# Historie verzí

Formát podle [Keep a Changelog](https://keepachangelog.com/cs/), verze podle sémantického verzování
(DEPLOYMENT.md → Verzování). Ke každé verzi existuje anotovaný tag `vX.Y.Z` a image `pcr-mmch:git-<revize>`.

## 0.14.0 – 22. 12. 2026

### Přidáno
- **Záznamy z kamer / DVR Dahua (`.dav`)** ve výchozích povolených příponách: stejný limit, streamovaný upload, SHA-256
  a antivirová kontrola jako u ostatních souborů. Obsah se ověřuje podle hlavičky (`DHAV` / `DAHUA`), přejmenovaný
  soubor se odmítne (415). Ukládá a stahuje se jako `application/octet-stream`; MMCH ho nemůže přehrát v prohlížeči,
  jen stáhnout, s poznámkou, že se otevírá přehrávačem Dahua (Smart Player). Délku záznamu lze zadat ručně.
- **Více přestupců u jednoho případu:** v kroku 1 průvodce „Přidat dalšího přestupce“ a „Odebrat“ (bez JavaScriptu,
  alespoň jeden zůstává, nejvýše 20, u každého povinné příjmení). Nová tabulka `case_offenders` s pořadím.
- Zobrazení všech přestupců v kontrole před odesláním, v detailu PČR i MMCH a v PDF protokolu („Přestupce 1…N“);
  v přehledech první přestupce a „a další N“; vyhledávání podle kteréhokoli přestupce.
- Snímek předání ve schématu 5 (seznam přestupců).

### Změněno
- Migrace `VicePrestupcu` převede stávajícího přestupce každého případu bez ztráty (kontrola počtů) a odstraní sloupce
  `cases.offender_*`. **Návrat na 0.13.x jen obnovou zálohy** (migrace zpět vrátí jen prvního přestupce).
- Skartace a `purge-test-cases` mažou i všechny přestupce (grant skartační role na `case_offenders`).
- Audit úpravy případu uvádí u přestupců jen „přestupci“ / změnu počtu, bez jmen. Avíza beze změny – bez osobních údajů.
- Nápověda, návody PDF, TESTOVACI_PROTOKOL (B1a, B1b, B3a, C3a, C4a), OPERATIONS, KONFIGURACE, DEPLOYMENT.
- E2E: PC-02 se dvěma přestupci (přidat / odebrat řádek), PC-09 s `.dav`, MM-01 „a další 1“ a hledání podle druhého
  přestupce, MM-02A stažení `.dav` bez přehrání, AD-08 bez obou příjmení v avízu.

## 0.13.0 – 19. 12. 2026

### Přidáno
- **Podatelna:** po odeslání případu PČR může odejít zapečetěný PDF protokol e-mailem na adresu podatelny / spisové služby
  (předmět `Předávací protokol PRE-… – ČJ …`, krátký text, jediná příloha – uložený protokol ověřený SHA-256; bez videí a ZIP).
- Administrace → **Nastavení**: přepínač „Odesílat protokoly do podatelny“ a adresa (výchozí `podatelna@chomutov.cz`,
  `FILING_DEFAULT_ADDRESS`). Ukládá se v DB (`app_settings`), mění se bez restartu. **Výchozí stav vypnuto, i po migraci.**
  Případy odeslané v době vypnutí se nedoposílají.
- Tlačítko **„Odeslat testovací e-mail do podatelny“** (předmět `TEST – …`, testovací PDF bez údajů, i při vypnutém odesílání).
- Doručení přes stávající outbox s opakováním (nový druh zprávy 4); výpadek SMTP odeslání případu neblokuje. Výsledek
  v auditu (`filing.*`), na stránce Nastavení a v detailu případu u MMCH (karta Zpracování → Podatelna).
- Limit přílohy `FILING_MAX_ATTACHMENT_MB` (výchozí 10 MB) a kontrola limitu SIZE hlášeného SMTP serverem; překročení,
  chybějící nebo změněný protokol = chyba bez opakování.
- Audit změn nastavení (kdo, kdy, staré → nové hodnoty) a každého pokusu o doručení.

### Změněno
- Fronta avíz ukazuje u zpráv do podatelny předmět bez ČJ (administrátor nevidí údaje případů).
- Nápověda, návod administrátora (kapitola Nastavení – podatelna), OPERATIONS, BEZPECNOST, KONFIGURACE, `.env.example`.
- E2E: kontroly AD-03A (výchozí vypnuto, zapnutí, testovací e-mail s PDF v Mailpitu) a AD-08A (protokol do podatelny).

## 0.12.1 – 18. 12. 2026

### Přidáno
- **Viditelnost podle útvaru PČR** (`ACCESS_PCR_VISIBILITY=Unit`): uživatelé PČR vidí všechny případy svého útvaru,
  včetně rozpracovaných konceptů kolegů (mohou je doplnit, nahrát soubory a odeslat; smazat jen autor). Jiné útvary
  nevidí nic – přehled, detail, protokol PDF, úpravy, upload i odeslání vracejí 404 s auditem „Přístup odepřen“.
  Uživatel bez útvaru vidí jen své případy. Videozáznamy po odeslání PČR nevidí nikdy (beze změny).
- **Číselník útvarů PČR** (administrace → Útvary PČR): přidat, přejmenovat (promítne se do profilu uživatelů a nových
  protokolů), deaktivovat; útvar se nemaže. V kartě uživatele výběr útvaru místo volného textu.
- Případ si pamatuje útvar autora v okamžiku založení (`cases.pcr_unit_id`).
- Sloupec **„Založil“** v přehledu a seznamu případů PČR; v průvodci upozornění „Rozpracovaný případ založil(a) …“.
- Audit: otevření konceptu kolegy („Zobrazení případu“, koncept jiného uživatele útvaru), změna útvaru uživatele
  (s bezpečnostním avízem), založení / přejmenování / (de)aktivace útvaru.

### Změněno
- Migrace `UtvaryPcr`: z dosavadního textu „Útvar“ uživatelů PČR vznikne číselník (sjednocené mezery a velikost
  písmen), uživatelé a jejich případy se na něj napojí.
- Neplatná hodnota `ACCESS_PCR_VISIBILITY` zastaví start aplikace (dříve tiše znamenala `Own`).
- E2E a PDF návody běží s `ACCESS_PCR_VISIBILITY=Unit`; návod administrátora má kapitolu Útvary PČR.

## 0.12.0 – 18. 12. 2026

### Přidáno
- **Archiv ZIP od PČR** jako příloha případu (`.zip`, ověřuje se hlavička `PK\x03\x04`, stejné limity jako videa).
  MMCH archiv nikdy nepřehrává ani nerozbaluje – jen „Stáhnout“ (`application/zip`, `Content-Disposition: attachment`,
  audit). Protokol PDF i detail uvádějí archiv s názvem, velikostí a SHA-256; skartace ho maže jako videa.
- **Antivirová kontrola ClamAV** každého nahraného souboru (videa i ZIP včetně obsahu): služba `clamav` v compose
  (připnutý digest, clamd + freshclam, volume s databází, interní síť `scan` bez publikovaného portu, freshclam přes
  samostatnou síť `clamav-update`, healthcheck). Klient clamd INSTREAM (TCP 3310), kontrola na pozadí.
- Stavy souboru **Kontroluje se / Čistý / Zavirovaný / Chyba kontroly** (+ „Nekontrolováno“ při vypnutém antiviru).
  Odeslat případ a stáhnout/přehrát soubor u MMCH jde jen u stavu „Čistý“ (jinak HTTP 409 a audit).
- Kontrola archivu v aplikaci před clamd: šifrovaný, nečitelný, příliš velký po rozbalení (ZIP bomba), příliš mnoho
  souborů nebo vnoření = nález (clamd ZIP64 bombu ani poškozený archiv neodhalil – ověřeno).
- Nález: přesun do `DATA_DIR/quarantine/` (nepřístupné, popis `.json`), audit „Antivir: nález, karanténa“, avízo
  na `NOTIFY_SECURITY_RECIPIENTS` (bez názvu souboru a údajů o přestupci).
- Nedostupný clamd: soubor zůstává „Kontroluje se“ a kontrola se opakuje; nic nezkontrolovaného se neuvolní.
- Přehled správce: stav antiviru (dostupnost, verze, stáří virové databáze, počty podle stavu, karanténa),
  tlačítko „Znovu zkontrolovat soubory s chybou kontroly“ (audit).
- Příkaz `antivirus-test` (verze, stáří databáze, EICAR jen v paměti = nález, čistá data = OK).
- `.env`: `CLAMAV_ENABLED`, `CLAMAV_HOST`, `CLAMAV_PORT`, `CLAMAV_TIMEOUT`, `CLAMAV_MEM_LIMIT`, `CLAMAV_FRESHCLAM_CHECKS`,
  `DOCKER_SCAN_SUBNET`, `DOCKER_CLAMAV_UPDATE_SUBNET`. Dokumentace docs/ANTIVIR.md.

### Změněno
- Migrace `Antivir`: sloupce `scan_*` v `attachments`; existující soubory = „Nekontrolováno“ a po zapnutí antiviru
  se při startu zařadí ke kontrole (MMCH je do výsledku „Čistý“ nestáhne).
- Se zapnutým antivirem je největší soubor 4000 MB (limit clamd INSTREAM).
- Snímek předání schéma 4 (výsledek antivirové kontroly), protokol „Předané soubory“ při přiloženém archivu.
- Záložka MMCH „Soubory“ (dříve „Videozáznamy“), texty „soubor“ místo „video“ tam, kde jde i o ZIP.
- `scripts/test.sh` spouští i skutečný ClamAV (testy proti němu bez něj selžou, nepřeskakují se); E2E a návody
  běží se zapnutým antivirem.
- Nápověda, PDF návody, OPERATIONS, SERVER_REQUIREMENTS (ClamAV 2–3 GB RAM), KONFIGURACE, BEZPECNOST,
  OTEVRENE_OTAZKY (otázka 8 vyřešena), DEPLOYMENT.

## 0.11.4 – 17. 12. 2026

### Přidáno
- Příkaz `tsa-test`: zkušební časové razítko RFC 3161 stejnou cestou jako při pečetění (přihlášení, důvěra TLS), bez
  případu a bez databáze; vypíše čas razítka, vydavatele a certifikát TSA a ověření řetězce.
- `SEAL_TSA_CA_FILE` (`Seal:TsaCaFile`): důvěra k TSA s certifikátem z interní CA (AD CS) bez přestavby image; platí jen
  pro spojení k TSA, jméno serveru se ověřuje vždy, chybný soubor = TSA se nevolá.

### Změněno
- Chyba HTTP od TSA se v přehledu administrace a logu zobrazí jako „TSA vrátila HTTP <kód>“ místo názvu výjimky.
- Testy ověřují formát požadavku na TSA (POST, `application/timestamp-query`, SHA-256, nonce, certReq) a HTTPS s interní CA.

## 0.11.3 – 16. 12. 2026

Bezpečnostní opravná verze (body K1–K3 z kontroly 16. 12. 2026).

### Opraveno
- Nový digest základních image `mcr.microsoft.com/dotnet/aspnet:10.0` a `sdk:10.0` (glibc 2.39-0ubuntu8.13 – oprava
  CVE-2026-136270 a dalších nálezů v OS balíčcích); .NET zůstává 10.0.16.
- Aplikace neposílá hlavičku `Server: Kestrel` (`KestrelServerOptions.AddServerHeader = false`, test).
- `deploy/apache/pcr-mmch.conf`: zapnuté HSTS `max-age=86400` (certifikát z AD CS `SMCH-INT-CA`), aktualizované komentáře
  k certifikátu. Projeví se až po nasazení konfigurace do Apache (root).

### Změněno
- Dokumentace (BEZPECNOST, DEPLOYMENT, PROVOZNI_PRIRUCKA, OTEVRENE_OTAZKY, VYSLEDKY_TESTU), PDF návody pro 0.11.3.

## 0.11.2 – 16. 12. 2026

Dokumentační a testovací vydání, **beze změny chování aplikace** (kód aplikace a migrace shodné s 0.11.1).

### Přidáno
- Dokumentace: přehled systému a architektura (PREHLED_SYSTEMU.md se schématem), provozní příručka
  (PROVOZNI_PRIRUCKA.md), bezpečnostní dokumentace ZoKB/GDPR (BEZPECNOST.md), všechny proměnné `.env`
  (KONFIGURACE.md), požadavky na připojení PČR (PRIPOJENI_PCR.md), licence a SBOM (LICENCE_A_SBOM.md),
  tisknutelný protokol akceptačního testu (TESTOVACI_PROTOKOL.md), výsledky testů 0.11.1 (VYSLEDKY_TESTU.md),
  tato historie verzí.
- Nástroj `deploy/tools/e2e/run.sh`: end-to-end průchod hlavních scénářů v Playwrightu se snímky obrazovek
  v izolovaném dočasném prostředí (tmpfs, interní síť, Mailpit), report HTML/PDF.
- Nástroj `deploy/tools/dokumentace/build.sh`: převod dokumentace Markdown → PDF (Chromium, bez sítě).

### Změněno
- OTEVRENE_OTAZKY.md: nové body z bezpečnostní kontroly (glibc v základním image, HSTS, hlavička `Server`, kořenová CA
  na serveru, retence auditu), stav oddělení produkce.
- ODDELENI_PRODUKCE.md: oddělení je provedené (produkce běží z `/opt/pcr-mmch-prod`).
- PDF návody přegenerované pro verzi 0.11.2.

## 0.11.1 – 16. 12. 2026
- Tlačítko stažení PDF návodu v horní liště vedle nápovědy; soubor `Navod-<role>-v<verze>.pdf`.
- Nápověda a návody podle stavu 0.11; test hlídající zastaralé texty nápovědy.

## 0.11.0 – 16. 12. 2026
- Hesla podle ZoKB (12+ znaků, 3 ze 4 skupin, bez loginu a jména, historie 5 hesel); změna hesla z menu pro všechny role,
  e-mail o změně hesla.
- Smazání uživatele: úplné bez vazeb, jinak anonymizace („Smazaný uživatel (původně …)“).
- Avíza o předání podle skupin MMCH (uživatelé s e-mailem), záložní adresy z konfigurace.

## 0.10.1 – 16. 12. 2026
- CLI `purge-test-cases`: jednorázové odstranění testovacích případů cestou skartace, volitelný reset číslování.

## 0.10.0 – 16. 12. 2026
- Datum skartace = datum odeslání + `SHRED_DEFAULT_YEARS` let (PČR rok nezadává), MMCH může datum změnit.
- Přestupce ve třech polích (příjmení povinné, jméno a datum narození volitelné).
- Převzetí bez samostatného PDF potvrzení; protokol v jednom sloupci.

## 0.9.3 – 16. 12. 2026
- Přehledy MMCH a PČR: skupiny pod nadpisem, mřížka klikacích dlaždic, obsazení úložiště v levém panelu.

## 0.9.2 – 16. 12. 2026
- Copyright „OIT MMCH©2026“ a proměnná `APP_COPYRIGHT`.

## 0.9.1 – 15. 12. 2026
- Skartace podle data skartace, stránka MMCH „K výmazu“, týdenní souhrn; nové rozložení přehledů.
- Přihlášení k TSA (HTTP Basic, jen HTTPS); čitelný QR kód, pečeť vpravo dole na poslední straně.

## 0.9.0 – 15. 12. 2026
- Elektronická pečeť PAdES-B-B / B-T (časové razítko RFC 3161) na předávací protokol a potvrzení o převzetí.

## 0.8.1 – 15. 12. 2026
- Oprava: odkaz z avíza končil „Přístup odepřen“ i po přihlášení MMCH. Seznamy událostí s „Zobrazit vše“.

## 0.8.0 – 15. 12. 2026
- Nápověda `/Napoveda` podle role a PDF návody pro PČR, MMCH a administrátora (generátor ze syntetických dat).
- Protokol na jednu A4; `Storage:AllowedExtensions` z konfigurace nahrazuje výchozí seznam.
- Návrh oddělení produkce od vývoje.

## 0.7.0 – 15. 12. 2026
- Protokol v2 (logo, QR, profil předávajícího, účel a právní základ, údaje o záznamech, místo pro pečeť).
- Druh přestupku (Dopravní / Obecný a ostatní) a oddělený přístup skupin MMCH.

## 0.6.0 – 15. 12. 2026
- Export auditního logu do CSV a tisková verze; odkaz v avízu se skládá až při odeslání.

## 0.5.0 – 15. 12. 2026
- Produkční adresa `zaznamy-pcr.chomutov.cz` (dřívější `policie.chomutov.cz` přesměrována 301); nová horní lišta.

## 0.4.0 – 15. 12. 2026
- Kompaktní hlavička s logem z konfigurace; MMCH může měnit rok skartace (s důvodem, audit).

## 0.3.0 – 14. 12. 2026
- Bezpečnostní opravy: limit přihlášení podle IP, HSTS v návrhu Apache, rezervace místa pro souběžné uploady,
  absolutní limit relace 10 h, bezpečnostní avíza o změnách účtů, omezená DB role aplikace, image připnuté digestem.

## 0.2.0 – 14. 12. 2026
- První ucelená verze: přihlášení a role, průvodce PČR, streamovaný upload se SHA-256, odeslání s protokolem PDF
  a avízem přes outbox, část MMCH (přehrání, stažení, převzetí, evidence), administrace (uživatelé, audit,
  skartační přehled, fronta avíz), zálohy a obnova, návrh Apache, provozní CLI.
