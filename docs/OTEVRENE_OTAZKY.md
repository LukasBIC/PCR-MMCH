# Otevřené otázky a provozní body

Neschválené body jsou v aplikaci konfigurovatelné s restriktivním výchozím nastavením. Měnit je smí jen zadavatel.

| # | Otázka | Konfigurace / výchozí stav |
|---|---|---|
| 1 | ~~Viditelnost uvnitř PČR: jen vlastní případy, nebo celá skupina?~~ **Rozhodnuto 18. 12. 2026:** uživatelé PČR vidí všechny případy svého útvaru včetně rozpracovaných konceptů kolegů (mohou je doplnit a odeslat, smazat jen autor), jiné útvary nic; útvar z číselníku spravovaného administrátorem; bez útvaru jen vlastní | `ACCESS_PCR_VISIBILITY=Unit` (0.12.1; výchozí hodnota v kódu zůstává `Own`) |
| 2 | Smí PČR po odeslání číst metadata a protokol? (prototyp: ano, videa ne) | `Access:PcrCanViewAfterSubmit` = `true` |
| 3 | ~~Přesné pravidlo výmazu podle roku skartace, kdo výmaz schvaluje~~ **Rozhodnuto (0.10.0):** datum = datum odeslání + `SHRED_DEFAULT_YEARS` let (výchozí 3), MMCH může datum změnit, maže automaticky systém (jen převzaté, nepozastavené) | `SHRED_DEFAULT_YEARS`, `SHRED_ENABLED` (výchozí false = dry-run), `SHRED_DB_PASSWORD`, `SHRED_RUN_AT`, `SHRED_WARN_DAYS` |
| 4 | SMTP server, odesílatel a příjemci avíz MMCH | `Smtp:*`, `Notifications:Recipients` – neurčeno |
| 5 | HTTPS certifikát (interní PKI / jiná CA) a jeho obnova | **Částečně (15. 12. 2026):** certifikát z interní CA `SMCH-INT-CA`, platnost do 14. 12. 2028; otevřené: postup obnovy, distribuce `ca-root.cer` klientům PČR; HSTS zapnuté od 0.11.3 (1 den, zvýšit po ověření u klientů) |
| 6 | Očekávaný počet a velikost videí, max. velikost souboru | `Storage:MaxFileSizeMb=4096`, `MaxCaseSizeMb=16384` – předběžně |
| 7 | Cíl záloh mimo server a požadovaná doba obnovy | neurčeno |
| 8 | ~~Antivirová kontrola nahraných souborů~~ **Zavedeno v 0.12.0:** ClamAV (clamd v compose), kontrola každého souboru včetně obsahu ZIP, odeslat/stáhnout jen „Čistý“, karanténa a avízo bezpečnosti (docs/ANTIVIR.md). Otevřené: kdo posuzuje nálezy a jak se informuje PČR | `CLAMAV_ENABLED=true`, `CLAMAV_*` |
| 9 | Síťový přístup klientů PČR a MMCH (firewall, MAN) | neověřeno |
| 10 | Podatelna (0.13.0): šifrování SMTP na CVSA018:25 (STARTTLS?), limit velikosti zprávy na serveru, souhlas s posíláním osobních údajů v PDF e-mailem a zpracování ve spisové službě (zakládání, skartace) | odesílání vypnuto, dokud ho administrátor nezapne; limit `FILING_MAX_ATTACHMENT_MB=10` |

## Zjištění z kontroly 16. 12. 2026 (VYSLEDKY_TESTU.md, BEZPECNOST.md)

