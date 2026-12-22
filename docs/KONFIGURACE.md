# Konfigurace – proměnné `deploy/.env`

Verze **0.11.2**. Soubor `deploy/.env` vzniká kopií `deploy/.env.example` (`cp .env.example .env && chmod 600 .env`),
čte ho `docker compose` a předává aplikaci jako proměnné prostředí (sloupec „Klíč aplikace“, `__` = vnoření).
**Soubor obsahuje tajemství – nikdy ho necommitujte, nevypisujte ani nekopírujte do tiketů.** Tento dokument
neobsahuje žádné skutečné hodnoty.

Legenda: **P** = povinná (compose bez ní nespustí), **T** = tajemství, výchozí hodnota = hodnota v `docker-compose.yml`,
když proměnná chybí nebo je prázdná. Po změně `.env`: `docker compose -p pcr-mmch up -d` (znovu vytvoří změněné
kontejnery); změny DB rolí navíc `run --rm migrate`.

Kontrola bez vypsání tajemství (server jako vyvojar, v `/opt/pcr-mmch-prod/deploy`):
`docker compose -p pcr-mmch config -q && echo OK`.

## 1. Nasazení a image

| Proměnná | Výchozí | Klíč aplikace | Popis |
|---|---|---|---|
| `COMPOSE_PROJECT_NAME` | `pcr-mmch` | – | název Compose projektu (produkce `pcr-mmch`; vývoj vždy `-p pcr-mmch-dev`) |
| `APP_IMAGE` **P** | – | – | image aplikace, konkrétní tag `pcr-mmch:git-<12 znaků revize>` nebo digest; nikdy `latest` |
| `POSTGRES_IMAGE` | `postgres:17@sha256:97fb5337…af1a9` | – | image PostgreSQL připnutý digestem; měnit jen při plánované aktualizaci |
| `DB_DIR` **P** | – | – | adresář dat PostgreSQL na hostiteli, např. `/srv/pcr-mmch/postgres` (uid 999, 0700) |
| `DATA_DIR` **P** | – | `Storage:Root` = `/data` | adresář souborů na hostiteli, např. `/srv/pcr-mmch/data` (uid 1654, 0750) |
| `APP_HTTP_PORT` | `8080` | – | port aplikace, publikovaný **jen na 127.0.0.1** (volnost ověřit `ss -ltn`) |
| `DOCKER_SUBNET` | `172.30.80.0/24` | – | pevná podsíť Docker sítě `backend`; nesmí kolidovat s LAN ani MAN |
| `DOCKER_GATEWAY` | `172.30.80.1` | `Security:TrustedProxyNetworks` | brána sítě; jen z ní aplikace přijímá `X-Forwarded-*` |

## 2. Databáze

| Proměnná | Výchozí | Klíč aplikace | Popis |
|---|---|---|---|
| `POSTGRES_PASSWORD` **P T** | – | `ConnectionStrings:Owner` (jen `migrate`) | heslo vlastníka schématu `pcrmmch`; jen hex znaky (`openssl rand -hex 32`) |
| `APP_DB_PASSWORD` **P T** | – | `ConnectionStrings:Default`, `Database:AppRolePassword` | heslo aplikační role `pcrmmch_app`; nastaví/změní ho `run --rm migrate` |
| `SHRED_DB_PASSWORD` **T** | prázdné | `Database:ShredRolePassword` | heslo skartační role `pcrmmch_shred`; prázdné = role se nezaloží a skartace nic nesmaže |

## 3. Adresa, cookies a vzhled

