# syntax=docker/dockerfile:1

# ---- Base: restore everything once, reused by publish and test stages ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS base
WORKDIR /src
COPY . .
RUN dotnet restore ERP.slnx

# ---- Publish stage: used by the "runtime" image (the actual API) ---------
FROM base AS publish
RUN dotnet publish src/ERP.Api/ERP.Api.csproj -c Release -o /app/publish --no-restore

# ---- Runtime stage: small image that only runs the published API --------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=publish /app/publish .

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "ERP.Api.dll"]

# ---- Test stage: used by the "backend-tests" docker-compose service -----
# `docker compose run --rm backend-tests` (or `up`) runs the full test
# suite inside the container; nothing needs to be installed on the host.
FROM base AS test
ENTRYPOINT ["dotnet", "test", "ERP.slnx", "--logger", "console;verbosity=normal"]