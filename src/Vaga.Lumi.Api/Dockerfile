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
COPY src/Vaga.Lumi.Api/Vaga.Lumi.Api.csproj src/Vaga.Lumi.Api/packages.lock.json src/Vaga.Lumi.Api/
RUN dotnet restore src/Vaga.Lumi.Api/Vaga.Lumi.Api.csproj --locked-mode

COPY src/ src/
RUN dotnet publish src/Vaga.Lumi.Api/Vaga.Lumi.Api.csproj \
        --configuration Release \
        --no-restore \
        --output /app

# An empty directory to carry into the final image as the mount point for the Data Protection
# key ring. It exists only so the COPY below can set its owner: the final image is chiseled, with
# no shell, so mkdir and chown are not available there.
# /files is the same for the generated PDFs, which this host serves.
RUN mkdir -p /keys /files

# Chiseled: no shell, no package manager, no root. Nothing to pivot to if the app is breached.
# The minor tag floats on purpose so a rebuild picks up runtime security patches.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled AS final
WORKDIR /app
COPY --from=build /app .

# Docker seeds a fresh named volume from whatever the image holds at the mount point, ownership
# included. Without this the volume would be created root-owned, and the non-root process would
# fail to write its first key — at the moment the first user saves a token, not at start-up.
COPY --from=build --chown=$APP_UID:$APP_UID /keys /keys
COPY --from=build --chown=$APP_UID:$APP_UID /files /files

# APP_UID is defined by the chiseled base image (non-root).
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["./Vaga.Lumi.Api"]
