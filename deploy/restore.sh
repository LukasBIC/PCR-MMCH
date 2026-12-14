#!/usr/bin/env bash
# Obnova zálohy vytvořené backup.sh – POUZE do prázdného prostředí (prázdná DB i úložiště), nic nepřepisuje.
# Spouští se: server jako root nebo vyvojar (podle práv k záloze), v adresáři s docker-compose.yml:
#   ./restore.sh /srv/pcr-mmch/backups/pcr-mmch-20261214-020000
# Jiný Compose projekt (např. testovací obnova): COMPOSE="docker compose -p pcr-mmch-obnova --env-file obnova.env -f docker-compose.yml" ./restore.sh ZALOHA
# Postup: ověření SHA256SUMS → start DB → kontrola prázdné DB → pg_restore → rozbalení souborů →
#         migrate (novější image; vždy aplikační DB role a granty) → verify-storage → start aplikace.
set -euo pipefail
src="${1:?Použití: restore.sh <adresář zálohy>}"
compose=${COMPOSE:-docker compose}

echo "1/7 Kontrolní součty"
(cd "$src" && sha256sum -c --quiet SHA256SUMS) || { echo "Záloha je poškozená (SHA256SUMS nesouhlasí)." >&2; exit 3; }

echo "2/7 Start databáze"
$compose up -d --wait db

echo "3/7 Kontrola, že cílová databáze je prázdná"
tables="$($compose exec -T db sh -c 'psql -U "$POSTGRES_USER" -d "$POSTGRES_DB" -tAc "select count(*) from information_schema.tables where table_schema = '"'"'public'"'"'"')"
if [ "${tables//[[:space:]]/}" != "0" ]; then
  echo "Cílová databáze není prázdná ($tables tabulek). Obnova jen do nového prostředí (nové DB_DIR/DATA_DIR)." >&2
  exit 4
fi
files="$($compose run --rm --no-deps -T --entrypoint sh app -c 'find /data/files /data/protocols -type f 2>/dev/null | wc -l')"
if [ "${files//[[:space:]]/}" != "0" ]; then
  echo "Cílové úložiště /data už obsahuje soubory. Obnova jen do prázdného úložiště." >&2
  exit 4
fi

echo "4/7 Obnova databáze"
$compose exec -T db sh -c 'pg_restore -U "$POSTGRES_USER" -d "$POSTGRES_DB" --no-owner --no-privileges --exit-on-error --single-transaction' < "$src/db.dump"

echo "5/7 Obnova souborů"
$compose run --rm --no-deps -T --entrypoint tar app -C /data -xf - < "$src/data.tar"

echo "6/7 Migrace a kontrola úložiště"
$compose run --rm migrate   # migrace + aplikační role a její oprávnění (granty se ze zálohy neobnovují)
$compose run --rm app verify-storage || { echo "verify-storage hlásí problémy – aplikace se nespouští, zkontrolujte výpis." >&2; exit 5; }

echo "7/7 Start aplikace"
$compose up -d --wait app
echo "Obnova dokončena."
