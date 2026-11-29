# The one deployable image (DEC-71): Node builds the SPA, the .NET SDK publishes the API, and the
# runtime serves both from one origin, the SPA files as wwwroot. Render builds this file.

FROM node:24-bookworm-slim AS frontend
WORKDIR /src/frontend
COPY frontend/package.json frontend/package-lock.json ./
RUN npm ci
COPY frontend/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0.100 AS build
WORKDIR /src
COPY global.json ./
# The repository's analyzer settings, including the generated-code rule for EF migrations.
COPY .editorconfig ./
COPY backend/ backend/
RUN dotnet publish backend/src/TireScheduler.Api/TireScheduler.Api.csproj --configuration Release --output /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app ./
COPY --from=frontend /src/frontend/dist ./wwwroot
USER $APP_UID
ENTRYPOINT ["dotnet", "TireScheduler.Api.dll"]
