# Vaga.Lumi

[![CI](https://github.com/VFernandesz/vaga-lumi/actions/workflows/ci.yml/badge.svg)](https://github.com/VFernandesz/vaga-lumi/actions/workflows/ci.yml)
[![CodeQL](https://github.com/VFernandesz/vaga-lumi/actions/workflows/codeql.yml/badge.svg)](https://github.com/VFernandesz/vaga-lumi/actions/workflows/codeql.yml)

Self-hosted job-search copilot for developers: syncs remote jobs from the [Rebase Jobs](https://rebasedev.com.br/jobs/) API,
scores each one against your profile with an explainable match, tracks your applications in a kanban pipeline
and prepares a tailored resume per job. **Lumi** is the assistant behind the AI-powered actions.

> Status: early development. See [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) for how it is put
> together and [`docs/PLAN.md`](docs/PLAN.md) for where it is going.

## Stack

.NET 10 · ASP.NET Core · EF Core · PostgreSQL · Next.js · TypeScript · Docker Compose

## Running locally

Requires Docker and the .NET 10 SDK.

```bash
cp .env.example .env     # then edit: the stack refuses to start with placeholders
docker compose up -d     # api, worker and db
curl http://127.0.0.1:8080/health/live
docker compose down
```

Only `api` publishes a port, and only on `127.0.0.1`. PostgreSQL is reachable from the compose
network and nowhere else. Both .NET services run from chiseled images as a non-root user, with a
read-only root filesystem and all Linux capabilities dropped.

To work outside containers:

```bash
dotnet restore --locked-mode
dotnet build
dotnet test
dotnet run --project src/Vaga.Lumi.Api
```

## Security

Security is a first-class requirement of this project. See [`SECURITY.md`](SECURITY.md).

## License

[MIT](LICENSE)
