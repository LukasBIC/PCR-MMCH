# PČR → MMCH: předávání videozáznamů

Webová aplikace (ASP.NET Core .NET 10, Razor Pages, PostgreSQL 17) pro předávání videozáznamů z Policie ČR
na Magistrát města Chomutova přes síť MAN. Zadání a pravidla: [CLAUDE.md](CLAUDE.md).

## Stav

Hotová kostra: Identity a role (Admin/Pcr/Mmch), přihlášení s lockoutem a povinnou změnou dočasného hesla,
audit chráněný triggerem, první migrace, CLI příkazy, healthchecky, layout podle prototypu, Docker a testy.
Průvodce založením případu pro PČR (údaje → videa → kontrola) s pravidly viditelnosti a zamčením po odeslání.
Streamovaný upload videí (průběh, SHA-256, kontrola typu podle obsahu, limity, úklid přerušených uploadů).
Odeslání na MMCH: zámek řádku + unikátní index proti duplicitě, číslo předání ze sekvence, neměnný JSON snímek,
PDF protokol (SHA-256), e-mailové avízo bez osobních údajů přes trvalou frontu s opakováním.
Část MMCH: přehled, přijaté případy s vyhledáváním (ČJ, číslo předání, eSPIS…), detail, přehrání (Range)
a stažení originálu přes kontrolovaný endpoint s auditem, potvrzení převzetí, interní evidence (eSPIS, poznámka).
Administrace: uživatelé a role (založení s dočasným heslem, reset hesla, odblokování, deaktivace),
auditní log s filtry, skartační přehled (počty, poslední běh úlohy, pozastavení), automatická skartace podle data skartace (výchozí dry-run), fronta avíz
a provozní stav. Administrátor nemá přístup k obsahu případů.

## Vývoj (server jako vyvojar, v /opt/pcr-mmch)

Na hostiteli není .NET SDK; vše běží v kontejnerech. Produkce má běžet ze samostatného klonu `/opt/pcr-mmch-prod`
(docs/ODDELENI_PRODUKCE.md); souběžnou práci na jiné větvi umožní `git worktree` (např. `/home/vyvojar/pcr-mmch-dev`).

```bash
scripts/dotnet.sh build PcrMmch.slnx                 # sestavení v SDK kontejneru
scripts/test.sh                                      # testy proti dočasnému PostgreSQL 17
scripts/dotnet.sh tool run dotnet-ef migrations add Nazev -p src/PcrMmch.Web -o Data/Migrations

cd deploy
docker compose -p pcr-mmch-dev -f docker-compose.dev.yml up -d --build   # app 127.0.0.1:8081, Mailpit 127.0.0.1:8025
docker compose -p pcr-mmch-dev -f docker-compose.dev.yml run --rm app create-admin --username admin.dev
docker compose -p pcr-mmch-dev -f docker-compose.dev.yml run --rm app create-user --username pcr.dev --role Pcr
docker compose -p pcr-mmch-dev -f docker-compose.dev.yml stop
```

Z notebooku přes SSH tunel: `ssh -L 8081:127.0.0.1:8081 -L 8025:127.0.0.1:8025 vyvojar@policie.chomutov.cz`.
Vývojové prostředí je samostatný Compose projekt `pcr-mmch-dev` s vlastními volumy. **Pouze syntetická data.**

## CLI příkazy (místo webového serveru)

| Příkaz | Účel |
|---|---|
| `migrate` | aplikuje migrace (pod `ConnectionStrings:Owner`), nastaví aplikační DB roli (`Database:AppRole`) a založí role uživatelů; při startu se migrace nespouští |
| `create-admin --username X [--name ..] [--email ..]` | administrátor s náhodným dočasným heslem (vypíše se jednou) |
| `create-user --username X --role Pcr\|Mmch` | provizorní zakládání uživatelů, než bude správa v UI |
| `healthcheck` | pro Docker HEALTHCHECK (GET /health/ready) |

## Dokumentace

| Dokument | Obsah |
|---|---|
| [docs/PREHLED_SYSTEMU.md](docs/PREHLED_SYSTEMU.md) | přehled, architektura, toky dat, role a oprávnění |
| [docs/PROVOZNI_PRIRUCKA.md](docs/PROVOZNI_PRIRUCKA.md) | provoz: adresáře, nasazení, aktualizace, rollback, zálohy, skartace, pečeť, certifikáty, SMTP, logy, monitoring, problémy |
| [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md), [docs/OPERATIONS.md](docs/OPERATIONS.md) | podrobné nasazení (Apache) a provoz aplikace |
| [docs/BACKUP_RESTORE.md](docs/BACKUP_RESTORE.md), [docs/PECET.md](docs/PECET.md) | zálohy a obnova, elektronická pečeť |
| [docs/SERVER_REQUIREMENTS.md](docs/SERVER_REQUIREMENTS.md), [docs/ODDELENI_PRODUKCE.md](docs/ODDELENI_PRODUKCE.md) | požadavky na server, oddělení produkce |
| [docs/BEZPECNOST.md](docs/BEZPECNOST.md) | ZoKB/GDPR opatření, hesla, audit, šifrování, síť, osobní údaje a retence |
| [docs/KONFIGURACE.md](docs/KONFIGURACE.md) | všechny proměnné `deploy/.env` |
| [docs/PRIPOJENI_PCR.md](docs/PRIPOJENI_PCR.md) | požadavky na připojení PČR (síť, hosts, `ca-root.cer`, účty) |
| [docs/NAVODY.md](docs/NAVODY.md) | nápověda a PDF návody pro role (`src/PcrMmch.Web/Help/*.pdf`) |
| [docs/TESTOVACI_PROTOKOL.md](docs/TESTOVACI_PROTOKOL.md), [docs/VYSLEDKY_TESTU.md](docs/VYSLEDKY_TESTU.md) | akceptační test (k tisku), výsledky automatických, E2E a bezpečnostních testů |
| [docs/LICENCE_A_SBOM.md](docs/LICENCE_A_SBOM.md) | licence knihoven, SBOM |
| [CHANGELOG.md](CHANGELOG.md), [docs/OTEVRENE_OTAZKY.md](docs/OTEVRENE_OTAZKY.md) | historie verzí, otevřené body |

PDF verze dokumentace: `deploy/tools/dokumentace/build.sh` (výstup `docs/pdf/`, není v Gitu).
End-to-end test se snímky: `deploy/tools/e2e/run.sh` (výstup `tests/TestResults/e2e/`).
