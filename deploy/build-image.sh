#!/usr/bin/env bash
# Sestaví image aplikace s tagem podle git revize: pcr-mmch:git-<12 znaků sha>.
# Spouští se: server jako vyvojar (nebo vývojový stroj), z libovolného adresáře repozitáře.
# Necommitnuté změny odmítne (tag by neodpovídal revizi); ALLOW_DIRTY=1 přidá příponu -dirty.
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
cd "$repo"
rev_full="$(git rev-parse HEAD)"
tag="git-$(git rev-parse --short=12 HEAD)"
if [ -n "$(git status --porcelain)" ]; then
  if [ "${ALLOW_DIRTY:-0}" != "1" ]; then
    echo "Pracovní strom obsahuje necommitnuté změny. Commitněte je, nebo použijte ALLOW_DIRTY=1." >&2
    exit 1
  fi
  tag="${tag}-dirty"
fi
image="${IMAGE_NAME:-pcr-mmch}:${tag}"
docker build --pull --build-arg GIT_REVISION="$rev_full" -t "$image" .
echo
echo "Sestaveno: $image"
echo "Do deploy/.env nastavte: APP_IMAGE=$image"
echo "Digest obsahu (pro kontrolu): $(docker image inspect --format '{{.Id}}' "$image")"
