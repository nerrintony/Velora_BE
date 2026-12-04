FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src
COPY Velora.Migrator/Velora.Migrator.csproj Velora.Migrator/
COPY Velora.Database/Velora.Database.csproj Velora.Database/
RUN dotnet restore Velora.Migrator/Velora.Migrator.csproj
COPY . .
RUN dotnet publish Velora.Migrator/Velora.Migrator.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/runtime:9.0
WORKDIR /app
COPY --from=build /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "Velora.Migrator.dll"]