var builder = WebApplication.CreateBuilder(args);

// Errors leave the API as ProblemDetails; details are suppressed outside Development by the host defaults.
builder.Services.AddProblemDetails();

builder.Services.AddHealthChecks();

builder.Services.AddOpenApi();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// Liveness only: the process is up and serving. Plain "Healthy" text, no internal details in the body.
// There is deliberately no /health/ready yet — a readiness probe with no checks registered would
// report Healthy while PostgreSQL is down. It lands in phase 1, with the DbContext it should check.
app.MapHealthChecks("/health/live");

app.Run();
