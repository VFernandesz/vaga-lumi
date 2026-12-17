using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Net.Http.Headers;
using Vaga.Lumi.Api.Authentication;
using Vaga.Lumi.Api.Contracts;
using Vaga.Lumi.Api.Jobs;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Tailoring;
using Vaga.Lumi.Domain.Tailoring;

namespace Vaga.Lumi.Api.Tailoring;

internal static class TailoringEndpoints
{
    /// <summary>The burst limit on asking for a tailored résumé, per signed-in user.</summary>
    internal const string RequestRateLimitPolicy = "tailoring";

    /// <summary>
    /// How many generations the job page lists. A bound on a list nobody pages through: twenty is
    /// more than a person makes for one job, and the daily limit keeps it so.
    /// </summary>
    private const int ListLimit = 20;

    /// <summary>
    /// A body that names a method, or a manual one with its pasted answer: an answer of the largest
    /// size the validator accepts, every character of it escaped to the six bytes of <c>\u0001</c>,
    /// still fits, so the validator — not the transport — is what refuses an answer that is too long.
    /// </summary>
    internal const long MaxBodyBytes = 512 * 1024;

    public static void MapTailoringEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var forJob = endpoints.MapGroup("/jobs/{slug}/tailored-resumes")
            .RequireAuthorization();

        forJob.MapPost("/", async (
            string slug,
            [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RequestTailoredResumeRequest? body,
            IValidator<RequestTailoredResumeRequest> validator,
            ITailoredResumeStore store,
            CancellationToken cancellationToken) =>
        {
            if (JobEndpoints.TooLong(slug) is { } refusal)
            {
                return refusal;
            }

            // No body is the rules, which is what every client sent before there was a choice.
            body ??= new RequestTailoredResumeRequest(null);

            var validation = await validator.ValidateAsync(body, cancellationToken).ConfigureAwait(false);

            if (!validation.IsValid)
            {
                return Results.ValidationProblem(validation.ToDictionary());
            }

            TailoringRequest request;

            if (body.Method == RequestTailoredResumeRequest.Manual)
            {
                request = await store
                    .RequestManualAsync(slug, body.Answer!, body.Fingerprint!, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                var method = body.Method == RequestTailoredResumeRequest.Llm
                    ? TailoringMethod.Llm
                    : TailoringMethod.Rules;

                request = await store.RequestAsync(slug, method, cancellationToken).ConfigureAwait(false);
            }

            return request.Outcome switch
            {
                // 202: the PDF is drawn by the worker, so what exists now is the request. The
                // Location is the row a screen polls until it is ready or failed.
                TailoringRequestOutcome.Queued => Results.Accepted(
                    $"/tailored-resumes/{request.Resume!.Id}",
                    Describe(request.Resume)),

                // 200 with the row already in flight: asking twice is not an error, and the answer
                // is the same thing to watch.
                TailoringRequestOutcome.AlreadyQueued => Results.Ok(Describe(request.Resume!)),

                TailoringRequestOutcome.JobNotFound => Results.Problem(
                    title: "There is no such job.",
                    statusCode: StatusCodes.Status404NotFound),

                TailoringRequestOutcome.NoBaseResume => Results.Problem(
                    title: "Save your résumé first.",
                    detail: "A tailored résumé is cut from your base résumé, and you have not saved one.",
                    statusCode: StatusCodes.Status409Conflict),

                TailoringRequestOutcome.LimitReached => new LimitReachedResult(
                    request.RetryAt!.Value,
                    "You have reached today's limit of tailored résumés.",
                    "The limit counts the last 24 hours, so a slot opens as the oldest request ages out."),

                // 409, not 503: nothing will change by waiting. The server's operator has to set a
                // provider, and until then the screen should not offer the button at all.
                TailoringRequestOutcome.ModelNotConfigured => Results.Problem(
                    title: "No model is configured on this server.",
                    detail: "Ask for the rules-based kind, or set a model provider in the server's configuration.",
                    statusCode: StatusCodes.Status409Conflict),

                TailoringRequestOutcome.CostCapReached => new LimitReachedResult(
                    request.RetryAt!.Value,
                    "You have reached today's AI budget.",
                    "The budget counts the tokens of the last 24 hours, so it frees up as the oldest requests age out. The rules-based kind is still available."),

                // 409: the copy is stale, and copying again is the way out.
                TailoringRequestOutcome.SelectionChanged => Results.Problem(
                    title: "The job or the résumé changed since the prompt was copied.",
                    detail: "Copy the prompt again and ask your assistant once more.",
                    statusCode: StatusCodes.Status409Conflict),

                TailoringRequestOutcome.AnswerUnreadable => Results.Problem(
                    title: "The answer is not in the shape asked for.",
                    detail: "Paste the assistant's whole answer; it should hold a JSON object with a \"bullets\" list.",
                    statusCode: StatusCodes.Status422UnprocessableEntity),

                // 409: nothing is wrong with the request — a pasted answer, or a click for another
                // kind — and sending it again once the row in flight ends is the way out.
                TailoringRequestOutcome.StillGenerating => Results.Problem(
                    title: "A generation for this job is still running.",
                    detail: "Wait for it to finish, then try again.",
                    statusCode: StatusCodes.Status409Conflict),

                TailoringRequestOutcome.AnswerMismatch => Results.Problem(
                    title: "The answer is not about the lines that were sent.",
                    detail: "Paste the whole answer from the chat the prompt was pasted into; it should name every line of that prompt, once.",
                    statusCode: StatusCodes.Status422UnprocessableEntity),

                _ => throw new InvalidOperationException($"Unknown outcome {request.Outcome}."),
            };
        })
        .WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes))
        .AddEndpointFilter<AntiforgeryFilter>()
        .RequireRateLimiting(RequestRateLimitPolicy)
        .WithName("RequestTailoredResume");

