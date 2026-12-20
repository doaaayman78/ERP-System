FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY backend/ERP.slnx ./backend/
COPY backend/src ./backend/src
RUN dotnet publish backend/src/ERP.Api/ERP.Api.csproj -c Release -o /out
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out .
EXPOSE 8081
ENTRYPOINT ["dotnet", "ERP.Api.dll"]
