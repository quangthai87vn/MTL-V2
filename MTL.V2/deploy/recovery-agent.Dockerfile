FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props Directory.Packages.props ./
COPY tools/MTL.RecoveryAgent/MTL.RecoveryAgent.csproj tools/MTL.RecoveryAgent/
RUN dotnet restore tools/MTL.RecoveryAgent/MTL.RecoveryAgent.csproj
COPY tools/MTL.RecoveryAgent tools/MTL.RecoveryAgent
RUN dotnet publish tools/MTL.RecoveryAgent/MTL.RecoveryAgent.csproj -c Release -o /app/publish --no-restore

FROM docker:29-cli AS dockercli

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*
COPY --from=dockercli /usr/local/bin/docker /usr/local/bin/docker
COPY --from=dockercli /usr/local/libexec/docker/cli-plugins/docker-compose /usr/local/lib/docker/cli-plugins/docker-compose
COPY --from=build /app/publish .
ENV ASPNETCORE_URLS=http://+:8090
EXPOSE 8090
ENTRYPOINT ["dotnet", "MTL.RecoveryAgent.dll"]
