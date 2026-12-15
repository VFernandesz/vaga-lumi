# syntax=docker/dockerfile:1

# The SDK tag is pinned to the exact version global.json asks for. A floating 10.0 tag could
# resolve to a feature band below 10.0.4xx, and the build would fail on the SDK check.
FROM mcr.microsoft.com/dotnet/sdk:10.0.404-noble AS build
WORKDIR /src

# Restore sees only the files that shape the dependency graph, so editing C# does not
# invalidate the restore layer.
COPY global.json NuGet.config Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Vaga.Lumi.Domain/Vaga.Lumi.Domain.csproj src/Vaga.Lumi.Domain/packages.lock.json src/Vaga.Lumi.Domain/
COPY src/Vaga.Lumi.Application/Vaga.Lumi.Application.csproj src/Vaga.Lumi.Application/packages.lock.json src/Vaga.Lumi.Application/
COPY src/Vaga.Lumi.Infrastructure/Vaga.Lumi.Infrastructure.csproj src/Vaga.Lumi.Infrastructure/packages.lock.json src/Vaga.Lumi.Infrastructure/
COPY src/Vaga.Lumi.Worker/Vaga.Lumi.Worker.csproj src/Vaga.Lumi.Worker/packages.lock.json src/Vaga.Lumi.Worker/
RUN dotnet restore src/Vaga.Lumi.Worker/Vaga.Lumi.Worker.csproj --locked-mode

COPY src/ src/
RUN dotnet publish src/Vaga.Lumi.Worker/Vaga.Lumi.Worker.csproj \
        --configuration Release \
        --no-restore \
        --output /app

# The mount point for the generated PDFs, which this host writes. It exists only so the COPY below
# can set its owner: the final image is chiseled, with no shell, so mkdir and chown are not
# available there.
RUN mkdir -p /files

# Runtime, not aspnet: the worker serves no HTTP and publishes no port.
# Chiseled: no shell, no package manager, no root. Nothing to pivot to if the app is breached.
# The minor tag floats on purpose so a rebuild picks up runtime security patches.
FROM mcr.microsoft.com/dotnet/runtime:10.0-noble-chiseled AS final
WORKDIR /app
COPY --from=build /app .

# Docker seeds a fresh named volume from the image of whichever container mounts it first,
# ownership included. Both hosts mount this one and either may start first, so both images carry
# the directory owned by the non-root user — or a worker that won the race would leave the volume
# root-owned and fail to write its first PDF.
COPY --from=build --chown=$APP_UID:$APP_UID /files /files

# APP_UID is defined by the chiseled base image (non-root).
USER $APP_UID
ENTRYPOINT ["./Vaga.Lumi.Worker"]
