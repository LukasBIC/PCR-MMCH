# Nasazení na server (návrh)

> Apache (HTTPS, reverzní proxy) zatím není nastaven – návrh je v `deploy/apache/pcr-mmch.conf.example`
> a postup v sekci „Apache – reverzní proxy s HTTPS“. Související dokumenty: požadavky na server
> (SERVER_REQUIREMENTS.md), zálohy a obnova (BACKUP_RESTORE.md), běžný provoz (OPERATIONS.md).

## 1. Jednorázová příprava – server jako root

Ověřeno 14. 12. 2026: `vyvojar` je ve skupině `docker`, `/opt/pcr-mmch` patří vyvojar (0750),
`/srv/pcr-mmch` patří root (0750). Datové podadresáře zatím neexistují:

```bash
install -d -o 999  -g 999  -m 0700 /srv/pcr-mmch/postgres   # PostgreSQL v kontejneru (uid 999)
install -d -o 1654 -g 1654 -m 0750 /srv/pcr-mmch/data       # aplikace v kontejneru (uživatel app, uid 1654)
ls -ld /srv/pcr-mmch /srv/pcr-mmch/*                         # kontrola
```

## 2. Sestavení image – server jako vyvojar

```bash
cd /opt/pcr-mmch
git status                       # musí být čistý strom
deploy/build-image.sh            # vytvoří pcr-mmch:git-<revize> a vypíše hodnotu pro APP_IMAGE
```

## 3. Konfigurace – server jako vyvojar

```bash
cd /opt/pcr-mmch/deploy
cp .env.example .env && chmod 600 .env
# v .env nastavit APP_IMAGE, POSTGRES_PASSWORD a APP_DB_PASSWORD (každé zvlášť: openssl rand -hex 32),
# APP_ALLOWED_HOSTS, APP_PUBLIC_URL, NOTIFY_RECIPIENTS, NOTIFY_SECURITY_RECIPIENTS
docker compose config -q && echo OK
```

## 4. První spuštění – server jako vyvojar

```bash
cd /opt/pcr-mmch/deploy
docker compose run --rm migrate                               # migrace + aplikační DB role pcrmmch_app
docker compose run --rm app create-admin --username <jmeno>   # dočasné heslo se zobrazí jen jednou
docker compose up -d
docker compose ps                                             # app i db „healthy“
curl -s http://127.0.0.1:8080/health/ready                    # Healthy
docker compose run --rm app verify-storage                    # V pořádku.
```

Poté (server jako root) nastavit pravidelnou zálohu podle BACKUP_RESTORE.md.

## Důležité vlastnosti

- Aplikace naslouchá jen na `127.0.0.1:${APP_HTTP_PORT}`; PostgreSQL se nepublikuje vůbec.
- V produkci jsou cookies `Secure`. Přímý HTTP požadavek na přihlášení proto skončí chybou 500
  („request is not an SSL request“) – to je záměr. Klienti přistupují přes Apache s HTTPS, který posílá
  `X-Forwarded-Proto: https`. Tyto hlavičky aplikace přijímá jen od brány Docker sítě (`DOCKER_GATEWAY`).
- Migrace se při startu nespouští; bez nich hlásí `/health/ready` 503 a kontejner je `unhealthy`.
  Spouští je jen služba `migrate` (profil `tools`), jediná vedle `db`, která zná heslo vlastníka schématu.
  Aplikace běží pod omezenou rolí `pcrmmch_app` (viz OPERATIONS.md → Databázové role).
- Aktualizace: viz OPERATIONS.md (nový tag → `APP_IMAGE` v `.env` → záloha → `migrate` → `up -d`).
  Návrat na starší image nevrací schéma databáze.
- Logy kontejnerů se rotují (10 × 20 MB).
- Nikdy `docker compose down -v` (smazalo by to data).

## Oddělení produkce od vývoje

