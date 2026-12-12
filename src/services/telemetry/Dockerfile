# syntax=docker/dockerfile:1
# Build context: repository root.
# The build stage runs on the builder's own architecture: the published output is
# architecture-neutral IL, so only the runtime stage follows the target platform.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0.402 AS build
WORKDIR /repo

COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/building-blocks/PowerHub.ServiceDefaults/PowerHub.ServiceDefaults.csproj src/building-blocks/PowerHub.ServiceDefaults/packages.lock.json src/building-blocks/PowerHub.ServiceDefaults/
COPY src/services/telemetry/PowerHub.Telemetry/PowerHub.Telemetry.csproj src/services/telemetry/PowerHub.Telemetry/packages.lock.json src/services/telemetry/PowerHub.Telemetry/
RUN dotnet restore src/services/telemetry/PowerHub.Telemetry --locked-mode

COPY .editorconfig ./
COPY src/building-blocks/PowerHub.ServiceDefaults src/building-blocks/PowerHub.ServiceDefaults
COPY src/services/telemetry/PowerHub.Telemetry src/services/telemetry/PowerHub.Telemetry
RUN dotnet publish src/services/telemetry/PowerHub.Telemetry -c Release --no-restore -o /app \
    -p:OpenApiGenerateDocuments=false -p:UseAppHost=false

# Chiseled image: no shell or package manager, runs as a non-root user by default.
FROM mcr.microsoft.com/dotnet/aspnet:10.0.16-noble-chiseled
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "PowerHub.Telemetry.dll"]
