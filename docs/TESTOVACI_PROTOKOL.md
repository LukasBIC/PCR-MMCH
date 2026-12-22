<!-- pdf: landscape -->
# Protokol akceptačního testu – Předávání videozáznamů PČR → MMCH

| Údaj | Vyplní se |
|---|---|
| Verze aplikace (patička / přihlašovací stránka) | ................................................ |
| Prostředí a adresa | ☐ produkce https://zaznamy-pcr.chomutov.cz   ☐ jiné: ................................ |
| Datum a místo testu | ................................................ |
| Za PČR (jméno, útvar) | ................................................ |
| Za MMCH (jméno, odbor) | ................................................ |
| Za OIT MMCH (správce) | ................................................ |

**Pravidla testu:** používají se **jen smyšlená (syntetická) data** – ČJ ve tvaru `TEST-…`, smyšlený přestupce,
krátká testovací videa bez osob a registračních značek. Testovací případy se po testu odstraní příkazem
`purge-test-cases` (OPERATIONS.md). Do sloupce **Výsledek** zapište **OK** / **NOK** a u NOK popis odchylky (případně
číslo snímku obrazovky). Sloupec **Podpis** = zkratka testujícího.

Připravené účty (zakládá správce před testem): `test.pcr1`, `test.pcr2` (PČR), `test.mmch.doprava` (skupina
Dopravní), `test.mmch.obecne` (skupina Obecné a ostatní), administrátor. Pro testy připravte videa MP4 (~10 MB)
a jeden textový soubor přejmenovaný na `.mp4`; pro test formátu Dahua krátký záznam `.dav` (export z testovacího DVR
bez osob a registračních značek) a textový soubor přejmenovaný na `.dav`.

## A. Přihlášení a hesla (všechny role)

| # | Krok | Očekávaný výsledek | Výsledek | Podpis |
|---|---|---|---|---|
| A1 | Otevřít adresu aplikace v prohlížeči na stanici PČR i MMCH | Zámek v adresním řádku bez varování; přihlašovací stránka s verzí aplikace | | |
| A2 | Otevřít `http://zaznamy-pcr.chomutov.cz` a `https://policie.chomutov.cz` | Přesměrování na `https://zaznamy-pcr.chomutov.cz` | | |
| A3 | Přihlásit se s chybným heslem | Hláška o neplatném přihlášení, bez prozrazení, zda účet existuje | | |
| A4 | První přihlášení `test.pcr1` dočasným heslem | Vynucená změna hesla; pravidla se u formuláře odškrtávají | | |
| A5 | Zkusit slabé heslo (krátké / s loginem) | Heslo odmítnuto s vysvětlením | | |
| A6 | Nastavit platné heslo, pokračovat do aplikace | Přehled PČR; e-mail „Vaše heslo bylo změněno“ (má-li účet e-mail) | | |
| A7 | Ikona **?** a ikona stažení v horní liště | Nápověda pro roli; stáhne se `Navod-PCR-v<verze>.pdf` | | |
| A8 | Odhlásit se | Návrat na přihlášení; zpět v prohlížeči neukáže data | | |

## B. PČR – založení, videa, odeslání, protokol