Produkce má běžet ze samostatného klonu `/opt/pcr-mmch-prod` na tagu s vlastním `deploy/.env`; vývoj zůstává
v `/opt/pcr-mmch`. Návrh, důvody a přesné příkazy přechodu (bez přesunu dat): docs/ODDELENI_PRODUKCE.md.

## Elektronická pečeť

`SEAL_PFX_PATH`, `SEAL_PFX_PASSWORD`, volitelně `SEAL_TSA_URL` v `deploy/.env`; podrobnosti, oprávnění souboru a ověření:
docs/PECET.md.

## Nahrávání videí – limity a proxy

- Limity aplikace: `Storage:MaxFileSizeMb` (výchozí 4096 = 4 GB na soubor), `Storage:MaxCaseSizeMb` (16384 = 16 GB
  na případ), `Storage:MinFreeSpaceMb` (5120 – rezerva volného místa, pod ní se upload odmítne s chybou 507).
- Povolené formáty: `Storage:AllowedExtensions` (výchozí `.mp4 .mov .avi .mkv .zip .dav`; ZIP od 0.12.0, ověřuje se
  hlavička `PK\x03\x04`, MMCH ho jen stahuje; `.dav` – záznam kamer/DVR Dahua od 0.14.0, ověřuje se hlavička `DHAV`
  nebo `DAHUA`, ukládá a stahuje se jako `application/octet-stream`, MMCH ho jen stahuje a otevírá přehrávačem Dahua Smart Player).
- Antivir (od 0.12.0): každý soubor po uploadu kontroluje clamd (služba `clamav`, docs/ANTIVIR.md); se zapnutým
  antivirem je největší soubor 4000 MB (limit clamd INSTREAM).
- Seznam přípon z konfigurace výchozí **nahrazuje** (od 0.8.0; dříve se k němu připojoval), např. jen MP4 a MOV
  v `docker-compose.override.yml`: `Storage__AllowedExtensions__0: ".mp4"`, `Storage__AllowedExtensions__1: ".mov"`.
  Jiné přípony než těchto šest aplikace neumí ověřit podle obsahu – start s nimi skončí chybou validace konfigurace.
- Upload: `POST /Pcr/Cases/{id}/Attachments?name=…`, tělo = obsah souboru (`application/octet-stream`), token
  antiforgery v hlavičce. Aplikace zvedá limit těla jen pro tento endpoint; ostatní požadavky mají 30 MB.
- Apache: pro upload `LimitRequestBody 0` (Apache neumí limit nad 2 GB, limity vynucuje aplikace), jinde
  30 MB; `ProxyTimeout` omezuje nečinnost, ne délku přenosu – viz sekce „Apache – reverzní proxy s HTTPS“.
- Soubory: `/data/files/<guid>` (0640), dočasné `/data/tmp/<guid>.part` na stejném oddílu → atomický přesun.
  Přerušené uploady se označí jako selhané a dočasné soubory se uklízí při startu a každou hodinu
  (`Storage:StaleUploadHours`, výchozí 24 h).
- Nahrávání v prohlížeči vyžaduje JavaScript (průběh a odeslání souboru jako proudu dat).

## E-mailová avíza (fronta outbox)

- Odeslání případu uloží avízo do tabulky `outbox_emails` ve stejné transakci jako předání. Výpadek SMTP
  tak předání nezablokuje ani neztratí; služba na pozadí zprávu doručuje s opakováním
  (1, 2, 4, … minut, nejvýše 60 minut mezi pokusy, nejvýše `Notifications:MaxAttempts` pokusů, výchozí 20),
  potom ji označí jako selhanou (administrace → Fronta avíz, opakování tlačítkem „Zkusit znovu“).
- Avízo obsahuje jen číslo předání, čas, počet souborů, druh přestupku a odkaz (`APP_PUBLIC_URL`).
- Příjemci (od 0.11.0): aktivní uživatelé MMCH s e-mailem ve skupině podle druhu přestupku, každý vlastní e-mail
  (viz OPERATIONS.md). `NOTIFY_TRAFFIC_RECIPIENTS` / `NOTIFY_GENERAL_RECIPIENTS` / `NOTIFY_RECIPIENTS` jsou jen
  **záložní** adresy pro skupinu bez členů s e-mailem (přehled administrátora na to upozorní). Neobsahuje údaje
  o přestupci, číslo jednací, název případu ani videozáznamy.
