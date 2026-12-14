#!/usr/bin/env bash
# Spustí příkaz `dotnet` v kontejneru .NET SDK (na hostiteli SDK není potřeba).
# Použití (server jako vyvojar, v kořeni repozitáře):
#   scripts/dotnet.sh build
#   scripts/dotnet.sh tool run dotnet-ef migrations add Nazev -p src/PcrMmch.Web
# Soubory vznikají pod UID/GID volajícího. NuGet cache je v pojmenovaném volume.
# Proměnná DOTNET_DOCKER_ARGS umožní přidat další parametry `docker run` (síť, env).
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
tty_flag=""; [ -t 0 ] && [ -t 1 ] && tty_flag="-it"
# shellcheck disable=SC2086
exec docker run --rm $tty_flag \
  --user "$(id -u):$(id -g)" \
  -e HOME=/home/dev -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_NOLOGO=1 \
  -e NUGET_PACKAGES=/home/dev/.nuget/packages \
  -v pcr-mmch-dev-home:/home/dev \
  -v "$repo":/src -w /src \
  ${DOTNET_DOCKER_ARGS:-} \
  mcr.microsoft.com/dotnet/sdk:10.0@sha256:aff8e56307cc2389d1b07d60a2d9512402361d445be6e24630e1edf89ae50bcd dotnet "$@"
