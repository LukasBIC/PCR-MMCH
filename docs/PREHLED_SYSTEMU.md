# Přehled systému a architektura

Stav k verzi **0.11.2** (16. 12. 2026). Podrobnosti k jednotlivým tématům: DEPLOYMENT.md, OPERATIONS.md,
PROVOZNI_PRIRUCKA.md, BEZPECNOST.md, KONFIGURACE.md.

## 1. Účel

Aplikace **Předávání videozáznamů** slouží k předávání videozáznamů z přestupkových věcí z **Policie ČR (PČR)** na
**Magistrát města Chomutova (MMCH)** přes městskou síť MAN. Nahrazuje předávání na nosičích. Každé předání je
doložené neměnným předávacím protokolem PDF s kontrolními součty SHA-256 (volitelně elektronicky zapečetěným),
všechny úkony se zapisují do auditního logu chráněného proti změně.

Aplikace je napsaná obecně: jiné město ji nasadí samostatně jen změnou konfigurace (názvy organizací, logo, barvy,
adresa, SMTP, úložiště). Sdílený (multitenantní) provoz se nepožaduje.

## 2. Role a oprávnění

| | Rozpracovaný případ | Odeslaný případ | Videa po odeslání | Interní evidence MMCH | Správa uživatelů, audit, skartační přehled, fronta avíz |
|---|---|---|---|---|---|
| **Pcr** | jen vlastní (`ACCESS_PCR_VISIBILITY=Own`), upravuje | jen čtení údajů a protokolu (`ACCESS_PCR_CAN_VIEW_AFTER_SUBMIT`) | **ne** | ne | ne |
| **Mmch** | nevidí | vidí případy druhu svých skupin, potvrzuje převzetí | přehrát, stáhnout | čte i upravuje (eSPIS, poznámka, druh, datum skartace) | ne |
| **Admin** | nevidí obsah | nevidí obsah | ne | ne | ano (bez obsahu případů) |

- Uživatelé MMCH jsou ve skupinách **Dopravní přestupky** a **Obecné a ostatní přestupky** (lze obě). Bez skupiny
  nevidí žádný případ.
- Oprávnění se vynucují na serveru u každé stránky i u každého stažení souboru. Pokus o přístup k cizí stránce
  zobrazí „Přístup odepřen“ a zapíše se do auditu.
- Administrátor nemá přístup k obsahu případů. Protože by si mohl založit účet MMCH nebo resetovat cizí heslo,
  odchází o každé takové změně bezpečnostní avízo vedení MMCH (`NOTIFY_SECURITY_RECIPIENTS`).

## 3. Komponenty

![Architektura](img/architektura.svg)

| Komponenta | Technologie | Poznámka |
|---|---|---|
| Reverzní proxy | Apache 2.4 na hostiteli | TLS 1.2/1.3, přesměrování HTTP→HTTPS a starého jména, upload bez limitu Apache, ostatní 30 MB, log bez query stringu, `/health` jen lokálně |
| Aplikace `app` | ASP.NET Core .NET 10 (LTS), Razor Pages, EF Core 10 + Npgsql | kontejner uid 1654, read-only kořen, bez Linux capabilities, port jen na `127.0.0.1` |
| Databáze `db` | PostgreSQL 17 | kontejner uid 999, read-only kořen, port se nepublikuje; tři DB role (vlastník, aplikace, skartace) |
| Migrace `migrate` | stejný image, profil `tools` | jednorázově při nasazení; jediná služba vedle `db`, která zná heslo vlastníka schématu |
| Úložiště | adresář hostitele `/srv/pcr-mmch/data` → `/data` | videa pod GUID, protokoly jen pro čtení, klíče Data Protection, certifikát pečeti |
| Zálohy | `deploy/backup.sh` (root) → `/srv/pcr-mmch/backups` | `pg_dump` + tar souborů + SHA256SUMS |
| E-mail | SMTP server (konfigurace) | avíza přes trvalou frontu `outbox_emails` s opakováním |
| Časová razítka | TSA RFC 3161 (volitelně) | pečeť PAdES-B-T |
| Monitoring | Zabbix agent2 | `/health/ready` z hostitele |