- `SMTP_MODE`: `None` (nic se neodesílá, zprávy čekají ve frontě), `Pickup` (soubory .eml do `/data/maildrop`,
  pro test), `Smtp` (skutečné odesílání). `SMTP_SECURITY`: `StartTls` (výchozí), `SslOnConnect`, `Auto`, `None`.
- Ve vývoji (`docker-compose.dev.yml`) jdou avíza do Mailpitu (`http://127.0.0.1:8025`) na adresu
  `mmch-avizo@example.invalid`, nikdy skutečným adresátům.

## Předávací protokol PDF

- Vzniká při odeslání ze snímku údajů, ukládá se do `/data/protocols` jen pro čtení (0440), jeho SHA-256 je
  v tabulce `handovers`. Při stažení se otisk ověřuje; změněný soubor aplikace nevydá (HTTP 500 a chyba v logu).
- Záznam v `handovers` je chráněn triggerem: nelze ho smazat ani změnit číslo, případ, čas, předávajícího
  ani otisk protokolu.
- Generování: knihovna PdfPig (Apache-2.0), font DejaVu Sans vložený v aplikaci (licence
  `src/PcrMmch.Web/Resources/Fonts/LICENSE-DejaVu.txt`). Nepotřebuje systémové fonty ani internet.

## Přehrávání a stažení videí (MMCH)

- Přehrát a stáhnout jde jen soubor po antivirové kontrole ve stavu „Čistý“ (jinak HTTP 409 a audit „Přístup odepřen“).
  Archiv ZIP se nikdy nepřehrává: vždy `Content-Type: application/zip` a `Content-Disposition: attachment`.
- Videa se vydávají jen přes `/Mmch/Cases/{případ}/Videos/{příloha}` (role Mmch, odeslaný a neskartovaný
  případ); endpoint podporuje HTTP Range, takže přehrávač může přeskakovat. Reverzní proxy musí hlavičky
  `Range`/`Content-Range` propouštět beze změny (Apache mod_proxy to dělá ve výchozím stavu) a nesmí odpovědi
  ukládat do cache (aplikace posílá `Cache-Control: no-store`).
- `ProxyTimeout` omezuje dobu čekání na data od aplikace (nečinnost), ne celkovou délku přenosu, takže dlouhé
  stahování velkého souboru nepřeruší.

## Verzování

- Sémantické verzování (MAJOR.MINOR.PATCH): `Version` v `src/PcrMmch.Web/PcrMmch.Web.csproj`.
  PATCH = opravy bez změny chování, MINOR = nové funkce zpětně kompatibilní (včetně migrací, které nevyžadují
  zásah obsluhy), MAJOR = nekompatibilní změna (konfigurace, ruční kroky při nasazení, změna rozhraní).
- Sestavení image (`deploy/build-image.sh`) předá git revizi; aplikace zobrazuje „verze 0.1.0 (&lt;12 znaků sha&gt;)“
  – stejná zkratka jako tag image `pcr-mmch:git-<12 znaků>`. Verze je v patičce postranního panelu, na přihlášení,
  v zápatí PDF protokolu a v `GET /health/live` (`{"status","version","revision","display"}`).
- Vydání: při sloučení do `main` se zvýší `Version` v csproj (samostatný commit) a na sloučený commit v `main`
  se vytvoří anotovaný tag `vX.Y.Z`. Tagy se nepřepisují.
- Text vedle verze je v konfiguraci `Branding:Copyright` (výchozí „OIT MMCH©2026“), v nasazení proměnná `APP_COPYRIGHT`
  v `deploy/.env` (compose ji předá jako `Branding__Copyright`; prázdná = výchozí text).

## Nápověda a PDF návody

