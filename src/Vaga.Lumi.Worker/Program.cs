using Vaga.Lumi.Infrastructure.Observability;
using Vaga.Lumi.Worker;

var builder = Host.CreateApplicationBuilder(args);

// The same set-up as the API, from the same place: one masking formatter, not two that drift.
builder.AddVagaLumiLogging();

builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
