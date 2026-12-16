# Oddělení produkce od vývoje

**Stav k 16. 12. 2026: provedeno.** Produkční kontejnery (Compose projekt `pcr-mmch`) běží z `/opt/pcr-mmch-prod/deploy`
(ověřeno štítkem `com.docker.compose.project.working_dir`), vývoj z `/opt/pcr-mmch` a `/home/vyvojar/pcr-mmch-dev`.
Níže je původní návrh a postup přechodu (pro jiné nasazení).

Původní stav k 15. 12. 2026: produkce běžela z vývojového pracovního stromu `/opt/pcr-mmch` (Compose projekt
`pcr-mmch`, `deploy/.env` tamtéž).

## Proč

- `/opt/pcr-mmch` slouží zároveň k vývoji i k nasazení. Přepnutí na jinou větev nebo tag kvůli vývoji mění soubory,
  ze kterých běží produkce (`deploy/docker-compose.yml`), a vývoj musí kvůli nasazení čekat na „detached“ tag.
- Produkční `deploy/.env` (s `COMPOSE_PROJECT_NAME=pcr-mmch`) leží vedle `docker-compose.dev.yml`. Vývojový příkaz
  bez `-p pcr-mmch-dev` by zasáhl produkci (stalo se 14. 12. 2026, viz docs/OPERATIONS.md).

## Cílový stav

| Cesta | Účel | Vlastník | Větev / revize |
|---|---|---|---|
| `/opt/pcr-mmch-prod` | **jen nasazení**: klon z GitHubu, vždy na tagu `vX.Y.Z`, žádné ruční úpravy souborů z Gitu | vyvojar, 0750 | tag |
| `/opt/pcr-mmch-prod/deploy/.env` | produkční konfigurace a tajemství (není v Gitu) | vyvojar, 0600 | – |
| `/opt/pcr-mmch` | vývoj (větve, testy, `docker-compose.dev.yml`), **bez** produkčního `.env` | vyvojar, 0750 | libovolná |
| `/home/vyvojar/pcr-mmch-dev` | volitelný `git worktree` pro souběžnou práci na feature větvi | vyvojar | větev |
| `/srv/pcr-mmch/{db,data}` | trvalá data produkce (beze změny) | beze změny | – |
| `/srv/pcr-mmch/backups` | zálohy (beze změny) | root, 0700 | – |

- Produkční Compose se spouští **jen** z `/opt/pcr-mmch-prod/deploy` jako `docker compose -p pcr-mmch …`.
- Image se staví z čistého stromu na tagu (`deploy/build-image.sh` odmítne neuložené změny) a `.env` na něj odkazuje
  přes `APP_IMAGE=pcr-mmch:git-<revize>`.
- Data se nepřesouvají: `DB_DIR` a `DATA_DIR` v `.env` jsou absolutní cesty do `/srv/pcr-mmch`, název projektu
  (`pcr-mmch`), síť i svazky zůstávají stejné. Přesouvá se jen pracovní adresář Compose a `.env`.

## Přechod

Výpadek dat nehrozí: databáze i soubory zůstávají v `/srv/pcr-mmch` a před přepnutím se dělá záloha. Aplikace se při
přepnutí jednou restartuje (desítky sekund). Původní `.env` se smaže až po ověření, do té doby jde přepnutí vrátit.

Doporučený postup spojuje přechod s nasazením nové verze (např. v0.9.0), protože při něm se kontejnery vytvářejí
znovu. Kroky 1–4 lze udělat kdykoli předem, produkce se jich netýká.

### 1. Kontrola výchozího stavu – server jako vyvojar

```bash
docker ps --format '{{.Names}}\t{{.Image}}\t{{.Status}}' | grep '^pcr-mmch-'
docker inspect pcr-mmch-app-1 --format '{{index .Config.Labels "com.docker.compose.project.working_dir"}}'
# očekáváno: /opt/pcr-mmch/deploy
ls -ld /opt/pcr-mmch-prod 2>/dev/null || echo "neexistuje – OK"
```

### 2. Adresář pro nasazení – server jako root

```bash
install -d -o vyvojar -g vyvojar -m 0750 /opt/pcr-mmch-prod
```

(`/opt` patří rootovi, proto tento krok nejde udělat jako vyvojar.)

### 3. Klon na právě běžícím tagu – server jako vyvojar

