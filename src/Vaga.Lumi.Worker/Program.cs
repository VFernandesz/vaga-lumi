using Vaga.Lumi.Infrastructure;
using Vaga.Lumi.Infrastructure.Catalog;
using Vaga.Lumi.Infrastructure.Interests;
using Vaga.Lumi.Infrastructure.Observability;
using Vaga.Lumi.Infrastructure.Tailoring;

var builder = Host.CreateApplicationBuilder(args);

// The same set-up as the API, from the same place: one masking formatter, not two that drift.
builder.AddVagaLumiLogging();

// The database, the Data Protection key ring and the Rebase clients. The key ring has to be the
// same one the API writes with: it is what the stored tokens were encrypted under, and this host
// is the one that decrypts them.
builder.Services.AddInfrastructure(builder.Configuration);

// The scheduler, and with it the only ICurrentUser this host has — one declared per scope, since a
// background round has no request to read an identity from.
builder.Services.AddCatalogSync(builder.Configuration);

// The outbox that forwards hidden jobs to the provider. After the line above, which is what
// registers the per-scope identity a delivery pass runs under.
builder.Services.AddInterestDelivery(builder.Configuration);

// The tailored résumés: the poll that draws the PDFs somebody asked for. Also after the per-scope
// identity, for the same reason.
builder.Services.AddTailoring(builder.Configuration);

var host = builder.Build();
host.Run();
