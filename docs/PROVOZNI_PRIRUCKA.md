# Provozní příručka

Souhrnná příručka pro správce serveru, verze **0.11.2**. Podrobné postupy jsou v navazujících dokumentech:
DEPLOYMENT.md (první nasazení, Apache), OPERATIONS.md (provoz aplikace), BACKUP_RESTORE.md (zálohy),
PECET.md (elektronická pečeť), KONFIGURACE.md (proměnné `.env`), BEZPECNOST.md.

U každého příkazu je uvedeno, **kde a pod kterým účtem** se spouští. Zkratka:

```bash
# server jako vyvojar
cd /opt/pcr-mmch-prod/deploy
alias dc='docker compose -p pcr-mmch'
```

> Produkční příkazy vždy s `-p pcr-mmch` a z `/opt/pcr-mmch-prod/deploy`. Vývoj má vlastní projekt
> `-p pcr-mmch-dev`. Nikdy `docker compose down -v`, `docker system prune` ani `chmod 777`.

## 1. Server

| Položka | Hodnota (ověřeno 16. 12. 2026) |
|---|---|
| Jméno, adresa | `zaznamy-pcr.chomutov.cz` (dříve `policie.chomutov.cz`, přesměrováno 301), 10.0.19.4 |
| OS | Debian 13, x86_64, 7,8 GiB RAM |
| Docker | Engine 29.x, Compose v5.x; účet `vyvojar` (uid 1001) ve skupině `docker` (= fakticky root) |
| Apache | 2.4, `:80` přesměrování, `:443` TLS 1.2/1.3, certifikát vydaný `SMCH-INT-CA` (platnost do 14. 12. 2028) |
| Monitoring | Zabbix agent2 na 10050 |
| Disk | `/`, `/opt` a `/srv` na jednom oddílu – viz SERVER_REQUIREMENTS.md (odhad kapacity pro videa) |

## 2. Adresáře

| Cesta | Účel | Vlastník, práva |
|---|---|---|
| `/opt/pcr-mmch-prod` | produkční klon z GitHubu, vždy na tagu `vX.Y.Z`; bez ručních úprav | vyvojar, 0750 |
| `/opt/pcr-mmch-prod/deploy/.env` | produkční konfigurace a **tajemství** (není v Gitu, nezálohuje se) | vyvojar, 0600 |
| `/opt/pcr-mmch`, `/home/vyvojar/pcr-mmch-dev` | vývoj (větve, testy, dev compose) | vyvojar |
| `/srv/pcr-mmch/postgres` | data PostgreSQL | uid 999, 0700 |
| `/srv/pcr-mmch/data` | `files/` videa, `protocols/` PDF, `keys/` Data Protection, `tmp/` uploady, `secrets/` pečeť, `branding/`, `maildrop/` | uid 1654, 0750 |
| `/srv/pcr-mmch/backups` | místní zálohy | root, 0700 |
| `/srv/pcr-mmch/export` | předávací balíky dokumentace a zdrojů | vyvojar (zakládá root) |
| `/etc/apache2/sites-available/pcr-mmch.conf` | VirtualHost (vzor `deploy/apache/pcr-mmch.conf`) | root |
| `/etc/ssl/certs/pcr-mmch.crt`, `/etc/ssl/private/pcr-mmch.key` | certifikát a klíč | root, klíč 0600 |

## 3. Nasazení na čistý server

Stručně (podrobně DEPLOYMENT.md, postup z předávacího balíku v jeho README):

```bash
# server jako root – adresáře
install -d -o vyvojar -g vyvojar -m 0750 /opt/pcr-mmch-prod
install -d -o root -g root -m 0750 /srv/pcr-mmch
install -d -o 999  -g 999  -m 0700 /srv/pcr-mmch/postgres
install -d -o 1654 -g 1654 -m 0750 /srv/pcr-mmch/data
install -d -o root -g root -m 0700 /srv/pcr-mmch/backups

# server jako vyvojar – kód a image
git clone <repozitář nebo git bundle> /opt/pcr-mmch-prod && cd /opt/pcr-mmch-prod
git -c advice.detachedHead=false checkout vX.Y.Z
deploy/build-image.sh                       # nebo: docker load < pcr-mmch_git-<rev>.tar.gz
cd deploy && cp .env.example .env && chmod 600 .env && editor .env   # KONFIGURACE.md
dc config -q && dc run --rm migrate && dc run --rm app create-admin --username <jmeno>
dc up -d && dc ps && curl -s http://127.0.0.1:8080/health/ready
```

