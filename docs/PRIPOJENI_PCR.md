# Požadavky na připojení PČR

Podklad pro IT Policie ČR a pro správce sítě MAN. Verze aplikace **0.11.2**, stav k 16. 12. 2026.

## 1. Shrnutí

| Položka | Hodnota |
|---|---|
| Adresa aplikace | **https://zaznamy-pcr.chomutov.cz** |
| IP adresa serveru | 10.0.19.4 (síť MAN / LAN MMCH) |
| Protokol, port | HTTPS, **443/tcp** (port 80 jen přesměruje na HTTPS) |
| Certifikát serveru | vydaný interní certifikační autoritou města **SMCH-INT-CA** (soubor `ca-root.cer`) |
| Klient | aktuální Microsoft Edge, Google Chrome nebo Mozilla Firefox, zapnutý JavaScript |
| Účty | zakládá administrátor aplikace (OIT MMCH) na žádost PČR |
| Dřívější adresa | `https://policie.chomutov.cz` – automaticky přesměruje na novou |

## 2. Síť

1. Ze stanic PČR (sítě, ze kterých se bude pracovat) musí být povolené spojení na **10.0.19.4:443/tcp** přes MAN.
   Jiné porty nejsou potřeba. Odchozí spojení ze serveru do sítě PČR se nenavazuje.
2. Pokud bude firewall MMCH omezovat přístup podle zdrojových adres, PČR sdělí rozsahy adres svých stanic
   (případně adresu NAT). Aplikace omezuje počet pokusů o přihlášení z jedné adresy (20 za minutu) – při společném NATu
   pro mnoho uživatelů to sdělte správci aplikace.
3. Propustnost: videa se nahrávají celá přes síť (jeden soubor až 4 GB, případ až 16 GB). Přenos 1 GB trvá při
   100 Mb/s přibližně 1,5 minuty, při 10 Mb/s přibližně 15 minut. Během nahrávání musí zůstat stránka otevřená.
4. Proxy server PČR (pokud se používá) musí adresu `zaznamy-pcr.chomutov.cz` vynechat z proxy, nebo propouštět
   velké požadavky `POST` a nečinnost spojení aspoň 5 minut. Nesmí obsah HTTPS rozbalovat (TLS inspekce) – jinak
   prohlížeč certifikát odmítne nebo upload selže.

Ověření z klientské stanice (PowerShell):

```powershell
Test-NetConnection zaznamy-pcr.chomutov.cz -Port 443      # TcpTestSucceeded : True
Resolve-DnsName zaznamy-pcr.chomutov.cz                   # 10.0.19.4
```

## 3. Překlad jména (DNS / hosts)

Doporučeno: záznam v DNS PČR (podmíněné přesměrování na DNS MMCH, nebo statický záznam A
`zaznamy-pcr.chomutov.cz → 10.0.19.4`).

Náhradní řešení na jednotlivých stanicích – řádek v souboru hosts (Windows: `C:\Windows\System32\drivers\etc\hosts`,
úprava jako správce):

```
10.0.19.4    zaznamy-pcr.chomutov.cz
```

Aplikace musí být otevírána **jménem**, ne IP adresou (certifikát a nastavení serveru jsou vázané na jméno).

## 4. Certifikát `ca-root.cer`

Server používá certifikát vydaný interní CA Statutárního města Chomutov:

| Položka | Hodnota |
|---|---|
| Kořenová CA | `CN=SMCH-INT-CA, O=STATUTARNI MESTO CHOMUTOV, C=CZ` |
| Certifikát serveru | `CN=zaznamy-pcr.chomutov.cz`, SAN `zaznamy-pcr.chomutov.cz`, `policie.chomutov.cz`; platnost do 14. 12. 2028 |
| Otisk SHA-256 certifikátu serveru | `7A:ED:42:FF:1E:D0:28:CF:42:9F:EA:EE:35:02:47:9F:61:4F:1E:9D:CB:21:78:DC:FA:95:EF:B0:68:AF:25:84` |
| Otisk SHA-256 kořenové CA | sdělí OIT MMCH spolu se souborem `ca-root.cer` (ověřte před importem) |

