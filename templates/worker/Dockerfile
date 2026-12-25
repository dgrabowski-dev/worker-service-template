# docker build -t company-worker .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Company.Worker/Company.Worker.csproj src/Company.Worker/
RUN dotnet restore src/Company.Worker/Company.Worker.csproj
COPY src/ src/
RUN dotnet publish src/Company.Worker/Company.Worker.csproj -c Release -o /app --no-restore

# Chiseled: no shell, no package manager, non-root by default. Smaller image, fewer CVEs to patch.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
WORKDIR /app
COPY --from=build /app .
EXPOSE 8080
# No HEALTHCHECK: a chiseled image has no curl. Orchestrators probe /health/live and /health/ready themselves.
ENTRYPOINT ["dotnet", "Company.Worker.dll"]
