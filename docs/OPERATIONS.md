# Provoz

Příkazy se spouští **na serveru jako vyvojar** v adresáři `/opt/pcr-mmch/deploy`, pokud není uvedeno jinak.
Zkratka `dc` = `docker compose -p pcr-mmch` (produkční projekt; vývoj má vlastní `-p pcr-mmch-dev`).

> **Oddělení produkce:** po přechodu podle docs/ODDELENI_PRODUKCE.md běží produkce z `/opt/pcr-mmch-prod/deploy`
> (klon na tagu, `.env` tam). V příkazech níže pak místo `/opt/pcr-mmch/deploy` platí `/opt/pcr-mmch-prod/deploy`.

## Denní přehled

| Co | Kde |
|---|---|
| Stav kontejnerů | `dc ps` – `app`, `db` i `clamav` musí být `healthy` |
| Antivir (dostupnost, stáří databáze, nálezy, fronta) | administrace → Správa systému → Antivirová kontrola; `dc run --rm --no-deps app antivirus-test` |
| Zdraví aplikace | `curl -s http://127.0.0.1:8080/health/ready` |
| Verze | `curl -s http://127.0.0.1:8080/health/live` (`{"status","version","revision","display"}`), patička aplikace |
| Provozní stav, volné místo, fronta avíz | administrace → Správa systému (dashboard) |
| Selhaná avíza | administrace → Fronta avíz, filtr „Selhalo“ |
| Skartace (po termínu, do 30 dní, poslední běh úlohy) | administrace → Skartační přehled; nebo `dc run --rm app retention-report` (jen výpis) |

## Healthchecky

- `GET /health/live` – proces běží (bez DB). Pro restart kontejneru.
- `GET /health/ready` – databáze dostupná, migrace aplikované, úložiště zapisovatelné, volné místo.
  `Healthy`/`Degraded` = 200 (Degraded = volné místo pod `Storage:MinFreeSpaceMb`, uploady se odmítají),
  `Unhealthy` = 503.
- Docker HEALTHCHECK volá `dotnet PcrMmch.Web.dll healthcheck` (runtime image nemá curl).
- Monitoring (Zabbix): web scenario nebo `curl` na `/health/ready` z hostitele (port je jen na loopbacku);
  doporučené položky: HTTP kód, obsazenost `/srv`, počet selhaných avíz (dashboard nebo SQL níže).

## Logy

```bash
dc logs --since 1h app          # aplikace
dc logs --since 1h db           # PostgreSQL
```

Rotace: 10 × 20 MB na kontejner (`x-logging` v docker-compose.yml). Logy neobsahují hesla, tokeny, údaje
o přestupcích ani původní názvy souborů; obsahují uživatelská jména, ID případů a čísla předání. Kdo co dělal,
se dohledává v **auditním logu** (administrace → Auditní log), ne v lozích.

## Pravidelné úlohy v aplikaci

| Úloha | Interval | Co dělá |
|---|---|---|
| Úklid uploadů | při startu a každou hodinu | uploady starší než `Storage:StaleUploadHours` (24 h) → Failed, mazání dočasných souborů |
| Fronta avíz | každých 30 s a hned po odeslání případu | doručení s opakováním 1, 2, 4 … 60 min, max. `Notifications:MaxAttempts` (20) |
| Skartace | denně v `SHRED_RUN_AT` (výchozí 3:00 místního času) | bez `SHRED_ENABLED=true` jen dry-run do logu; v `Shred:DigestDay` (pondělí) navíc týdenní souhrn MMCH |

## Nápověda

- Uživatelé najdou nápovědu pod ikonou **?** v horní liště; část o přihlášení a časté dotazy (zapomenuté heslo, certifikát
  a import kořenové CA, formáty a limity, kontakt na podporu) i bez přihlášení na `/Napoveda`.
- Před vydáním, které mění obrazovky, přegenerujte PDF návody: `deploy/tools/navody/generate.sh` (viz [NAVODY.md](NAVODY.md)).

## Uživatelé

- Zakládání, role, deaktivace, reset hesla a odblokování: administrace → Uživatelé a role. Nové a resetované
  heslo je dočasné, zobrazí se jednou a při prvním přihlášení se musí změnit.
- Lockout: po 5 neúspěšných pokusech na 15 minut (odblokovat lze ručně).
- **Útvary PČR (od 0.12.1):** administrace → Útvary PČR (číselník: přidat, přejmenovat, deaktivovat; útvar se nemaže).
  Útvar se přiřazuje v kartě uživatele PČR. Při `ACCESS_PCR_VISIBILITY=Unit` vidí uživatelé PČR všechny případy
  svého útvaru (koncepty kolegů mohou doplnit a odeslat, smazat jen autor), jiné útvary nic; uživatel bez útvaru
  vidí jen své případy (stránka Útvary PČR na ně upozorní). Případ patří útvaru autora v okamžiku založení –
  po přeřazení uživatele zůstávají jeho starší případy původnímu útvaru (autor je vidí dál). Změna útvaru uživatele
  platí okamžitě, je v auditu („Změna útvaru uživatele PČR“) a odchází o ní bezpečnostní avízo. Otevření konceptu
  kolegy se zapisuje jako „Zobrazení případu“ s poznámkou „koncept jiného uživatele útvaru“.