| Proměnná | Výchozí | Klíč aplikace | Popis |
|---|---|---|---|
| `APP_ALLOWED_HOSTS` **P** | – | `AllowedHosts` | povolené hodnoty hlavičky Host oddělené `;` – DNS jméno(a) a `127.0.0.1` (interní healthcheck) |
| `APP_PUBLIC_URL` | prázdné | `Notifications:PublicBaseUrl` | veřejná adresa `https://…` pro odkazy v avízech a QR kód v protokolu |
| `APP_REQUIRE_HTTPS_COOKIES` | `true` | `Security:RequireHttpsCookies` | cookie jen přes HTTPS; `false` jen pro dočasný test bez HTTPS |
| `APP_ENVIRONMENT_LABEL` | prázdné | `Branding:EnvironmentLabel` | štítek prostředí v rozhraní (např. „TEST“); v produkci prázdné |
| `APP_COPYRIGHT` | `OIT MMCH©2026` | `Branding:Copyright` | text vedle verze v patičce a na přihlášení |
| `APP_LOGO_PATH` | prázdné | `Branding:LogoPath` | logo v panelu, cesta **v kontejneru** (např. `/data/branding/logo.svg`); SVG/PNG/WebP/JPEG |
| `APP_PDF_LOGO_PATH` | prázdné (= `APP_LOGO_PATH`, je-li PNG/JPEG) | `Branding:PdfLogoPath` | logo v protokolu PDF, jen PNG/JPEG do 2 MB |
| `PROTOCOL_PURPOSE` | prázdné (= text o zákoně č. 250/2016 Sb.) | `Protocol:Purpose` | sekce „Účel a právní základ“ v protokolu; platí pro nová předání |

Další texty a barvy (`Branding:AppTitle`, `SenderName`, `RecipientName`, `Colors:*` …) nejsou v `.env`; pro jiné město
se nastaví v `docker-compose.override.yml` (DEPLOYMENT.md → Vzhled a texty pro jiné město).

## 4. Přístup (otevřené otázky)

| Proměnná | Výchozí | Klíč aplikace | Popis |
|---|---|---|---|
| `ACCESS_PCR_VISIBILITY` | `Own` | `Access:PcrVisibility` | `Own` = uživatel PČR vidí jen své případy; `Unit` (od 0.12.1) = i případy svého útvaru z číselníku Útvary PČR – rozpracované může upravit a odeslat, smazat jen autor; bez útvaru jen vlastní; `Organization` = všechny případy PČR (otázka 1). Jiná hodnota = aplikace nenastartuje |
| `ACCESS_PCR_CAN_VIEW_AFTER_SUBMIT` | `true` | `Access:PcrCanViewAfterSubmit` | PČR smí po odeslání číst údaje a protokol (videa nikdy) (otázka 2) |

## 5. E-mail (SMTP) a avíza

| Proměnná | Výchozí | Klíč aplikace | Popis |
|---|---|---|---|
| `SMTP_MODE` | `None` | `Smtp:Mode` | `None` = nic se neodesílá (fronta čeká), `Pickup` = soubory `.eml` do `/data/maildrop` (test), `Smtp` = odesílání |
| `SMTP_HOST` | prázdné | `Smtp:Host` | poštovní server |
| `SMTP_PORT` | `25` | `Smtp:Port` | port SMTP |
| `SMTP_SECURITY` | `StartTls` | `Smtp:Security` | `StartTls`, `SslOnConnect`, `Auto`, `None` |
| `SMTP_FROM` | `noreply@example.invalid` | `Smtp:From` | adresa odesílatele |
| `SMTP_FROM_NAME` | prázdné (= „Předávání videozáznamů“) | `Smtp:FromName` | jméno odesílatele |
| `SMTP_USERNAME` | prázdné | `Smtp:UserName` | přihlášení k SMTP, vyžaduje-li ho server |
| `SMTP_PASSWORD` **T** | prázdné | `Smtp:Password` | heslo k SMTP |
| `FILING_DEFAULT_ADDRESS` | `podatelna@chomutov.cz` | `Filing:DefaultAddress` | adresa podatelny předvyplněná v administraci (Nastavení), dokud ji správce neuloží. **Zapnutí a skutečná adresa se ukládají v DB**, ne v `.env` (0.13.0) |
| `FILING_MAX_ATTACHMENT_MB` | `10` | `Filing:MaxAttachmentMb` | největší PDF protokol poslaný do podatelny (1–100 MB); větší → zpráva selže bez opakování. Hlásí-li SMTP server limit (SIZE), kontroluje se i ten |
| `NOTIFY_RECIPIENTS` | prázdné | `Notifications:Recipients` | **záložní** příjemci avíz o předání (čárkou) pro skupinu bez uživatelů s e-mailem |
| `NOTIFY_TRAFFIC_RECIPIENTS` | prázdné (= `NOTIFY_RECIPIENTS`) | `Notifications:TrafficRecipients` | záložní příjemci pro „Dopravní přestupky“ |
| `NOTIFY_GENERAL_RECIPIENTS` | prázdné (= `NOTIFY_RECIPIENTS`) | `Notifications:GeneralRecipients` | záložní příjemci pro „Obecné a ostatní přestupky“ |
| `NOTIFY_SECURITY_RECIPIENTS` | prázdné | `Notifications:SecurityRecipients` | příjemci bezpečnostních avíz (založení účtu, reset hesla, změna role, smazání) – vedení MMCH / bezpečnost |

