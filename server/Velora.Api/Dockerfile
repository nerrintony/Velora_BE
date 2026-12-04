FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src
COPY Velora.Api/Velora.Api.csproj Velora.Api/
COPY Velora.Database/Velora.Database.csproj Velora.Database/
RUN dotnet restore Velora.Api/Velora.Api.csproj
COPY . .
RUN dotnet publish Velora.Api/Velora.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:9.0
WORKDIR /app
COPY --from=build /app/publish .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Velora.Api.dll"]