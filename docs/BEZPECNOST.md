# Bezpečnostní dokumentace

Verze aplikace **0.11.2**, stav k 16. 12. 2026. Dokument popisuje technická a organizační opatření aplikace
Předávání videozáznamů (PČR → MMCH) pro posouzení podle předpisů o kybernetické bezpečnosti (ZoKB) a ochraně
osobních údajů (GDPR). Zařazení systému, režim povinností a právní hodnocení musí potvrdit manažer kybernetické
bezpečnosti a pověřenec pro ochranu osobních údajů MMCH – dokument je technický podklad, ne právní posudek.

## 1. Shrnutí

| Oblast | Opatření | Stav |
|---|---|---|
| Řízení přístupu | role Pcr / Mmch / Admin, skupiny MMCH, útvary PČR (od 0.12.1, `ACCESS_PCR_VISIBILITY=Unit`), kontrola na serveru u každé stránky a souboru | zavedeno, pokryto testy (přístupová matice, viditelnost útvaru) a E2E |
| Autentizace | jméno + heslo, pravidla hesel, lockout, limit pokusů z IP, povinná změna dočasného hesla | zavedeno |
| Audit | všechny bezpečnostně významné úkony, tabulka chráněná triggerem, export CSV | zavedeno |
| Integrita | SHA-256 videí a protokolů, neměnný snímek předání, trigger proti změně předání, pečeť PAdES | zavedeno (pečeť podle konfigurace) |
| Důvěrnost v přenosu | HTTPS TLS 1.2/1.3 (Apache), HTTP jen na loopbacku | zavedeno |
| Důvěrnost v úložišti | práva souborů, oddělení kontejnerů, bez veřejných URL | zavedeno; **šifrování disku a záloh není** (otevřený bod) |
| Minimalizace | avíza bez osobních údajů, logy bez hesel a údajů o přestupcích | zavedeno |
| Retence | datum skartace, automatická skartace (dry-run do schválení), anonymizace účtů | zavedeno, zapnutí výmazu čeká na schválení |
| Zranitelnosti | připnuté image, kontrola NuGet a skenování image | provedeno 16. 12. 2026 (viz kap. 10) |
| Antivir | ClamAV (clamd) na každý nahraný soubor včetně obsahu ZIP, kontrola archivu v aplikaci (šifrování, bomba), karanténa, avízo; nezkontrolovaný soubor nejde odeslat ani stáhnout | zavedeno v 0.12.0 (docs/ANTIVIR.md) |

## 2. Právní rámec (orientačně)

- **Kybernetická bezpečnost:** zákon č. 264/2025 Sb., o kybernetické bezpečnosti, a prováděcí vyhlášky. Pravidla hesel
  v aplikaci vycházejí z požadavků vyhlášky č. 82/2018 Sb. (délka, složitost, historie), které nástupnické předpisy
  přebírají. Zda systém spadá pod regulovanou službu MMCH a v jakém režimu, určí manažer kybernetické bezpečnosti.
- **Osobní údaje:** nařízení (EU) 2016/679 (GDPR) a zákon č. 110/2019 Sb. MMCH zpracovává údaje jako správní orgán
  pro řízení o přestupku (zákon č. 250/2016 Sb.); PČR předává podklady podle svých zákonných oprávnění. Text
  „Účel a právní základ“ v protokolu je konfigurovatelný (`PROTOCOL_PURPOSE`).
- Záznamy o činnostech zpracování, posouzení vlivu (DPIA) a smlouva/dohoda o předávání mezi PČR a MMCH nejsou
  předmětem dodávky aplikace – doporučeno doplnit (OTEVRENE_OTAZKY.md).

## 3. Identity, hesla a relace

