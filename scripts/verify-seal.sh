#!/usr/bin/env bash
# Ověří elektronickou pečeť (PAdES) v PDF nástrojem pdfsig (Poppler, GPL – běží jen v dočasném kontejneru, není součástí aplikace).
# Spouští se: server jako vyvojar (nebo vývojový stroj s Dockerem):
#   scripts/verify-seal.sh soubor.pdf [další.pdf …]
# Výstup pdfsig: „Signature Validation: Signature is Valid.“ = podpis a integrita v pořádku.
# U testovacího self-signed certifikátu je „Certificate Validation: Certificate issuer isn't Trusted.“ očekávané.
set -euo pipefail
[ $# -ge 1 ] || { echo "Použití: $0 soubor.pdf [...]" >&2; exit 2; }
image="mcr.microsoft.com/playwright:v1.57.0-noble"   # Ubuntu 24.04; poppler-utils se doinstaluje do dočasného kontejneru
args=(); mounts=()
i=0
for f in "$@"; do
  [ -f "$f" ] || { echo "Soubor nenalezen: $f" >&2; exit 2; }
  abs="$(cd "$(dirname "$f")" && pwd)/$(basename "$f")"
  mounts+=(-v "$abs:/in/$i.pdf:ro"); args+=("$i.pdf=$(basename "$f")"); i=$((i+1))
done
docker run --rm "${mounts[@]}" "$image" sh -c '
  apt-get -qq update >/dev/null 2>&1 && apt-get -qq install -y poppler-utils >/dev/null 2>&1 || { echo "Instalace poppler-utils selhala" >&2; exit 3; }
  pdfsig -v | head -1
  rc=0
  for a in "$@"; do f="${a%%=*}"; n="${a#*=}"; echo "=== $n"; pdfsig "/in/$f" || rc=1; done
  exit $rc' sh "${args[@]}"
