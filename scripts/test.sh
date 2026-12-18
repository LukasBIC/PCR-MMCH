#!/usr/bin/env bash
# Spustí testy proti skutečnému PostgreSQL 17 v dočasném kontejneru (data jen v tmpfs) a skutečnému antiviru ClamAV
# (stejný image a deploy/clamav/clamd.conf jako produkce, virová databáze z image, bez stahování aktualizací; ~1,5 GB RAM).
# Spouští se: server jako vyvojar, v kořeni repozitáře:  scripts/test.sh [další parametry dotnet test]
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
net="pcr-mmch-test-$$"
pg="pcr-mmch-test-pg-$$"
av="pcr-mmch-test-clamav-$$"
clamav_image="clamav/clamav:stable@sha256:46eb6eaa5c37f92e472b9347090a5bb09f6d2ed57a0fce36af0843ddea98eddd"
cleanup() {
  docker rm -f "$pg" "$av" >/dev/null 2>&1 || true
  docker network rm "$net" >/dev/null 2>&1 || true
}
trap cleanup EXIT

docker network create "$net" >/dev/null
# Heslo platí jen pro tento dočasný kontejner bez publikovaného portu.
docker run -d --name "$pg" --network "$net" \
  -e POSTGRES_PASSWORD=test-only -e POSTGRES_INITDB_ARGS="--encoding=UTF8 --locale=C.UTF-8" \
  --tmpfs /var/lib/postgresql/data postgres:17@sha256:97fb53376be3e4fb1a8a61421daa69dcc3bf2fa39bda3259f5245f9a455af1a9 >/dev/null

docker run -d --name "$av" --network "$net" -e CLAMAV_NO_FRESHCLAMD=true \
  -v "$repo/deploy/clamav/clamd.conf:/etc/clamav/clamd.conf:ro" "$clamav_image" >/dev/null

for _ in $(seq 1 60); do
  docker exec "$pg" pg_isready -U postgres -h 127.0.0.1 >/dev/null 2>&1 && break
  sleep 1
done
docker exec "$pg" pg_isready -U postgres -h 127.0.0.1 >/dev/null

# clamd načítá databázi do paměti (desítky sekund). Bez něj testy RealClamdTests selžou – záměrně se nepřeskakují.
for _ in $(seq 1 150); do
  docker exec "$av" clamdcheck.sh >/dev/null 2>&1 && break
  sleep 2
done
docker exec "$av" clamdcheck.sh >/dev/null 2>&1 || { echo "clamd v testovacím kontejneru nenaběhl" >&2; docker logs --tail 30 "$av" >&2; exit 1; }

mkdir -p "$repo/tests/TestResults"
# TEST_DOCKER_ARGS: další parametry kontejneru, např. "-e UKAZKY_OUT=/src/docs/ukazky" (ukázková PDF z testů).
DOTNET_DOCKER_ARGS="--network $net -e TEST_PG_ADMIN=Host=$pg;Username=postgres;Password=test-only;GssEncryptionMode=Disable -e TEST_CLAMD=$av:3310 ${TEST_DOCKER_ARGS:-}" \
  "$repo/scripts/dotnet.sh" test PcrMmch.slnx \
    --logger "console;verbosity=normal" \
    --logger "trx;LogFileName=results.trx" \
    --results-directory tests/TestResults "$@"
