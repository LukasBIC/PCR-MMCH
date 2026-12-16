# Elektronická pečeť PAdES

Od verze 0.9.0 aplikace opatřuje **předávací protokol** elektronickou pečetí PAdES (ETSI EN 319 142-1). Potvrzení
o převzetí se od 0.10.0 negeneruje; potvrzení vytvořená ve verzích 0.9.x zůstávají zapečetěná a stažitelná. Úrovně pečeti:

| Úroveň | Kdy | Obsah |
|---|---|---|
| **PAdES-B-B** | výchozí | CMS (CAdES) podpis SHA-256, atribut ESS signing-certificate-v2, `SubFilter ETSI.CAdES.detached`, čas pečetění v `/M` |
| **PAdES-B-T** | při `SEAL_TSA_URL` | navíc časové razítko RFC 3161 nad hodnotou podpisu (nepodepsaný atribut signature-time-stamp) |

- Pečeť se vkládá do vyhrazeného rámečku 70 × 25 mm (od 0.9.1 na pevném místě vpravo dole na poslední straně, nad
  zápatím) jako **viditelné razítko**: „Elektronicky zapečetěno“,
  organizace z certifikátu (atribut O, jinak CN), datum a čas (SEČ/SELČ), název pečeti (CN). Rámeček je zároveň podpisové
  pole, na které lze v Readeru klepnout.
- Pečeť se připojuje inkrementální aktualizací ke stejnému PDF, jaké vzniká bez pečeti. **SHA-256 v databázi se počítá
  z finálního zapečetěného souboru**, kontrola při stažení i `verify-storage` tedy ověřují zapečetěný soubor.
- Dříve vytvořené protokoly a potvrzení se nemění ani dodatečně nepečetí (jsou neměnné; jejich pravost dál dokládá SHA-256).
- Implementace nepoužívá knihovny třetích stran: CMS podpis a časové razítko zajišťuje `System.Security.Cryptography.Pkcs`
  (součást .NET, MIT), zápis do PDF vlastní kód (`Services/Handovers/PdfSealer.cs`). Žádná AGPL (iText) ani PDFsharp.

## Konfigurace (deploy/.env)

| Proměnná | Význam |
|---|---|
| `SEAL_PFX_PATH` | cesta k .pfx **uvnitř kontejneru**, např. `/data/secrets/pecet.pfx` (= `DATA_DIR/secrets/pecet.pfx` na serveru) |
| `SEAL_PFX_PASSWORD` | heslo k .pfx – tajemství; aplikace ho nikdy neloguje ani nezobrazuje |
| `SEAL_TSA_URL` | URL autority časových razítek (RFC 3161, `application/timestamp-query`); prázdné = B-B |
| `SEAL_TSA_USERNAME`, `SEAL_TSA_PASSWORD` | přihlášení k TSA (HTTP Basic), vyžaduje-li ho poskytovatel (např. placená TSA certifikační autority). Posílá se jen přes `https://`; heslo se neloguje. Odmítnuté přihlášení (401/403) = dokument zapečetěn bez razítka a přehled administrace ukáže „TSA odmítla přihlášení“ |

- Soubor .pfx musí číst uživatel aplikace v kontejneru (**UID 1654**): vlastník 1654, práva 0400; adresář
  `secrets/` průchozí pro 1654 (např. vlastník 1654, 0500).
- Certifikát se načte **při startu** aplikace. Když chybí, nejde přečíst nebo je špatné heslo, v logu je jasná hláška
  (bez hesla), např. `Elektronická pečeť není k dispozici: Certifikát nelze načíst (chybné heslo nebo poškozený soubor PKCS#12).`
  Aplikace běží dál a dokumenty vytváří bez pečeti. Po opravě `.env` je nutný restart aplikace.
- Úspěšné načtení: `Elektronická pečeť načtena: CN=…, platnost do RRRR-MM-DD, časové razítko: vypnuto|<host TSA>`.

## Přehled administrace

Karta **Elektronická pečeť protokolů**: vlastník a vydavatel certifikátu, platnost od–do, úroveň (B-B / B-T).
Upozornění:

- pečeť není nastavena nebo ji nejde načíst → dokumenty jsou bez pečeti;
- platnost certifikátu končí do 30 dnů (`Seal__WarnDays`);
- poslední selhání (např. nedostupná TSA → dokument zapečetěn bez razítka; selhání pečetění → dokument bez pečeti).

Předání ani převzetí se kvůli pečeti nikdy nezablokuje.

## Ověření pečeti

**Adobe Acrobat Reader** (návod i v nápovědě aplikace, „Časté dotazy → Jak ověřit elektronickou pečeť“):
Panel podpisů → zelená fajfka = platná a důvěryhodná. Žlutý otazník u kvalifikované pečeti obvykle znamená, že Reader nemá
načtený seznam důvěryhodných certifikátů EU: Předvolby → Správce důvěryhodnosti → EUTL → Aktualizovat nyní.

**pdfsig (Poppler)** – server jako vyvojar, v repozitáři:

```bash
scripts/verify-seal.sh soubor.pdf
```

Očekávaný výstup: `Signature Type: ETSI.CAdES.detached`, `Total document signed`, `Signature Validation: Signature is Valid.`
U ukázek v `docs/ukazky/*zapecet*.pdf` (syntetický self-signed certifikát) je `Certificate issuer is unknown` očekávané.
pdfsig běží jen v dočasném kontejneru (Poppler je GPL, není součástí aplikace).

## Testy

`tests/PcrMmch.Tests/SealTests.cs` – self-signed certifikáty (RSA i ECDSA) a testovací TSA vytvořené za běhu testu:
ověření CMS nad ByteRange, ESS signing-certificate-v2, absence signing-time, časové razítko B-T, výpadek TSA (B-B),
chybné heslo (hláška bez hesla), SHA-256 z finálního souboru, přehled administrace (vlastník, platnost, upozornění 30 dní).

## Provoz

- **Zálohy:** `secrets/pecet.pfx` je v `DATA_DIR`, záloha ho tedy obsahuje (šifrovaný heslem PKCS#12). Heslo je jen v `.env`,
  které se nezálohuje – uložte ho odděleně (trezor hesel).
- **Obnova certifikátu:** nový .pfx uložit na stejnou cestu (nebo změnit `SEAL_PFX_PATH`), případně nové heslo do `.env`,
  pak `docker compose -p pcr-mmch up -d` (změna `.env`) nebo `restart app` (jen nový soubor). Kontrola v logu a na přehledu.
- **TSA:** vyžaduje odchozí spojení ze serveru (firewall, proxy). Timeout 15 s (`Seal__TsaTimeoutSeconds`).
