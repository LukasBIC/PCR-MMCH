# Zálohování a obnova

> **Oddělení produkce:** po přechodu podle docs/ODDELENI_PRODUKCE.md běží produkce z `/opt/pcr-mmch-prod/deploy`
> (klon na tagu, `.env` tam). V příkazech níže pak místo `/opt/pcr-mmch/deploy` platí `/opt/pcr-mmch-prod/deploy`.

Cíl záloh mimo server a požadovaná doba obnovy (RTO/RPO) **nejsou stanoveny** (otázka 7). Tento dokument
popisuje místní zálohu na serveru a postup obnovy; kopie mimo server je nutné doplnit.

## Co se zálohuje

| Část | Kde | Zálohuje `backup.sh` | Poznámka |
|---|---|---|---|
| Databáze (případy, předání, uživatelé, audit, fronta avíz) | `DB_DIR` → `db.dump` | ano (`pg_dump -Fc`) | konzistentní snímek |
| Videa | `DATA_DIR/files` | ano (`data.tar`) | po dokončení uploadu se nemění |
| PDF protokoly | `DATA_DIR/protocols` | ano | jen pro čtení, SHA-256 v DB |
| Klíče Data Protection | `DATA_DIR/keys` | ano | bez nich se po obnově jen všichni znovu přihlásí |
| Dočasné uploady, maildrop | `DATA_DIR/tmp`, `DATA_DIR/maildrop` | ne | nedokončené uploady se po obnově označí jako selhané |
| Konfigurace a tajemství | `deploy/.env` | **ne** | uložit zvlášť (trezor hesel); obsahuje heslo DB a SMTP |
| Image aplikace | Docker | ne | znovu sestavit z git tagu/revize (`deploy/build-image.sh`) nebo uchovat `docker save` |

Záloha obsahuje **osobní údaje** (údaje o přestupcích, videa) a klíče. Skript zakládá adresáře 0700 a soubory
0600; kopie mimo server musí být šifrované a přístupné jen oprávněným osobám.

## Vytvoření zálohy – server jako root

```bash
cd /opt/pcr-mmch/deploy
./backup.sh /srv/pcr-mmch/backups                   # za běhu aplikace
STOP_APP=1 ./backup.sh /srv/pcr-mmch/backups        # s krátkým zastavením aplikace (plně konzistentní)
KEEP_DAYS=14 ./backup.sh /srv/pcr-mmch/backups      # navíc smaže místní zálohy starší než 14 dní
```

Výsledek: `/srv/pcr-mmch/backups/pcr-mmch-RRRRMMDD-HHMMSS/` s `db.dump`, `data.tar`, `manifest.txt`
(čas, image, velikosti, počet souborů) a `SHA256SUMS`.

**Konzistence za běhu:** nejdřív se uloží databáze, hned potom soubory. Dokončené soubory se nemění, takže
záloha obsahuje vše, na co databáze odkazuje. Soubor nahraný mezi oběma kroky je v záloze navíc (po obnově ho
`verify-storage` ohlásí jako osiřelý). Soubor smazaný mezi kroky (odebrání přílohy z rozpracovaného případu,
skartace) by v záloze chyběl – pro takovou jistotu použijte `STOP_APP=1` (zastavení na dobu tar, typicky
sekundy až minuty podle objemu).

Pravidelné spouštění (návrh, **server jako root**, soubor `/etc/cron.d/pcr-mmch-backup`):

```cron
30 2 * * * root cd /opt/pcr-mmch/deploy && KEEP_DAYS=14 ./backup.sh /srv/pcr-mmch/backups >> /var/log/pcr-mmch-backup.log 2>&1
```

Skript leží v repozitáři, který patří `vyvojar`. Protože je `vyvojar` ve skupině `docker` (fakticky root), to
riziko nezvyšuje; pokud by se členství ve skupině `docker` odebralo, zkopírujte skript do adresáře vlastněného
rootem.

## Kopie mimo server

Doplnit podle odpovědi na otázku 7 (např. rsync/borg/restic na zálohovací server MMCH, šifrovaně). Místní
záloha na stejném disku nechrání před ztrátou serveru ani disku.

## Obnova

Skript `restore.sh` obnovuje **jen do prázdného prostředí** (prázdná databáze i úložiště) a nic nepřepisuje.
Postup: kontrola SHA256SUMS → start DB → kontrola prázdnoty → `pg_restore` → rozbalení souborů →
`migrate` (migrace, je-li image novější než záloha, a vždy aplikační role s oprávněními – granty se ze zálohy
neobnovují) → `verify-storage` → start aplikace. V `.env` cílového prostředí musí být `APP_DB_PASSWORD`.

### Obnova produkce po havárii – server jako root