        // The prompt for the manual mode. A read: it creates nothing and spends nothing, so copying
        // and never pasting leaves no trace. It holds the person's own résumé lines, so it is kept
        // out of every cache.
        forJob.MapGet("/prompt", async (
            string slug,
            ITailoredResumeStore store,
            HttpContext http,
            CancellationToken cancellationToken) =>
        {
            if (JobEndpoints.TooLong(slug) is { } refusal)
            {
                return refusal;
            }

            var lookup = await store.GetManualPromptAsync(slug, cancellationToken).ConfigureAwait(false);

            http.Response.Headers.CacheControl = "private, no-store";

            return lookup.Status switch
            {
                ManualPromptStatus.Ready => Results.Ok(
                    new ManualPromptResponse(lookup.Prompt!.Text, lookup.Prompt.Fingerprint)),

                ManualPromptStatus.JobNotFound => Results.Problem(
                    title: "There is no such job.",
                    statusCode: StatusCodes.Status404NotFound),

                ManualPromptStatus.NoBaseResume => Results.Problem(
                    title: "Save your résumé first.",
                    detail: "A tailored résumé is cut from your base résumé, and you have not saved one.",
                    statusCode: StatusCodes.Status409Conflict),

                _ => throw new InvalidOperationException($"Unknown status {lookup.Status}."),
            };
        })
        .WithName("ManualTailoringPrompt");

        forJob.MapGet("/", async (
            string slug,
            ITailoredResumeStore store,
            LlmPolicy llm,
            CancellationToken cancellationToken) =>
        {
            if (JobEndpoints.TooLong(slug) is { } refusal)
            {
                return refusal;
            }

            var rows = await store
                .ListForJobAsync(slug, ListLimit, cancellationToken)
                .ConfigureAwait(false);

            return rows is null
                ? Results.Problem(title: "There is no such job.", statusCode: StatusCodes.Status404NotFound)
                : Results.Ok(new TailoredResumeListResponse([.. rows.Select(Describe)], llm.Enabled));
        })
        .WithName("TailoredResumesForJob");

        // By id, outside the job: the id is what a 202 hands back, and what the PDF link carries.
        // Somebody else's id answers 404 like one that never existed — the query filter makes the
        // two indistinguishable, which is the point.
        var byId = endpoints.MapGroup("/tailored-resumes/{id:guid}")
            .RequireAuthorization();