- První administrátor: `dc run --rm app create-admin --username <jmeno>`. Aplikace nedovolí deaktivovat
  posledního aktivního administrátora ani odebrat roli sám sobě.
- Odchod pracovníka: účet **deaktivovat**, nebo **smazat** (od 0.11.0, karta uživatele → Smazat uživatele,
  potvrzení napsáním loginu):
  - účet **bez vazeb** (žádné případy, předání, převzetí, změny evidence MMCH ani audit kromě vlastního
    přihlašování/odhlášení/změny hesla) se smaže úplně, audit `user.deleted`;
  - účet **s vazbami** se anonymizuje: login `smazany-<prvních 8 znaků id>`, jméno „Smazaný uživatel“, bez e-mailu,
    telefonu, útvaru, služebního čísla, hesla, role a skupin, `is_active = false`, `deleted_at`, trvalý lockout,
    historie hesel smazána, security stamp změněn (běžící relace skončí do 1 minuty). Audit `user.anonymized`
    (role, seznam vazeb, nový login). Vazby (`user_id` v auditu, autor případu, převzetí …) zůstávají; audit a export
    zobrazují „Smazaný uživatel (původně <login>)“ – původní login je jen v textu auditních záznamů.
  - Nelze smazat sám sebe ani posledního aktivního administrátora; login s předponou `smazany-` nelze založit.
    Smazání i anonymizace jsou bezpečnostně významné změny (avízo na `NOTIFY_SECURITY_RECIPIENTS`).
- **Hesla (od 0.11.0, ZoKB – vyhl. 82/2018 Sb.)**: nejméně 12 znaků, aspoň 3 ze 4 skupin (malá, velká písmena,
  číslice, speciální znaky), nesmí obsahovat login (ani jeho části oddělené `. - _ @`) ani slova jména o 3+ znacích
  (bez ohledu na diakritiku a velikost písmen) a nesmí být stejné jako posledních 5 hesel (tabulka `password_history`,
  jen hashe; migrace 0.11.0 do ní vloží současné hashe). Platí pro změnu uživatelem, povinnou změnu po resetu i pro
  dočasná hesla generovaná aplikací (`create-admin`, `create-user`, web). Stávající hesla, která pravidla nesplňují,
  zůstávají platná do další změny.
- **Změna hesla uživatelem**: odkaz „Změnit heslo“ pod jménem vpravo nahoře (všechny role). Po změně skončí ostatní
  relace uživatele do 1 minuty (security stamp), audit `user.password_changed` a e-mail „Vaše heslo bylo změněno“
  uživateli (bez hesla; jen má-li účet e-mail, `outbox_emails.kind = 3`).
- **Bezpečnostní avíza:** administrátor nemá přístup k obsahu případů, ale mohl by si založit účet MMCH nebo
  resetovat heslo cizího účtu. Proto každé založení účtu (web i `create-admin`/`create-user`), reset hesla
  a změna role jde e-mailem na `NOTIFY_SECURITY_RECIPIENTS` (vedoucí MMCH / bezpečnost) – bez hesla
  a bez údajů o případech. Stejné akce ukazuje přehled administrátora v sekci „Bezpečnostně významné změny
  účtů“; bez nastavených příjemců tam svítí upozornění a avíza se ve frontě označí jako selhaná.
  Příjemce avíz by měl neočekávanou změnu ověřit (audit, telefonicky u správce).
- Limity přihlášení: nejvýš `Security:LoginAttemptsPerWindow` (20) pokusů za `Security:LoginWindowSeconds`
  (60 s) z jedné IP adresy, pak HTTP 429 (audit „Překročen limit pokusů o přihlášení“, jednou za okno).
  Klienti za společným NATem sdílejí limit – při potížích zvýšit. Relace končí po 30 min nečinnosti
  a nejpozději po `Security:SessionAbsoluteHours` (10 h) od přihlášení heslem.

## Druh přestupku a skupiny MMCH

- PČR v kroku 1 průvodce povinně volí **druh přestupku**: Dopravní / Obecný a ostatní (bez výchozí hodnoty; od 0.10.0
  jen nový popisek, interní kód `General` je stejný). Druh je ve snímku předání (od schématu 2) i v protokolu; po odeslání ho PČR nezmění. Rozpracovaný případ bez druhu nejde odeslat.
- Uživatelé MMCH jsou ve skupinách **„Dopravní přestupky“** a **„Obecné a ostatní přestupky“** (i v obou). Přiřazuje je
  administrátor v kartě uživatele. **Bez skupiny uživatel MMCH nevidí žádný případ** (na přehledu má upozornění).
  Účty založené příkazem `create-user` skupinu nemají – doplňte ji v administraci.
- Uživatel MMCH vidí (přehled, seznam, hledání, detail, videa, stažení, protokol, převzetí, interní evidence) jen
  případy **platného druhu** svých skupin. Kontrola je na serveru v jediném dotazu (`CaseAccessService.VisibleToMmch`),
  skupiny se čtou z databáze u každého požadavku. Cizí druh = 404 a `access.denied` v auditu.
- Případy odeslané před zavedením druhu mají druh **„Neurčeno“**: vidí je obě skupiny a kdokoli z MMCH je může v detailu
  (Interní evidence → Druh přestupku) zařadit, důvod je volitelný. Potom je vidí jen příslušná skupina.
