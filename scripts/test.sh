#!/usr/bin/env bash
# Spustí testy proti skutečnému PostgreSQL 17 v dočasném kontejneru (data jen v tmpfs).
# Spouští se: server jako vyvojar, v kořeni repozitáře:  scripts/test.sh [další parametry dotnet test]
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
net="pcr-mmch-test-$$"
pg="pcr-mmch-test-pg-$$"
cleanup() {
  docker rm -f "$pg" >/dev/null 2>&1 || true
  docker network rm "$net" >/dev/null 2>&1 || true
}
trap cleanup EXIT

docker network create "$net" >/dev/null
# Heslo platí jen pro tento dočasný kontejner bez publikovaného portu.
docker run -d --name "$pg" --network "$net" \
  -e POSTGRES_PASSWORD=test-only -e POSTGRES_INITDB_ARGS="--encoding=UTF8 --locale=C.UTF-8" \
  --tmpfs /var/lib/postgresql/data postgres:17@sha256:97fb53376be3e4fb1a8a61421daa69dcc3bf2fa39bda3259f5245f9a455af1a9 >/dev/null

for _ in $(seq 1 60); do
  docker exec "$pg" pg_isready -U postgres -h 127.0.0.1 >/dev/null 2>&1 && break
  sleep 1
done
docker exec "$pg" pg_isready -U postgres -h 127.0.0.1 >/dev/null

mkdir -p "$repo/tests/TestResults"
# TEST_DOCKER_ARGS: další parametry kontejneru, např. "-e UKAZKY_OUT=/src/docs/ukazky" (ukázková PDF z testů).
DOTNET_DOCKER_ARGS="--network $net -e TEST_PG_ADMIN=Host=$pg;Username=postgres;Password=test-only;GssEncryptionMode=Disable ${TEST_DOCKER_ARGS:-}" \
  "$repo/scripts/dotnet.sh" test PcrMmch.slnx \
    --logger "console;verbosity=normal" \
    --logger "trx;LogFileName=results.trx" \
    --results-directory tests/TestResults "$@"