Pak Apache podle DEPLOYMENT.md (kapitola „Apache – reverzní proxy s HTTPS“) a pravidelná záloha (kap. 6).

## 4. Aktualizace

```bash
# server jako vyvojar
cd /opt/pcr-mmch-prod && git fetch --tags && git -c advice.detachedHead=false checkout vX.Y.Z
deploy/build-image.sh                                   # vypíše APP_IMAGE=pcr-mmch:git-<revize>
editor deploy/.env                                      # APP_IMAGE=… (původní hodnotu si poznamenejte pro rollback)
# server jako root
cd /opt/pcr-mmch-prod/deploy && STOP_APP=1 ./backup.sh /srv/pcr-mmch/backups
# server jako vyvojar
cd /opt/pcr-mmch-prod/deploy && dc run --rm migrate && dc up -d
dc ps && curl -s http://127.0.0.1:8080/health/live      # verze a revize
```

Po aktualizaci: přihlášení, přehled administrátora (provozní stav, fronta avíz, pečeť), `dc logs --since 10m app`.

Base image (`dotnet/aspnet`, `postgres`) jsou připnuté digestem – bezpečnostní opravy OS se do image dostanou
jen obnovením digestu v repozitáři a novou verzí (OPERATIONS.md → Aktualizace základních image).

## 5. Rollback

| Situace | Postup |
|---|---|
| Nová verze **nepřinesla migrace** (porovnejte `git diff vSTARÁ vNOVÁ --stat -- src/PcrMmch.Web/Data/Migrations`) | v `.env` vrátit předchozí `APP_IMAGE`, `dc up -d`, kontrola `/health/live` |
| Nová verze **přinesla migrace** | starší image novější schéma nezná: obnova zálohy pořízené před aktualizací (kap. 6, „Obnova produkce“) a předchozí `APP_IMAGE`; data vzniklá po záloze se ztratí – proto rozhodnout podle závažnosti chyby, případně raději opravná verze |
| Chybná konfigurace | vrátit `.env` (zálohu souboru uchovávat mimo Git, např. `.env.RRRRMMDD`, 0600), `dc up -d` |

Tagy se nepřepisují; předchozí image zůstávají v Dockeru (`docker images pcr-mmch`), dokud je správce nesmaže.

## 6. Zálohy a obnova

- Záloha (server jako root): `cd /opt/pcr-mmch-prod/deploy && KEEP_DAYS=14 ./backup.sh /srv/pcr-mmch/backups`
  → `db.dump`, `data.tar`, `manifest.txt`, `SHA256SUMS`. Pravidelně přes `/etc/cron.d/pcr-mmch-backup` (BACKUP_RESTORE.md).
- `.env` se nezálohuje – hesla (DB, SMTP, pečeť, TSA) uložte do trezoru hesel.
- **Kopie mimo server není zřízená** (otázka 7). Místní záloha na stejném disku nechrání před ztrátou serveru.
- Obnova: `restore.sh` jen do prázdného prostředí; kontrola `verify-storage`, `/health/ready`, audit. Po obnově staré
  zálohy zkontrolovat skartace provedené po jejím vzniku (BACKUP_RESTORE.md → Kontrola po obnově).
- Zkušební obnovu dělejte do odděleného projektu (BACKUP_RESTORE.md), nikdy přes produkci.

## 7. Skartace