| Pravidlo | Hodnota |
|---|---|
| Účty | jen interní databáze aplikace (ASP.NET Core Identity), zakládá administrátor; první administrátor CLI `create-admin` |
| Úložiště hesel | hash PBKDF2 (ASP.NET Core Identity v3, HMAC-SHA512, 100 000 iterací, sůl) – hesla se nikde neukládají v čitelné podobě |
| Pravidla hesla | min. 12 znaků, 3 ze 4 skupin znaků, nesmí obsahovat login ani části jména, nesmí se opakovat posledních 5 hesel |
| Dočasná hesla | náhodná, zobrazí se jednou, povinná změna při prvním přihlášení; po resetu se ukončí relace uživatele |
| Lockout | 5 neúspěšných pokusů → 15 min; ruční odblokování administrátorem |
| Limit z IP | 20 pokusů / 60 s, pak HTTP 429 a audit |
| Relace | cookie `HttpOnly`, `SameSite=Strict`, `Secure` (za HTTPS), nečinnost 30 min, absolutně 10 h; změna hesla/role ukončí ostatní relace do 1 min |
| Ochrana formulářů | antiforgery token u všech formulářů a uploadu |
| Neexistující účet | stejná doba odpovědi, zadané jméno se neukládá |
| Smazání účtu | bez vazeb úplně; s vazbami anonymizace (login `smazany-…`, bez e-mailu, hesla, skupin, trvale zablokovaný) |
| Bezpečnostní avíza | založení účtu, reset hesla, změna role, smazání → e-mail `NOTIFY_SECURITY_RECIPIENTS`; změna hesla → e-mail uživateli |
| Administrátoři | aspoň jeden aktivní; nelze vyřadit sám sebe; administrátor nevidí obsah případů |

Vícefaktorové ověření (MFA) aplikace nemá. Kompenzace: přístup jen ze sítě MAN/LAN, lockout, bezpečnostní avíza.
Pokud ho bude ZoKB pro tento systém vyžadovat, je to otevřený bod.

## 4. Audit

- Zapisuje se: přihlášení (úspěch/neúspěch, lockout, limit), odhlášení, změna hesla, správa uživatelů (založení,
  změna role/skupin, reset, odblokování, deaktivace, smazání/anonymizace), založení a úprava případu, upload,
  odeslání, zobrazení detailu, přehrání a stažení videa, stažení protokolu, převzetí, změny evidence MMCH, druhu
  a data skartace, pozastavení a provedení skartace, odepřený přístup, export auditu.
- Položky: čas, uživatel (ID a login), akce, objekt (případ, číslo předání), detail, IP adresa, výsledek.
- Tabulka `audit_events` je chráněná triggerem proti `UPDATE` a `DELETE`; aplikační DB role má jen `SELECT/INSERT`.
  Ani skartace audit nemaže (přidá záznam „Skartace provedena“ bez osobních údajů o přestupci).
- Prohlížení, filtr, export CSV (ochrana proti CSV injection) a tisk: jen role Admin; export se sám audituje.
- Doba uchování auditu není stanovená (záznamy se nemažou) – otevřený bod.

## 5. Šifrování

| Kde | Stav |
|---|---|
| Prohlížeč ↔ Apache | TLS 1.2 a 1.3 (ECDHE, AES-GCM, ChaCha20), TLS 1.0/1.1 odmítnuto (ověřeno 16. 12. 2026) |
| Apache ↔ aplikace | HTTP na `127.0.0.1` (nepřekračuje hranici hostitele) |
| Aplikace ↔ PostgreSQL | interní Docker síť na stejném hostiteli, bez TLS |
| Aplikace ↔ SMTP | `SMTP_SECURITY=StartTls` (výchozí) nebo `SslOnConnect` |
| Aplikace ↔ TSA | HTTPS (přihlašovací údaje se posílají jen přes `https://`) |
| Data na disku (DB, videa, protokoly) | **nešifrováno aplikací**; ochrana právy souborů a přístupem k serveru. Doporučeno šifrování svazku `/srv` (LUKS) – otevřený bod |
| Zálohy | soubory 0600 v adresáři 0700; kopie mimo server musí být šifrované (zatím nezřízeno) |
| Klíče Data Protection (`/data/keys`) | 0700, nešifrované (log „No XML encryptor configured“) – otevřený bod |
| Certifikát pečeti | PKCS#12 chráněný heslem, soubor 0400 uid 1654, heslo jen v `.env` |
| Integrita | SHA-256 všech videí a protokolů (kontrola při stažení protokolu a `verify-storage`), pečeť PAdES s časovým razítkem |

## 6. Síťová pravidla