- **Oprava druhu** (dopravní ↔ obecný a ostatní) smí jen člen skupiny, kam případ právě patří, s povinným důvodem. Případ tím přejde
  do druhé skupiny – kdo v ní není, přestane ho vidět. Údaj PČR v případu, snímku i protokolu zůstává; platný druh je
  v `mmch_case_info.offense_kind_override`, historie v `offense_kind_changes` (aplikace smí jen přidávat),
  audit `case.offense_kind_changed` (starý → nový druh, důvod). PČR opravu nevidí.
- **Změna skupin uživatele** je bezpečnostně významná: audit `user.groups_changed` (stav před → po), bezpečnostní avízo
  na `NOTIFY_SECURITY_RECIPIENTS` a odhlášení uživatele do 1 minuty (security stamp). Přístup se mění okamžitě.
- Administrátor obsah případů dál nevidí; skartační přehled ukazuje jen technické údaje (číslo předání, data, stav) bez druhu a ČJ.
  Export i tisk auditu mají sloupec / údaj „Druh přestupku“ (aktuální platný druh případu v okamžiku exportu).
- **Avíza o předání podle skupin (od 0.11.0):** při odeslání dostane avízo každý aktivní (nesmazaný) uživatel MMCH
  s e-mailem, který má skupinu odpovídající druhu (Dopravní → „Dopravní přestupky“, Obecný a ostatní → „Obecné
  a ostatní přestupky“, Neurčeno → obě skupiny). Každý adresát vlastní e-mail, nejvýše jeden na případ (stejná adresa
  u více účtů = jeden e-mail; `outbox_emails.recipient_user_id`). Při opravě / zařazení druhu v MMCH dostanou avízo
  „zařazeno do vaší skupiny“ jen ti z nové skupiny, kdo ho k případu ještě nedostali.
- **Záložní příjemci:** `NOTIFY_TRAFFIC_RECIPIENTS` / `NOTIFY_GENERAL_RECIPIENTS` (prázdné = `NOTIFY_RECIPIENTS`)
  se použijí **jen pro skupinu, která nemá žádného aktivního uživatele s e-mailem**. Přehled administrátora pak
  ukáže upozornění „Avíza o předání – skupina bez příjemců“ (i když nejsou ani záložní adresy – avízo se pak uloží
  jako selhané). Fronta avíz ukazuje členy skupin a záložní adresy. Týdenní souhrn ke skartaci jde stejně:
  každý adresát jednu zprávu jen s případy svých skupin.
- Detail uživatele v administraci má kartu „Avíza, která dostává“.
- Znovu zařazené avízo bez příjemců dostane příjemce podle aktuálního platného druhu případu (bez těch, kdo už avízo mají).

## Export a tisk auditu

- Administrace → Auditní log: tlačítka **Export CSV** a **Tisk** použijí aktuální filtry a berou všechny odpovídající
  záznamy (ne jen zobrazenou stránku), nejnovější první, nejvýše `Audit:ExportMaxRows` (výchozí 50 000). Při
  překročení stránka upozorní, výstup obsahuje nejnovější záznamy do limitu (CSV hlavička `X-Export-Truncated`).
- CSV: UTF-8 s BOM, oddělovač středník, CRLF, české záhlaví, čas `dd.MM.yyyy HH:mm:ss` (Europe/Prague), soubor
  `audit_RRRRMMDD-HHMM.csv`. Hodnoty začínající `= + - @`, tabulátorem nebo CR mají na začátku apostrof (ochrana
  proti CSV injection v tabulkovém procesoru).
- Tisk: samostatná tisková verze (A4 na šířku, bez menu), hlavička s filtry, kdo a kdy tiskl; čísla stran
  „Strana N / M“ doplní prohlížeč (Chromium/Edge; Firefox vlastní zápatí prohlížeče).
- Export i otevření tiskové verze se zapisují do auditu (`audit.exported`, `audit.printed`: filtry a počet řádků),
  ještě před přenosem dat. Jen role Admin.

## Seznamy událostí a historie

Přehledy a detaily ukazují nejvýš 10 nejnovějších položek a odkaz **Zobrazit vše** na úplný seznam s filtrem:

| Kde | Úplný seznam |
|---|---|
| Přehled administrace – poslední auditní události | Auditní log |
| Přehled administrace – bezpečnostně významné změny účtů | Auditní log, filtr „Skupina: Bezpečnostní změny účtů“ (`?skupina=bezpecnost`) |
| Detail uživatele – poslední události | Auditní log, filtr účtu (`?ucet=jmeno` – co účet provedl i správa účtu) |
| Detail případu MMCH – Historie | `?tab=historie&historie=vse`, filtr podle typu události |
| Fronta avíz | `?vse=true`, stránkování po 50, filtr stavu |
| Přehled PČR / MMCH – poslední případy | seznam případů |

## Fronta avíz

- Stav v administraci → Fronta avíz. Selhané avízo (např. dlouhý výpadek SMTP nebo chybějící příjemci) lze po
  odstranění příčiny znovu zařadit tlačítkem „Zkusit znovu“ (doplní aktuální příjemce z konfigurace).