- Nápověda `/Napoveda` (ikona ? v horní liště, odkaz z přihlášení). Kontakt na podporu a údaje o kořenové CA
  nastavte v `.env` (`HELP_SUPPORT_*`, `HELP_ROOT_CA_*`) – zobrazí se i nepřihlášeným, neuvádějte nic neveřejného.
- PDF návody pro role jsou přibalené v image; vlastní (logo a názvy nasazení) přes `HELP_GUIDES_PATH`.
  Generování a podrobnosti: [NAVODY.md](NAVODY.md).

## Vzhled a texty pro jiné město

Hlavička postranního panelu: logo/znak, pod ním název aplikace a směr předání „předávající → přijímající“.
Pod 1240 px je panel sbalený na ikony a zůstává jen logo.

| Klíč | Význam | Výchozí |
|---|---|---|
| `Branding:LogoPath` (`APP_LOGO_PATH`) | soubor loga/znaku uvnitř kontejneru (SVG/PNG/WebP/JPEG); prázdné nebo neexistující = ikona aplikace | prázdné |
| `Branding:PdfLogoPath` (`APP_PDF_LOGO_PATH`) | logo v hlavičce předávacího protokolu, **jen PNG/JPEG** do 2 MB | prázdné = `LogoPath`, je-li PNG/JPEG; jinak bez loga |
| `Protocol:Purpose` (`PROTOCOL_PURPOSE`) | text sekce „Účel a právní základ“ v protokolu | předání podkladů pro řízení o přestupku dle zákona č. 250/2016 Sb. |
| `Branding:AppTitle` | název aplikace v hlavičce | Předávání videozáznamů |
| `Branding:SenderNameCompact` | krátký název předávající organizace v hlavičce (prázdné = `SenderName`) | Policie ČR |
| `Branding:SenderName` | plný název předávající organizace (protokol, detail případu) | Policie České republiky |
| `Branding:RecipientName` | přijímající organizace | Magistrát města Chomutova |
| `Branding:Colors:*` | barvy `#RRGGBB` | barvy MMCH |

Logo v produkci: `install -m 0644 logo.svg "$DATA_DIR/branding/logo.svg"` a v `.env`
`APP_LOGO_PATH=/data/branding/logo.svg`, pak `docker compose up -d` (znovuvytvoří jen kontejner aplikace).
Pro PDF je potřeba PNG/JPEG verze (např. `logo.png`, ideálně ~300 px na výšku) a `APP_PDF_LOGO_PATH`.
Převod SVG → PNG s průhledným pozadím: `deploy/tools/svg2png.sh` v obrazu `mcr.microsoft.com/playwright`
(Chromium headless shell, licence BSD; běží s `--network none`, nic se neinstaluje), např. jako root:

```bash
T=$(mktemp -d) && cp "$DATA_DIR/branding/logo.svg" "$T/"
docker run --rm --network none --user 0:0 -e HOME=/tmp -v "$T":/b -v /opt/pcr-mmch/deploy/tools:/conv:ro \
  --entrypoint sh mcr.microsoft.com/playwright:v1.57.0-noble /conv/svg2png.sh /b/logo.svg /b/logo.png 300
install -m 0644 "$T/logo.png" "$DATA_DIR/branding/logo.png" && rm -rf "$T"
```
Logo i texty se do PDF vkládají při vzniku dokumentu – změna konfigurace se projeví jen u nových předání
a převzetí, uložené protokoly a potvrzení se nepřegenerovávají.

### Upozornění v administraci a odpovídající konfigurace

Uživatelské rozhraní záměrně neukazuje technické názvy voleb. Přehled pro správce serveru:

| Text v aplikaci | Konfigurace |
|---|---|
| „E-mailová upozornění na změny účtů nejsou nastavena“ (přehled admina, fronta avíz) | `Notifications:SecurityRecipients` (`NOTIFY_SECURITY_RECIPIENTS`) |
| „Avíza o předání – skupina bez příjemců“, „avíza jdou na záložní adresy“ (přehled admina, fronta avíz) | e-mail a skupina u uživatelů MMCH; záložně `NOTIFY_TRAFFIC_RECIPIENTS` / `NOTIFY_GENERAL_RECIPIENTS` / `NOTIFY_RECIPIENTS` |
| „Odesílání je vypnuto“, „Způsob doručení: Vypnuto / Poštovní (SMTP) server / Ukládání do souborů“ | `Smtp:Mode` = `None` / `Smtp` / `Pickup` (`SMTP_MODE`) |
| „Není nastaven poštovní (SMTP) server“ | `Smtp:Host` (`SMTP_HOST`) |
| Lhůta skartace v letech od odeslání (nápověda, průvodce PČR) | `Shred:DefaultYears` (`SHRED_DEFAULT_YEARS`, výchozí 3, 1–100) |
| Skartační úloha: „Dry-run – jen výpis do logu“ / „Zapnuto – úloha maže“ | `Shred:Enabled` (`SHRED_ENABLED`) |
| „Zapnuto, ale chybí skartační DB role“ | `Database:ShredRolePassword` (`SHRED_DB_PASSWORD`), pak `migrate` |
| Čas úlohy, „Do 30 dní“, den týdenního souhrnu | `Shred:RunAt` (`SHRED_RUN_AT`), `Shred:WarnDays` (`SHRED_WARN_DAYS`), `Shred:DigestDay` |

## Apache – reverzní proxy s HTTPS

Návrh: `deploy/apache/pcr-mmch.conf.example`. **Zatím nic není v `/etc` ani zapnuté** – následující kroky
provede správce serveru, až bude znám certifikát (otázka 5) a DNS jméno.

### Proměnné v hlavičce souboru

| Proměnná (`Define`) | Význam | Výchozí v návrhu |
|---|---|---|
| `PCR_MMCH_SERVER_NAME` | DNS jméno pro klienty; musí odpovídat certifikátu, `APP_ALLOWED_HOSTS` a `APP_PUBLIC_URL` | `zaznamy-pcr.chomutov.cz` |
| `PCR_MMCH_OLD_NAME` | jen `pcr-mmch.conf`: dřívější jméno, `ServerAlias` s přesměrováním 301 na nové; musí být v SAN certifikátu | `policie.chomutov.cz` |
| `PCR_MMCH_CERT_FILE` | certifikát v PEM včetně mezilehlých (fullchain) | `/etc/ssl/pcr-mmch/fullchain.pem` (zástupné) |
| `PCR_MMCH_KEY_FILE` | soukromý klíč, `root:root 0600` | `/etc/ssl/pcr-mmch/privkey.pem` (zástupné) |
| `PCR_MMCH_BACKEND` | publikovaný port aplikace (`APP_HTTP_PORT`) | `http://127.0.0.1:8080` |
| `PCR_MMCH_BODY_LIMIT` | limit těla mimo upload (= limit aplikace) | `31457280` (30 MB) |

### Co návrh dělá

- `:80` pro `ServerName` jen přesměruje na HTTPS; výchozí web `000-default` zůstává beze změny pro ostatní jména.
- `:443`: TLS 1.2 a 1.3 (Mozilla intermediate), proxy na aplikaci, `ProxyPreserveHost`, `X-Forwarded-Proto: https`;
  hlavičky `X-Forwarded-*` od klienta se zahodí. Bezpečnostní hlavičky (CSP, X-Frame-Options, …) posílá aplikace.
- Upload (`POST /Pcr/Cases/{guid}/Attachments`) bez limitu Apache (`LimitRequestBody 0`); limity souboru, případu,
  volného místa a typu kontroluje aplikace. Ostatní požadavky max. 30 MB.
- `ProxyTimeout 300` (nečinnost aplikace, ne délka přenosu), `Proxy100Continue Off`.
- `/health/*` jen z tohoto serveru (`Require local`) – neprozrazuje ven verzi; monitoring volá `127.0.0.1:8080`.
- Přístupový log `pcr-mmch-access.log` **bez query stringu** (vyhledávání `?q=` může obsahovat jména přestupců).
- HSTS je zapnuté s krátkou platností `max-age=86400` (1 den), bez `includeSubDomains` a `preload`.
  Po ověření certifikátu u všech klientů PČR a MMCH zvýšit na 604800 (týden) a pak 31536000 (rok).
