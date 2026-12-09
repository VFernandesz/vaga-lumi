using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Vaga.Lumi.Api.Authentication;
using Vaga.Lumi.Api.Contracts;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Resumes;
using Vaga.Lumi.Domain.Resumes;

namespace Vaga.Lumi.Api.Resumes;

internal static class ResumeEndpoints
{
    /// <summary>
    /// Twenty-five jobs with twelve bullets each, plus education and skills. Generous for the real
    /// thing and still a bound, so a caller cannot make the server buffer megabytes before
    /// validation runs — which is the half of security rule 5 a validator cannot do by itself.
    /// </summary>
    private const long MaxBodyBytes = 128 * 1024;

    public static void MapResumeEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        // Authorisation on the group, as with the profile routes: a route added later is protected
        // by default rather than by whoever adds it remembering.
        var group = endpoints.MapGroup("/me/resume")
            .RequireAuthorization();

        group.MapGet("/", async (
            IResumeStore store,
            CancellationToken cancellationToken) =>
        {
            var current = await store.GetCurrentAsync(cancellationToken).ConfigureAwait(false);

            // 404 rather than an empty document. A résumé with no name is not a thing this model
            // can hold, so there is no honest empty shape to answer with — and a screen needs to
            // tell "nothing saved yet" apart from "saved and blank", which is unreachable.
            return current is null
                ? Results.Problem(
                    title: "You have not saved a résumé yet.",
                    detail: "Save one and this will answer with its current version.",
                    statusCode: StatusCodes.Status404NotFound)
                : Results.Ok(Describe(current, isCurrent: true));
        })
        .WithName("CurrentResume");

        group.MapGet("/versions", async (
            [AsParameters] ResumeHistoryRequest request,
            IValidator<ResumeHistoryRequest> validator,
            IResumeStore store,
            CancellationToken cancellationToken) =>
        {
            var validation = await validator
                .ValidateAsync(request, cancellationToken)
                .ConfigureAwait(false);

            if (!validation.IsValid)
            {
                return Results.ValidationProblem(validation.ToDictionary());
            }

            var history = await store
                .ListAsync(request.ToQuery(), cancellationToken)
                .ConfigureAwait(false);

            return Results.Ok(new ResumeHistoryResponse(
                [
                    .. history.Versions.Select(version => new ResumeSummaryResponse(
                        version.Version,
                        version.FullName,
                        version.Headline,
                        version.ExperienceCount,
                        version.SkillCount,
                        version.IsCurrent,
                        version.CreatedAt)),
                ],
                history.Total,
                history.Page,
                history.PageSize));
        })
        .WithName("ResumeVersions");

        group.MapGet("/versions/{version:int}", async (
            int version,
            IResumeStore store,
            CancellationToken cancellationToken) =>
        {
            var found = await store.GetAsync(version, cancellationToken).ConfigureAwait(false);

            if (found is null)
            {
                return Results.Problem(
                    title: "There is no such version of your résumé.",
                    statusCode: StatusCodes.Status404NotFound);
            }

            var current = await store.GetCurrentAsync(cancellationToken).ConfigureAwait(false);

            return Results.Ok(Describe(found, found.Version == current?.Version));
        })
        .WithName("ResumeVersion");

        group.MapPut("/", async (
            SaveResumeRequest request,
            IValidator<SaveResumeRequest> validator,
            IResumeStore store,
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
                .SaveAsync(ToDocument(request), cancellationToken)
                .ConfigureAwait(false);

            // 200 either way, and the version in the body says which it was. A 201 for the new one
            // and a 200 for the no-op would make a client branch on the status code to learn
            // something the body already states, and a re-sent save is not an error.
            return Results.Ok(Describe(saved.Version, isCurrent: true));
        })
        .WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes))
        .AddEndpointFilter<AntiforgeryFilter>()
        .WithName("SaveResume");
    }

    /// <summary>
    /// Builds the document from a request the validator has already approved.
    /// </summary>
    /// <remarks>
    /// The <c>!</c> and the throwing parses are deliberate. Anything that did not parse has been
    /// refused with a 400 naming the field, so reaching one of them means this mapper and the
    /// validator have drifted apart — and silently dropping a value would make that drift look
    /// like a résumé the person saved.
    /// </remarks>
    private static ResumeDocument ToDocument(SaveResumeRequest request) => ResumeDocument.Create(
        ResumeHeader.Create(
            request.Header!.FullName!,
            request.Header.Headline,
            request.Header.Location,
            request.Header.Email,
            request.Header.Phone),
        request.Summary,
        [.. (request.Experience ?? []).Select(Read)],
        [.. (request.Education ?? []).Select(Read)],
        [.. (request.Skills ?? []).Select(name => ResumeSkill.Create(name!))]);

    private static ResumeExperience Read(SaveResumeExperienceRequest? entry) =>
        ResumeExperience.Create(
            entry!.Company!,
            entry.Role!,
            YearMonth.Parse(entry.Start!),
            entry.End is null ? null : YearMonth.Parse(entry.End),
            [.. (entry.Bullets ?? []).Select(line =>
                ResumeBullet.Create(line!.Text!, [.. (line.Skills ?? []).Select(skill => skill!)]))]);

    private static ResumeEducation Read(SaveResumeEducationRequest? entry) =>
        ResumeEducation.Create(
            entry!.Institution!,
            entry.Course!,
            YearMonth.Parse(entry.Start!),
            entry.End is null ? null : YearMonth.Parse(entry.End));

    /// <summary>The stored version as the wire sees it.</summary>
    private static ResumeResponse Describe(ResumeVersion resume, bool isCurrent) => new(
        resume.Version,
        isCurrent,
        resume.CreatedAt,
        new ResumeHeaderResponse(
            resume.Document.Header.FullName,
            resume.Document.Header.Headline,
            resume.Document.Header.Location,
            resume.Document.Header.Email,
            resume.Document.Header.Phone),
        resume.Document.Summary,
        [
            .. resume.Document.Experience.Select(entry => new ResumeExperienceResponse(
                entry.Company,
                entry.Role,
                entry.Start.ToString(),
                entry.End?.ToString(),
                [
                    .. entry.Bullets.Select(line => new ResumeBulletResponse(
                        line.Text,
                        [.. line.Skills.Select(skill => skill.Value)])),
                ])),
        ],
        [
            .. resume.Document.Education.Select(entry => new ResumeEducationResponse(
                entry.Institution,
                entry.Course,
                entry.Start.ToString(),
                entry.End?.ToString())),
        ],
        [
            .. resume.Document.Skills.Select(skill =>
                new ResumeSkillResponse(skill.Key.Value, skill.DisplayName)),
        ]);
}
