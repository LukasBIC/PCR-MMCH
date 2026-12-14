# Nasazení na server (návrh)

> Apache (HTTPS, reverzní proxy) zatím není nastaven (krok 10). Související dokumenty: požadavky na server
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
# v .env nastavit APP_IMAGE, POSTGRES_PASSWORD (openssl rand -hex 32), APP_ALLOWED_HOSTS, APP_PUBLIC_URL
docker compose config -q && echo OK
```

## 4. První spuštění – server jako vyvojar

```bash
cd /opt/pcr-mmch/deploy
docker compose run --rm app migrate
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
- Aktualizace: viz OPERATIONS.md (nový tag → `APP_IMAGE` v `.env` → záloha → `migrate` → `up -d`).
  Návrat na starší image nevrací schéma databáze.
- Logy kontejnerů se rotují (10 × 20 MB).
- Nikdy `docker compose down -v` (smazalo by to data).

## Nahrávání videí – limity a proxy

- Limity aplikace: `Storage:MaxFileSizeMb` (výchozí 4096 = 4 GB na soubor), `Storage:MaxCaseSizeMb` (16384 = 16 GB
  na případ), `Storage:MinFreeSpaceMb` (5120 – rezerva volného místa, pod ní se upload odmítne s chybou 507).
- Upload: `POST /Pcr/Cases/{id}/Attachments?name=…`, tělo = obsah souboru (`application/octet-stream`), token
  antiforgery v hlavičce. Aplikace zvedá limit těla jen pro tento endpoint; ostatní požadavky mají 30 MB.
- Apache (krok 10) musí mít `LimitRequestBody` alespoň na limitu souboru (pozor: maximum Apache je 2 GB,
  `0` = bez limitu) a `ProxyTimeout` dost dlouhý pro nejpomalejšího klienta (4 GB při 50 Mbit/s ≈ 11 min).
  Vyžaduje to i vypnuté bufferování požadavku na straně proxy (Apache mod_proxy tělo streamuje).
- Soubory: `/data/files/<guid>` (0640), dočasné `/data/tmp/<guid>.part` na stejném oddílu → atomický přesun.
  Přerušené uploady se označí jako selhané a dočasné soubory se uklízí při startu a každou hodinu
  (`Storage:StaleUploadHours`, výchozí 24 h).
- Nahrávání v prohlížeči vyžaduje JavaScript (průběh a odeslání souboru jako proudu dat).

## E-mailová avíza (fronta outbox)

- Odeslání případu uloží avízo do tabulky `outbox_emails` ve stejné transakci jako předání. Výpadek SMTP
  tak předání nezablokuje ani neztratí; služba na pozadí zprávu doručuje s opakováním
  (1, 2, 4, … minut, nejvýše 60 minut mezi pokusy, nejvýše `Notifications:MaxAttempts` pokusů, výchozí 20),
  potom ji označí jako selhanou (administrace → Fronta avíz, opakování tlačítkem „Zkusit znovu“).
- Avízo obsahuje jen číslo předání, čas, počet souborů a odkaz (`APP_PUBLIC_URL`). Neobsahuje údaje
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

- Videa se vydávají jen přes `/Mmch/Cases/{případ}/Videos/{příloha}` (role Mmch, odeslaný a neskartovaný
  případ); endpoint podporuje HTTP Range, takže přehrávač může přeskakovat. Reverzní proxy musí hlavičky
  `Range`/`Content-Range` propouštět beze změny (Apache mod_proxy to dělá ve výchozím stavu) a nesmí odpovědi
  ukládat do cache (aplikace posílá `Cache-Control: no-store`).
- `ProxyTimeout` omezuje dobu čekání na data od aplikace (nečinnost), ne celkovou délku přenosu, takže dlouhé
  stahování velkého souboru nepřeruší.

## Verzování

- Sémantické verzování (MAJOR.MINOR.PATCH): `Version` v `src/PcrMmch.Web/PcrMmch.Web.csproj` (výchozí 0.1.0).
  PATCH = opravy bez změny chování, MINOR = nové funkce zpětně kompatibilní (včetně migrací, které nevyžadují
  zásah obsluhy), MAJOR = nekompatibilní změna (konfigurace, ruční kroky při nasazení, změna rozhraní).
- Sestavení image (`deploy/build-image.sh`) předá git revizi; aplikace zobrazuje „verze 0.1.0 (&lt;12 znaků sha&gt;)“
  – stejná zkratka jako tag image `pcr-mmch:git-<12 znaků>`. Verze je v patičce postranního panelu, na přihlášení,
  v zápatí PDF protokolu a v `GET /health/live` (`{"status","version","revision","display"}`).
- Vydání: při sloučení do `main` se zvýší `Version` v csproj (samostatný commit) a na sloučený commit v `main`
  se vytvoří anotovaný tag `vX.Y.Z`. Tagy se nepřepisují.
- Text vedle verze je v konfiguraci `Branding:Copyright` (výchozí „© OIT MMCH 2026“), pro jiné město
  např. proměnnou prostředí `Branding__Copyright`.