        byId.MapGet("/", async (
            Guid id,
            ITailoredResumeStore store,
            CancellationToken cancellationToken) =>
        {
            var row = await store.GetAsync(id, cancellationToken).ConfigureAwait(false);

            return row is null ? NotFound() : Results.Ok(Describe(row));
        })
        .WithName("TailoredResume");

        byId.MapGet("/pdf", async (
            Guid id,
            ITailoredResumeStore store,
            IFileStorage files,
            HttpContext http,
            CancellationToken cancellationToken) =>
        {
            var row = await store.GetAsync(id, cancellationToken).ConfigureAwait(false);

            if (row is null)
            {
                return NotFound();
            }

            if (row.Status != TailoringStatus.Ready || row.FileKey is null)
            {
                return Results.Problem(
                    title: "This résumé has no PDF.",
                    detail: row.Status == TailoringStatus.Pending
                        ? "It is still being drawn."
                        : "Its generation failed.",
                    statusCode: StatusCodes.Status409Conflict);
            }

            // The key comes from the row, never from the request: the route names a row the
            // filter has already scoped to this person, and the row names the file.
            var stream = await files.OpenReadAsync(row.FileKey, cancellationToken).ConfigureAwait(false);

            if (stream is null)
            {
                return NotFound();
            }

            // A résumé is personal: kept out of any shared cache, and never sniffed into something
            // a browser would run.
            http.Response.Headers.CacheControl = "private, no-store";
            http.Response.Headers.XContentTypeOptions = "nosniff";

            return Results.File(
                stream,
                "application/pdf",
                fileDownloadName: string.Create(
                    CultureInfo.InvariantCulture,
                    $"curriculo-{row.RequestedAt:yyyy-MM-dd}.pdf"));
        })
        .WithName("TailoredResumePdf");
    }

    /// <summary>
    /// The per-user burst limit, registered with the other policies in <c>Program</c>.
    /// </summary>
    /// <remarks>
    /// A burst limit only. The daily limit is counted in the database, where it survives a restart
    /// and is shared by every instance; this one stops a stuck button from queueing a dozen rows in
    /// a second, which the daily count would let through until it was spent.
    /// </remarks>
    internal static RateLimitPartition<string> Partition(HttpContext http) =>
        RateLimitPartition.GetFixedWindowLimiter(
            http.User.FindFirstValue(ClaimTypes.NameIdentifier)
                ?? http.Connection.RemoteIpAddress?.ToString()
                ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            });

    private static IResult NotFound() =>
        Results.Problem(title: "There is no such tailored résumé.", statusCode: StatusCodes.Status404NotFound);

    private static TailoredResumeResponse Describe(TailoredResume row) => new(
        row.Id,
        row.Status.ToString(),
        row.Method.ToString(),
        row.BaseVersion,
        row.RequestedAt,
        row.CompletedAt,
        [.. row.Matched.Select(skill => skill.Value)],
        row.KeptBullets,
        row.DroppedBullets,
        row.FileSize,
        row.Failure?.ToString(),
        row.Model,
        row.RewrittenBullets);

    /// <summary>
    /// A 429 that says when to come back: <c>Retry-After</c> in seconds, and the moment in the body.
    /// </summary>
    private sealed class LimitReachedResult(DateTimeOffset retryAt, string title, string detail) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            ArgumentNullException.ThrowIfNull(httpContext);

            var time = httpContext.RequestServices.GetRequiredService<TimeProvider>();
            var wait = retryAt - time.GetUtcNow();
            var seconds = Math.Max(1, (long)Math.Ceiling(wait.TotalSeconds));

            httpContext.Response.Headers[HeaderNames.RetryAfter] =
                seconds.ToString(CultureInfo.InvariantCulture);

            return Results.Problem(
                    title: title,
                    detail: detail,
                    statusCode: StatusCodes.Status429TooManyRequests,
                    extensions: new Dictionary<string, object?> { ["retryAt"] = retryAt })
                .ExecuteAsync(httpContext);
        }
    }
}
