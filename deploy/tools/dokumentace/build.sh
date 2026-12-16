#!/usr/bin/env bash
# Převede dokumentaci (Markdown) do PDF. Spouští se: server jako vyvojar, z libovolného adresáře repozitáře:
#   deploy/tools/dokumentace/build.sh [výstupní adresář] [soubor.md ...]
# Bez souborů převede README.md, CHANGELOG.md a docs/*.md (kromě interních podkladů). Výchozí výstup: docs/pdf.
# Síť je potřeba jen poprvé (instalace závislostí z registru npm do Docker svazku); převod běží s --network none.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../../.." && pwd)"
pw_image="mcr.microsoft.com/playwright:v1.57.0-noble"
npm_volume=pcr-mmch-dokumentace-npm
out="$(realpath -m "${1:-$repo/docs/pdf}")"; shift || true
mkdir -p "$out"

if [ "$#" -eq 0 ]; then
  cd "$repo"
  set -- README.md CHANGELOG.md $(ls docs/*.md | grep -vE 'docs/(PRVNI_ZADANI|PCR_MMCH_PREDANI_DO_CLAUDE)\.md$')
fi
version="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$repo/src/PcrMmch.Web/PcrMmch.Web.csproj")"

lock_hash="$(sha256sum "$here/package-lock.json" | cut -c1-64)"
if ! docker run --rm -v "$npm_volume":/deps "$pw_image" sh -c "test \"\$(cat /deps/.lock-hash 2>/dev/null)\" = '$lock_hash'"; then
  docker run --rm -v "$npm_volume":/deps -v "$here/package.json":/in/package.json:ro -v "$here/package-lock.json":/in/package-lock.json:ro \
    -w /deps "$pw_image" sh -c "cp /in/package.json /in/package-lock.json . && npm ci --no-audit --no-fund --loglevel=error >/dev/null && echo '$lock_hash' > .lock-hash && mkdir -p src"
fi

# Soubory se předávají jako cesty uvnitř kontejneru (repozitář je připojený jen pro čtení na /repo).
args=()
for f in "$@"; do args+=("/repo/$(realpath --relative-to="$repo" "$(realpath "$f")")"); done
docker run --rm --network none --user "$(id -u):$(id -g)" -e HOME=/tmp -e TZ=Europe/Prague \
  -v "$npm_volume":/deps -v "$here":/deps/src:ro -v "$repo":/repo:ro -v "$out":/out \
  "$pw_image" node /deps/src/md2pdf.mjs /out "$version" "${args[@]}"
echo "Hotovo: $out"