| # | Krok | Očekávaný výsledek | Výsledek | Podpis |
|---|---|---|---|---|
| B1 | Nové předání: druh **Dopravní**, ČJ `TEST-1/2026`, název, příjmení přestupce, popis; Uložit a pokračovat | Krok 2 Videozáznamy; datum skartace „určí se při odeslání“ | | |
| B1a | V kroku 1 případu `TEST-1/2026` zvolit **Přidat dalšího přestupce**, vyplnit 2. přestupce; přidat 3. řádek a **Odebrat** ho; Uložit | Zůstanou 2 přestupci, ostatní vyplněné údaje se nezměnily; jediný řádek nejde odebrat | | |
| B1b | Uložit s řádkem přestupce, kde je jen jméno bez příjmení | Chyba „Zadejte příjmení přestupce.“, nic se neuloží | | |
| B2 | Nahrát textový soubor přejmenovaný na `.mp4` | Odmítnuto: „Obsah souboru neodpovídá videu“ | | |
| B3 | Nahrát 2 videa MP4 | Průběh nahrávání, stav „Nahráno“, velikost a SHA-256 | | |
| B3a | Nahrát záznam Dahua `.dav`; pak textový soubor přejmenovaný na `.dav` | `.dav` nahrán (Kontroluje se → Čistý, SHA-256), délku lze zadat ručně; přejmenovaný soubor odmítnut „Obsah souboru neodpovídá záznamu Dahua (DAV)“ | | |
| B4 | Doplnit u videa datum a čas pořízení a zdroj, uložit | Údaje uložené u videa | | |
| B5 | Pokračovat na rekapitulaci, bez potvrzení zkusit odeslat | Odeslání vyžaduje potvrzení správnosti | | |
| B6 | Potvrdit a **Odeslat na MMCH** | Hláška „Případ byl odeslán. Číslo předání PRE-…“; případ jen ke čtení | | |
| B7 | Stáhnout předávací protokol PDF | Protokol s číslem předání, údaji (**oba přestupci** jako „Přestupce 1“, „Přestupce 2“), seznamem souborů včetně `.dav`, SHA-256, QR kódem (a pečetí, je-li nastavena) | | |
| B8 | Ověřit pečeť v Adobe Acrobat Reader (je-li nastavena) | Panel podpisů: podpis platný, dokument nezměněn | | |
| B9 | V detailu odeslaného případu zkusit upravit údaje nebo přidat video | Úpravy ani upload nejsou možné; videa nelze přehrát ani stáhnout | | |
| B10 | Historie předání | Případ s číslem předání a stavem „Odesláno · nepřevzato“ | | |
| B11 | Přihlásit `test.pcr2` | Případ `TEST-1/2026` uživatele pcr1 nevidí (při `ACCESS_PCR_VISIBILITY=Own`) | | |
| B12 | Založit `TEST-2/2026` druhu **Obecný a ostatní** s jedním videem a odeslat | Odesláno, nové číslo předání | | |

## C. MMCH – převzetí, evidence, druh, skartace

| # | Krok | Očekávaný výsledek | Výsledek | Podpis |
|---|---|---|---|---|
| C1 | Zkontrolovat e-mail `test.mmch.doprava` | Avízo „Nové předání videozáznamu PRE-…“ s odkazem; **bez jmen přestupců, ČJ a videa** | | |
| C2 | Otevřít odkaz z avíza (nepřihlášen) | Přihlášení a poté detail případu | | |
| C3 | Přehled a seznam případů `test.mmch.doprava` | Vidí `TEST-1/2026` (Dopravní), nevidí `TEST-2/2026` (Obecný) | | |
| C3a | V seznamu případů řádek `TEST-1/2026`; hledat příjmení **druhého** přestupce | V seznamu první přestupce a „a další 1“; hledání najde `TEST-1/2026`; v detailu oba přestupci s datem narození | | |
| C4 | Detail případu, záložka Videozáznamy: Přehrát | Video se přehraje v prohlížeči | | |
| C4a | U souboru `.dav` | Bez tlačítka Přehrát, poznámka „otevřete přehrávačem Dahua (Smart Player)“; Stáhnout uloží soubor `.dav`, SHA-256 shodný s protokolem, otevře se v Dahua Smart Player | | |
| C5 | Stáhnout video; spočítat SHA-256 (`Get-FileHash`) | Otisk shodný s protokolem | | |
| C6 | Vyplnit eSPIS a **Potvrdit převzetí MMCH** | Stav „Převzato“ s časem a jménem; PČR vidí stav Převzato | | |
| C7 | Uložit interní poznámku | Uloženo; uživatel PČR poznámku ani eSPIS nevidí | | |
| C8 | Opravit druh na „Obecný a ostatní“ s důvodem | Případ přejde do skupiny Obecné; `test.mmch.doprava` ho přestane vidět, `test.mmch.obecne` ho vidí; v protokolu zůstává údaj PČR | | |
| C9 | (`test.mmch.obecne`) změnit datum skartace na zítřek | Nové datum v detailu, změna v historii; PČR ji nevidí | | |
| C10 | Stránka **K výmazu** | Případ s datem skartace do 30 dní je v seznamu | | |
| C11 | Stáhnout návod MMCH z horní lišty | `Navod-MMCH-v<verze>.pdf` | | |

## D. Administrátor

