# Výsledky testů – verze 0.11.1

Testovaná revize: tag `v0.11.1`, commit `d641c85b723f`, image `pcr-mmch:git-d641c85b723f` (totožný s produkcí
k 16. 12. 2026). Verze 0.11.2 mění jen dokumentaci a nástroje, kód aplikace je shodný. Spuštěno 16. 12. 2026 na serveru
jako vyvojar, **jen se syntetickými daty**, bez zásahu do produkce ani vývojového prostředí.
Úplné výstupy (TRX, HTML, pokrytí, report E2E se snímky, výstupy skenerů) jsou v předávacím balíku v adresářích
`testy/` a `bezpecnost/`.

## 1. Automatické testy (xUnit, WebApplicationFactory, skutečný PostgreSQL 17)

| Položka | Výsledek |
|---|---|
| Příkaz | `scripts/test.sh --logger "html;…" --collect:"XPlat Code Coverage"` |
| Testů celkem | **447** |
| Úspěšné / neúspěšné / přeskočené | **447 / 0 / 0** |
| Pokrytí řádků (celkem / bez vygenerovaných migrací EF) | 95,9 % / **92,1 %** |
| Pokrytí větví (celkem / bez migrací) | 78,1 % / **79,1 %** |
| Pokrytí metod | 96,4 % |
| Výstupy | `results.trx`, `results.html`, `coverage.cobertura.xml`, `pokryti/index.html` (ReportGenerator), log běhu |

Testy pokrývají mimo jiné: přístupovou matici rolí a stavů, zákaz změn po předání (včetně přímých URL), souběžné
a opakované odeslání, nedokončený a přerušený upload, výpadek SMTP, avízo bez osobních údajů, pečeť PAdES (B-B, B-T,
výpadek TSA), skartaci a dry-run, hesla ZoKB, mazání a anonymizaci uživatelů, audit a jeho ochranu triggerem.

## 2. End-to-end průchod (Playwright, Chromium)

Nástroj `deploy/tools/e2e/run.sh` – dočasné izolované prostředí `pcr-mmch-e2e` (PostgreSQL a úložiště v tmpfs,
interní síť bez internetu, Mailpit pro avíza), testovaný image `pcr-mmch:git-d641c85b723f`. Po skončení se
prostředí odstraní. Výsledek: **31 z 31 kontrol v pořádku**, 36 snímků obrazovek.

| ID | Oblast | Scénář | Výsledek |
|---|---|---|---|
| AN-01 | Nepřihlášený | Přihlašovací stránka, bezpečnostní hlavičky (CSP bez unsafe-inline, X-Frame-Options DENY, nosniff, Referrer-Policy), cookie HttpOnly + SameSite=Strict | OK |
| AN-02 | Nepřihlášený | Chráněné stránky a návody bez přihlášení → 302 na přihlášení | OK |
| AN-03 | Nepřihlášený | Špatné heslo neprojde | OK |
| AD-01 | Administrátor | První přihlášení s dočasným heslem vynutí změnu hesla | OK |
| AD-02 | Administrátor | Založení uživatelů PČR a MMCH (role, skupiny, profil předávajícího) | OK |
| AD-03 | Administrátor | Přístup odepřen na stránky PČR i MMCH | OK |
| PC-01 | PČR | Přihlášení, změna dočasného hesla, přehled | OK |
| PC-02 | PČR | Založení případu (krok 1) | OK |
| PC-03 | PČR | Soubor, který není video (magické bajty), je odmítnut | OK |
| PC-04 | PČR | Upload dvou videí, SHA-256, údaje o záznamu | OK |
| PC-05 | PČR | Souběžné dvojí odeslání → jediné předání `PRE-2026-000001` | OK |
| PC-06 | PČR | Předávací protokol PDF ke stažení | OK |
| PC-07 | PČR | Po odeslání zamčeno (`/Edit`, `/Videos`, `/Review` přesměrují na detail) | OK |
| PC-08 | PČR | Přístup odepřen na stránky MMCH; návod `Navod-PCR-v0.11.1.pdf`; návod MMCH → 404 | OK |
| PC-09 | PČR | Druhý případ (Obecný a ostatní) celým průvodcem | OK |
| MM-01 | MMCH | Přihlášení, přehled, případ v seznamu právě jednou | OK |
| MM-02 | MMCH | Detail, přehrání v prohlížeči, stažení videa se shodným SHA-256 | OK |
| MM-03 | MMCH | Potvrzení převzetí, eSPIS a poznámka | OK |
| MM-04 | MMCH | Oprava druhu přestupku s důvodem (Dopravní → Obecný) | OK |
| MM-05 | MMCH | Změna data skartace na zítřek, případ na stránce K výmazu | OK |
| MM-06 | MMCH | Návod MMCH (PDF), Přístup odepřen na stránky PČR | OK |
| BZ-01 | Bezpečnost | Přímá URL videa: PČR, admin → `/Account/AccessDenied`, nepřihlášený → `/Account/Login`, MMCH → 200 | OK |
| BZ-02 | Bezpečnost | PČR nevidí detail MMCH ani eSPIS a poznámku | OK |
| BZ-09 | Bezpečnost | Log aplikace z běhu bez hesel a soukromých klíčů | OK |
| AD-04 | Administrátor | Reset hesla MMCH: staré neplatí, dočasné vynutí změnu | OK |
| AD-05 | Administrátor | Dobrovolná změna vlastního hesla, přihlášení novým | OK |
| AD-06 | Administrátor | Smazání uživatele bez vazeb (úplně) a s vazbami (anonymizace) | OK |
| AD-07 | Administrátor | Auditní log a export CSV (57 událostí, číslo předání, „Smazaný uživatel“) | OK |
| AD-08 | Administrátor | Fronta avíz; avízo doručené do Mailpitu jen skupině MMCH, bez přílohy a jména přestupce | OK |
| AD-09 | Administrátor | Stažení návodu administrátora | OK |
| SK-01 | Skartace | Skartační přehled v režimu „Dry-run – jen výpis do logu“ | OK |
| SK-02 | Skartace | CLI `retention-report`: kandidát `PRE-2026-000001`, „Jen výpis – nic se nemaže“ | OK |

