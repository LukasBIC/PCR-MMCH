# Antivirová kontrola souborů (ClamAV) – od 0.12.0

Každý soubor, který PČR nahraje (videozáznamy MP4/MOV/AVI/MKV i archivy ZIP), projde po dokončení uploadu antivirovou
kontrolou. Odeslat případ na MMCH a stáhnout nebo přehrát soubor u MMCH jde **jen u souboru ve stavu „Čistý“**.

## 1. Jak to funguje

```
PČR upload ──► soubor uložen (SHA-256) ──► stav „Kontroluje se“ ──► pracovník na pozadí
                                                                     │
                         ZIP: kontrola archivu v aplikaci ◄──────────┤ (šifrování, bomba, počet souborů, vnoření,
                                                                     │  poškozený archiv)
                         clamd INSTREAM (TCP 3310, síť „scan“) ◄─────┘
                                   │
         ┌─────────────────────────┼──────────────────────────────┬───────────────────────────┐
     „Čistý“                   „Zavirovaný“                   „Chyba kontroly“             clamd nedostupný
  odeslat / stáhnout     karanténa, audit, avízo         nejde odeslat ani stáhnout;     zůstává „Kontroluje se“,
                         bezpečnosti, nepřístupný        správce: „Znovu zkontrolovat“   opakuje se (RetrySeconds)
```

| Stav (UI) | Hodnota v DB (`attachments.scan_status`) | Odeslat (PČR) | Stáhnout / přehrát (MMCH) |
|---|---|---|---|
| Kontroluje se | 0 | ne | ne |
| Čistý | 1 | ano | ano |
| Zavirovaný | 2 | ne (soubor odeberte) | ne – soubor je v karanténě |
| Chyba kontroly | 3 | ne | ne |
| Nekontrolováno | 4 | jen při **vypnutém** antiviru | jen při vypnutém antiviru |

- **Nikdy se neuvolní nezkontrolovaný soubor.** Když clamd neběží, soubor zůstává „Kontroluje se“ a pracovník to zkouší
  znovu (výchozí každých 60 s). Kontrola, které opakovaně vyprší čas (`Antivirus:MaxTimeouts`, výchozí 3× po 900 s),
  skončí „Chyba kontroly“.
- **Po zapnutí antiviru** (např. při nasazení 0.12.0) se všechny dříve nahrané soubory „Nekontrolováno“ při startu
  aplikace zařadí ke kontrole. Do jejich vyčištění je MMCH nemůže stáhnout ani přehrát (přehled správce ukazuje počet).
- **ZIP** se u MMCH nikdy nepřehrává ani nerozbaluje – jen „Stáhnout“ (`Content-Type: application/zip`,
  `Content-Disposition: attachment`), každé stažení je v auditu. Archiv musí začínat `PK\x03\x04` (samotná přípona nestačí).
- Protokol PDF uvádí u každého souboru název, velikost a SHA-256, u archivu „ZIP“ místo délky, a řádek
  „Antivirová kontrola“ (např. „všechny soubory bez nálezu (ClamAV 1.5.5/28215)“).

### Proč kontrola archivu v aplikaci

Ověřeno 18. 12. 2026 proti ClamAV 1.5.5 s plnou databází (testy v `tests/PcrMmch.Tests/AntivirusTests.cs`):

| Testovací archiv (syntetický) | clamd | aplikace |
|---|---|---|
| EICAR v ZIP | `Eicar-Test-Signature FOUND` | – (rozhoduje clamd) |
| šifrovaný ZIP (ZipCrypto) | `Heuristics.Encrypted.Zip FOUND` | `PcrMmch.Zip.Encrypted` |
| 20 vnořených ZIP | `Heuristics.Limits.Exceeded.MaxRecursion FOUND` | `PcrMmch.Zip.TooDeep` (nad 8) |
| 11 000 souborů | `Heuristics.Limits.Exceeded.MaxFiles FOUND` | `PcrMmch.Zip.TooManyFiles` (nad 10 000) |
| ZIP bomba (19,6 MB → 4,2 GB nul, ZIP64) | **OK – neodhalil** | `PcrMmch.Zip.Bomb` (nad 4 000 MB rozbaleně) |
| poškozený archiv | **OK – neodhalil** | `PcrMmch.Zip.Unreadable` |

Aplikace proto ZIP před clamd projde sama: skutečně rozbalí každý soubor (jen počítá bajty, nic neukládá kromě
vnořených ZIP do dočasného souboru) a zablokuje šifrovaný, nečitelný, příliš velký, příliš hluboký archiv nebo archiv
s nepodporovanou kompresí. Nález z aplikace se zpracuje stejně jako nález clamd (karanténa, audit, avízo).