| Směr | Port | Pravidlo |
|---|---|---|
| Klienti PČR (MAN) a MMCH (LAN) → server | 443/tcp | povolit jen ze sítí klientů (otevřený bod 9 – firewall neověřen) |
| Klienti → server | 80/tcp | jen přesměrování na HTTPS; lze zakázat, pokud klienti používají `https://` |
| Aplikace | 127.0.0.1:8080 | jen loopback, z jiných stanic nedostupné |
| PostgreSQL | – | nepublikováno, jen interní síť Dockeru |
| `/health/*` | 443 | Apache `Require local` – zvenku 403 |
| Server → SMTP | podle `SMTP_PORT` | odchozí na poštovní server MMCH |
| Server → TSA | 443/80 | odchozí jen pokud je zapnuté časové razítko |
| Server → internet | – | za běhu není potřeba; při sestavení image mcr.microsoft.com, Docker Hub, nuget.org (případně jen na vývojovém stroji) |
| Správa | 22/tcp (SSH) | jen ze sítě správců |
| Monitoring | 10050/tcp | Zabbix server → agent |

- Docker síť má pevnou podsíť `DOCKER_SUBNET` (172.30.80.0/24); hlavičky `X-Forwarded-*` aplikace přijímá jen z brány
  této sítě, Apache hlavičky od klienta zahazuje.
- HTTP hlavičky aplikace: CSP bez inline skriptů a stylů, `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`,
  `Referrer-Policy: no-referrer`, `Permissions-Policy`, `Cross-Origin-Opener-Policy`, `Cache-Control: no-store`.
- Soubory nejsou dostupné přes statické URL; videa a protokoly jen přes kontrolované endpointy s auditem.

## 7. Kontejnery a server

- Aplikace jako neprivilegovaný uživatel (uid 1654), DB jako uid 999; oba s read-only kořenovým souborovým systémem,
  `cap_drop: ALL`, `no-new-privileges`. Zapisovatelné jen `/data` (resp. datový adresář DB) a tmpfs.
- Tři DB role: vlastník schématu jen pro migrace a zálohy, aplikační role bez vlastnictví (nemůže vypnout triggery),
  skartační role jako jediná smí mazat odeslaná data.
- Image jsou verzované podle git revize; základní image a PostgreSQL připnuté digestem.
- Členství ve skupině `docker` = práva roota; mají ho jen správci. Žádné plošné `sudo` bez hesla, `docker.sock`
  není obecně zapisovatelný.
- Tajemství jen v `deploy/.env` (0600), nikdy v Gitu ani v logu. `.env.example` neobsahuje skutečné hodnoty.

## 8. Osobní údaje a jejich retence

| Subjekt | Údaje | Kde | Kdo vidí | Retence |
|---|---|---|---|---|
| Přestupce | příjmení, jméno, datum narození | `cases`, snímek v `handovers`, PDF protokol | PČR (autor), MMCH (skupina) | do data skartace (odeslání + 3 roky, MMCH může změnit), pak výmaz; v zálohách do jejich expirace |
| Přestupce a další osoby na záznamu | obraz (a zvuk) ve videu | `files/` | jen MMCH (po odeslání), PČR před odesláním | dtto |
| Přestupce | popis případu, interní poznámka MMCH | `cases`, `mmch_case_info` | PČR / MMCH | dtto |
| Pracovníci PČR | jméno, login, e-mail, útvar, služební číslo, telefon | `users`, protokol (předávající) | administrátor; v protokolu MMCH | účet do smazání/anonymizace; v protokolu do skartace případu |
| Pracovníci MMCH | jméno, login, e-mail, skupiny | `users` | administrátor; jméno přebírajícího v případu | dtto |
| Všichni uživatelé | login, IP adresa, čas a úkon | `audit_events` | administrátor | **nestanoveno** (audit se nemaže) |
| Přestupce, předávající (PČR) | celý PDF protokol (jméno, datum narození, ČJ, popis, předávající) | e-mail do podatelny (0.13.0, jen je-li zapnuto), poštovní server, spisová služba | podatelna / spisová služba MMCH | podle spisového a skartačního řádu MMCH – **výmaz v aplikaci e-mail ani záznam ve spisové službě nemaže** |
| Všichni uživatelé | e-mailová adresa, text avíza | `outbox_emails` | administrátor (fronta avíz) | fronta se nečistí (avíza neobsahují údaje o přestupci) – doporučeno stanovit |
| Všichni uživatelé | hash hesla, historie hashů | `users`, `password_history` | nikdo | do změny / smazání účtu |
| Návštěvníci | IP, čas, URL bez query stringu | log Apache | správce serveru | podle logrotate (výchozí Debian 14 dní) |
| – | logy kontejnerů (loginy, ID případů) | Docker | správce serveru | rotace 10 × 20 MB |

