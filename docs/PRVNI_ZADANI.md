# První zadání pro Claude Code na serveru

Vlož do Claude Code (server, účet vyvojar, v adresáři projektu) tento text:

---

Přečti CLAUDE.md, docs/PCR_MMCH_PREDANI_DO_CLAUDE.md a prohlédni si vizuální prototyp v docs/prototyp/.

1. Ověř prostředí: `id`, `docker version`, `docker compose version`, `docker ps -a`, `df -h /`, `ls -ld /opt/pcr-mmch /srv/pcr-mmch`, `ss -ltn`. Nic neměň, jen shrň stav a napiš, co musím spustit jako root.
2. Projdi rozpracovaný kód v src/PcrMmch.Web a navrhni, co ponechat a co upravit.
3. Pak dokonči kostru podle CLAUDE.md bod 7, kroky 2 a 3: Program.cs, Identity a role, první migrace, příkazy migrate/create-admin/healthcheck, layout podle prototypu, Dockerfile a docker-compose. Spusť to lokálně na syntetických datech a ukaž mi výsledky testů.
4. Commituj po menších krocích. Na GitHub pushni až po mém potvrzení.

---