Na hostiteli není potřeba .NET SDK ani jiný runtime – sestavení i vývoj běží v kontejnerech. Za běhu aplikace
nepotřebuje internet (žádné CDN ani webové fonty); internet je nutný jen při sestavení image.

### Vnitřní členění aplikace (`src/PcrMmch.Web`)

| Adresář | Obsah |
|---|---|
| `Domain/` | entity (případ, příloha, předání, evidence MMCH, audit, fronta avíz, historie hesel …) |
| `Data/` | `AppDbContext`, migrace EF Core, nastavení DB rolí a triggerů |
| `Services/` | případy PČR, upload, odeslání a protokol PDF, pečeť, MMCH, administrace, skartace, e-mail, CLI |
| `Infrastructure/` | konfigurace, bezpečnostní hlavičky, endpointy souborů, branding, healthchecky |
| `Pages/` | Razor Pages: `Account`, `Pcr`, `Mmch`, `Admin`, `Napoveda` |
| `Help/` | PDF návody pro role (přibalené v image) |

### Úlohy na pozadí

| Úloha | Interval | Co dělá |
|---|---|---|
| Fronta avíz | každých 30 s a hned po odeslání | doručení s opakováním (1, 2, 4 … 60 min, max. 20 pokusů) |
| Úklid uploadů | při startu a každou hodinu | nedokončené uploady starší 24 h → „Selhalo“, smazání dočasných souborů |
| Skartace | denně v `SHRED_RUN_AT` (3:00) | bez `SHRED_ENABLED=true` jen výpis do logu (dry-run); v pondělí týdenní souhrn MMCH |

## 4. Toky dat

### 4.1 Předání (PČR → MMCH)

1. **Založení případu (krok 1):** PČR vyplní druh přestupku, číslo jednací, název, přestupce (příjmení povinné,
   jméno a datum narození volitelné) a popis. Záznam se uloží jako rozpracovaný.
2. **Videa (krok 2):** prohlížeč posílá soubor jako proud dat na `POST /Pcr/Cases/{id}/Attachments`. Aplikace
   zapisuje do `/data/tmp/<guid>.part` a zároveň počítá SHA-256, kontroluje limity (soubor 4 GB, případ 16 GB,
   rezerva volného místa), příponu a magické bajty (MP4/MOV `ftyp`, AVI `RIFF`, MKV `EBML`). Po dokončení soubor
   atomicky přesune do `/data/files/<guid>`. Původní název je jen metadato.
3. **Kontrola a odeslání (krok 3):** v jedné transakci se zámkem řádku (`SELECT … FOR UPDATE`) a unikátním indexem
   `handovers(case_id)` vznikne předání s číslem `PRE-RRRR-NNNNNN` ze sekvence, neměnný JSON snímek údajů, PDF protokol
   (přílohy, velikosti, SHA-256, QR kód, volitelně pečeť PAdES) a záznam avíza ve frontě. Datum skartace = datum
   odeslání + `SHRED_DEFAULT_YEARS` let. Případ se pro PČR zamkne.
4. **Avízo:** služba na pozadí doručí e-mail členům skupiny MMCH podle druhu přestupku (nejvýše jeden na případ).
   E-mail obsahuje jen číslo předání, čas, počet souborů, druh a odkaz – **bez videí a údajů o přestupci**.
   Výpadek SMTP předání neblokuje.

### 4.2 Zpracování na MMCH

Pracovník MMCH otevře případ (z odkazu v avízu nebo ze seznamu), přehraje video v prohlížeči (MP4/MOV, HTTP Range)
nebo ho stáhne přes kontrolovaný endpoint `/Mmch/Cases/{id}/Videos/{příloha}`, potvrdí převzetí a vede interní
evidenci (číslo eSPIS, poznámka). Může opravit druh přestupku (s povinným důvodem; případ tím přejde do druhé
skupiny) a změnit datum skartace. Údaje PČR ani protokol se tím nemění; změny jsou v historii a auditu.

### 4.3 Skartace

Denní úloha smaže převzaté a nepozastavené případy po datu skartace (videa, protokol, evidence, historie, záznam
případu); zůstane jen auditní záznam „Skartace provedena“. Výchozí režim je **dry-run** (jen výpis do logu).
Výmaz v aplikaci nemaže zálohy – data v nich zůstávají do jejich expirace.