## 2. Služba clamav v Docker Compose

- Image `clamav/clamav:stable` připnutý na digest (ClamAV 1.5.5), konfigurace `deploy/clamav/clamd.conf` (jen pro čtení).
- **Sítě:** `scan` (internal, jen aplikace ↔ clamd, port 3310 se nepublikuje) a `clamav-update` (jen odchozí HTTPS pro
  freshclam). clamav není v síti s databází.
- **Virová databáze** ve volume `pcr-mmch_clamav-db` (~350 MB). Nezálohuje se – freshclam ji kdykoli stáhne znovu.
- **Healthcheck** `clamdcheck.sh` (PING), `start_period` 10 min (první stažení databáze). Start s databází ve volume
  trvá cca 20–60 s.
- **Paměť:** clamd s plnou databází ~1,0–1,5 GB (změřeno ~950 MiB v klidu); limit kontejneru `CLAMAV_MEM_LIMIT=3g`.
  `ConcurrentDatabaseReload no` – při aktualizaci databáze se paměť nezdvojuje, clamd na pár sekund pozdrží kontroly.
- **Práva:** `cap_drop: ALL` + CHOWN, SETUID, SETGID, DAC_OVERRIDE, FOWNER (init image upraví vlastníka databáze
  a přepne na uživatele `clamav`; s menší sadou kontejner nenaběhne – ověřeno), `no-new-privileges`.

### Limity (musí odpovídat aplikaci)

| clamd.conf | Hodnota | Aplikace |
|---|---|---|
| `StreamMaxLength`, `MaxFileSize`, `MaxScanSize` | 4000M | `Antivirus:MaxFileSizeMb=4000` – efektivní max. soubor = min(`Storage:MaxFileSizeMb`, 4000) |
| `MaxRecursion` | 16 | `Antivirus:ZipMaxDepth=8` |
| `MaxFiles` | 10000 | `Antivirus:ZipMaxEntries=10000` |
| `MaxScanTime` | 600000 ms | `CLAMAV_TIMEOUT=900` s |
| `ScanArchive`, `AlertEncrypted`, `AlertExceedsMax` | yes | překročení limitu = nález (soubor se neuvolní) |

Při zvětšení limitu nad 4000 MB je nutné změnit obojí; clamd INSTREAM víc než 4 GB nepřijme.
Orientačně: 1,5 GB náhodných dat clamd zkontroloval za 56 s.

### Aktualizace virové databáze (freshclam)

freshclam potřebuje odchozí **HTTPS (443) na `database.clamav.net`** (CDN Cloudflare). Ověřeno 18. 12. 2026 ze serveru:
freshclam stáhl `daily.cvd` 28215 – **firewall úpravu nepotřebuje**. (Obyčejný `curl` na tuto adresu dostane HTTP 403,
CDN blokuje jiné klienty než freshclam – to není chyba sítě.)

Pokud by odchozí přístup později zablokován:
1. povolit na firewallu odchozí TCP 443 ze serveru na `database.clamav.net` (doménu, IP adresy CDN se mění), nebo
2. **privátní mirror** v síti MMCH (např. `cvdupdate` na stroji s internetem, publikovaný přes interní HTTP server)
   a v compose u služby clamav nastavit `FRESHCLAM_CONF_PrivateMirror: http://mirror.example.invalid/` (adresa
   mirroru), případně proxy `FRESHCLAM_CONF_HTTPProxyServer` / `HTTPProxyPort`.

Stáří databáze ukazuje přehled správce (varování nad `Antivirus:DatabaseMaxAgeHours`, výchozí 48 h) a příkaz
`antivirus-test`.

## 3. Konfigurace (`deploy/.env`)

| Proměnná | Výchozí | Význam |
|---|---|---|
| `CLAMAV_ENABLED` | `true` | `false` = bez kontroly (soubory „Nekontrolováno“, odeslání bez omezení) |
| `CLAMAV_HOST` | `clamav` | jméno služby v compose |
| `CLAMAV_PORT` | `3310` | TCP port clamd |
| `CLAMAV_TIMEOUT` | `900` | max. doba kontroly jednoho souboru (s) |
| `CLAMAV_MEM_LIMIT` | `3g` | paměťový limit kontejneru clamav |
| `CLAMAV_FRESHCLAM_CHECKS` | `12` | kontrol aktualizací denně |
| `DOCKER_SCAN_SUBNET` / `DOCKER_CLAMAV_UPDATE_SUBNET` | `172.30.82.0/24` / `172.30.83.0/24` | pevné podsítě (nesmí kolidovat s MAN) |
| `NOTIFY_SECURITY_RECIPIENTS` | – | příjemci avíza o nálezu (stejní jako u změn účtů) |

