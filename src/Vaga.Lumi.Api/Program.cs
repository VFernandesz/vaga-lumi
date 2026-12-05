using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Vaga.Lumi.Api.Authentication;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Infrastructure;
using Vaga.Lumi.Infrastructure.Persistence;

// Marks the checks that answer "can this instance serve traffic", as opposed to "is the process
// alive". One constant, so the registration below and the endpoint cannot drift apart.
const string readyTag = "ready";

var builder = WebApplication.CreateBuilder(args);

// Errors leave the API as ProblemDetails; details are suppressed outside Development by the host defaults.
builder.Services.AddProblemDetails();

// The owner every personal query is scoped to. Registered before AddInfrastructure, which resolves
// it into the DbContext. There is no login yet, so this yields null and the global filter hides
// every personal row — the scoping is proven before anything can authenticate.
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, HttpContextCurrentUser>();

builder.Services.AddInfrastructure(builder.Configuration);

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

app.UseExceptionHandler();
app.UseStatusCodePages();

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

app.Run();
