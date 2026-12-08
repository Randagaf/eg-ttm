# Trading platform simulator (whole trade contract, draft 0.3.1, in memory) for development only.
# Build from the repo root:  docker build -f tools/TradingPlatformSimulator/Dockerfile -t eg-ttm-trading-simulator:local .
# In Kubernetes it runs only as a sidecar of the trader, bound to 127.0.0.1 (deploy/components/trading-simulator).
# It has dev credentials (appsettings.Development.json) and no persistence: never put it behind an Ingress.

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

COPY global.json Directory.Build.props Directory.Packages.props ./
COPY tools/TradingPlatformSimulator/TradingPlatformSimulator.csproj tools/TradingPlatformSimulator/
RUN dotnet restore tools/TradingPlatformSimulator/TradingPlatformSimulator.csproj

COPY tools/TradingPlatformSimulator/ tools/TradingPlatformSimulator/
RUN dotnet publish tools/TradingPlatformSimulator/TradingPlatformSimulator.csproj -c Release -o /out/app -p:UseAppHost=false

# Runtime: Ubuntu chiseled, non-root UID 1654, ICU and tzdata for Europe/Vienna market days.
FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute-chiseled-extra AS runtime
WORKDIR /app
COPY --from=build /out/app .

# Development = the dev accounts of appsettings.Development.json (obviously fake values).
# JSON log lines like our services; only the loopback interface unless overridden.
ENV ASPNETCORE_ENVIRONMENT=Development \
    ASPNETCORE_URLS=http://127.0.0.1:5080 \
    Logging__Console__FormatterName=json

USER 1654
EXPOSE 5080
ENTRYPOINT ["dotnet", "TradingPlatformSimulator.dll"]