- Omezení na sítě klientů (`Require ip`, otázka 9) je připravené jako komentář.
- Globální nastavení serveru se nemění. Doporučení pro správce (týká se všech webů): `ServerTokens Prod`,
  `ServerSignature Off` v `conf-available/security.conf` (dnes `OS` / `On`).

### Postup aktivace – server jako root

```bash
# 0) Kontrola výchozího stavu (nic nemění)
apache2ctl -S; apache2ctl -M | grep -E 'ssl|proxy|headers'; ss -ltn | grep -E ':(80|443) '

# 1) Certifikát a klíč (až budou k dispozici)
install -d -o root -g root -m 0755 /etc/ssl/pcr-mmch
install -o root -g root -m 0644 fullchain.pem /etc/ssl/pcr-mmch/fullchain.pem
install -o root -g root -m 0600 privkey.pem   /etc/ssl/pcr-mmch/privkey.pem

# 2) Konfigurace – zkopírovat a upravit proměnné Define v hlavičce
install -o root -g root -m 0644 /opt/pcr-mmch/deploy/apache/pcr-mmch.conf.example /etc/apache2/sites-available/pcr-mmch.conf
editor /etc/apache2/sites-available/pcr-mmch.conf

# 3) Moduly a web (ssl zapne i Listen 443 z ports.conf)
a2enmod ssl proxy proxy_http headers
a2ensite pcr-mmch
apache2ctl configtest            # musí vypsat „Syntax OK“; jinak a2dissite pcr-mmch a nereloadovat
systemctl reload apache2

# 4) Firewall: povolit 443/tcp ze sítí PČR a MMCH (otázka 9) – mimo rozsah tohoto návrhu
```

Současně v `deploy/.env` (server jako vyvojar): `APP_ALLOWED_HOSTS=<jméno>`, `APP_PUBLIC_URL=https://<jméno>`,
`APP_REQUIRE_HTTPS_COOKIES=true`, pak `docker compose up -d app`.

### Kontrola po aktivaci – server jako vyvojar

```bash
N=zaznamy-pcr.chomutov.cz
curl -sI http://$N/ | head -3                         # 301 na https://
curl -s -o /dev/null -w '%{http_code}\n' https://$N/Account/Login        # 200 (500 = aplikace nevěří X-Forwarded-Proto,
                                                                          #  zkontrolovat DOCKER_GATEWAY)
curl -s -o /dev/null -w '%{http_code}\n' https://$N/health/ready         # 200 z tohoto serveru
curl -sI https://$N/Account/Login | grep -i strict-transport            # max-age=86400
```

Z klientské stanice: `/health/ready` musí vrátit 403, přihlášení a upload videa v prohlížeči fungují.

**Vrácení:** `a2dissite pcr-mmch && systemctl reload apache2` (moduly mohou zůstat zapnuté, výchozí web
se nemění). Prohlížeče, které web už navštívily, si HSTS pamatují do vypršení `max-age` (nejvýš 1 den) a do
té doby jméno přes HTTP neotevřou.

### Změna jména (15. 12. 2026): policie.chomutov.cz → zaznamy-pcr.chomutov.cz

- `deploy/apache/pcr-mmch.conf`: `ServerName zaznamy-pcr.chomutov.cz`, staré jméno jako `ServerAlias`.
  Na `:80` obě jména přesměrují rovnou na `https://zaznamy-pcr.chomutov.cz/…`; na `:443` staré jméno
  přesměruje `mod_rewrite` (301, cesta i query string zůstávají) dřív, než se požadavek předá aplikaci.
  Proto je potřeba `a2enmod rewrite`.