Spuštění (server jako vyvojar, v repozitáři): `E2E_APP_IMAGE=pcr-mmch:git-<revize> deploy/tools/e2e/run.sh`
→ `tests/TestResults/e2e/report.html`. Sdílí Docker svazek závislostí s generátorem návodů (`pcr-mmch-navody-npm`);
síť potřebuje jen při první instalaci závislostí.

## 3. Bezpečnostní kontrola

| Kontrola | Nástroj | Výsledek |
|---|---|---|
| Zranitelné NuGet balíčky | `dotnet list package --vulnerable --include-transitive` | žádné |
| Sken image | Trivy 0.77.0 (kontejner `aquasec/trivy`, databáze zranitelností z 16. 12. 2026) | 0 CRITICAL, 2 HIGH (glibc CVE-2026-136270, oprava v `2.39-0ubuntu8.13`), 63 MEDIUM, 5 LOW – vše v OS balíčcích základního image; 27 s dostupnou opravou; .NET knihovny bez nálezů |
| Tajemství v image | Trivy secret scanner | nic |
| SBOM | Syft 1.57.2 | 112 komponent (97 deb, 14 NuGet), CycloneDX + SPDX |
| Licence | nuspec + SBOM | bez AGPL (LICENCE_A_SBOM.md) |
| HTTPS produkce (jen anonymní GET přihlašovací stránky) | curl, openssl | TLS 1.0/1.1 odmítnuto, 1.2/1.3 OK; přesměrování HTTP a starého jména; hlavičky CSP, XFO, nosniff, Referrer-Policy, Permissions-Policy, COOP; cookie `secure; samesite=strict; httponly`. **Chybí HSTS**, odpověď obsahuje `Server: Kestrel`; řetězec certifikátu neověřen (kořenová CA není na serveru) |

Trivy a Syft běžely jako kontejnery (bez instalace na hostitele, bez roota na hostiteli; uživatel `vyvojar` je ve
skupině `docker`). Image se skenoval z `docker save` archivu, nikoli přes `docker.sock`.

## 3a. Opravná verze 0.11.3 (16. 12. 2026)

| Kontrola | Výsledek |
|---|---|
| Automatické testy (nové SDK `dotnet/sdk:10.0@sha256:8e275ae1…`) | **448 / 448** úspěšných (nový test: Kestrel neposílá hlavičku `Server`) |
| Trivy 0.77.0 na image s novým základem `dotnet/aspnet:10.0@sha256:70aed277…` | **0 CRITICAL, 0 HIGH** (glibc 2.39-0ubuntu8.13), 40 MEDIUM, 5 LOW; opravu mají už jen 2 nálezy |
| Syntaxe `deploy/apache/pcr-mmch.conf` s HSTS | `Syntax OK` (izolovaný kontejner `httpd:2.4`, testovací certifikát) |
| HSTS a hlavička `Server` na produkci | **neověřeno** – projeví se až po nasazení 0.11.3 a konfigurace Apache (kontrola v krocích nasazení) |

