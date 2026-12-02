# Shop.Core image (docs/INFRA.md section 2: multi-stage, non-root, no secrets baked in).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source

# Restore the project graph on its own layer, so a source change does not re-restore packages.
# `.editorconfig` carries the analyzer severities too, so the image must see it.
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Shop.Core/Shop.Core.csproj src/Shop.Core/
COPY src/Shop.BuildingBlocks/Shop.BuildingBlocks.csproj src/Shop.BuildingBlocks/
COPY src/Shop.Messages/Shop.Messages.csproj src/Shop.Messages/
COPY src/Shop.Modules.Catalog/Shop.Modules.Catalog.csproj src/Shop.Modules.Catalog/
COPY src/Shop.Modules.Cart/Shop.Modules.Cart.csproj src/Shop.Modules.Cart/
COPY src/Shop.Modules.Ordering/Shop.Modules.Ordering.csproj src/Shop.Modules.Ordering/
COPY src/Shop.Modules.Catalog.PublicApi/Shop.Modules.Catalog.PublicApi.csproj src/Shop.Modules.Catalog.PublicApi/
RUN dotnet restore src/Shop.Core/Shop.Core.csproj

COPY src/ src/
RUN dotnet publish src/Shop.Core/Shop.Core.csproj \
    -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

# curl is what the compose healthcheck uses (docs/INFRA.md section 2: every service has one).
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

# The base image ships an `app` user; running as root is not an option (docs/INFRA.md section 2).
USER $APP_UID
ENV ASPNETCORE_URLS=http://0.0.0.0:8080
EXPOSE 8080

COPY --from=build /app ./

ENTRYPOINT ["dotnet", "Shop.Core.dll"]
