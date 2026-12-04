# syntax=docker/dockerfile:1
# One image for every backend role: EPMS_ROLE=api|worker|all; args "migrate" / "seed" run a command and exit.
# Build context is the repository root (the kernel embeds packages/permissions/role-templates.json).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY packages/permissions/ packages/permissions/
COPY backend/global.json backend/Directory.Build.props backend/Directory.Packages.props backend/
COPY backend/src/ backend/src/
RUN dotnet publish backend/src/Epms.Host/Epms.Host.csproj -c Release -o /app --no-self-contained

FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine AS runtime
RUN apk add --no-cache icu-libs tzdata wget
ENV DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false \
    ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production
WORKDIR /app
COPY --from=build /app .
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "Epms.Host.dll"]
