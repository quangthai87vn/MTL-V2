FROM mcr.microsoft.com/dotnet/sdk:10.0 AS print-service
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY tools/MTL.PrintAgent/Barcode.cs tools/MTL.PrintAgent/PrintClient.cs tools/MTL.PrintAgent/
COPY tools/MTL.PrintService/ tools/MTL.PrintService/
RUN pwsh -NoProfile -File tools/MTL.PrintService/Package.ps1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY global.json Directory.Build.props Directory.Packages.props MTL.V2.slnx ./
COPY src/MTL.Domain/MTL.Domain.csproj src/MTL.Domain/
COPY src/MTL.Application/MTL.Application.csproj src/MTL.Application/
COPY src/MTL.Infrastructure/MTL.Infrastructure.csproj src/MTL.Infrastructure/
COPY src/MTL.Api/MTL.Api.csproj src/MTL.Api/
RUN dotnet restore src/MTL.Api/MTL.Api.csproj

COPY src/MTL.Domain src/MTL.Domain
COPY src/MTL.Application src/MTL.Application
COPY src/MTL.Infrastructure src/MTL.Infrastructure
COPY src/MTL.Api src/MTL.Api
COPY tools/MTL.PrintAgent/Barcode.cs tools/MTL.PrintAgent/SaleA4.cs tools/MTL.PrintAgent/
RUN dotnet publish src/MTL.Api/MTL.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl fonts-liberation2 ffmpeg \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /keys /app/repair-photos /app/voice-secrets \
    && chmod 700 /app/voice-secrets \
    && chown -R app:app /app /keys

COPY --from=build --chown=app:app /app/publish .
COPY --from=print-service /src/artifacts/MTL-Print-Agent-Service-win-x64.zip /app/downloads/
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "MTL.Api.dll"]

