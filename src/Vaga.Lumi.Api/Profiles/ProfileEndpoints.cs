using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Vaga.Lumi.Api.Authentication;
using Vaga.Lumi.Api.Contracts;
using Vaga.Lumi.Application.Abstractions;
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
            var profile = await store
                .SaveAsync(ToDraft(request), cancellationToken)
                .ConfigureAwait(false);

            return Results.Ok(Describe(profile));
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
        PreferredHiringModels = [.. Read(request.PreferredHiringModels)],
        Skills = [.. Read(request.Skills)],
    };

    private static IEnumerable<JobHiringModel> Read(IReadOnlyList<string?>? models)
    {
        foreach (var model in models ?? [])
        {
            if (ProfileWire.TryReadHiringModel(model, out var read))
            {
                yield return read;
            }
        }
    }

    private static IEnumerable<ProfileSkill> Read(IReadOnlyList<SaveProfileSkillRequest?>? skills)
    {
        foreach (var skill in skills ?? [])
        {
            if (skill?.Name is { } name)
            {
                yield return ProfileSkill.Create(name, skill.Weight, skill.Years);
            }
        }
    }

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
