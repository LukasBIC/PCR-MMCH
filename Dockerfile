# syntax=docker/dockerfile:1
# Image aplikace PČR → MMCH. Sestavení: deploy/build-image.sh (tag podle git revize).

# Základní image připnuté na digest (N8) – stejný vstup dává stejný výsledek a podvržený tag se neprojeví.
# Aktualizace (bezpečnostní opravy .NET): viz docs/OPERATIONS.md → Aktualizace základních image.
# sdk 10.0 / aspnet 10.0.16, digest ověřen 14. 12. 2026.
FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:8e275ae10c1e25bad09a33afd15ae38a96fb8c7b7183b3a158a35d58e4dd46da AS build
WORKDIR /src
COPY src/PcrMmch.Web/PcrMmch.Web.csproj src/PcrMmch.Web/
RUN dotnet restore src/PcrMmch.Web/PcrMmch.Web.csproj
COPY src/PcrMmch.Web/ src/PcrMmch.Web/
# Git revize jde do InformationalVersion (např. 0.1.0+<sha>) – zobrazuje se v patičce, /health/live a v PDF.
ARG GIT_REVISION=unknown
RUN dotnet publish src/PcrMmch.Web/PcrMmch.Web.csproj -c Release -o /app --no-restore /p:UseAppHost=false \
    "/p:SourceRevisionId=${GIT_REVISION}"

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:70aed2775011f119f2f2cca25a498b252db7bd67e6a683fd2b76ac729c21e784 AS runtime
ARG GIT_REVISION=unknown
LABEL org.opencontainers.image.title="pcr-mmch" \
      org.opencontainers.image.description="Předávání videozáznamů PČR → MMCH" \
      org.opencontainers.image.revision="${GIT_REVISION}"
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    Storage__Root=/data \
    TZ=Europe/Prague \
    APP_REVISION=${GIT_REVISION}
WORKDIR /app
COPY --from=build /app ./
# /data je trvalé úložiště (soubory, protokoly, klíče Data Protection); připojuje se zvenku.
RUN mkdir -p /data && chown "$APP_UID:$APP_UID" /data && chmod 0750 /data
# Neprivilegovaný uživatel z oficiálního image (app, UID 1654).
USER $APP_UID
EXPOSE 8080
# Runtime image nemá curl – healthcheck volá aplikace sama (GET /health/ready).
HEALTHCHECK --interval=30s --timeout=10s --start-period=40s --retries=3 \
    CMD ["dotnet", "PcrMmch.Web.dll", "healthcheck"]
ENTRYPOINT ["dotnet", "PcrMmch.Web.dll"]