Bez proměnné v `.env` (appsettings / `Antivirus__*`): `RetrySeconds=60`, `MaxTimeouts=3`, `ConnectTimeoutSeconds=5`,
`MaxFileSizeMb=4000`, `ZipMaxUncompressedMb=4000`, `ZipMaxEntries=10000`, `ZipMaxDepth=8`, `DatabaseMaxAgeHours=48`.

## 4. Provoz

```bash
# server jako vyvojar, v /opt/pcr-mmch-prod/deploy
dc() { docker compose -p pcr-mmch "$@"; }
dc ps clamav                                   # musí být healthy
dc run --rm --no-deps app antivirus-test       # verze, stáří databáze, EICAR = nález, čistá data = OK (exit 0)
dc logs --tail 50 clamav                       # freshclam / clamd
```

`antivirus-test` vytvoří testovací řetězec EICAR jen v paměti a pošle ho clamd; nic neukládá a nepotřebuje databázi.
Exit kódy: 0 = funguje, 2 = antivir vypnutý, 7 = clamd nedostupný, 8 = nečekaný výsledek.

### Nález (avízo „Zachycen zavirovaný nebo podezřelý soubor“)

1. Avízo jde na `NOTIFY_SECURITY_RECIPIENTS`; obsahuje nález, ID přílohy, SHA-256, velikost, uživatele PČR a číslo
   předání – **ne** název souboru ani údaje o přestupci.
2. Soubor je přesunutý do `DATA_DIR/quarantine/<id>` (nikomu v aplikaci nepřístupný), vedle něj `<id>.json` s popisem.
   Audit: „Antivir: nález, karanténa“.
3. PČR vidí u souboru „Zavirovaný“ s popisem, případ nejde odeslat; soubor odebere a nahraje čistou verzi.
   Odebráním se smaže jen záznam – soubor v karanténě zůstává pro správce.
4. Správce posoudí nález s bezpečnostním manažerem (falešná shoda / skutečný malware, informovat PČR). Soubor
   v karanténě **neotvírat** na běžné stanici. Smazat ho může root na serveru:
   ```bash
   # server jako root – až po rozhodnutí bezpečnostního manažera
   ls -l /srv/pcr-mmch/data/quarantine/
   rm /srv/pcr-mmch/data/quarantine/<id> /srv/pcr-mmch/data/quarantine/<id>.json
   ```
   Skartace případu soubor v karanténě smaže automaticky spolu s ostatními soubory případu.

### clamd nedostupný

Přehled správce: „Antivir (clamd) neodpovídá“. Nové soubory čekají ve stavu „Kontroluje se“ (PČR nemůže odeslat,
MMCH stáhnout nové soubory). Řešení: `dc ps clamav`, `dc logs clamav` (paměť, databáze), `dc up -d clamav`.
Po obnovení se fronta zpracuje sama. Soubory „Chyba kontroly“ vrátí do fronty tlačítko
„Znovu zkontrolovat soubory s chybou kontroly“ v přehledu správce (audit „Antivir: nová kontrola“).

### Dočasné vypnutí antiviru

`CLAMAV_ENABLED=false` a `dc up -d app` – nové soubory budou „Nekontrolováno“ a půjdou odeslat i stáhnout. Jen
v nouzi a po dohodě s bezpečnostním manažerem; po opětovném zapnutí se tyto soubory automaticky zkontrolují.

### Návrat na 0.11.x

Jen **obnovou zálohy z doby před nasazením 0.12.0** (OPERATIONS.md → Aktualizace aplikace). Verze 0.11.x nezná stav
kontroly ani karanténu – vydala by i soubor, který antivir zachytil, a nepoznala by ZIP. Samotná výměna image zpět nestačí.

## 5. Omezení

- ClamAV je signaturový antivir s heuristikami – nenahrazuje antivir na stanicích MMCH, které soubory otevírají.
- Šifrovaný archiv se vždy blokuje (obsah nejde zkontrolovat); PČR musí poslat nešifrovaný ZIP.
- Kontrola velkých souborů trvá (4 GB řádově minuty); PČR do té doby vidí „Kontroluje se“ (stránka se obnovuje sama).