```bash
GIT_SSH_COMMAND="ssh -i ~/.ssh/github_pcr_mmch -o IdentitiesOnly=yes" \
  git clone git@github.com:LukasBIC/PCR-MMCH.git /opt/pcr-mmch-prod
cd /opt/pcr-mmch-prod
git config core.sshCommand "ssh -i ~/.ssh/github_pcr_mmch -o IdentitiesOnly=yes"
git -c advice.detachedHead=false checkout v0.7.0     # verze, která teď běží
```

### 4. Kopie `.env` a ověření, že konfigurace je shodná – server jako vyvojar

```bash
install -m 0600 /opt/pcr-mmch/deploy/.env /opt/pcr-mmch-prod/deploy/.env

# Porovnání bez vypsání tajemství: oba otisky musí být stejné.
(cd /opt/pcr-mmch/deploy      && docker compose -p pcr-mmch config | sha256sum)
(cd /opt/pcr-mmch-prod/deploy && docker compose -p pcr-mmch config | sha256sum)
```

Pokud se otisky liší, nepokračovat (zjistit rozdíl, např. `diff <(…config --no-interpolate)` – tato varianta
tajemství nevypíše, protože hodnoty z `.env` nedosadí).

### 5. Nová verze v produkčním klonu – server jako vyvojar

```bash
cd /opt/pcr-mmch-prod
git fetch --tags && git -c advice.detachedHead=false checkout v0.9.0
deploy/build-image.sh                     # vypíše APP_IMAGE=pcr-mmch:git-<revize>
# APP_IMAGE v /opt/pcr-mmch-prod/deploy/.env nastavit na vypsanou hodnotu (editorem, obsah nevypisovat)
cd deploy && docker compose -p pcr-mmch config --quiet && echo "konfigurace OK"
```

### 6. Záloha – server jako root

```bash
cd /opt/pcr-mmch-prod/deploy && STOP_APP=1 ./backup.sh /srv/pcr-mmch/backups
```

### 7. Přepnutí – server jako vyvojar

```bash
cd /opt/pcr-mmch-prod/deploy
docker compose -p pcr-mmch run --rm migrate      # bezpečné i bez nových migrací
docker compose -p pcr-mmch up -d                 # app (a db) se vytvoří znovu z nového adresáře
docker compose -p pcr-mmch ps                    # app i db „healthy“
curl -s http://127.0.0.1:8080/health/live        # verze 0.9.0
docker inspect pcr-mmch-app-1 --format '{{index .Config.Labels "com.docker.compose.project.working_dir"}}'
# očekáváno: /opt/pcr-mmch-prod/deploy
```

Pak přihlášení v prohlížeči a otevření jednoho předaného případu (pracovník MMCH).

**Návrat**, kdyby něco selhalo (původní `.env` je ještě na místě):
`cd /opt/pcr-mmch/deploy && docker compose -p pcr-mmch up -d` (s původním `APP_IMAGE`); při migracích
obnova zálohy podle docs/BACKUP_RESTORE.md.

### 8. Úklid po ověření – server jako vyvojar, pak root

```bash
# vyvojar: produkční .env z vývojového stromu pryč (od teď z /opt/pcr-mmch produkci spustit nejde)
rm /opt/pcr-mmch/deploy/.env
ls -la /opt/pcr-mmch/deploy/.env 2>/dev/null || echo "odstraněno"
```

```bash
# root: případná naplánovaná záloha musí mířit na nový adresář
grep -rn 'pcr-mmch/deploy' /etc/crontab /etc/cron.d /var/spool/cron/crontabs 2>/dev/null
# nalezené řádky přepsat z /opt/pcr-mmch/deploy na /opt/pcr-mmch-prod/deploy
```

Apache se nemění (proxy dál na `127.0.0.1:8080`), `/srv/pcr-mmch` také ne.

## Po přechodu

- **Nasazení nové verze:** postup v docs/OPERATIONS.md, „Aktualizace aplikace“ – vše v `/opt/pcr-mmch-prod`.
- **Vývoj:** `/opt/pcr-mmch` (nebo worktree `/home/vyvojar/pcr-mmch-dev`), dev prostředí dál jen
  `docker compose -p pcr-mmch-dev -f docker-compose.dev.yml …`. Bez produkčního `.env` už chybějící `-p` produkci
  nezasáhne (platí `name: pcr-mmch-dev`), přesto `-p` uvádějte.
- **Zálohy:** `cd /opt/pcr-mmch-prod/deploy && ./backup.sh …` (root), obnova stejně.
- V `/opt/pcr-mmch-prod` se nic needituje ani necommituje; jediný soubor mimo Git je `deploy/.env`
  (případně `deploy/docker-compose.override.yml`). `git status` tam musí být čistý.
