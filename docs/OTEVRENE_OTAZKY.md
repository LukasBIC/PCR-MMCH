# Otevřené otázky a provozní body

Neschválené body jsou v aplikaci konfigurovatelné s restriktivním výchozím nastavením. Měnit je smí jen zadavatel.

| # | Otázka | Konfigurace / výchozí stav |
|---|---|---|
| 1 | Viditelnost uvnitř PČR: jen vlastní případy, nebo celá skupina? | `Access:PcrVisibility` = `Own` |
| 2 | Smí PČR po odeslání číst metadata a protokol? (prototyp: ano, videa ne) | `Access:PcrCanViewAfterSubmit` = `true` |
| 3 | Přesné pravidlo výmazu podle roku skartace, kdo výmaz schvaluje | `Retention:EligibleFrom`, `AutoPurgeEnabled=false`, `ManualPurgeEnabled=false` |
| 4 | SMTP server, odesílatel a příjemci avíz MMCH | `Smtp:*`, `Notifications:Recipients` – neurčeno |
| 5 | HTTPS certifikát (interní PKI / jiná CA) a jeho obnova | neurčeno |
| 6 | Očekávaný počet a velikost videí, max. velikost souboru | `Storage:MaxFileSizeMb=4096`, `MaxCaseSizeMb=16384` – předběžně |
| 7 | Cíl záloh mimo server a požadovaná doba obnovy | neurčeno |
| 8 | Antivirová kontrola nahraných souborů | **není k dispozici** – SHA-256 ani kontrola typu ji nenahrazují |
| 9 | Síťový přístup klientů PČR a MMCH (firewall, MAN) | neověřeno |

## Technické body k rozhodnutí

- **Oddělení DB rolí.** Aplikace i migrace zatím používají stejnou DB roli (vlastníka tabulek). Trigger na
  `audit_events` brání UPDATE/DELETE/TRUNCATE z aplikace, ale vlastník tabulky může trigger vypnout.
  Doporučení: migrace pod rolí vlastníka, aplikace pod rolí jen s DML právy (na auditu jen INSERT/SELECT).
- **Šifrování klíčů Data Protection.** Klíče jsou v `/data/keys` (0700, uživatel kontejneru) nešifrované
  (varování „No XML encryptor configured“ v logu). Případně doplnit ochranu certifikátem.
- **Pevná podsíť Docker sítě** `172.30.80.0/24` – ověřit, že nekoliduje s rozsahy MAN.
- **Base image** `mcr.microsoft.com/dotnet/*:10.0` a `postgres:17` jsou plovoucí tagy; pro reprodukovatelnost
  zvážit připnutí digestu.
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
