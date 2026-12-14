# CLAUDE.md – PČR → MMCH: předávání videozáznamů

Tento soubor čte Claude Code na vývojovém serveru. Komunikuj **česky**, věcně a po zvládnutelných krocích.

## 1. Co stavíme

Webová aplikace pro předávání videozáznamů z Policie ČR (PČR) na Magistrát města Chomutova (MMCH) přes městskou síť MAN.

- Přihlášení jménem a heslem z interní databáze aplikace.
- Role: **Admin**, **Pcr** (uživatelé PČR), **Mmch** (uživatelé MMCH).
- PČR založí případ: číslo jednací (ČJ), název, údaje o přestupci, popis (volitelný), rok skartace.
- PČR přiloží jedno nebo více videí (MP4, MOV, AVI, MKV) a případ odešle na MMCH.
- Odesláním vznikne neměnný předávací protokol (PDF) a e-mailové avízo pro MMCH.
- Po odeslání je případ pro PČR zamčený. MMCH k němu má přístup, potvrzuje převzetí a vede vlastní interní evidenci (číslo eSPIS, poznámka) odděleně od údajů PČR.
- Po skončení doby uchování se data mažou podle pravidla, které **zatím není stanovené**.
- Vzhled vychází z vizuálního prototypu `docs/prototyp/PCR_MMCH_vizualni_prototyp_Chomutov.html` (barvy, rozložení, texty obrazovek).
- Aplikace se musí dát nasadit pro jiné město jen změnou konfigurace (název, logo, barvy, organizace, URL, SMTP, úložiště) a samostatným nasazením. Sdílený multitenantní provoz se nepožaduje.

## 2. Stack a struktura

Repozitář začíná od nuly, žádná starší aplikace neexistuje.

- ASP.NET Core **.NET 10 (LTS)**, Razor Pages (vykreslování na serveru, minimum JavaScriptu).
- PostgreSQL 17, EF Core + Npgsql (balíčky řady 10.x, ne 11.x – ty vyžadují .NET 11).
- ASP.NET Core Identity pro účty, role, hashování hesel a lockout.
- Docker + Docker Compose; aplikace běží jako neprivilegovaný uživatel kontejneru.
- Apache na hostiteli bude později reverzní proxy (HTTPS). Zatím jen návrh VirtualHostu.

```
src/PcrMmch.Web/        aplikace (Domain/, Data/, Services/, Infrastructure/, Pages/)
tests/PcrMmch.Tests/    xUnit + WebApplicationFactory, testy proti skutečnému PostgreSQL
deploy/                 docker-compose.yml, .env.example, apache/*.conf.example
docs/                   DEPLOYMENT, SERVER_REQUIREMENTS, BACKUP_RESTORE, OPERATIONS, OTEVRENE_OTAZKY
```

V `src/PcrMmch.Web` už je rozpracovaný návrh (Domain/Entities.cs, Data/AppDbContext.cs, Infrastructure/Options.cs, Services/AuditService.cs, Services/CliCommands.cs). Je to **neověřený výchozí bod**: sestaví se, ale není zapojený v Program.cs, nemá migrace ani testy. Uprav ho podle potřeby.

## 3. Pravidla chování aplikace

### Přístup (vynucovat na serveru u každé stránky i u každého stažení souboru)
| | Rozpracovaný případ | Odeslaný případ | Videa po odeslání | Interní evidence MMCH |
|---|---|---|---|---|
| Pcr | jen podle `Access:PcrVisibility` (Own / Organization), smí upravovat | jen čtení metadat a protokolu (`Access:PcrCanViewAfterSubmit`) | **ne** | ne |
| Mmch | nevidí | vidí vše, potvrzuje převzetí | ano (přehrát, stáhnout) | čte i upravuje |
| Admin | nevidí obsah | nevidí obsah automaticky | ne | ne |

Admin spravuje uživatele, audit, skartační přehled a provozní stav, ale nemá automatický přístup k obsahu případů.

### Předání
- Před odesláním ověřit, že jsou všechny uploady dokončené (aspoň jedna příloha, žádná ve stavu „nahrává se“).
- Zabránit duplicitnímu odeslání i při opakovaném nebo souběžném požadavku: zámek řádku (`SELECT … FOR UPDATE`) v transakci a unikátní index `handovers(case_id)`.
- Při odeslání uložit neměnný JSON snímek údajů a PDF protokol s číslem předání (např. `PRE-2026-000001` ze sekvence), přílohami, velikostmi a SHA-256.
- E-mailové avízo jde přes trvalou frontu (outbox) s opakováním. Výpadek SMTP nesmí zablokovat ani ztratit předání. V e-mailu **není** video ani údaje o přestupci (jen číslo předání, čas, počet souborů, odkaz).
- Ve vývoji se avíza ukládají lokálně (Mailpit nebo adresář .eml), nikdy ne skutečným adresátům.

