using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Vaga.Lumi.Api.Authentication;
using Vaga.Lumi.Api.Contracts;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Matching;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Profiles;

namespace Vaga.Lumi.Api.Profiles;

internal static class ProfileEndpoints
{
    /// <summary>
    /// A hundred skills with a name, a weight and a count of years. Generous for the real thing and
    /// still a bound, so a caller cannot make the server buffer megabytes before validation runs.
    /// </summary>
    private const long MaxBodyBytes = 32 * 1024;

    public static void MapProfileEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        // Authorisation on the group, as with the credential routes: a route added later is
        // protected by default rather than by whoever adds it remembering.
        var group = endpoints.MapGroup("/me")
            .RequireAuthorization();

        group.MapGet("/profile", async (
            IProfileStore store,
            CancellationToken cancellationToken) =>
        {
            var profile = await store.GetAsync(cancellationToken).ConfigureAwait(false);

            return Results.Ok(profile is null ? ProfileResponse.Empty : Describe(profile));
        })
        .WithName("Profile");

        group.MapPut("/profile", async (
            SaveProfileRequest request,
            IValidator<SaveProfileRequest> validator,
            IProfileStore store,
            JobMatcher matcher,
            CancellationToken cancellationToken) =>
        {
            var validation = await validator
                .ValidateAsync(request, cancellationToken)
                .ConfigureAwait(false);

            if (!validation.IsValid)
            {
                return Results.ValidationProblem(validation.ToDictionary());
            }

            // Every value below has been checked above, which is why these calls can throw and
            // nothing catches them: reaching a throw here would mean the validator and the domain
            // had drifted apart, and a 500 is the right answer to that — it is a bug, not input.
            var saved = await store
                .SaveAsync(ToDraft(request), cancellationToken)
                .ConfigureAwait(false);

            if (saved.Changed)
            {
                // In the request, not in the background. Every score the person is about to look at
                // was computed against the profile they just replaced, and a job list sorted by
                // yesterday's profile is the kind of wrong that looks like it is working. The cost
                // is bounded by the catalogue's size and only the rows whose score moved are
                // written, so a second save of the same profile does none of this.
                await matcher.RecalculateAsync(cancellationToken).ConfigureAwait(false);
            }

            return Results.Ok(Describe(saved.Profile));
        })
        .WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes))
        .AddEndpointFilter<AntiforgeryFilter>()
        .WithName("SaveProfile");
    }

    private static ProfileDraft ToDraft(SaveProfileRequest request) => new()
    {
        TargetSeniority = ProfileWire.TryReadSeniority(request.TargetSeniority, out var seniority)
            ? seniority
            : null,
        PreferredHiringModels = [.. (request.PreferredHiringModels ?? []).Select(Read)],
        Skills = [.. (request.Skills ?? []).Select(Read)],
    };

    /// <summary>
    /// Reads one value the validator has already approved.
    /// </summary>
    /// <remarks>
    /// Both of these throw rather than skip. Anything that does not parse has already been refused
    /// with a 400, so reaching the throw means the validator and this mapper have drifted apart —
    /// and silently dropping the value would make that drift look like a profile the person saved.
    /// </remarks>
    private static JobHiringModel Read(string? model) =>
        ProfileWire.TryReadHiringModel(model, out var read)
            ? read
            : throw new InvalidOperationException($"'{model}' is not a hiring model.");

    /// <inheritdoc cref="Read(string?)"/>
    private static ProfileSkill Read(SaveProfileSkillRequest? skill) =>
        skill?.Name is { } name
            ? ProfileSkill.Create(name, skill.Weight, skill.Years)
            : throw new InvalidOperationException("A skill with no name reached the mapper.");

    /// <summary>
    /// The stored profile as the wire sees it.
    /// </summary>
    /// <remarks>
    /// The canonical key travels beside the display name. A screen shows the name, and the key is
    /// what a filter URL will carry in the next phase item — so the caller never has to guess how
    /// the server spelled it.
    /// </remarks>
    private static ProfileResponse Describe(Profile profile) => new(
        profile.TargetSeniority?.ToString(),
        [.. profile.PreferredHiringModels.Select(model => model.ToString())],
        [.. profile.Skills.Select(skill => new ProfileSkillResponse(
            skill.Key.Value,
            skill.DisplayName,
            skill.Weight,
            skill.Years))],
        profile.UpdatedAt);
}