- Certifikát musí mít v SAN obě jména (a IP 10.0.19.4), jinak prohlížeč u staré adresy přesměrování
  přes HTTPS nezobrazí. Self-signed certifikát je nový, klienti ho musí znovu přijmout nebo importovat.
- `deploy/.env`: `APP_PUBLIC_URL=https://zaznamy-pcr.chomutov.cz` (odkazy v nových avízech);
  `APP_ALLOWED_HOSTS` obsahuje nové i staré jméno, aby přechod nezávisel na pořadí kroků
  (Apache předá aplikaci jen nové jméno). Staré jméno lze z `APP_ALLOWED_HOSTS` později odebrat.
- Avíza odeslaná dříve odkazují na starou adresu – díky přesměrování fungují dál.
- HSTS bylo do 0.11.2 vypnuté (self-signed certifikát). Od 15. 12. 2026 je certifikát z interní CA města (AD CS,
  `SMCH-INT-CA`) a od 0.11.3 je v `pcr-mmch.conf` HSTS zapnuté s `max-age=86400`; aplikace od 0.11.3 neposílá hlavičku
  `Server: Kestrel`. Postup self-signed certifikátu níže zůstává jen pro testovací prostředí.

Nový self-signed certifikát se SAN pro obě jména (server jako root):

```bash
umask 077; T=$(mktemp -d)
openssl req -x509 -newkey rsa:3072 -sha256 -days 365 -nodes \
  -keyout "$T/pcr-mmch.key" -out "$T/pcr-mmch.crt" -subj "/CN=zaznamy-pcr.chomutov.cz" \
  -addext "subjectAltName=DNS:zaznamy-pcr.chomutov.cz,DNS:policie.chomutov.cz,IP:10.0.19.4" \
  -addext "basicConstraints=critical,CA:FALSE" -addext "keyUsage=critical,digitalSignature,keyEncipherment" \
  -addext "extendedKeyUsage=serverAuth"
install -o root -g root -m 0644 "$T/pcr-mmch.crt" /etc/ssl/certs/pcr-mmch.crt
install -o root -g root -m 0600 "$T/pcr-mmch.key" /etc/ssl/private/pcr-mmch.key
rm -rf "$T"
```

### Obnova certifikátu

Postup závisí na vydavateli (otázka 5). Po výměně souborů na stejných cestách: `apache2ctl configtest &&
systemctl reload apache2`. Doporučeno sledovat expiraci (Zabbix: šablona pro kontrolu certifikátu webu).

### Ověřeno 14. 12. 2026 (izolovaný kontejner `httpd:2.4` – Apache 2.4.72, port 127.0.0.1:18443, self-signed certifikát, backend = vývojová aplikace)

| Kontrola | Výsledek |
|---|---|
| Syntaxe (`httpd -t`) | Syntax OK |
| HTTP → HTTPS | 301 |
| TLS 1.3 / TLS 1.1 | 200 / spojení odmítnuto |
| `X-Forwarded-Proto` důvěřováno aplikací | cookie s příznakem `Secure` |
| Bezpečnostní hlavičky aplikace prochází | CSP, X-Frame-Options, nosniff, Referrer-Policy |
| HTTP Range | 206 |
| Upload 2,54 GiB přes proxy (přihlášený syntetický uživatel PČR) | 201, SHA-256 a velikost v DB shodné se zdrojem; paměť Apache ~12 MiB (tělo se nebufferuje) |
| `Expect: 100-continue` | bez `Proxy100Continue Off` chyba 500, s ním správné odpovědi aplikace |
| `LimitRequestBody` 30 MB | 40 MB na cestu bez proxy → 413. Přes proxy aplikace odpoví (nebo zavře spojení) dřív, než Apache limit vyhodnotí → klient dostane 502/400; požadavek tedy neprojde, jen jiným kódem |
| Log bez query stringu | ověřeno |

Neověřeno: konfigurace v Debian Apache na tomto serveru (v `/etc` se nic neměnilo), skutečný certifikát,
`Require local` z jiné stanice (403), přístup z MAN.

