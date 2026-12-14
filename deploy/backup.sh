#!/usr/bin/env bash
# Záloha PČR → MMCH: databáze (pg_dump) + soubory (videa, protokoly, klíče Data Protection).
# Spouští se: server jako root (cíl /srv/pcr-mmch/backups je jen pro root), v adresáři /opt/pcr-mmch/deploy:
#   ./backup.sh /srv/pcr-mmch/backups              # za běhu (viz konzistence v docs/BACKUP_RESTORE.md)
#   STOP_APP=1 ./backup.sh /srv/pcr-mmch/backups   # aplikace se na dobu zálohy zastaví (plně konzistentní)
#   KEEP_DAYS=14 ./backup.sh /srv/pcr-mmch/backups # navíc smaže zálohy tohoto skriptu starší než 14 dní
# Jiný Compose projekt: COMPOSE="docker compose -p jmeno --env-file soubor.env -f docker-compose.yml" ./backup.sh CIL
# Záloha obsahuje osobní údaje a klíče – adresáře 0700, soubory 0600. Soubor .env se nezálohuje (tajemství).
set -euo pipefail
umask 077
dest_root="${1:?Použití: backup.sh <cílový adresář>}"
compose=${COMPOSE:-docker compose}
ts="$(date +%Y%m%d-%H%M%S)"
dest="$dest_root/pcr-mmch-$ts"
[ -d "$dest_root" ] || { echo "Cílový adresář $dest_root neexistuje." >&2; exit 2; }
mkdir "$dest"

restart_app=0
cleanup() { if [ "$restart_app" = 1 ]; then $compose start app >/dev/null; echo "Aplikace znovu spuštěna."; fi; }
trap cleanup EXIT
if [ "${STOP_APP:-0}" = 1 ]; then
  $compose stop app >/dev/null && restart_app=1 && echo "Aplikace zastavena na dobu zálohy."
fi

echo "1/3 Databáze → db.dump"
$compose exec -T db sh -c 'pg_dump -U "$POSTGRES_USER" -d "$POSTGRES_DB" -Fc --no-owner' > "$dest/db.dump"

# Soubory hned po DB: dokončené soubory se nemění, takže záloha obsahuje vše, na co DB odkazuje
# (soubor nahraný až po dumpu je v záloze navíc a verify-storage ho po obnově ohlásí jako osiřelý).
echo "2/3 Soubory → data.tar (files, protocols, keys)"
$compose run --rm --no-deps -T --entrypoint tar app -C /data -cf - files protocols keys > "$dest/data.tar"

echo "3/3 Kontrolní součty a manifest"
image="$($compose config --images 2>/dev/null | grep -v postgres | head -1 || true)"
{
  echo "created=$(date -Iseconds)"
  echo "host=$(hostname)"
  echo "app_image=${image:-?}"
  echo "db_dump_bytes=$(stat -c %s "$dest/db.dump")"
  echo "data_tar_bytes=$(stat -c %s "$dest/data.tar")"
  echo "data_files=$(tar -tf "$dest/data.tar" | grep -c -v '/$')"
} > "$dest/manifest.txt"
(cd "$dest" && sha256sum db.dump data.tar manifest.txt > SHA256SUMS)
echo "Záloha hotová: $dest ($(du -sh "$dest" | cut -f1))"

if [ -n "${KEEP_DAYS:-}" ]; then
  find "$dest_root" -maxdepth 1 -type d -name 'pcr-mmch-[0-9]*' -mtime +"$KEEP_DAYS" -print -exec rm -r {} +
fi