```bash
cd /opt/pcr-mmch/deploy
docker compose down                                   # nikdy ne „down -v“
mv /srv/pcr-mmch/postgres /srv/pcr-mmch/postgres.havarie-$(date +%F)   # stará data neničit, jen odsunout
mv /srv/pcr-mmch/data     /srv/pcr-mmch/data.havarie-$(date +%F)
install -d -o 999  -g 999  -m 0700 /srv/pcr-mmch/postgres
install -d -o 1654 -g 1654 -m 0750 /srv/pcr-mmch/data
./restore.sh /srv/pcr-mmch/backups/pcr-mmch-RRRRMMDD-HHMMSS
```

`APP_IMAGE` v `.env` musí být stejná nebo novější verze aplikace než ta, která zálohu vytvořila
(viz `manifest.txt`); starší image neumí novější schéma databáze.

### Zkušební obnova do odděleného prostředí – server jako vyvojar

Vlastní Compose projekt, port a podsíť, data v pojmenovaných volumech (nezasahuje do produkce):

```bash
cd /opt/pcr-mmch/deploy
# obnova.env: COMPOSE_PROJECT_NAME=pcr-mmch-obnova, APP_IMAGE=…, POSTGRES_PASSWORD=<nové>, APP_DB_PASSWORD=<nové>, APP_HTTP_PORT=8083,
#             DOCKER_SUBNET=172.30.83.0/24, DOCKER_GATEWAY=172.30.83.1, APP_ALLOWED_HOSTS=localhost;127.0.0.1,
#             APP_REQUIRE_HTTPS_COOKIES=false, DB_DIR/DATA_DIR libovolné (přepíše override)
# obnova.override.yml: db → volume obnova-db:/var/lib/postgresql/data, app → volume obnova-data:/data
export COMPOSE="docker compose --env-file obnova.env -f docker-compose.yml -f obnova.override.yml"
./restore.sh /cesta/k/zaloze
curl -s http://127.0.0.1:8083/health/ready
# úklid: $COMPOSE down  a potom  docker volume rm pcr-mmch-obnova_obnova-db pcr-mmch-obnova_obnova-data
```

Zálohu v `/srv/pcr-mmch/backups` čte jen root – pro zkušební obnovu ji zkopírujte (jako root) do adresáře
s právy 0700 pro `vyvojar` a po testu smažte.

### Kontrola po obnově

1. `docker compose run --rm app verify-storage` – existence, velikost a SHA-256 všech videí a protokolů,
   osiřelé soubory (exit 0 = v pořádku, 6 = problémy). Spouští ho i `restore.sh`.
2. `/health/ready` = 200, přihlášení administrátora, auditní log obsahuje události do času zálohy.
3. **Skartace po obnově:** obnova staré zálohy vrátí i data, která byla mezitím skartována. V auditním logu
   vyhledejte `retention.purged` s časem po vytvoření zálohy (v původním prostředí, nebo z exportu auditu)
   a výmaz zopakujte: obnovené případy po termínu smaže další noční běh skartační úlohy sám (je-li zapnutá);
   případy, u kterých se mezitím změnilo datum skartace, zkontrolujte ručně podle auditu.

## Výmaz v aplikaci a zálohy

Výmaz (skartace) v aplikaci **nemaže okamžitě zálohy**. Data skartovaného případu – videa, protokoly i osobní
údaje – zůstávají v dříve vytvořených zálohách serveru až do jejich expirace (místně `KEEP_DAYS`, mimo server
podle tamní retence). Skutečné odstranění všech kopií tedy nastane až uplynutím doby uchování záloh;
uveďte to ve skartačním řádu a dobu uchování záloh volte s ohledem na něj.

## Ověřeno 14. 12. 2026 (syntetická data)

| Krok | Výsledek |
|---|---|
| Záloha vývojového prostředí (`backup.sh`, za běhu) | 7 videí, 4 protokoly, 1 klíč; 43 MB; SHA256SUMS vytvořen |
| Obnova do odděleného projektu `pcr-mmch-restoretest` (produkční compose, vlastní volumy, port 8083) | 22 s, `verify-storage` v pořádku (SHA-256 všech 42 MB souhlasí) |
| Porovnání zdroje a obnovy | shodné počty uživatelů, případů, příloh, předání, auditu, avíz, interní evidence; shodný stav sekvence čísel předání a otisky |
| Ochrana auditu a předání po obnově | DELETE v `audit_events` i změna čísla předání odmítnuty triggerem |
| Opakovaná obnova do neprázdného prostředí | odmítnuta (exit 4), nic se nezměnilo |
| Poškozená záloha (změněný `data.tar`) | odmítnuta kontrolou SHA256SUMS (exit 3) |
| Znovuvytvoření kontejnerů (`down` + `up`) | data zachována, `verify-storage` v pořádku, `/health/ready` 200 |

Neověřeno: obnova na jiném serveru, kopie mimo server, obnova produkční zálohy (produkce zatím neběží).