Minimalizace: avízo neobsahuje jméno přestupce, ČJ, název případu ani video (výjimka: e-mail do podatelny, viz níže); logy neobsahují údaje o přestupcích ani
původní názvy souborů; přístupový log je bez vyhledávacích dotazů. Testy, E2E a návody používají jen syntetická data.

**Podatelna (0.13.0, výchozí stav vypnuto):** po zapnutí administrátorem odchází zapečetěný PDF protokol s osobními údaji
přestupce e-mailem (`SMTP_HOST`, port 25) na adresu podatelny. Přenos v MAN je chráněn jen tím, co podporuje SMTP server
(`SMTP_SECURITY`; bez STARTTLS jde zpráva nešifrovaně) – před zapnutím ověřit u správce pošty, že spojení zůstává v interní síti
a podatelna je oprávněným příjemcem. Videa ani ZIP se neposílají. Zapnutí, adresa a výsledek každého pokusu jsou v auditu;
administrátor vidí ve frontě jen číslo předání (předmět bez ČJ), ne obsah protokolu.

Práva subjektů (přístup, výmaz, oprava) se vyřizují mimo aplikaci podle postupů MMCH; aplikace umožňuje dohledat
případ podle jména (MMCH) a opravu údajů jen u rozpracovaného případu (PČR). Odeslaný snímek a protokol jsou neměnné.

## 9. Kontinuita a obnova

Zálohy, obnova a jejich ověření: BACKUP_RESTORE.md. Kopie mimo server, RTO/RPO a test obnovy na jiném serveru jsou
otevřené (otázka 7).

## 10. Výsledky bezpečnostní kontroly 16. 12. 2026 (verze 0.11.1, image `pcr-mmch:git-d641c85b723f`)

| Kontrola | Výsledek |
|---|---|
| `dotnet list package --vulnerable --include-transitive` | žádný známý zranitelný balíček (aplikace i testy) |
| Trivy (sken image, OS balíčky Ubuntu 24.04 + .NET) | 0 CRITICAL, **2 HIGH** (glibc CVE-2026-136270, `libc6`/`libc-bin` 2.39-0ubuntu8.12, opraveno v 8.13), 63 MEDIUM, 5 LOW; 27 nálezů má opravu v novějším základním image; v knihovnách aplikace nic |
| Trivy – tajemství v image | nic nenalezeno |
| HTTPS (zaznamy-pcr.chomutov.cz) | TLS 1.0/1.1 odmítnuto, 1.2/1.3 OK; HTTP → 301 HTTPS; staré jméno → 301; bezpečnostní hlavičky aplikace procházejí; cookie `secure; samesite=strict; httponly` |
| Zjištění HTTPS | **chybí `Strict-Transport-Security`** (HSTS vypnuté kvůli dřívějšímu self-signed certifikátu); odpověď obsahuje `Server: Kestrel`; řetězec certifikátu nešlo ze serveru ověřit (kořenová CA není v úložišti serveru) |
| E2E kontrola oprávnění | přímé URL videa: PČR, admin i nepřihlášený → přesměrování, MMCH → 200; PČR nevidí detail ani evidenci MMCH; zamčení po odeslání; souběžné dvojí odeslání → jediné předání |

Řešení ve verzi **0.11.3**:

1. ~~Obnovit digest základního image~~ – nový digest `dotnet/aspnet:10.0` a `dotnet/sdk:10.0` (glibc 2.39-0ubuntu8.13), výsledek skenu v VYSLEDKY_TESTU.md.
2. ~~Zapnout HSTS~~ – `Strict-Transport-Security: max-age=86400` v `pcr-mmch.conf` (certifikát z AD CS); po ověření u klientů zvýšit.
3. ~~Hlavička `Server: Kestrel`~~ – aplikace ji neposílá. Apache doplní vlastní `Server: Apache…`; zkrácení přes `ServerTokens Prod` je globální nastavení serveru (správce).

Zbývající doporučení:

- Nainstalovat kořenovou CA `SMCH-INT-CA` do úložiště serveru (monitoring certifikátu, kontroly `curl` bez `-k`).
- Šifrování svazku `/srv` a záloh mimo server, rozhodnutí o retenci auditu a fronty avíz, postup při nálezu antiviru
  (kdo posuzuje karanténu, informování PČR).