Hlavní příjemci avíz o předání se nenastavují v `.env`: jsou to aktivní uživatelé MMCH s e-mailem ve skupině podle
druhu přestupku (administrace → Uživatelé). Opakování doručení: `Notifications:MaxAttempts` (20).

## 6. Nápověda

| Proměnná | Výchozí | Klíč aplikace | Popis |
|---|---|---|---|
| `HELP_SUPPORT_NAME` | prázdné | `Help:SupportName` | kontakt na podporu (vidí i nepřihlášení – nic neveřejného) |
| `HELP_SUPPORT_EMAIL` | prázdné | `Help:SupportEmail` | e-mail podpory |
| `HELP_SUPPORT_PHONE` | prázdné | `Help:SupportPhone` | telefon podpory |
| `HELP_SUPPORT_HOURS` | prázdné | `Help:SupportHours` | provozní doba podpory |
| `HELP_ROOT_CA_NAME` | prázdné | `Help:RootCaName` | název kořenové CA (návod k importu certifikátu) |
| `HELP_ROOT_CA_URL` | prázdné | `Help:RootCaUrl` | odkaz ke stažení certifikátu CA (`http`/`https`) |
| `HELP_ROOT_CA_FINGERPRINT` | prázdné | `Help:RootCaFingerprint` | otisk SHA-256 certifikátu CA k ověření před importem |
| `HELP_GUIDES_PATH` | prázdné (= návody v image) | `Help:GuidesPath` | adresář s vlastními PDF návody v kontejneru, např. `/data/napoveda` |

## 7. Elektronická pečeť

| Proměnná | Výchozí | Klíč aplikace | Popis |
|---|---|---|---|
| `SEAL_PFX_PATH` | prázdné (= bez pečeti) | `Seal:PfxPath` | certifikát PKCS#12 v kontejneru, např. `/data/secrets/pecet.pfx` (vlastník 1654, 0400) |
| `SEAL_PFX_PASSWORD` **T** | prázdné | `Seal:PfxPassword` | heslo k .pfx |
| `SEAL_TSA_URL` | prázdné (= PAdES-B-B) | `Seal:TsaUrl` | autorita časových razítek RFC 3161 (PAdES-B-T) |
| `SEAL_TSA_USERNAME` | prázdné | `Seal:TsaUsername` | přihlášení k TSA (HTTP Basic, jen přes `https://`) |
| `SEAL_TSA_PASSWORD` **T** | prázdné | `Seal:TsaPassword` | heslo k TSA |
| `SEAL_TSA_CA_FILE` | prázdné (= systémové CA) | `Seal:TsaCaFile` | (od 0.11.4) CA pro HTTPS k TSA z interní PKI, PEM/DER v kontejneru, např. `/data/ca/smch-int-ca.pem` |

Dále bez `.env`: `Seal:TsaTimeoutSeconds` (15), `Seal:WarnDays` (30).

## 8. Skartace

| Proměnná | Výchozí | Klíč aplikace | Popis |
|---|---|---|---|
| `SHRED_DEFAULT_YEARS` | `3` | `Shred:DefaultYears` | datum skartace = datum odeslání + tolik let (1–100); platí pro nová odeslání |
| `SHRED_ENABLED` | `false` | `Shred:Enabled` | `false` = dry-run (jen výpis do logu); `true` = úloha maže (po schválení, s `SHRED_DB_PASSWORD`) |
| `SHRED_RUN_AT` | `03:00` | `Shred:RunAt` | čas denní úlohy (místní čas) |
| `SHRED_WARN_DAYS` | `30` | `Shred:WarnDays` | upozornění „K výmazu“ a týdenní souhrn tolik dní předem |

Dále bez `.env`: `Shred:DigestDay` (pondělí), `Shred:DigestEnabled` (`true`).

## 8a. Antivirová kontrola (ClamAV, od 0.12.0)

Podrobně docs/ANTIVIR.md.