## 3b. Verze 0.11.4 – časové razítko (17. 12. 2026)

| Kontrola | Výsledek |
|---|---|
| Automatické testy | **454 / 454** úspěšných; nové `TsaTests` (6) a rozšířená kontrola formátu požadavku ve `FakeTsa` |
| Formát požadavku na TSA | ověřeno testy: `POST`, `Content-Type: application/timestamp-query`, TimeStampReq v1, SHA-256, nonce, certReq, HTTP Basic s jménem obsahujícím `@` |
| HTTPS k TSA s interní CA | ověřeno testem se skutečným TLS (Kestrel, syntetická kořenová + mezilehlá CA, server posílá jen koncový certifikát): bez `SEAL_TSA_CA_FILE` odmítnuto, s ním přijato, nesouhlasné jméno serveru odmítnuto vždy |
| Dostupnost `cvsa047.chomutov.cz` (10.0.8.151) z 10.0.19.4 | **nedostupné** – TCP 443 i 80 vypršení, ping bez odpovědi (brána a internet dostupné); stejně z kontejneru (`tsa-test` exit 7, timeout) |
| Certifikát serveru TSA | **neověřeno** (není spojení) – otevřený bod K9 |
| Razítko skutečnou TSA s přihlášením | **neověřeno** – heslo je jen v produkčním `.env`, test až po nasazení (`tsa-test`) |

## 4. Co testováno nebylo

- Ruční akceptační test s uživateli PČR a MMCH – připraven TESTOVACI_PROTOKOL.md.
- Přístup ze sítě PČR přes MAN, firewall, import kořenové CA na klientech (PRIPOJENI_PCR.md).
- Skutečný SMTP server MMCH (E2E používal Mailpit), skutečný certifikát pečeti a TSA (automatické testy používají
  syntetické certifikáty a testovací TSA).
- Velká videa přes produkční Apache (ověřeno dříve v izolovaném Apache: 2,54 GiB, viz DEPLOYMENT.md).
- Obnova zálohy na jiném serveru, kopie záloh mimo server.
- Antivirová kontrola: od 0.12.0 zavedena – viz doplněk níže (netestováno: soubory 4 GB přes produkční Apache, dlouhodobé aktualizace freshclam).

## Doplněk – verze 0.12.0 (ZIP a antivir ClamAV), 18. 12. 2026

Větev `feature/zip-antivir`, spuštěno na serveru jako vyvojar, jen syntetická data (EICAR = standardní neškodný testovací
vzorek, skládaný až za běhu).

| Položka | Výsledek |
|---|---|
| `scripts/test.sh` (xUnit + PostgreSQL 17 + **skutečný ClamAV 1.5.5** v dočasném kontejneru) | **482 / 482** úspěšných |
| z toho antivir a ZIP (`AntivirusTests.cs`) | 28: EICAR v ZIP → karanténa, audit, avízo; šifrovaný ZIP; ZIP bomba; příliš mnoho souborů / vnoření; poškozený ZIP; podvržená přípona (MP4 jako .zip, EXE jako .zip, ZIP jako .mp4); nedostupný clamd → zůstává „Kontroluje se“; opakovaný timeout → „Chyba kontroly“ a nová kontrola správcem; MMCH 409 pro nečistý soubor; ZIP jen `application/zip` attachment s auditem; protokol PDF se ZIP; skartace karantény; `antivirus-test` |
| E2E (`deploy/tools/e2e/run.sh`, Chromium, image `pcr-mmch:git-c059597b8120`, clamav v compose) | **31 kontrol, 0 chyb**, nový krok PC-04A (EICAR v ZIP zachycen v prohlížeči, odeslání zablokováno, soubor jde odebrat) |
| freshclam ze serveru na `database.clamav.net:443` | funguje (daily 28215) – firewall bez úprav |
| Přímé zkoušky clamd INSTREAM (docs/ANTIVIR.md, kap. 1) | clamd neodhalí ZIP64 bombu ani poškozený ZIP → kontrola archivu v aplikaci |
| Kontejner clamav s `cap_drop: ALL` | potřebuje CHOWN, SETUID, SETGID, DAC_OVERRIDE, FOWNER (s menší sadou nenaběhne) |