### Soubory
- Velká videa streamovat na disk, nikdy celá do RAM. SHA-256 počítat během zápisu.
- Upload do dočasného souboru na stejném oddílu, po dokončení atomicky přesunout.
- Kontrolovat limit velikosti souboru i případu, volné místo, příponu a magické bajty (ftyp / RIFF AVI / EBML).
- Úložné názvy generovat interně (GUID), původní název jen jako metadata.
- Soubory nesmí být dostupné přes statické adresy; stahovat jen přes kontrolovaný endpoint s auditem.
- Ošetřit přerušený upload (stav Failed, úklid dočasných souborů).
- Antivirová kontrola zatím není k dispozici. Evidovat jako otevřený provozní bod; SHA-256 ani kontrola MIME ji nenahrazují.

### Bezpečnost
- Standardní Identity, lockout po neúspěšných pokusech, povinná změna dočasného hesla.
- Cookie HttpOnly, SameSite=Strict, Secure za HTTPS; antiforgery u všech formulářů a uploadů.
- Hlavičky: CSP bez inline skriptů, X-Frame-Options DENY, nosniff, Referrer-Policy.
- Forwarded headers přijímat jen z důvěryhodné sítě (Docker bridge s pevnou podsítí).
- Data Protection klíče ukládat trvale do `/data/keys`.
- Audit: přihlášení, správa uživatelů, založení, upload, odeslání, zobrazení, stažení, převzetí, změny evidence MMCH, skartace. Tabulku auditu chránit triggerem proti UPDATE/DELETE.
- Logy bez hesel, tokenů a zbytečných osobních údajů.

### Uchování a výmaz
Pravidlo pro rok skartace **není schválené**. Implementuj:
- seznam kandidátů výmazu (dry-run), pozastavení skartace u případu, audit;
- `Retention:AutoPurgeEnabled=false` a `Retention:ManualPurgeEnabled=false` jako výchozí;
- výmaz odstraní soubory a osobní údaje, ponechá technický záznam o předání a audit;
- v dokumentaci popsat, že výmaz v aplikaci nemaže okamžitě zálohy.

### Konfigurace a provoz
- Explicitní migrace (`dotnet PcrMmch.Web.dll migrate`), v produkci žádná automatická migrace při startu.
- Jednorázové založení admina (`create-admin --username …`) s náhodným dočasným heslem, žádné pevné výchozí heslo.
- Healthchecky `/health/live` a `/health/ready` (DB + zapisovatelné úložiště); Docker HEALTHCHECK přes `dotnet PcrMmch.Web.dll healthcheck` (runtime image nemá curl).
- Runtime nesmí potřebovat veřejné cloudové služby (žádné CDN, fonty z internetu apod.).
- Image verzovat podle git revize; produkční compose odkazuje na konkrétní tag nebo digest.
- `.env.example` bez tajemství; skutečný `.env` nikdy do Gitu.

## 4. Server (Debian 13, policie.chomutov.cz, 10.0.19.4)

Údaje z průzkumu 22. 11. 2026, **před použitím ověř**:
- x86_64, 7,8 GiB RAM, ~110 GB volno na `/` (stejný oddíl jako /opt a /srv).
- Docker Engine 29.x, Compose v5.x, Git 2.47, sudo nebylo instalované.
- Apache běží na portu 80 jen s výchozím `000-default.conf`; moduly ssl/proxy/proxy_http/headers/rewrite nebyly zapnuté; 443 volný, certifikát neznámý.
- Zabbix agent2 na 10050. Firewall neověřený.
- Účet `vyvojar` (uid 1001) neměl skupinu `docker`. Doporučené (nepotvrzené) příkazy pro root:
  ```bash
  usermod -aG docker vyvojar
  install -d -o vyvojar -g vyvojar -m 0750 /opt/pcr-mmch
  install -d -o root -g root -m 0750 /srv/pcr-mmch
  install -d -o root -g root -m 0700 /srv/pcr-mmch/backups
  ```
  Nejdřív ověř (`id`, `ls -ld /opt/pcr-mmch /srv/pcr-mmch`, `docker ps -a`), neopakuj je naslepo.