- Předání nezávisí na doručení avíza – MMCH vidí nové případy v přehledu i bez e-mailu.
- Změna SMTP nebo příjemců: upravit `.env` a `dc up -d app`.
- Druhy avíz (`outbox_emails.kind`): 0 = nové předání (členové skupin MMCH, záložně `NOTIFY_*`), 1 = bezpečnostní avízo
  o změně účtu (`NOTIFY_SECURITY_RECIPIENTS`), 2 = souhrn ke skartaci, 3 = upozornění uživateli („Vaše heslo bylo změněno“),
  4 = PDF protokol do podatelny (0.13.0).
- Odkaz v avízu o předání se skládá **až při odeslání** z aktuální `APP_PUBLIC_URL` (v uložené zprávě je jen
  zástupný text). Po změně adresy aplikace dostanou novou adresu i avíza, která čekají nebo se zařadí znovu –
  včetně avíz uložených verzí ≤ 0.5.0, kde byl odkaz v textu přímo (řádek s odkazem se při odeslání nahradí).

## Podatelna – PDF protokol e-mailem (od 0.13.0)

- Administrace → **Nastavení**: přepínač „Odesílat protokoly do podatelny“ a adresa (výchozí `FILING_DEFAULT_ADDRESS`,
  tj. podatelna@chomutov.cz). Ukládá se v DB (`app_settings`), platí hned bez restartu. **Výchozí stav i po migraci: vypnuto.**
- Zapnuto: odeslání případu zařadí do outboxu (ve stejné transakci) e-mail s předmětem `Předávací protokol PRE-… – ČJ …`,
  krátkým textem a jedinou přílohou – uloženým zapečetěným PDF protokolem (`PRE-….pdf`, ověřené SHA-256). Žádná videa ani ZIP.
  Odesílatel `SMTP_FROM`, server `SMTP_HOST:SMTP_PORT`.
- Případy odeslané při vypnutí se **nedoposílají** (ani po zapnutí). Zpráva zařazená při zapnutí se doručí i po pozdějším
  vypnutí; adresa se bere v okamžiku zařazení.
- Výpadek SMTP: opakování s rostoucím odstupem (1, 2, 4 … 60 min, `NOTIFY_MAX_ATTEMPTS`), pak „Selhalo“; znovu zařadit
  ve Frontě avíz. Trvalé chyby bez opakování: protokol větší než `FILING_MAX_ATTACHMENT_MB` (výchozí 10 MB) nebo nad limit
  SIZE hlášený SMTP serverem, protokol chybí (skartace) nebo nesouhlasí SHA-256.
- Audit: `filing.settings_changed` (kdo, kdy, staré → nové hodnoty), `filing.queued`, `filing.sent`,
  `filing.attempt_failed`, `filing.failed`, `filing.test_queued`. Stav vidí MMCH v detailu případu (karta Zpracování).
- Ověření: tlačítko „Odeslat testovací e-mail do podatelny“ (předmět `TEST – …`, testovací PDF bez údajů; funguje i při
  vypnutém odesílání). Výsledek v seznamu na stránce Nastavení a v auditu.
- Kontrola SQL (bez obsahu): `SELECT status, count(*) FROM outbox_emails WHERE kind = 4 GROUP BY status;`

## Přestupce (od 0.10.0) a více přestupců (od 0.14.0)

- Od 0.14.0 může mít případ **více přestupců** (tabulka `case_offenders`, pořadí `position`, nejvýše 20). V průvodci
  PČR tlačítka „Přidat dalšího přestupce“ / „Odebrat“ (alespoň jeden zůstává, u každého povinné příjmení). Detail PČR
  i MMCH a PDF protokol ukazují všechny („Přestupce 1…N“ s datem narození), přehledy prvního a „a další N“, hledání
  prochází všechny. Audit úprav uvádí jen „přestupci“ (případně změnu počtu), nikdy jména. **Avíza ani podatelna
  v těle e-mailu přestupce neuvádějí** (PDF protokol do podatelny je obsahuje).
- Migrace `VicePrestupcu` (0.14.0) zkopíruje stávajícího přestupce každého případu jako prvního a teprve pak odstraní
  sloupce `cases.offender_*`; při nesouhlasu počtů se migrace zruší (transakce). Návrat migrace (`migrate` na starší
  verzi) vrátí jen prvního přestupce – vracet se proto jen obnovou zálohy.
- Snímek předání **schématu 5** má seznam `offenders`; pole prvního přestupce a `offenderInfo` (všichni, oddělení „; “)
  zůstávají pro čtení starším kódem. Starší snímky a protokoly se nemění.
- Skartace i `purge-test-cases` mažou i všechny přestupce případu (skartační role má na `case_offenders` SELECT, DELETE).

- PČR zadává **Příjmení** (povinné, max. 100 znaků), **Jméno** a **Datum narození** (obě volitelná). Všude se
  zobrazuje jednotně „PŘÍJMENÍ Jméno“ (příjmení velkými), datum narození samostatně. Hledání prochází příjmení i jméno.
- Migrace `PrestupceDatumSkartace` převedla dosavadní jedno textové pole: jedno slovo → příjmení; dvě slova, z nichž
  právě jedno je VELKÝMI → to je příjmení, druhé jméno; jediné platné datum `d. m. rrrr` (s „nar.“ apod.) → datum
  narození. **Vše ostatní zůstalo celé v příjmení** a případ je zapsán v tabulce `offender_migration_review`.
