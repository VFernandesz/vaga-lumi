using System.Threading.RateLimiting;
using FluentValidation;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Serilog;
using Vaga.Lumi.Api.Auditing;
using Vaga.Lumi.Api.Authentication;
using Vaga.Lumi.Api.Contracts;
using Vaga.Lumi.Api.Credentials;
using Vaga.Lumi.Api.Jobs;
using Vaga.Lumi.Api.Pipeline;
using Vaga.Lumi.Api.Profiles;
using Vaga.Lumi.Api.Resumes;
using Vaga.Lumi.Api.Tailoring;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Infrastructure;
using Vaga.Lumi.Infrastructure.Observability;
using Vaga.Lumi.Infrastructure.Persistence;

// Marks the checks that answer "can this instance serve traffic", as opposed to "is the process
// alive". One constant, so the registration below and the endpoint cannot drift apart.
const string readyTag = "ready";

var builder = WebApplication.CreateBuilder(args);

// First, so that anything logged during the rest of start-up already goes through the masker.
builder.AddVagaLumiLogging();

// Errors leave the API as ProblemDetails; details are suppressed outside Development by the host defaults.
builder.Services.AddProblemDetails();

// The owner every personal query is scoped to. Registered before AddInfrastructure, which resolves
// it into the DbContext. On an anonymous request it yields null and the global filter hides every
// personal row, which is the behaviour the scoping was proven against before login existed.
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, HttpContextCurrentUser>();
builder.Services.AddScoped<IRequestOrigin, HttpContextRequestOrigin>();

// Registered one by one rather than by scanning the assembly. That needs
// FluentValidation.DependencyInjectionExtensions, and a second package to save a line is a poor
// trade; it also means a validator nobody registered fails to resolve loudly at the endpoint
// instead of silently not running.
builder.Services.AddScoped<IValidator<SaveRebaseTokenRequest>, SaveRebaseTokenRequestValidator>();
builder.Services.AddScoped<IValidator<SaveProfileRequest>, SaveProfileRequestValidator>();
builder.Services.AddScoped<IValidator<JobListRequest>, JobListRequestValidator>();
builder.Services.AddScoped<IValidator<RequestTailoredResumeRequest>, RequestTailoredResumeRequestValidator>();
builder.Services.AddScoped<IValidator<MoveStageRequest>, MoveStageRequestValidator>();
builder.Services.AddScoped<IValidator<AddEventRequest>, AddEventRequestValidator>();
builder.Services.AddScoped<IValidator<SaveResumeRequest>, SaveResumeRequestValidator>();
builder.Services.AddScoped<IValidator<ResumeHistoryRequest>, ResumeHistoryRequestValidator>();

builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddVagaLumiAuthentication(builder.Configuration);

builder.Services.AddAntiforgery(options =>
{
    // The browser sends the token in a header, not a form field: this application posts JSON.
    options.HeaderName = "X-CSRF-TOKEN";
    options.Cookie.Name = "vagalumi.antiforgery";
    options.Cookie.SameSite = SameSiteMode.Lax;

    // SameAsRequest, where the session cookie uses Always, and the difference is forced rather
    // than chosen. The antiforgery system does not merely set the flag: it checks the request
    // scheme and throws "the current request is not an SSL request" when the policy is Always over
    // plain HTTP. There is no TLS locally (adr/0005), so Always would make every state-changing
    // call fail with a 500 in exactly the configuration the project ships. SameAsRequest tracks
    // the real scheme, which UseForwardedHeaders fills in, so it becomes Secure the moment this
    // runs behind TLS. The cookie is one half of a double submit and carries no authority alone.
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;

    // HttpOnly, like the session cookie. An earlier version of this cleared the flag, on the
    // reasoning that a double submit needs the page to read one half back. That is the Angular
    // XSRF-TOKEN design, not this one: the page gets its request token from the body of
    // GET /auth/antiforgery, and this cookie holds the other half, which only the server compares.
    // Nothing reads it from script, so letting script read it was exposure bought for nothing.
    options.Cookie.HttpOnly = true;
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    // Stricter on login than anywhere else, as the plan asks. Keyed by remote address because
    // there is no user yet: whoever is hammering the login has not identified themselves.
    options.AddPolicy(AuthEndpoints.LoginRateLimitPolicy, http =>
        RateLimitPartition.GetFixedWindowLimiter(
            http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }));

    // Per user, since by then there is one. See TailoringEndpoints.Partition for why a burst limit
    // sits beside the daily one.
    options.AddPolicy(TailoringEndpoints.RequestRateLimitPolicy, TailoringEndpoints.Partition);
});

// AddDbContextCheck opens a connection and runs a trivial query. That is the whole difference from
// the probe removed in phase 0, which reported Healthy with PostgreSQL down because it had no
// checks registered at all.
builder.Services.AddHealthChecks()
    .AddDbContextCheck<AppDbContext>(name: "postgres", tags: [readyTag]);

// The browser reaches `web`, never this service, so every request arrives through a proxy
// (docs/adr/0004-session-shape-and-single-origin.md). Without this, ASP.NET Core builds absolute
// URLs — the OAuth redirect_uri most importantly — from the internal scheme and host.
//
// Clearing KnownIPNetworks and KnownProxies trusts the headers from any caller, because the compose
// network assigns the proxy's address dynamically and there is no stable value to pin. The trade is
// acceptable only because of how this service is exposed: port 8080 is bound to 127.0.0.1, so a
// spoofed X-Forwarded-Proto requires local access to the host already. It must be revisited before
// this service is ever reachable from a network.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

builder.Services.AddOpenApi();

var app = builder.Build();

// Before anything that reads the scheme or host, so they already reflect the original request.
app.UseForwardedHeaders();

// An inclusion list, not an exclusion list. The default ASP.NET Core request log writes the
// query string, and this project puts a returnUrl there; more to the point, an exclusion list
// protects against the fields somebody remembered. This writes method, path, status and duration
// and has no way to say anything else — a header, a query string or a body cannot leak from a
// template that has no place to put them.
app.UseSerilogRequestLogging(options =>
{
    options.MessageTemplate =
        "{RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms";

    // Left empty deliberately. This is the hook that would enrich the request log with headers or
    // claims, and the whole point of the template above is that nothing arrives here to be added.
    options.EnrichDiagnosticContext = null;
});

app.UseExceptionHandler();
app.UseStatusCodePages();

// The middleware that enforces the policies registered above. Without it, RequireRateLimiting is
// metadata nobody reads: the routes accept the tag, every request goes through, and nothing fails —
// which is how the login limit went unenforced until AuthEndpointsTests.Login_IsRateLimited. After
// the routing and authentication the host adds on its own, so a policy can read the endpoint it
// applies to and the signed-in user.
app.UseRateLimiter();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// Liveness: the process is up and serving, with no dependency consulted. The predicate excludes
// every registered check, so adding one cannot silently turn this into a readiness probe.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });

// Readiness: PostgreSQL answers. 503 when it does not.
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains(readyTag),
});

app.MapAuthEndpoints();
app.MapCredentialEndpoints();
app.MapProfileEndpoints();
app.MapJobEndpoints();
app.MapPipelineEndpoints();
app.MapResumeEndpoints();
app.MapTailoringEndpoints();

app.Run();