Soubor `ca-root.cer` předá OIT MMCH (není součástí tohoto balíku). **Před importem ověřte otisk** po telefonu nebo
jinou nezávislou cestou.

Import – doporučeno centrálně (skupinová politika domény PČR):
*Konfigurace počítače → Zásady → Nastavení systému Windows → Nastavení zabezpečení → Zásady veřejných klíčů →
Důvěryhodné kořenové certifikační autority → Importovat `ca-root.cer`*.

Ruční import na jedné stanici (správce): `certlm.msc` → *Důvěryhodné kořenové certifikační autority → Certifikáty →
Všechny úlohy → Importovat*, nebo v PowerShellu jako správce:

```powershell
Get-FileHash .\ca-root.cer -Algorithm SHA256              # porovnat s otiskem od OIT MMCH
Import-Certificate -FilePath .\ca-root.cer -CertStoreLocation Cert:\LocalMachine\Root
```

- Edge a Chrome používají úložiště Windows. **Firefox** má vlastní úložiště: buď zásada `ImportEnterpriseRoots`
  (`security.enterprise_roots.enabled = true`), nebo import v *Nastavení → Soukromí a zabezpečení → Certifikáty*.
- Po importu musí prohlížeč zobrazit zámek bez varování. Pokud se zobrazuje varování, aplikaci nepoužívejte
  a kontaktujte podporu (neklikejte na „pokračovat i tak“).
- Návod je i v nápovědě aplikace (dostupná bez přihlášení: odkaz pod přihlašovacím formulářem).

## 5. Uživatelské účty

1. Vedoucí útvaru PČR pošle správci aplikace (OIT MMCH) žádost o založení účtu pro každého uživatele:
   celé jméno, služební e-mail, útvar, služební číslo, telefon. Útvar, služební číslo a telefon se tisknou do
   předávacího protokolu jako údaje předávajícího.
2. Správce založí účet s rolí **PČR** a předá **dočasné heslo** bezpečnou cestou (osobně / telefonicky, ne společně
   s loginem v jednom e-mailu). Při prvním přihlášení si ho uživatel musí změnit.
3. Pravidla hesla: aspoň 12 znaků, 3 ze 4 skupin (malá, velká písmena, číslice, speciální znaky), bez loginu a jména,
   neopakovat posledních 5 hesel. Po 5 chybných pokusech se účet na 15 minut zablokuje.
4. Účty jsou osobní, nesdílejí se. Odchod nebo přeřazení pracovníka PČR ohlásí správci – účet se deaktivuje nebo smaže.
5. Uživatel PČR vidí své rozpracované a odeslané případy (podle nastavení `ACCESS_PCR_VISIBILITY`); po odeslání
   může číst údaje a protokol, **videa už ne**.

## 6. Kontrolní seznam před zahájením provozu

| # | Bod | Kdo | Splněno |
|---|---|---|---|
| 1 | Prostupnost 10.0.19.4:443 z pracovních stanic PČR (MAN, firewall PČR i MMCH) | IT PČR, správce MAN, OIT MMCH | ☐ |
| 2 | Překlad `zaznamy-pcr.chomutov.cz` na 10.0.19.4 (DNS nebo hosts) | IT PČR | ☐ |
| 3 | Kořenová CA `ca-root.cer` importovaná, otisk ověřen | IT PČR | ☐ |
| 4 | Výjimka v proxy / bez TLS inspekce | IT PČR | ☐ |
| 5 | Seznam uživatelů s údaji předán OIT MMCH | vedoucí útvaru PČR | ☐ |
| 6 | Účty založené, dočasná hesla předána | OIT MMCH | ☐ |
| 7 | Zkušební přihlášení a nahrání krátkého testovacího videa (bez osobních údajů) | uživatel PČR | ☐ |
| 8 | Akceptační test podle TESTOVACI_PROTOKOL.md | PČR a MMCH | ☐ |

## 7. Podpora

Kontakt na podporu je v nápovědě aplikace (ikona **?** a odkaz na přihlašovací stránce). Uživatelské návody PDF
(PČR, MMCH, administrátor) lze stáhnout po přihlášení ikonou vedle nápovědy.
