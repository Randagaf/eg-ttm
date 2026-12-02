# Data cache service of energy community eg-ttm (the only OctoMesh reader).
# Build from the repo root:  docker build -f src/EgTtm.DataCache/Dockerfile -t eg-ttm-data-cache:local .
# Run (local only):           docker run --rm -p 127.0.0.1:8081:8080 -e OctoMesh__ClientSecret -e InternalApi__Callers__dashboard -v eg-ttm-data-cache:/data eg-ttm-data-cache:local
# Secrets (OctoMesh client secret, caller keys) are never part of the image: pass them at run time.

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

# Restore first (cached as long as project files and package versions do not change).
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/EgDashboard.Core/EgDashboard.Core.csproj src/EgDashboard.Core/
COPY src/EgDashboard.OctoMesh/EgDashboard.OctoMesh.csproj src/EgDashboard.OctoMesh/
COPY src/EgTtm.DataCache.Contracts/EgTtm.DataCache.Contracts.csproj src/EgTtm.DataCache.Contracts/
COPY src/EgTtm.Hosting/EgTtm.Hosting.csproj src/EgTtm.Hosting/
COPY src/EgTtm.DataCache/EgTtm.DataCache.csproj src/EgTtm.DataCache/
RUN dotnet restore src/EgTtm.DataCache/EgTtm.DataCache.csproj

COPY src/ src/
RUN dotnet publish src/EgTtm.DataCache/EgTtm.DataCache.csproj -c Release -o /out/app -p:UseAppHost=false \
    && mkdir -p /out/data

# Runtime: Ubuntu chiseled (no shell, no package manager), non-root user "app" (UID 1654),
# "extra" = ICU and tzdata, needed for Europe/Vienna community days.
FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute-chiseled-extra AS runtime
WORKDIR /app
COPY --from=build /out/app .
COPY --from=build --chown=1654:1654 /out/data /data

ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    Logging__Format=json \
    Data__CachePath=/data/eg-ttm-data-cache.db

USER 1654
EXPOSE 8080
VOLUME ["/data"]
ENTRYPOINT ["dotnet", "EgTtm.DataCache.dll"]