| # | Krok | Očekávaný výsledek | Výsledek | Podpis |
|---|---|---|---|---|
| D1 | Přehled správy systému | Počty uživatelů, předání, provozní stav (DB, úložiště, volné místo), stav pečeti a fronty avíz | | |
| D2 | Založit uživatele MMCH se skupinou a e-mailem | Dočasné heslo zobrazeno jednou; bezpečnostní avízo odejde na příjemce bezpečnostních avíz | | |
| D3 | Resetovat heslo uživatele | Nové dočasné heslo; staré neplatí; při přihlášení vynucená změna | | |
| D4 | Změnit vlastní heslo (Změnit heslo pod jménem) | Heslo změněno, nové funguje | | |
| D5 | Smazat uživatele bez vazeb (nikdy nepřihlášený testovací účet) | Účet „smaže se úplně“ a zmizí ze seznamu | | |
| D6 | Smazat `test.pcr2` po vytvoření případu (má vazby) | Účet anonymizován („Smazaný uživatel“), v auditu „Smazaný uživatel (původně test.pcr2)“ | | |
| D7 | Auditní log: filtr podle uživatele, Export CSV, Tisk | Události přihlášení, uploadu, odeslání, stažení, převzetí, změn; CSV se otevře v Excelu | | |
| D8 | Fronta avíz | Avíza o předání a bezpečnostní avíza ve stavu Odesláno; příjemci podle skupin | | |
| D9 | Skartační přehled | Režim „Dry-run – jen výpis do logu“, poslední běh, případ s blízkým datem; lze pozastavit s důvodem | | |
| D10 | Otevřít stránku PČR (`/Pcr/Cases/New`) jako administrátor | „Přístup odepřen“ s informací o účtu; zapsáno do auditu | | |
| D11 | Stáhnout návod administrátora | `Navod-Admin-v<verze>.pdf` | | |

## E. Bezpečnost a oprávnění

| # | Krok | Očekávaný výsledek | Výsledek | Podpis |
|---|---|---|---|---|
| E1 | Jako MMCH zkopírovat adresu stažení videa; vložit ji v prohlížeči přihlášeném jako PČR | Přístup odepřen, video se nestáhne | | |
| E2 | Tutéž adresu otevřít v anonymním okně (nepřihlášen) | Přihlašovací stránka, video se nestáhne | | |
| E3 | Tutéž adresu jako administrátor | Přístup odepřen | | |
| E4 | Uživatel PČR otevře adresu detailu MMCH (`/Mmch/Cases/…`) | Přístup odepřen | | |
| E5 | 5× chybné heslo testovacího účtu | Účet dočasně zablokován; administrátor ho může odblokovat | | |
| E6 | Nechat přihlášenou stránku 30 min bez práce | Odhlášení při další akci | | |
| E7 | Dvakrát rychle kliknout na Odeslat (nový testovací případ) | Vznikne jediné předání s jedním číslem | | |
| E8 | Přerušit nahrávání velkého videa zavřením stránky | Neúplné video se neuloží; po opětovném otevření lze nahrát znovu; odeslání bez dokončených videí není možné | | |

## F. Skartace (dry-run) a provoz – správce serveru

| # | Krok | Očekávaný výsledek | Výsledek | Podpis |
|---|---|---|---|---|
| F1 | `docker compose -p pcr-mmch run --rm app retention-report` (server jako vyvojar) | „Jen výpis – nic se nemaže“, seznam kandidátů; žádná data nesmazána | | |
| F2 | Ověřit v logu po nočním běhu „Skartace (dry-run“ | Úloha jen vypsala kandidáty | | |
| F3 | `docker compose -p pcr-mmch run --rm app verify-storage` | „V pořádku.“ | | |
| F4 | Záloha `backup.sh` (server jako root) | Adresář zálohy s `db.dump`, `data.tar`, `SHA256SUMS` | | |
| F5 | Odstranění testovacích případů `purge-test-cases --ids …` (nejdřív bez `--confirm`) | Dry-run výpis, poté smazání jen uvedených testovacích případů | | |

## Závěr

| | |
|---|---|
| Počet kroků OK / NOK | ........ / ........ |
| Zjištěné odchylky (číslo kroku, popis, závažnost) | |
| | |
| | |
| Závěr | ☐ akceptováno   ☐ akceptováno s výhradami (viz odchylky)   ☐ neakceptováno |

| Za | Jméno | Datum | Podpis |
|---|---|---|---|
| Policie ČR | | | |
| Magistrát města Chomutova | | | |
| OIT MMCH (správce aplikace) | | | |