- Seznam nejasných záznamů (jen číslo předání, ČJ, id případu a důvod – bez jmen) vypíše `migrate` na konci a kdykoli
  `dc run --rm app offender-review`. Záznam zmizí ze seznamu, jakmile má některý přestupce případu vyplněné jméno. Rozpracované případy
  opraví PČR v průvodci; odeslané se nemění (snímek a protokol jsou neměnné) – v aplikaci zůstanou ve tvaru z migrace.
- Snímek předání ve **schématu 3** obsahuje navíc příjmení, jméno, datum narození a datum skartace. Starší snímky
  a protokoly zůstávají beze změny (u nich se zobrazuje původní text).

## Předávací protokol

- **Předávací protokol** (PDF) vzniká při odeslání ze snímku předání. Od verze 0.7.0 je snímek ve **schématu 2**:
  navíc profil předávajícího (útvar, služební číslo, telefon, e-mail – vyplňuje administrátor v kartě uživatele),
  řádek „Účel a právní základ“ (`PROTOCOL_PURPOSE`), odkaz na detail pro QR kód (z `APP_PUBLIC_URL`) a volitelné
  údaje o záznamech (čas pořízení, místo/zdroj, poznámka, délka). Snímky a protokoly vytvořené dřívějšími verzemi
  zůstávají beze změny (schéma 1 se čte dál, PDF se nikdy nepřegenerovává).
- Hlavička PDF: logo (`APP_PDF_LOGO_PATH`, PNG/JPEG), „předávající → přijímající“ a titulek. **QR kód** je od 0.10.0
  na poslední straně vlevo dole nad vodorovnou čarou zápatí (přes celou šířku textu), vedle něj popisek „Detail předání
  v aplikaci“ s odkazem; rámeček pečeti zůstává vpravo dole. Od 0.9.1 obsahuje QR jen krátký odkaz
  `<APP_PUBLIC_URL>/p/<číslo předání>` (bez veřejné adresy jen číslo předání), symbol má od 0.10.0 cca 20 × 20 mm
  (nejméně 20 mm, modul zaokrouhlený nahoru), tichou zónu 4 moduly, korekci chyb M a je kreslen vektorově čistě černobíle –
  čitelnost ověřuje test dekódováním PDF vykresleného při 150 dpi. Stránka `/p/…` vyžaduje přihlášení a přesměruje
  na detail podle role a oprávnění (MMCH na detail MMCH, PČR na svůj detail); bez oprávnění i u neexistujícího
  čísla odpoví 404. Starší protokoly mají v QR číslo předání a dlouhý odkaz `/Mmch/Cases/<id>` – ten funguje dál.
  Časy jsou uvedeny jako SEČ/SELČ, SHA-256 ve skupinách po 8 znacích.
- **Rozvržení (od 0.10.0):** všechny bloky pod sebou v jednom sloupci – Údaje o předání (včetně příloh a počtu stran),
  Předávající, Údaje o případu, tabulka videozáznamů, prohlášení – s mezerou cca 8 mm mezi bloky; počet stran se
  neomezuje. Protokoly vytvořené dřívějšími verzemi zůstávají v původní podobě.
- **Rozvržení 0.8.0–0.9.x (starší protokoly):** běžný případ (do cca 5 videí) se vejde na jednu stranu A4 – logo 14 mm, údaje o předání
  a předávající ve dvou sloupcích (prázdná pole profilu se vynechají), videa v tabulce (č., název se SHA-256 pod ním,
  velikost, délka, pořízeno), prohlášení s místem pro pečeť (70 × 25 mm) vedle sebe. Od 0.9.1: hodnoty běžným
  řezem (tučně jen titulek a nadpisy), řádek „Přílohy“ a prohlášení přes celou šířku, rámeček pečeti na pevném
  místě v pravém dolním rohu poslední strany nad zápatím (když by se s ním obsah překrýval, přejde prohlášení
  s rámečkem na novou stranu), SHA-256 v tabulce na jednom řádku (7,5 pt). „Počet stran“ se uvádí jen
  u vícestránkového dokumentu. Při větším počtu videí tabulka pokračuje na dalších stranách se zopakovaným
  záhlavím. Protokoly a potvrzení vytvořené dřívějšími verzemi zůstávají v původní podobě (nepřegenerovávají se).
- Délka videa se zjišťuje z hlavičky souboru (MP4/MOV `mvhd`, AVI `avih`, MKV `Info/Duration`) vlastním kódem,
  bez ffprobe/FFmpeg (licence GPL u sestavení v Debianu, zbytečně velký image). Když ji ze souboru zjistit nelze,
  PČR ji může zadat ručně (v protokolu „zadáno ručně“).
- **Potvrzení o převzetí** (PDF) se **od 0.10.0 negeneruje** – převzetí se jen zapíše (stav, kdo, kdy, volitelně eSPIS),
  je vidět v detailu, historii případu a v auditu (`case.received`). Potvrzení vytvořená verzemi 0.9.x zůstávají
  stažitelná: MMCH v historii případu, PČR v „Historii dokumentů“ v detailu. Popis těchto starších potvrzení:
  vzniklo jednou při převzetí MMCH: číslo předání, ČJ, kdo a kdy převzal, číslo
  eSPIS (lze zadat přímo při převzetí) a SHA-256 předávacího protokolu. Neobsahuje údaje o přestupci. Stahuje ho
  MMCH i PČR (při `ACCESS_PCR_CAN_VIEW_AFTER_SUBMIT=true`), stažení se audituje (`receipt.downloaded`), vznik
  také (`receipt.created`). Soubor je v `receipts/`, jen pro čtení; jeho SHA-256 a čas vzniku nelze v databázi
  změnit (trigger). Kontrolu provádí i `verify-storage`.