### 4.4 Data mimo server

| Kam | Co | Kdy |
|---|---|---|
| SMTP server | avízo o předání (bez osobních údajů), bezpečnostní avízo (login, role, kdo změnu provedl), oznámení o změně hesla, týdenní souhrn ke skartaci (počty, čísla předání) | podle fronty |
| TSA | hash podpisu protokolu (žádný obsah) | při odeslání, je-li nastaveno `SEAL_TSA_URL` |
| Zálohy mimo server | celá DB a soubory (osobní údaje, videa) | podle provozního postupu – **zatím nestanoveno** (otázka 7) |

## 5. Datový model (tabulky)

| Tabulka | Obsah | Osobní údaje |
|---|---|---|
| `users`, `user_roles`, `roles` (+ Identity) | účty, role, skupiny MMCH, útvar, služební číslo, telefon, e-mail, hash hesla, lockout | ano – zaměstnanci |
| `password_history` | hashe posledních hesel | – |
| `cases` | ČJ, název, druh, přestupce (příjmení, jméno, datum narození), popis, stav, datum skartace | **ano – přestupce** |
| `attachments` | původní název, úložný klíč (GUID), velikost, SHA-256, délka, údaje o záznamu (čas, zdroj, poznámka) | nepřímo |
| `handovers` | číslo předání, čas, předávající, JSON snímek, klíč a SHA-256 protokolu (trigger proti změně) | ano (ve snímku) |
| `mmch_case_info` | eSPIS, interní poznámka, oprava druhu, datum skartace MMCH | možné (poznámka) |
| `shred_year_changes`, `offense_kind_changes` | historie změn data skartace a druhu | – |
| `audit_events` | čas, uživatel, akce, objekt, IP adresa, výsledek (trigger proti UPDATE/DELETE) | ano – login, IP |
| `outbox_emails` | fronta e-mailů (adresát, předmět, text, stav) | e-mailové adresy |
| `shred_runs` | běhy skartační úlohy (počty) | – |

Videa a PDF protokoly jsou soubory v úložišti, v DB je jen jejich klíč a otisk.

## 6. Rozhraní

| Rozhraní | Účel | Přístup |
|---|---|---|
| Webové stránky (HTTPS) | veškerá práce uživatelů | přihlášení jménem a heslem |
| `POST /Pcr/Cases/{id}/Attachments` | streamovaný upload | Pcr, antiforgery token |
| `GET /Mmch/Cases/{id}/Videos/{příloha}` | přehrání a stažení videa (Range) | Mmch, audit |
| `GET /Napoveda/Navod/{pcr|mmch|admin}` | PDF návod | jen přihlášený uživatel dané role |
| `GET /health/live`, `/health/ready` | stav procesu / DB + úložiště | jen z hostitele (Apache `Require local`) |
| CLI `dotnet PcrMmch.Web.dll <příkaz>` | `migrate`, `create-admin`, `create-user`, `verify-storage`, `retention-report`, `purge-test-cases`, `offender-review`, `healthcheck` | správce serveru přes `docker compose run` |

Aplikace nemá žádné jiné API ani napojení na jiné systémy (eSPIS se zapisuje ručně).

## 7. Prostředí na serveru

| Prostředí | Umístění | Compose projekt | Port | Data |
|---|---|---|---|---|
| Produkce | `/opt/pcr-mmch-prod` (klon na tagu), `deploy/.env` | `pcr-mmch` | 127.0.0.1:8080 | `/srv/pcr-mmch/{postgres,data}` |
| Vývoj | `/home/vyvojar/pcr-mmch-dev`, `/opt/pcr-mmch` | `pcr-mmch-dev` | 127.0.0.1:8081 (+ Mailpit 8025) | Docker volumy, jen syntetická data |
| Testy, E2E, návody | dočasně | `pcr-mmch-test-*`, `pcr-mmch-e2e`, `pcr-mmch-navody` | žádný | tmpfs, po skončení smazáno |

Ověřeno 16. 12. 2026: produkční kontejnery běží z `/opt/pcr-mmch-prod/deploy` s image `pcr-mmch:git-d641c85b723f`
(verze 0.11.1). Oddělení produkce od vývoje (ODDELENI_PRODUKCE.md) je tedy provedené.
