var builder = WebApplication.CreateBuilder(args);

// Errors leave the API as ProblemDetails; details are suppressed outside Development by the host defaults.
builder.Services.AddProblemDetails();

// No checks registered yet: the PostgreSQL readiness check lands with the DbContext (phase 1).
builder.Services.AddHealthChecks();

builder.Services.AddOpenApi();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// Plain "Healthy" text, no internal details in the body.
app.MapHealthChecks("/health/live");
app.MapHealthChecks("/health/ready");

app.Run();