| # | Bod | Doporučení |
|---|---|---|
| ~~K1~~ | **Vyřešeno v 0.11.3** (nový digest `dotnet/aspnet` a `dotnet/sdk`, glibc 2.39-0ubuntu8.13). Původně: základní image `dotnet/aspnet:10.0` (Ubuntu 24.04) má 2 HIGH nálezy (glibc CVE-2026-136270) a 61 dalších MEDIUM/LOW v OS balíčcích; 27 má opravu | obnovit digest v `Dockerfile`, testy, opravná verze (OPERATIONS.md → Aktualizace základních image) |
| ~~K2~~ | **Vyřešeno v 0.11.3** (`pcr-mmch.conf`, platí po nasazení konfigurace do Apache). Původně: Apache neposílal `Strict-Transport-Security` | po ověření u klientů zvýšit `max-age` na týden, pak rok |
| ~~K3~~ | **Vyřešeno v 0.11.3**: aplikace hlavičku `Server` neposílá (Kestrel `AddServerHeader=false`). Apache doplní vlastní `Server: Apache…` | správce serveru: `ServerTokens Prod` (globální nastavení) |
| K4 | Kořenová CA `SMCH-INT-CA` není v úložišti certifikátů serveru; server posílá jen koncový certifikát | nainstalovat CA na server (kontroly, monitoring); u mezilehlé CA posílat fullchain |
| K5 | Doba uchování auditního logu (`audit_events`, obsahuje loginy a IP) a fronty avíz není stanovená | rozhodnutí správce a pověřence (GDPR); případně provozní úloha pro výmaz starých avíz |
| K6 | Data na disku a zálohy nejsou šifrované aplikací | šifrovaný svazek `/srv` (LUKS) a šifrované kopie záloh mimo server |
| K7 | Vícefaktorové ověření není | posoudit podle zařazení systému v ZoKB |
| K8 | Záznamy o činnostech zpracování, DPIA a dohoda PČR–MMCH o předávání | doplnit organizačně (mimo aplikaci) |
| K9 | TSA `cvsa047.chomutov.cz` (10.0.8.151): ze serveru 10.0.19.4 nedostupná – TCP 443 i 80 vypršení (17. 12. 2026), certifikát serveru TSA proto neověřen | správce sítě: povolit 10.0.19.4 → 10.0.8.151:443; pak `tsa-test`, příp. `SEAL_TSA_CA_FILE` |

## Technické body k rozhodnutí

- ~~Oddělení DB rolí~~ – vyřešeno (N2): migrace pod vlastníkem `pcrmmch`, aplikace pod rolí `pcrmmch_app`
  bez vlastnictví (na auditu jen SELECT/INSERT, na předáních bez DELETE). Viz OPERATIONS.md → Databázové role.
- **Šifrování klíčů Data Protection.** Klíče jsou v `/data/keys` (0700, uživatel kontejneru) nešifrované
  (varování „No XML encryptor configured“ v logu). Případně doplnit ochranu certifikátem.
- **Pevná podsíť Docker sítě** `172.30.80.0/24` – ověřit, že nekoliduje s rozsahy MAN.
- ~~Plovoucí tagy base image~~ – vyřešeno (N8): připnuto na digest; aktualizace viz OPERATIONS.md.
- **Knihovna pro PDF:** PDFsharp/MigraDoc od verze 6.5 má licenci AGPL-3.0 s licenční kontrolou, proto se
  nepoužívá; protokol generuje PdfPig (Apache-2.0). Případný přechod na komerčně licencovanou knihovnu je
  rozhodnutí zadavatele.
- **Přehrávání v prohlížeči:** nabízí se jen pro MP4 a MOV; AVI a MKV jsou jen ke stažení (prohlížeče je
  obecně nepřehrají). Převod do jiného formátu se nedělá, aby se neměnil originál.
- **Integrita videa při stažení:** SHA-256 se počítá při nahrání a je v protokolu; při každém stažení se
  znovu nepřepočítává (u 4 GB souborů by to výrazně zdrželo odpověď). Pravidelnou kontrolu úložiště lze doplnit
  jako provozní úlohu.
- **Audit zobrazení:** `case.viewed` se zapisuje při každém otevření detailu (i přepnutí záložky);
  přehrání (`attachment.played`) jen při začátku přehrávání, ne u každého Range požadavku.
- **Skartace (rozhodnuto pro 0.9.1, docs/OPERATIONS.md):** maže se celý případ včetně ČJ, eSPIS a snímku; zůstává
  jen auditní záznam „Skartace provedena“ (číslo předání, ČJ, druh, data). Otevřené zůstává: kdy správce zapne
  `SHRED_ENABLED=true` a jak dlouho se drží zálohy (data v nich zůstávají do expirace).
- **Zakládání administrátorů přes web:** administrátor může v aplikaci založit dalšího administrátora; systém
  hlídá, aby zůstal aspoň jeden aktivní a aby se admin nemohl vyřadit sám. Případně omezit jen na CLI.
