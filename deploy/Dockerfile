# Build context: the repository root (deploy/docker-compose.yml sets it).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY ArtifactServer.slnx Directory.Build.props ./
COPY src/ArtifactServer.Domain/ArtifactServer.Domain.csproj src/ArtifactServer.Domain/
COPY src/ArtifactServer.Application/ArtifactServer.Application.csproj src/ArtifactServer.Application/
COPY src/ArtifactServer.Infrastructure/ArtifactServer.Infrastructure.csproj src/ArtifactServer.Infrastructure/
COPY src/ArtifactServer.Web/ArtifactServer.Web.csproj src/ArtifactServer.Web/
RUN dotnet restore src/ArtifactServer.Web/ArtifactServer.Web.csproj
COPY src/ src/
RUN dotnet publish src/ArtifactServer.Web/ArtifactServer.Web.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
# Data protection keys (admin cookie, antiforgery) live in a volume mounted here; the directory exists in the image
# with the app user as owner, so a new named volume starts with that owner too.
RUN mkdir -p /home/app/.aspnet/DataProtection-Keys && chown -R app:app /home/app/.aspnet
COPY --from=build /app .
USER app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "ArtifactServer.Web.dll"]
