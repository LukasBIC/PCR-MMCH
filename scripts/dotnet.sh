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
  mcr.microsoft.com/dotnet/sdk:10.0@sha256:8e275ae10c1e25bad09a33afd15ae38a96fb8c7b7183b3a158a35d58e4dd46da dotnet "$@"
