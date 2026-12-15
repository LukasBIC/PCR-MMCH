#!/usr/bin/env bash
# Přegeneruje obrázkové PDF návody (PČR, MMCH, administrátor) jedním příkazem.
# Spouští se: server jako vyvojar (nebo vývojový stroj s Dockerem), z libovolného adresáře repozitáře:
#   deploy/tools/navody/generate.sh
# Postup a volby: docs/NAVODY.md. Jen syntetická data – dočasné prostředí v tmpfs, po skončení se odstraní.
#
# Proměnné (volitelné):
#   NAVODY_OUT   výstupní adresář (výchozí src/PcrMmch.Web/Help – návody přibalené v image)
#   NAVODY_LOGO  logo na titulní stranu i do aplikace (SVG/PNG/JPEG; výchozí neutrální logo z repozitáře)
#   NAVODY_ROLE  jen jedna role: pcr | mmch | admin (výchozí všechny)
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../../.." && pwd)"
project=pcr-mmch-navody
pw_image="mcr.microsoft.com/playwright:v1.57.0-noble"   # Chromium (BSD), Playwright (Apache-2.0)
npm_volume=pcr-mmch-navody-npm
out="${NAVODY_OUT:-$repo/src/PcrMmch.Web/Help}"
logo="${NAVODY_LOGO:-$repo/src/PcrMmch.Web/wwwroot/img/logo-neutral.svg}"

[ -f "$logo" ] || { echo "Logo nenalezeno: $logo" >&2; exit 2; }
case "${logo,,}" in *.svg|*.png|*.jpg|*.jpeg) ;; *) echo "Logo musí být SVG, PNG nebo JPEG." >&2; exit 2;; esac
mkdir -p "$out"

work="$(mktemp -d)"
chmod 0755 "$work"
cp "$logo" "$work/logo.${logo##*.}"
chmod 0644 "$work"/logo.*
export NAVODY_LOGO_DIR="$work"
export NAVODY_LOGO_IN_CONTAINER="/navody-logo/logo.${logo##*.}"
compose=(docker compose -p "$project" -f "$here/docker-compose.navody.yml")

cleanup() {
  "${compose[@]}" down --remove-orphans >/dev/null 2>&1 || true
  rm -rf "$work"
}
trap cleanup EXIT

echo "1/5 Image aplikace z pracovního stromu (pcr-mmch:navody)…"
docker build -q --build-arg GIT_REVISION="$(git -C "$repo" rev-parse HEAD)" -t pcr-mmch:navody "$repo" >/dev/null

echo "2/5 Závislosti generátoru (playwright-core, pdf-lib) podle package-lock.json…"
lock_hash="$(sha256sum "$here/package-lock.json" | cut -c1-64)"
if ! docker run --rm -v "$npm_volume":/deps "$pw_image" sh -c "test \"\$(cat /deps/.lock-hash 2>/dev/null)\" = '$lock_hash'"; then
  # Jediný krok se sítí (registr npm); běží jako root kontejneru jen nad svazkem, ne nad repozitářem.
  docker run --rm -v "$npm_volume":/deps -v "$here/package.json":/in/package.json:ro -v "$here/package-lock.json":/in/package-lock.json:ro \
    -w /deps "$pw_image" sh -c "cp /in/package.json /in/package-lock.json . && npm ci --no-audit --no-fund --loglevel=error >/dev/null && echo '$lock_hash' > .lock-hash && mkdir -p src"
fi

echo "3/5 Dočasná databáze a migrace (tmpfs)…"
"${compose[@]}" down --remove-orphans >/dev/null 2>&1 || true
"${compose[@]}" up -d --wait db >/dev/null 2>&1
"${compose[@]}" run --rm -T migrate >/dev/null 2>&1
# Dočasné heslo syntetického správce jde do generátoru proměnnou prostředí, nikam se nevypisuje.
NAVODY_ADMIN_PASSWORD="$("${compose[@]}" run --rm -T app create-admin --username spravce.ukazka 2>/dev/null | sed -n 's/^Dočasné heslo[^:]*: //p')"
[ -n "$NAVODY_ADMIN_PASSWORD" ] || { echo "Nepodařilo se založit syntetického správce." >&2; exit 1; }
export NAVODY_ADMIN_PASSWORD

echo "4/5 Spuštění aplikace…"
"${compose[@]}" up -d --wait app >/dev/null 2>&1 || { "${compose[@]}" logs --tail 40 app >&2; exit 1; }

echo "5/5 Snímky obrazovek a PDF…"
docker run --rm --network "${project}_navody" --user "$(id -u):$(id -g)" -e HOME=/tmp \
  -e APP_URL=http://app:8080 -e NAVODY_ADMIN_USER=spravce.ukazka -e NAVODY_ADMIN_PASSWORD -e NAVODY_ROLE="${NAVODY_ROLE:-}" \
  -e NAVODY_LOGO="/navody-logo/logo.${logo##*.}" -e TZ=Europe/Prague \
  -v "$npm_volume":/deps -v "$here":/deps/src:ro -v "$work":/navody-logo:ro -v "$out":/out \
  "$pw_image" node /deps/src/generate.mjs

echo "Hotovo: $(cd "$out" && ls -1 navod-*.pdf | tr '\n' ' ')→ $out"
