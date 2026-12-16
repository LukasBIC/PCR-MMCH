# Nápověda a obrázkové návody (PDF)

## Nápověda v aplikaci

- Stránka `/Napoveda`, ikona **?** v horní liště (odkaz rovnou na část role) a odkaz z přihlašovací stránky.
- Bez přihlášení (i s dočasným heslem) je vidět jen **přihlášení**, **časté dotazy** a **kontakt na podporu**.
  Přihlášený uživatel navíc vidí část své role (PČR / MMCH / administrátor) a odkaz na PDF návod své role.
- Obsah je statický (Razor, `Pages/Napoveda/Index.cshtml`). Názvy organizací, limity a formáty videí, časy odhlášení
  a zámku účtu se berou z konfigurace, takže nápověda platí i pro jiné město.
- Konfigurace (vše volitelné, v `deploy/.env`):

  | Proměnná | Význam |
  |---|---|
  | `HELP_SUPPORT_NAME`, `HELP_SUPPORT_EMAIL`, `HELP_SUPPORT_PHONE`, `HELP_SUPPORT_HOURS` | kontakt na podporu (vidí ho i nepřihlášení) |
  | `HELP_ROOT_CA_NAME` | název kořenové CA pro dotaz „certifikát“ |
  | `HELP_ROOT_CA_URL` | odkaz ke stažení certifikátu CA (jen `http`/`https`, jinak se nezobrazí) |
  | `HELP_ROOT_CA_FINGERPRINT` | otisk SHA-256 certifikátu CA k ověření před importem |
  | `HELP_GUIDES_PATH` | adresář s vlastními PDF návody v kontejneru (prázdné = návody přibalené v image) |

## PDF návody

- Tři návody: `navod-pcr.pdf`, `navod-mmch.pdf`, `navod-admin.pdf` (A4, česky): titulní strana s logem, verzí aplikace
  a datem, obsah, očíslované kroky se snímky obrazovek, místa ke kliknutí zvýrazněná oranžovým rámečkem
  (u více prvků s čísly, na která odkazuje text). Dočasná hesla jsou na snímcích zakrytá.
- Leží v `src/PcrMmch.Web/Help/` (mimo `wwwroot`), přibalí se do image a stahují se jen přes
  `/Napoveda/Navod/{pcr|mmch|admin}` – **jen přihlášený uživatel dané role**, ostatním 404. Odkaz je na stránce
  Nápověda a (od 0.11.1) jako ikona stažení vedle „?“ v horní liště. Stažený soubor se jmenuje
  `Navod-<zkratka role>-v<verze>.pdf` (např. `Navod-PCR-v0.11.1.pdf`, `Navod-MMCH-…`, `Navod-Admin-…`; zkratky z brandingu bez diakritiky).
- Aktuálnost hlídá test `HelpCurrencyTests`: nápověda ani návody nesmí zmiňovat zrušené funkce (rok skartace zadávaný PČR,
  potvrzení o převzetí jako nový dokument, „Obecný“ bez „a ostatní“, jedno pole pro jméno přestupce, důvod u změny data skartace).
  Po změně textů v `generate.mjs` návody přegenerujte.
- Snímky obsahují **výhradně syntetická data** (smyšlené osoby, ČJ `UKAZKA-…`, adresy `example.invalid`,
  ukázková videa vykreslená v prohlížeči).

### Přegenerování (jedním příkazem)

Server jako vyvojar (nebo vývojový stroj s Dockerem), z repozitáře:

```bash
deploy/tools/navody/generate.sh
```

Skript:

1. sestaví image aplikace z pracovního stromu (`pcr-mmch:navody`, necommitnuté změny jsou povolené – jde jen o snímky),
2. při změně `package-lock.json` nainstaluje do Docker svazku `pcr-mmch-navody-npm` závislosti generátoru (jediný krok se sítí – registr npm),
3. spustí oddělené dočasné prostředí `docker compose -p pcr-mmch-navody` (`deploy/tools/navody/docker-compose.navody.yml`):
   PostgreSQL i úložiště v **tmpfs**, **interní síť bez internetu**, žádné publikované porty, nic společného s produkcí ani vývojovým prostředím,
4. založí syntetického správce (dočasné heslo jde do generátoru proměnnou prostředí, nevypisuje se),
5. v obrazu `mcr.microsoft.com/playwright` projde aplikaci jako administrátor, PČR a MMCH (založení uživatelů,
   případ se dvěma videi, odeslání, převzetí, interní evidence…), pořídí snímky a vysází PDF,
6. prostředí zastaví a odstraní (`down`; data byla jen v tmpfs).

Trvá asi 2 minuty. Výsledek zkontrolujte (otevřít PDF) a commitněte `src/PcrMmch.Web/Help/*.pdf`.
**Návody přegenerujte před každým vydáním**, které mění obrazovky, a vždy při změně verze (verze je na titulní straně).

Volby (proměnné prostředí):

| Proměnná | Význam |
|---|---|
| `NAVODY_OUT` | výstupní adresář (výchozí `src/PcrMmch.Web/Help`) |
| `NAVODY_LOGO` | logo na titulní stranu a do aplikace (SVG/PNG/JPEG; výchozí neutrální logo z repozitáře) |
| `NAVODY_ROLE` | jen jeden návod: `pcr`, `mmch` nebo `admin` |

Názvy a barvy jiného města: zkopírujte `deploy/tools/navody/navody.env.example` na `navody.env` (necommituje se)
a nastavte `Branding__*`. Návody s logem a názvy konkrétního nasazení vygenerujte do vlastního adresáře, zkopírujte
na server (např. `/srv/pcr-mmch/data/napoveda/`, čitelné pro UID 1654) a nastavte `HELP_GUIDES_PATH=/data/napoveda`.
Skutečný znak města do repozitáře necommitujte.

Při chybě generátor vypíše adresu a hlášku stránky a uloží `navody-chyba.png` do výstupního adresáře (soubor smažte,
necommitujte).

### Licence nástrojů

| Součást | Licence | Použití |
|---|---|---|
| `playwright-core` 1.57.0 | Apache-2.0 | ovládání prohlížeče, snímky, tisk HTML → PDF |
| Chromium (obraz `mcr.microsoft.com/playwright:v1.57.0-noble`) | BSD | vykreslení stránek a PDF |
| `pdf-lib` 1.17.1 (+ `pako` MIT/Zlib, `tslib` 0BSD, `@pdf-lib/*` MIT) | MIT | metadata PDF (název, autor, jazyk) |

Žádná součást není pod AGPL/GPL. Ukázková videa jsou VP9 v MP4 z `MediaRecorder` v Chromiu (bez H.264).
Nástroje běží jen při generování, do image aplikace se nedostanou (tam jsou jen hotová PDF).

### Úklid

Svazek se závislostmi a image se při dalším běhu použijí znovu. Odstranění (server jako vyvojar):

```bash
docker volume rm pcr-mmch-navody-npm
docker image rm pcr-mmch:navody
```
