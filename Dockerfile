# Build stage: restore against the two csproj files first so Docker layer
# caching survives source-only changes, then publish the API.
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY Directory.Build.props ./
COPY src/AfterAction.Core/AfterAction.Core.csproj src/AfterAction.Core/
COPY src/AfterAction.Api/AfterAction.Api.csproj src/AfterAction.Api/
RUN dotnet restore src/AfterAction.Api

COPY src/ src/
RUN dotnet publish src/AfterAction.Api -c Release -o /app/publish

# Runtime stage: aspnet base, published output, and the sample corpus so the
# image can self-heal via AfterAction__AutoIngest on Container Apps.
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app

COPY --from=build /app/publish ./
COPY data/postmortems ./data/postmortems

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "AfterAction.Api.dll"]