- Datum skartace = datum odeslání + `SHRED_DEFAULT_YEARS` (3) let; MMCH ho může změnit.
- Výchozí režim **dry-run** (`SHRED_ENABLED=false`): úloha v 3:00 jen zapíše do logu, co by smazala.
- Kontrola: `dc run --rm app retention-report` (server jako vyvojar) – výpis kandidátů, nic nemaže;
  administrace → Skartační přehled; v logu „Skartace (dry-run“.
- Zapnutí (po schválení): `SHRED_ENABLED=true` a `SHRED_DB_PASSWORD` v `.env`, `dc run --rm migrate`, `dc up -d app`.
- Pozastavení u konkrétního případu: administrace → Skartační přehled (povinný důvod, audit).
- Nepřevzatý případ se nesmaže. Výmaz nemaže zálohy (data v nich zůstávají do expirace záloh).

## 8. Elektronická pečeť a TSA

- `SEAL_PFX_PATH=/data/secrets/pecet.pfx` (na serveru `/srv/pcr-mmch/data/secrets/pecet.pfx`, vlastník 1654, 0400),
  `SEAL_PFX_PASSWORD` v `.env`. Volitelně `SEAL_TSA_URL` (+ `SEAL_TSA_USERNAME/PASSWORD`) pro PAdES-B-T.
- Načtení při startu – v logu „Elektronická pečeť načtena: CN=…, platnost do …“. Stav a upozornění 30 dní před
  koncem platnosti na přehledu administrátora.
- Výpadek TSA = protokol zapečetěn bez razítka; chyba pečeti = protokol bez pečeti. Předání se nikdy nezablokuje.
- Výměna certifikátu: nový soubor na stejnou cestu (případně nové heslo do `.env`), `dc up -d app` nebo `dc restart app`.
- Ověření: Adobe Acrobat Reader (panel podpisů), nebo `scripts/verify-seal.sh soubor.pdf` (server jako vyvojar, v repozitáři).

## 9. Certifikáty (HTTPS)

- Současný certifikát: subjekt `CN=zaznamy-pcr.chomutov.cz`, SAN `zaznamy-pcr.chomutov.cz`, `policie.chomutov.cz`,
  vydavatel `SMCH-INT-CA` (interní CA města, AD CS), platnost 15. 12. 2026 – 14. 12. 2028.
- HSTS (od 0.11.3): `Strict-Transport-Security: max-age=86400` v `pcr-mmch.conf`. Po ověření, že všichni klienti PČR
  i MMCH mají kořenovou CA, zvýšit na `604800` a potom `31536000`. Pozor: s HSTS prohlížeč nedovolí obejít varování
  o certifikátu – při výměně certifikátu nesmí dojít k výpadku důvěry (nový certifikát ze stejné CA).
- Server posílá jen koncový certifikát (bez řetězce). Klienti musí mít kořenovou CA importovanou
  (PRIPOJENI_PCR.md). Pokud by CA vydávala přes mezilehlou CA, je nutné do `SSLCertificateFile` dát fullchain.
- Obnova (server jako root): nové soubory na stejné cesty (`/etc/ssl/certs/pcr-mmch.crt`, `/etc/ssl/private/pcr-mmch.key`,
  0600) → `apache2ctl configtest && systemctl reload apache2` → kontrola `openssl s_client -connect zaznamy-pcr.chomutov.cz:443`.
- Doporučeno hlídat expiraci (Zabbix – kontrola certifikátu webu, upozornění 30 dní předem).
- Kořenovou CA zadejte do nápovědy (`HELP_ROOT_CA_NAME`, `HELP_ROOT_CA_URL`, `HELP_ROOT_CA_FINGERPRINT`).

## 10. SMTP a avíza

- `SMTP_MODE=Smtp`, `SMTP_HOST`, `SMTP_PORT`, `SMTP_SECURITY` (`StartTls` výchozí), `SMTP_FROM`, případně
  `SMTP_USERNAME/PASSWORD`. Bez SMTP (`None`) avíza čekají ve frontě a nic se neztratí.
- Příjemci avíz o předání: uživatelé MMCH s e-mailem podle skupiny (nastavuje administrátor v aplikaci);
  `NOTIFY_*_RECIPIENTS` jsou jen záložní adresy. Bezpečnostní avíza: `NOTIFY_SECURITY_RECIPIENTS`.
- Kontrola: administrace → Fronta avíz (stav, poslední chyba, „Zkusit znovu“).
- Test bez skutečných adresátů: `SMTP_MODE=Pickup` → soubory `.eml` v `/srv/pcr-mmch/data/maildrop`.

## 11. Logy

```bash
# server jako vyvojar
dc logs --since 1h app            # aplikace (JSON konzole Dockeru, rotace 10 × 20 MB)
dc logs --since 1h db
# server jako root
tail -f /var/log/apache2/pcr-mmch-access.log /var/log/apache2/pcr-mmch-error.log
```

- Logy neobsahují hesla, tokeny ani údaje o přestupcích; obsahují loginy, ID případů a čísla předání.
- „Kdo co udělal“ je v **auditním logu** aplikace (administrace → Auditní log, export CSV, tisk), ne v logu kontejneru.
- Přístupový log Apache je bez query stringu (vyhledávání může obsahovat jména).

## 12. Monitoring

| Položka | Jak | Mez |
|---|---|---|
| Dostupnost aplikace | `curl -s -o /dev/null -w '%{http_code}' http://127.0.0.1:8080/health/ready` (z hostitele) | 200; 503 = DB/migrace/úložiště |
| Kontejnery | `docker ps --filter name=pcr-mmch- --format '{{.Names}} {{.Status}}'` | `healthy` |
| Volné místo | `df -h /srv` | nad `Storage:MinFreeSpaceMb` + očekávané uploady; `/health/ready` hlásí `Degraded` pod limitem |
| Selhaná avíza | administrace → Fronta avíz; SQL `select status,count(*) from outbox_emails group by status` | 0 selhaných |
| Platnost certifikátu HTTPS a pečeti | Zabbix / přehled administrátora | > 30 dní |
| Zálohy | `ls -lt /srv/pcr-mmch/backups | head` (root) | záloha z posledních 24 h |
| Skartační úloha | administrace → Skartační přehled → Poslední běh | denně |

## 13. Řešení běžných problémů

| Příznak | Příčina | Řešení |
|---|---|---|
| Uživatel nemůže přihlásit, „účet je dočasně zablokován“ | 5 neúspěšných pokusů → lockout 15 min | počkat, nebo administrace → karta uživatele → Odblokovat |
| HTTP 429 při přihlášení | limit 20 pokusů/min z jedné IP (sdílený NAT) | počkat minutu; při trvalých potížích zvýšit `Security:LoginAttemptsPerWindow` |
| Zapomenuté heslo | – | administrátor: karta uživatele → Resetovat heslo (dočasné heslo předat bezpečnou cestou) |
| „Přístup odepřen“ | role/skupina neodpovídá stránce | zkontrolovat roli a skupiny MMCH; odkaz z avíza vyžaduje přihlášení účtem MMCH |
| Prohlížeč hlásí nedůvěryhodný certifikát | chybí kořenová CA na klientovi | import `ca-root.cer` (PRIPOJENI_PCR.md) |
| Stránka nejde otevřít z PČR | firewall / MAN / DNS | ověřit `nslookup` nebo `hosts`, port 443, viz PRIPOJENI_PCR.md |
| Upload skončí „Obsah souboru neodpovídá videu“ | přípona nesedí s obsahem (magické bajty) | nahrát originální soubor z kamerového systému; jiný formát převést mimo aplikaci |
| Upload odmítnut, HTTP 507 | málo místa (`Storage:MinFreeSpaceMb`) | uvolnit/rozšířit `/srv`; zkontrolovat zálohy na stejném disku |
| Upload skončí 413/502 | Apache limit (cesta mimo upload endpoint) nebo `ProxyTimeout` | ověřit `LocationMatch` s `LimitRequestBody 0` v `pcr-mmch.conf` |
| HTTP 500 „request is not an SSL request“ | přímý HTTP přístup na aplikaci s `APP_REQUIRE_HTTPS_COOKIES=true`, nebo aplikace nevěří `X-Forwarded-Proto` | přistupovat přes Apache; ověřit `DOCKER_GATEWAY` |
| `/health/ready` 503, kontejner `unhealthy` | DB nedostupná, nespuštěné migrace, nezapisovatelné úložiště | `dc logs app`, `dc run --rm migrate`, práva `/srv/pcr-mmch/data` (uid 1654) |
| Avíza nechodí | `SMTP_MODE=None`, chybný host, skupina bez příjemců | administrace → Fronta avíz (chyba), přehled administrátora (upozornění); po opravě „Zkusit znovu“ |
| Protokol bez pečeti | chybí/nejde načíst .pfx, špatné heslo, vypršel certifikát | log „Elektronická pečeť není k dispozici“, přehled administrátora; oprava `.env` a restart |
| Stažení protokolu → HTTP 500 | změněný soubor protokolu (nesouhlasí SHA-256) | `dc run --rm app verify-storage`; obnova souboru ze zálohy |
| Po obnově se všichni musí znovu přihlásit | chyběly klíče `/data/keys` | očekávané, nic se neztratilo |
| Skartace nic nemaže | dry-run, nebo chybí `SHRED_DB_PASSWORD`, nepřevzaté nebo pozastavené případy | Skartační přehled (režim, poslední běh), `retention-report` |

## 14. Kontakty a eskalace

Doplňte: správce serveru, správce aplikace (OIT MMCH), kontakt PČR, poskytovatel certifikátů a SMTP. Kontakt na
podporu pro uživatele se zobrazuje v nápovědě (`HELP_SUPPORT_*`).
