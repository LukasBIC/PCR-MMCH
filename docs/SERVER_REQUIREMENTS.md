# Požadavky na server

Stav ověřený 14. 12. 2026 na `policie.chomutov.cz` (10.0.19.4) je uveden u každého bodu. Hodnoty označené
„předběžně“ závisí na otevřených otázkách (docs/OTEVRENE_OTAZKY.md).

## Hardware a operační systém

| Položka | Minimum | Doporučeno | Ověřeno 14. 12. 2026 |
|---|---|---|---|
| Architektura | x86_64 | x86_64 | x86_64 |
| OS | Linux s Docker Engine | Debian 13 | Debian 13 |
| CPU | 2 vCPU | 4 vCPU (souběžné uploady a výpočet SHA-256) | neověřeno |
| RAM | 4 GiB, **s antivirem 6 GiB** | 8 GiB | 7,8 GiB (18. 12. 2026: 6,2 GiB volných před nasazením ClamAV) |
| Disk | viz výpočet níže | samostatný oddíl/LV pro `/srv` | ~110 GB volno na `/` (společný s `/opt` a `/srv`) |
| Čas | synchronizace NTP | NTP/chrony | neověřeno – čas je v auditu a protokolech |

Paměť: ve vývojovém prostředí v klidu aplikace ~85 MiB a PostgreSQL ~40 MiB (změřeno 14. 12. 2026,
`docker stats`). Upload se streamuje na disk po blocích, takže velikost videa paměť neovlivňuje; spotřebu při
souběžném provozu je potřeba změřit při pilotním provozu.

**Antivir ClamAV (od 0.12.0)** je největší spotřebitel paměti: clamd drží virovou databázi v RAM – změřeno ~950 MiB
v klidu s plnou databází (18. 12. 2026), při kontrole velkých archivů a aktualizaci víc. **Počítejte s 2–3 GB RAM
jen pro ClamAV**; kontejner má limit `CLAMAV_MEM_LIMIT=3g`. Kontrola zatěžuje CPU (1,5 GB souboru ~1 min jednoho jádra),
`MaxThreads 4` v `deploy/clamav/clamd.conf`. Disk: virová databáze ~350 MB (volume `clamav-db`), dočasné soubory clamd
při kontrole archivu až velikost souboru (4 GB) uvnitř kontejneru. Podrobnosti: docs/ANTIVIR.md.

## Disk

Vše trvalé leží v `/srv/pcr-mmch` (DB, soubory, protokoly, klíče, dočasné uploady). Dočasný adresář
uploadů `/data/tmp` musí být na **stejném souborovém systému** jako `/data/files` (atomický přesun) – je to
zajištěno tím, že oba jsou v `DATA_DIR`.

Odhad potřebného místa (předběžně – chybí údaje o počtu a velikosti videí, otázka 6):

```
videa      = průměrná velikost případu × počet případů za rok × doba uchování (roky)
rezerva    = Storage:MinFreeSpaceMb (5 GB) + souběžné uploady × max. soubor (4 GB)
zálohy     = (videa + DB) × počet místních záloh, pokud jsou na stejném disku (/srv/pcr-mmch/backups)
celkem     = videa + rezerva + zálohy + DB (stovky MB) + logy (max. 2 × 10 × 20 MB)
             + antivir: databáze ~350 MB + dočasné soubory kontroly (až 4 GB, Docker data /var/lib/docker)
```

Příklad: 300 případů ročně × 2 GB × 5 let = 3 TB – to by výrazně překročilo dnešních 110 GB. Před ostrým
provozem je nutné doplnit odhad a podle něj samostatný datový oddíl.

Aplikace odmítne upload (HTTP 507), pokud by po něm zbylo méně než `Storage:MinFreeSpaceMb`; volné místo
ukazuje přehled administrátora a `/health/ready` hlásí `Degraded` pod limitem.

## Software

