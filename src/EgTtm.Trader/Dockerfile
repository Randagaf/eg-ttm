# Trader service of energy community eg-ttm: forecast, E_net, at most one position per delivery day.
# Build from the repo root:  docker build -f src/EgTtm.Trader/Dockerfile -t eg-ttm-trader:local .
# Run (local only):           docker run --rm -p 127.0.0.1:8090:8080 -e DataCache__BaseUrl -e DataCache__ApiKey -e Trader__Callers__operator -v eg-ttm-trader:/data eg-ttm-trader:local
# Keys (data cache, trading platform, callers) are never part of the image: pass them at run time.
# Without TradingPlatform__* the trader starts but plans and sends nothing (docu/operations.md#trader).

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

# Restore first (cached as long as project files and package versions do not change).
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/EgTtm.DataCache.Contracts/EgTtm.DataCache.Contracts.csproj src/EgTtm.DataCache.Contracts/
COPY src/EgTtm.Trader.Contracts/EgTtm.Trader.Contracts.csproj src/EgTtm.Trader.Contracts/
COPY src/EgTtm.TradingPlatform/EgTtm.TradingPlatform.csproj src/EgTtm.TradingPlatform/
COPY src/EgTtm.Hosting/EgTtm.Hosting.csproj src/EgTtm.Hosting/
COPY src/EgTtm.Trader/EgTtm.Trader.csproj src/EgTtm.Trader/
RUN dotnet restore src/EgTtm.Trader/EgTtm.Trader.csproj

COPY src/ src/
RUN dotnet publish src/EgTtm.Trader/EgTtm.Trader.csproj -c Release -o /out/app -p:UseAppHost=false \
    && mkdir -p /out/data

# Runtime: Ubuntu chiseled (no shell, no package manager), non-root user "app" (UID 1654),
# "extra" = ICU and tzdata, needed for Europe/Vienna delivery days.
FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute-chiseled-extra AS runtime
WORKDIR /app
COPY --from=build /out/app .
COPY --from=build --chown=1654:1654 /out/data /data

ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    Logging__Format=json \
    Trader__StorePath=/data/eg-ttm-trader.db

USER 1654
EXPOSE 8080
VOLUME ["/data"]
ENTRYPOINT ["dotnet", "EgTtm.Trader.dll"]