- Předávací protokol má vpravo dole na poslední straně rámeček pro viditelnou elektronickou pečeť (od 0.10.0 se
  pečetí jen protokol). Od 0.9.0 se při nastaveném
  certifikátu pečetí (PAdES-B-B, s TSA B-T) – konfigurace, ověření a provoz: docs/PECET.md. Ukázky se syntetickými daty: `docs/ukazky/`; přegenerování:
  `TEST_DOCKER_ARGS="-e UKAZKY_OUT=/src/docs/ukazky" scripts/test.sh --filter "FullyQualifiedName~ProtocolLayoutTests"`.

## Kontrola úložiště

```bash
dc run --rm app verify-storage          # existence, velikost a SHA-256 všech videí, protokolů a potvrzení, osiřelé soubory
dc run --rm app verify-storage --quick  # bez přepočtu SHA-256 videí (rychlé)
```

Exit 0 = v pořádku, 6 = nalezeny problémy (výpis bez osobních údajů). Doporučeno: `--quick` denně, plná kontrola
týdně a vždy po obnově ze zálohy. Hlášení `missing`/`sha256` je bezpečnostní událost (ztráta nebo změna
důkazního materiálu) – obnovit soubor ze zálohy a prošetřit audit.

## Skartace

Pravidlo od 0.10.0 (otázka 3):

- **PČR rok skartace nezadává.** Datum skartace se nastaví automaticky při odeslání: **datum odeslání na MMCH (místní
  čas) + `SHRED_DEFAULT_YEARS` let** (výchozí 3, povolené 1–100); 29. 2. → 28. 2. PČR v průvodci a v detailu vidí
  jen informaci „Datum skartace: … (určí se při odeslání)“, po odeslání datum z protokolu (`cases.initial_shred_date`).
  Platné datum je `cases.shred_date`; je ve snímku (schéma 3) i v protokolu. Změna `SHRED_DEFAULT_YEARS` platí jen
  pro nová odeslání.
- **Datum skartace může změnit pracovník MMCH** v detailu případu kalendářem (nejdříve zítra, nejpozději za 50 let),
  bez důvodu. Audit `case.shred_date_changed` (kdo, kdy, staré → nové datum), historie v `shred_year_changes`
  (sloupce `old_date`, `new_date`). PČR změnu nevidí; MMCH a skartační přehled ji označí „upraveno MMCH“.
- Případy odeslané před 0.10.0 si ponechaly datum podle starého pravidla (den a měsíc odeslání v roce skartace zadaném
  PČR, případně upraveném MMCH); u rozpracovaných se rok PČR zrušil a datum se určí při odeslání.
- **Výmaz provádí jen systém** – denní úloha v `SHRED_RUN_AT` (výchozí 3:00). Žádný uživatel nemá tlačítko pro výmaz.
  Úloha vezme převzaté a nepozastavené případy s datem skartace dnes nebo dříve a **každý v jedné transakci** smaže:
  přílohy, předání (snímek JSON, otisky), interní evidenci MMCH, historii změn data skartace a druhu, frontu avíz k případu
  a záznam případu; po potvrzení transakce soubory videí, protokolu a potvrzení o převzetí z disku.
- **Zůstane jen audit**: nový záznam `retention.purged` „Skartace provedena“ (uživatel „systém (skartace)“, číslo
  předání, ČJ, druh, datum odeslání a skartace, počet souborů – bez jmen a údajů o přestupci). Starší auditní záznamy
  o případu zůstávají, jen už nemají na co odkazovat (`audit_events.case_id` nemá cizí klíč).
- **Pojistky:** pozastavení skartace (administrace, povinný důvod, audit) výmaz zablokuje. Případ, který MMCH
  nepřevzalo, se **nesmaže** – hlásí se na přehledu MMCH, ve stránce „K výmazu“, ve skartačním přehledu a v logu.
- **Upozornění:** stránka MMCH „K výmazu“ (podle skupin uživatele) ukazuje případy po termínu a do `SHRED_WARN_DAYS`
  (30) dní; týdenní souhrnný e-mail (pondělí) jde příjemcům avíz podle druhu přestupku – bez osobních údajů.
- **Zapnutí:** `SHRED_ENABLED=false` (výchozí) = dry-run: úloha jen zapíše do logu, co by smazala, a uloží běh
  (`shred_runs`, zobrazen v administraci). Zapnutí po schválení: `SHRED_ENABLED=true` a `SHRED_DB_PASSWORD`
  v `.env`, `dc run --rm migrate`, `dc up -d app`. Bez skartační role skartační přehled hlásí „chybí skartační DB role“.