| Proměnná | Výchozí | Popis |
|---|---|---|
| `CLAMAV_ENABLED` | `true` | kontrola každého nahraného souboru; odeslat/stáhnout jen „Čistý“. `false` = bez kontroly |
| `CLAMAV_HOST` / `CLAMAV_PORT` | `clamav` / `3310` | clamd (služba compose, jen interní síť) |
| `CLAMAV_TIMEOUT` | `900` | max. doba kontroly jednoho souboru (s) |
| `CLAMAV_MEM_LIMIT` | `3g` | paměťový limit kontejneru clamav |
| `CLAMAV_FRESHCLAM_CHECKS` | `12` | kontrol aktualizací virové databáze denně |
| `CLAMAV_IMAGE` | připnutý digest v compose | jen při aktualizaci image ClamAV |
| `DOCKER_SCAN_SUBNET` / `DOCKER_CLAMAV_UPDATE_SUBNET` | `172.30.82.0/24` / `172.30.83.0/24` | pevné podsítě sítí antiviru |

## 9. Nastavení bez proměnné v `.env`

Lze změnit v `docker-compose.override.yml` vedle `docker-compose.yml` (proměnné `Sekce__Klic`). Měnit jen s rozmyslem.

| Klíč | Výchozí | Popis |
|---|---|---|
| `Storage:MaxFileSizeMb` | `4096` | max. velikost jednoho souboru (MB); se zapnutým antivirem platí nejvýš `Antivirus:MaxFileSizeMb` (4000) |
| `Storage:MaxCaseSizeMb` | `16384` | max. velikost všech videí případu (MB) |
| `Storage:MinFreeSpaceMb` | `5120` | rezerva volného místa; pod ní se upload odmítne (507) a `/health/ready` hlásí `Degraded` |
| `Storage:AllowedExtensions` | `.mp4 .mov .avi .mkv .zip .dav` | povolené přípony (konfigurace seznam nahrazuje; jiné než těchto šest nelze ověřit podle obsahu). `.dav` = záznam Dahua (od 0.14.0, hlavička `DHAV`/`DAHUA`, jen ke stažení) |
| `Antivirus:RetrySeconds` | `60` | jak často zkoušet nedostupný clamd |
| `Antivirus:MaxTimeouts` | `3` | po kolika vypršeních času je soubor „Chyba kontroly“ |
| `Antivirus:MaxFileSizeMb` | `4000` | limit souboru pro clamd (musí odpovídat `StreamMaxLength` v `deploy/clamav/clamd.conf`) |
| `Antivirus:ZipMaxUncompressedMb` / `ZipMaxEntries` / `ZipMaxDepth` | `4000` / `10000` / `8` | kontrola archivu v aplikaci (bomba, počet souborů, vnoření) |
| `Antivirus:DatabaseMaxAgeHours` | `48` | varování „Stará databáze“ v přehledu správce |
| `Storage:StaleUploadHours` | `24` | po kolika hodinách se nedokončený upload označí jako selhaný |
| `Security:SessionIdleMinutes` | `30` | odhlášení po nečinnosti |
| `Security:SessionAbsoluteHours` | `10` | maximální délka relace od přihlášení |
| `Security:MaxFailedLogins` | `5` | neúspěšných pokusů do zablokování |
| `Security:LockoutMinutes` | `15` | doba zablokování |
| `Security:LoginAttemptsPerWindow` | `20` | pokusů o přihlášení z jedné IP za okno |
| `Security:LoginWindowSeconds` | `60` | délka okna |
| `Security:AccessDeniedAuditPerMinute` | `30` | omezení počtu auditních záznamů „Přístup odepřen“ |
| `Notifications:MaxAttempts` | `20` | pokusů o doručení avíza |
| `Branding:*` | hodnoty MMCH | názvy organizací, název aplikace, barvy (`Colors:Primary` …), `NetworkLabel`, `CityName` |

Změny `Storage:MaxFileSizeMb` a limitů je nutné sladit s Apache (`LimitRequestBody`, `ProxyTimeout`), viz DEPLOYMENT.md.

## 10. Kde jsou hodnoty v produkci

- `/opt/pcr-mmch-prod/deploy/.env` (vyvojar, 0600). Kopie tajemství patří do trezoru hesel, ne do zálohy serveru.
- `.env` se do předávacích balíků ani do Gitu nikdy nepřidává (`.gitignore`, kontrola při tvorbě balíku).