| Položka | Požadavek | Ověřeno 14. 12. 2026 |
|---|---|---|
| Docker Engine | ≥ 24 | 29.10.0 |
| Docker Compose | v2 ≥ 2.20 (`up --wait`) | v5.8.0 |
| Git | pro sestavení image z repozitáře | 2.47 |
| Apache httpd | reverzní proxy s HTTPS: `mod_ssl`, `mod_proxy`, `mod_proxy_http`, `mod_headers` | 2.4.71 na :80, moduly nezapnuté; návrh `deploy/apache/pcr-mmch.conf.example` |
| .NET SDK na hostiteli | **není potřeba** (sestavení i vývoj v kontejnerech) | není instalováno |

Image: `mcr.microsoft.com/dotnet/aspnet:10.0` (běh), `mcr.microsoft.com/dotnet/sdk:10.0` (sestavení),
`postgres:17`, `clamav/clamav:stable` (1.5.5) – všechny připnuté na digest (Dockerfile, `docker-compose.yml`, `scripts/`).
Aplikace nepotřebuje přístup k internetu (žádné CDN, fonty ani cloudové služby). Internet (mcr.microsoft.com,
Docker Hub, nuget.org) je potřeba při **sestavení** image a jedinou výjimkou za běhu je **aktualizace virové databáze**
(freshclam → `database.clamav.net:443`), viz Síť.

## Síť

| Směr | Port | Účel | Stav |
|---|---|---|---|
| klienti PČR a MMCH → server | 443/tcp | Apache HTTPS | otázka 9 (firewall, MAN) |
| Apache → aplikace | 127.0.0.1:8080 | reverzní proxy (jen loopback) | navrženo |
| aplikace → SMTP | podle `SMTP_HOST/PORT` | avíza | otázka 4 |
| aplikace → clamd | 3310/tcp jen v interní Docker síti `scan` | antivirová kontrola; nepublikuje se | 0.12.0 |
| clamav (freshclam) → internet | 443/tcp na `database.clamav.net` (CDN, IP se mění) | aktualizace virové databáze | ověřeno 18. 12. 2026 – funguje bez úpravy firewallu; alternativa privátní mirror (docs/ANTIVIR.md) |
| PostgreSQL | žádný | jen interní Docker síť, nepublikuje se | splněno |
| monitoring → server | 10050/tcp | Zabbix agent2 (už běží) | – |

Docker síť aplikace má pevnou podsíť `DOCKER_SUBNET` (výchozí 172.30.80.0/24, brána .1); hlavičky
`X-Forwarded-*` se přijímají jen z brány. Podsíť se nesmí překrývat s LAN (10.0.19.0/24) ani s MAN. Totéž platí pro
sítě antiviru `DOCKER_SCAN_SUBNET` (172.30.82.0/24, interní) a `DOCKER_CLAMAV_UPDATE_SUBNET` (172.30.83.0/24).

## Certifikát a DNS

- DNS jméno pro klienty (produkce: `zaznamy-pcr.chomutov.cz`, dřívější `policie.chomutov.cz` jen přesměrovává) a odpovídající
  certifikát (otázka 5). Jméno musí být v `APP_ALLOWED_HOSTS`.

## Účty a adresáře

- `vyvojar` (uid 1001) ve skupině `docker` – tím má fakticky práva roota; žádné plošné sudo.
- `/opt/pcr-mmch` – repozitář a konfigurace (vyvojar, 0750), `deploy/.env` 0600.
- `/srv/pcr-mmch/postgres` (uid 999, 0700), `/srv/pcr-mmch/data` (uid 1654, 0750),
  `/srv/pcr-mmch/backups` (root, 0700) – viz docs/DEPLOYMENT.md.

## Klienti

- Aktuální Chrome, Edge nebo Firefox; JavaScript zapnutý (nahrávání videí s průběhem).
- Přehrávání v prohlížeči: MP4 (H.264/AAC), MOV podle kodeku; AVI a MKV jen ke stažení.