- **Kontrola před zapnutím:** `dc run --rm app retention-report` vypíše případy po termínu a do 30 dní (číslo předání,
  datum, stav); v logu aplikace po 3:00 hledejte „Skartace (dry-run“.
- **Výmaz nemaže zálohy** – data zůstávají v zálohách serveru do jejich expirace (docs/BACKUP_RESTORE.md).

## Odstranění testovacích případů (od 0.10.1)

Jednorázově, např. po zkušebním provozu: `purge-test-cases` smaže vyjmenované případy **stejnou cestou jako skartace**
(skartační role `pcrmmch_shred`, každý případ v jedné transakci, soubory až po potvrzení transakce): záznam případu,
předání se snímkem, přílohy, interní evidenci MMCH, historii změn data skartace a druhu, frontu avíz a z disku videa,
protokol i případné potvrzení o převzetí. Na rozdíl od skartace nehledí na stav, pozastavení ani datum skartace.

```bash
dc run --rm app purge-test-cases --ids PRE-2026-000001,PRE-2026-000002                 # dry-run (výchozí)
dc run --rm app purge-test-cases --ids PRE-2026-000001,PRE-2026-000002 --confirm       # ostré smazání
dc run --rm app purge-test-cases --ids … --confirm --reset-numbering                    # + vrátit číslování
```

- `--ids` je povinné: jen výčet čísel předání `PRE-rrrr-nnnnnn` (nejvýše 100); „vše“, rozsahy ani zástupné znaky
  nejsou. Rozpracované případy (bez čísla předání) příkaz nemaže.
- Bez `--confirm` jen vypíše, co by smazal: číslo předání, ČJ, stav, počet souborů a velikost na disku, počet případů
  v DB před a po. Když některé číslo neexistuje, odmítne celý běh (exit 4) i s `--confirm`.
- `--reset-numbering`: po smazání nastaví sekvenci `handover_number_seq` tak, aby další předání dostalo pořadové číslo
  000001 (rok v čísle je rok odeslání). Jen když v databázi **nezůstane žádný případ** (ani rozpracovaný) – jinak
  odmítne předem a nic nesmaže. Ověření i změna proběhnou pod zámkem tabulek případů a předání.
- Audit: u každého případu „Odstranění testovacího případu“ (`case.test_purged`, uživatel „správce serveru
  (purge-test-cases)“, číslo předání, ČJ, datum odeslání, počet souborů – bez osobních údajů), u resetu „Číslování
  předání vráceno na začátek“ (`handover.numbering_reset`). Starší auditní záznamy případů zůstávají; po resetu se
  stejné číslo předání v auditu objeví znovu u nového případu – rozliší je čas a id případu.
- Předpoklady: `SHRED_DB_PASSWORD` v `.env` a `dc run --rm migrate` z verze ≥ 0.10.1 (založí roli a přidá jí právo
  na sekvenci). `SHRED_ENABLED` může zůstat `false` – noční skartace se tím nezapíná. Při ostrém mazání mějte
  aplikaci zastavenou (`dc stop app`), ať během něj nikdo nic neodesílá.
- Exit: 0 hotovo, 2 chybné parametry, 3 neaplikované migrace, 4 odmítnuto, 5 chybí skartační role, 1 chyba při
  mazání (pak `verify-storage` a audit). Zálohy smazaná data dál obsahují do své expirace.

## Aktualizace aplikace

Po oddělení produkce (docs/ODDELENI_PRODUKCE.md) vše v `/opt/pcr-mmch-prod`, nikoli ve vývojovém stromu:

```bash
cd /opt/pcr-mmch-prod && git fetch --tags && git checkout vX.Y.Z   # server jako vyvojar
deploy/build-image.sh                                     # vypíše APP_IMAGE=pcr-mmch:git-<revize>
cd deploy && nano .env                                    # nastavit APP_IMAGE
# server jako root: cd /opt/pcr-mmch-prod/deploy && STOP_APP=1 ./backup.sh /srv/pcr-mmch/backups
dc run --rm migrate
dc up -d
dc ps && curl -s http://127.0.0.1:8080/health/live        # kontrola verze
```

Návrat na předchozí image: jen pokud nová verze nepřinesla migrace (jinak obnova zálohy z doby před aktualizací).

### Aktualizace základních image (bezpečnostní opravy) – server jako vyvojar

Image `dotnet/sdk`, `dotnet/aspnet`, `postgres` a `clamav/clamav` jsou připnuté na digest, takže se samy neaktualizují.
Jednou měsíčně (a při oznámené zranitelnosti .NET nebo PostgreSQL) je třeba digesty obnovit:

```bash
for i in mcr.microsoft.com/dotnet/sdk:10.0 mcr.microsoft.com/dotnet/aspnet:10.0 postgres:17 clamav/clamav:stable; do
  docker pull -q "$i" >/dev/null && docker image inspect --format '{{index .RepoDigests 0}}' "$i"
done
# nové digesty zapsat do: Dockerfile (2× FROM), deploy/docker-compose.yml + .env (POSTGRES_IMAGE),
# deploy/docker-compose.dev.yml, scripts/dotnet.sh, scripts/test.sh → testy (scripts/test.sh) → commit → nový image
# ClamAV: digest v deploy/docker-compose.yml (CLAMAV_IMAGE), docker-compose.dev.yml, tools/e2e, tools/navody a scripts/test.sh;
# virová databáze se aktualizuje sama (freshclam), image jen kvůli opravám programu ClamAV.
```

Aktualizace PostgreSQL v rámci řady 17 (17.x → 17.y) nevyžaduje převod dat: záloha → nový `POSTGRES_IMAGE`
v `.env` → `dc up -d db` → kontrola `dc ps`. Přechod na novou hlavní verzi (18) je samostatná akce
s `pg_dump`/obnovou.

Kontejner databáze běží jako uid 999 bez capabilities, s read-only kořenovým souborovým systémem
(zapisovatelné jen `DB_DIR` a tmpfs `/var/run/postgresql`, `/tmp`).

## Zabezpečení provozu

- `deploy/.env` (0600) obsahuje heslo DB a SMTP – nevypisovat, nekopírovat do tiketů.
- `/srv/pcr-mmch/data/keys` – klíče Data Protection (cookies, antiforgery); jejich ztráta jen odhlásí uživatele.
- Členství ve skupině `docker` = práva roota; přidělovat jen správcům.
- PostgreSQL není publikovaný; přístup pro diagnostiku jen přes `dc exec db psql -U pcrmmch pcrmmch`
  (pouze čtení, žádné ruční změny dat – audit a předání jsou chráněné triggery).

### Databázové role

| Role | Kdo ji používá | Oprávnění |
|---|---|---|
| `pcrmmch` (vlastník, `POSTGRES_PASSWORD`) | `db`, jednorázová služba `migrate`, zálohy (`pg_dump`) | vlastní schéma a tabulky |
| `pcrmmch_app` (`APP_DB_PASSWORD`) | aplikace (`app`, `create-admin`, `verify-storage` …) | SELECT/INSERT/UPDATE/DELETE; `audit_events` jen SELECT/INSERT; `handovers`, `mmch_case_info`, `outbox_emails`, historie změn bez DELETE; odeslaný případ a jeho přílohy smazat nemůže (trigger); historie migrací jen SELECT; žádné vlastnictví |
| `pcrmmch_shred` (`SHRED_DB_PASSWORD`) | jen skartační úloha v aplikaci | SELECT/DELETE na případech, přílohách, předáních, evidenci MMCH, historii změn a frontě avíz; INSERT do auditu; jako jediná projde triggery, které jinak mazání odeslaných dat odmítnou |

Aplikace tak nemůže vypnout triggery ani měnit schéma – ani při zneužití. `dc run --rm migrate` roli
založí, nastaví jí heslo z `APP_DB_PASSWORD` a znovu přidělí oprávnění (i k novým tabulkám).

- **Přechod existující instalace (≤ 0.2.0):** do `.env` doplnit `APP_DB_PASSWORD` (`openssl rand -hex 32`),
  nasadit nový image a spustit `dc run --rm migrate` **před** `dc up -d`.
- **Změna hesla aplikační role:** změnit `APP_DB_PASSWORD` v `.env`, `dc run --rm migrate`, `dc up -d app`.
- **Skartační role:** `dc run --rm migrate` ji založí, je-li `SHRED_DB_PASSWORD` vyplněné (jinak funkce
  `pcrmmch_shred_role()` vrací prázdnou hodnotu a mazat odeslaná data nesmí nikdo). Změna hesla stejně jako u aplikační role.
- Granty se ze zálohy neobnovují (`pg_restore --no-privileges`); po obnově je nastaví `migrate` v `restore.sh`.

Užitečné dotazy (jen čtení; stavy se ukládají jako čísla podle výčtů v `src/PcrMmch.Web/Domain/Entities.cs`):

```sql
select status, count(*) from outbox_emails group by status;                -- fronta avíz
select status, count(*) from cases group by status;                         -- případy podle stavu
select action, count(*) from audit_events where at > now() - interval '1 day' group by action order by 2 desc;
```

## Antivirová kontrola (od 0.12.0)

Podrobný popis, nález a karanténa, výpadek clamd, aktualizace databáze: **docs/ANTIVIR.md**. Stručně:

- Každý nahraný soubor (videa, záznamy Dahua .dav i ZIP včetně obsahu) kontroluje clamd ze služby `clamav`. Odeslat a stáhnout jde jen
  soubor „Čistý“; když clamd neběží, soubory čekají „Kontroluje se“ a nic nezkontrolovaného se neuvolní.
- Nález = soubor v `DATA_DIR/quarantine/`, audit „Antivir: nález, karanténa“, avízo na `NOTIFY_SECURITY_RECIPIENTS`.
- „Chyba kontroly“ → přehled správce → „Znovu zkontrolovat soubory s chybou kontroly“.
- `dc run --rm --no-deps app antivirus-test` – ověření po nasazení i při potížích (EICAR jen v paměti).
- Virová databáze ve volume `pcr-mmch_clamav-db` se nezálohuje (stáhne se znovu); karanténa je v `DATA_DIR`
  a zálohuje se se soubory.

```sql
select scan_status, count(*) from attachments where status = 1 group by scan_status;  -- 0 kontroluje se, 1 čistý, 2 zavirovaný, 3 chyba, 4 nekontrolováno
```

## Otevřené provozní body

- Antivirová kontrola (otázka 8) je od 0.12.0 zavedená (ClamAV, docs/ANTIVIR.md). Otevřené: kdo posuzuje nálezy
  v karanténě a jak se informuje PČR; MMCH by i tak měla stažené soubory otevírat jen na stanicích s aktuálním antivirem.
- Cíl záloh mimo server a RTO/RPO (otázka 7), HTTPS certifikát a jeho obnova (otázka 5), SMTP (otázka 4),
  firewall a síťový přístup klientů (otázka 9).