Rozdělení: `/opt/pcr-mmch` = projekt a konfigurace nasazení, `/srv/pcr-mmch` = trvalá data (DB, soubory, protokoly, klíče), `/srv/pcr-mmch/backups` = místní příprava záloh.

Pozor: členství ve skupině `docker` dává faktická práva roota. Neměň docker.sock na obecně zapisovatelný a nedávej plošné sudo bez hesla.

## 5. Pravidla práce na serveru

- U každého příkazu pro uživatele napiš, **kde a pod kterým účtem** se spouští: `server jako root`, `server jako vyvojar`, `notebook`.
- Nesahej na výchozí web Apache, SSH, firewall ani systémové služby bez výslovného pokynu.
- Aplikační port publikovat jen na `127.0.0.1` (volný port ověř přes `ss -ltn`); PostgreSQL nepublikovat vůbec.
- Nepoužívej `docker compose down -v`, `docker system prune` ani `chmod 777`.
- Nevypisuj hesla, tokeny, klíče ani obsah `.env`.
- Používej **pouze syntetická testovací data**. Žádné skutečné policejní záznamy do repozitáře ani do konverzace.
- Git: vlastní větve, žádné force push ani přepisování historie; commity malé a popisné. Push jen na soukromý GitHub uživatele.
- Pro GitHub použij samostatný SSH klíč účtu `vyvojar`; před prvním připojením ověř fingerprint host key GitHubu proti oficiálním údajům.

## 6. Otevřené otázky (neschvaluj sám, dělej konfigurovatelné)

1. Viditelnost uvnitř PČR: jen vlastní případy, nebo celá skupina? (`Access:PcrVisibility`, výchozí `Own`)
2. Smí PČR po odeslání číst metadata a protokol? (prototyp: ano, videa ne)
3. Přesné pravidlo výmazu podle roku skartace a kdo výmaz schvaluje.
4. SMTP server, odesílatel a příjemci avíz MMCH.
5. HTTPS certifikát (interní PKI / jiná CA) a jeho obnova.
6. Očekávaný počet a velikost videí, maximální velikost souboru.
7. Cíl záloh mimo server a požadovaná doba obnovy.
8. Antivirová kontrola nahraných souborů.
9. Síťový přístup klientů PČR a MMCH (firewall, MAN).

## 7. Doporučené pořadí práce

1. Ověř prostředí (viz bod 4) a založ repozitář v `/opt/pcr-mmch` (nebo v domovském adresáři vyvojar pro vývoj).
2. Kostra: Program.cs, konfigurace, Identity + role, migrace, `migrate`/`create-admin`, healthchecky, layout podle prototypu.
3. Docker: Dockerfile (multi-stage, non-root), `deploy/docker-compose.yml` s Postgres a pevnou podsítí, `docker-compose.dev.yml` s Mailpit.
4. Případy PČR: průvodce ve 3 krocích (údaje → videa → kontrola a odeslání) jako v prototypu.
5. Streamovaný upload s průběhem, SHA-256, kontrolami a úklidem.
6. Odeslání: transakce, zámek, snímek, PDF protokol, outbox.
7. MMCH: přehled, detail, přehrání a stažení videa, převzetí, interní evidence.
8. Admin: uživatelé, audit, skartační přehled (dry-run, pozastavení), stav fronty avíz.
9. Testy (bod 8) a dokumentace (DEPLOYMENT, SERVER_REQUIREMENTS, BACKUP_RESTORE, OPERATIONS).
10. Návrh Apache VirtualHostu s explicitním ServerName, HTTPS, `LimitRequestBody` a `ProxyTimeout` sladěnými s limity aplikace.

## 8. Ověření před nasazením

1. Sestavení, Compose konfigurace a spuštění na oddělených testovacích datech.
2. Přihlášení, role, vytvoření záznamu, upload, odeslání, protokol, přístup MMCH, avízo.
3. Zákaz neoprávněných přístupů a změn po předání (včetně přímých URL ke stažení).
4. Souběžné a opakované odeslání, nedokončený upload, výpadek SMTP.
5. Zachování dat po znovuvytvoření kontejnerů; obnova zálohy v odděleném prostředí.
6. Retenční dry-run bez skutečného mazání.

Nedostupný test nikdy nevydávej za úspěšný.
