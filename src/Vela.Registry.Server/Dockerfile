# syntax=docker/dockerfile:1
# Build from the repository root:
#   docker build -f src/Vela.Registry.Server/Dockerfile -t vela-registry .

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /source

# Restoring first keeps the packages in a layer that only a project file change invalidates.
COPY global.json Directory.Build.props VERSION ./
COPY src/Vela.Packages/Vela.Packages.csproj src/Vela.Packages/
COPY src/Vela.Registry.Server/Vela.Registry.Server.csproj src/Vela.Registry.Server/
RUN dotnet restore src/Vela.Registry.Server -a $TARGETARCH

COPY src/Vela.Packages/ src/Vela.Packages/
COPY src/Vela.Registry.Server/ src/Vela.Registry.Server/
RUN dotnet publish src/Vela.Registry.Server -c Release -a $TARGETARCH --no-restore --no-self-contained -o /app \
    && mkdir -p /empty/data /empty/keys

# The chiseled image has no shell and no package manager, and its default user is 'app' (1654).
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
WORKDIR /app
COPY --from=build /app ./

# A new named volume takes the owner of the directory it covers.
COPY --from=build --chown=1654:1654 /empty/ /

# The server writes only to /data, so it runs with a read-only root file system: TMPDIR is its staging directory, which
# ASP.NET Core also uses for the keys that protect two-factor secrets, and the diagnostics socket is off.
ENV Registry__DataPath=/data \
    Registry__KeysPath=/keys \
    TMPDIR=/data/uploads \
    DOTNET_EnableDiagnostics=0
USER 1654:1654
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --start-interval=2s --retries=3 CMD ["/app/vela-registry", "healthcheck"]
ENTRYPOINT ["/app/vela-registry"]
