# Offline dashboard of energy community eg-ttm.
# Build from the repo root:  docker build -f src/EgDashboard.Web/Dockerfile -t eg-ttm-dashboard:local .
# Run (local only):           docker run --rm -p 127.0.0.1:8080:8080 -e OctoMesh__ClientSecret -v eg-ttm-dashboard-data:/data eg-ttm-dashboard:local
# The client secret is never part of the image: pass it at run time.

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

# Restore first (cached as long as project files and package versions do not change).
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/EgDashboard.Core/EgDashboard.Core.csproj src/EgDashboard.Core/
COPY src/EgDashboard.OctoMesh/EgDashboard.OctoMesh.csproj src/EgDashboard.OctoMesh/
COPY src/EgDashboard.Web/EgDashboard.Web.csproj src/EgDashboard.Web/
COPY src/EgTtm.DataCache.Contracts/EgTtm.DataCache.Contracts.csproj src/EgTtm.DataCache.Contracts/
COPY src/EgTtm.Trader.Contracts/EgTtm.Trader.Contracts.csproj src/EgTtm.Trader.Contracts/
RUN dotnet restore src/EgDashboard.Web/EgDashboard.Web.csproj

# No --no-restore here: the SDK adds the package with blazor.web.js
# (Microsoft.AspNetCore.App.Internal.Assets) only when it sees the .razor files, which the
# cached restore above cannot. Without it the page loads but nothing is interactive.
COPY src/ src/
RUN dotnet publish src/EgDashboard.Web/EgDashboard.Web.csproj -c Release -o /out/app -p:UseAppHost=false \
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
    Data__CachePath=/data/eg-dashboard-cache.db

USER 1654
EXPOSE 8080
VOLUME ["/data"]
ENTRYPOINT ["dotnet", "EgDashboard.Web.dll"]
