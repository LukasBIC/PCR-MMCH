# PČR–MMCH – předání kontextu do Claude Code

Export připraven: 14. 12. 2026. Poslední dodaný průzkum serveru pochází z konverzace dne 22. 11. 2026. Aktuální stav znovu ověř; export není živý inventář serveru.

## 1. Tvůj úkol a způsob práce

Převezmi rozpracovaný projekt webové aplikace pro předávání videozáznamů z Policie České republiky do Magistrátu města Chomutova. Aplikaci již vyvíjíme. Potřebujeme navázat na existující kód a připravit její provoz na Debian serveru.

**Nevytvářej druhou aplikaci, nový repozitář ani náhradní architekturu.** Nejprve najdi nebo připoj skutečný projekt a přečti jeho CLAUDE.md, AGENTS.md, README a dokumentaci. Ze samotné přípravy serveru nevyvozuj, že je aplikace hotová nebo nasazená.

Komunikuj česky, věcně a po zvládnutelných krocích. U příkazů vždy uveď, kde a pod jakým uživatelem se mají spustit: notebook, server jako root, nebo server jako vyvojar. Nevypisuj hesla, tokeny, soukromé klíče, autentizační konfigurace ani skutečné osobní údaje.

Rutinní místní implementační kroky prováděj samostatně v rozsahu zadané práce. Nezastavuj se pouze u obecného plánu. Chybějící údaje nejprve hledej v projektu. Ptej se na skutečně blokující informace. Neprováděj destruktivní Git operace, nepřepisuj existující klíče a zachovej cizí rozpracované změny.

## 2. Základní požadavky uživatele

- Webová aplikace pro privátní komunikaci přes městskou MAN.
- Přihlášení jménem a heslem z interní databáze.
- Role: administrátor, skupina uživatelů MMCH a skupina uživatelů PČR.
- PČR zakládá záznam s číslem jednacím, názvem, údaji o přestupci a rokem skartace.
- K záznamu přikládá video a následně jej odesílá na MMCH.
- Odesláním vzniká dokument o předání se všemi relevantními údaji a odešle se e-mailové avízo.
- Po odeslání je záznam pro PČR zamknutý; MMCH k němu má přístup. Po skončení příslušné doby uchování se mají data mazat podle stanoveného pravidla.
- Vzhled má vycházet z vizuálního stylu MMCH a dříve připraveného klikacího HTML prototypu.
- Aplikace se má dát zkopírovat pro jiné město pomocí konfigurace a samostatného nasazení.
- Docker patří do realizace; samotný HTML prototyp sloužil k posouzení vzhledu.
- Původní zamýšlený postup: vývoj ve vlastním prostředí → Git → kontejner → server. Nyní je Claude Code instalovaný také na cílovém serveru.

### Body, které nelze považovat za rozhodnuté

Přesný rozsah viditelnosti záznamů uvnitř skupiny PČR, možnost čtení po odeslání, rozsah úprav na straně MMCH, více příloh, přesné datum výmazu podle roku skartace a další podrobnosti porovnej s aktuálním zadáním v repozitáři. Původní formulace uživatele neurčuje tyto detaily úplně. Nezaměň návrhy v předchozí technické specifikaci za samostatné schválení uživatele. U operací s dopadem na přístup nebo výmaz si vyžádej chybějící rozhodnutí, pokud je projekt neobsahuje.

## 3. Ověřený stav serveru při posledním průzkumu

Zdrojem je výstup příkazů uživatele a jím vložená zpráva Claude Code. Jde o historické výsledky, nikoliv nově provedené ověření.

| Oblast | Zjištěný stav |
| --- | --- |
| Systém | Debian GNU/Linux 13, trixie; dodaný výstup uváděl 13.7 |
| Architektura | x86_64 / amd64 |
| RAM | 7,8 GiB; při průzkumu přibližně 7,1 GiB dostupných |
| Swap | 6,6 GiB |
| Disk | /dev/sda2, přibližně 118 GB celkem, 109–110 GB volných |
| Umístění /opt a /srv | Stejný oddíl jako /; nejde o další nezávislou kapacitu |
| Hostname a DNS | policie.chomutov.cz → 10.0.19.4, tento server |
| Čas | Europe/Prague, synchronizovaný přes systemd-timesyncd |
| Docker Engine | 29.10.0; služba aktivní |
| Compose | v5.8.0 |
| Test Dockeru | hello-world úspěšně stažen a spuštěn jako root |
| Git | 2.47.3 |
| Claude Code | Instalován; uživatel vložil dokončený průzkum provedený pod účtem vyvojar |
| Vyvojar | uid 1001, skupiny vyvojar a users; při průzkumu bez skupiny docker |
| sudo | Při průzkumu nebylo instalované |
| Další účet | lkuffa; jeho domovský adresář nebyl pro vyvojar přístupný |
| Docker socket | /var/run/docker.sock, root:docker, 660; vyvojar dostával permission denied |
| Kontejnery / volumes / sítě | Pod vyvojar nebylo možné ověřit, jejich stav tedy není známý |
| SSH | Port 22 |
| Apache | Aktivní, MPM event, port 80, pouze výchozí 000-default.conf |
| DocumentRoot | /var/www/html |
| Explicitní ServerName | Podle průzkumu nenastavený; hostname v apache2ctl -S není důkaz dedikovaného VirtualHostu |
| Moduly Apache | ssl, proxy, proxy_http, headers a rewrite při průzkumu nebyly zapnuté |
| TLS | Port 443 nebyl obsazen, default-ssl.conf nebyl zapnutý; průzkum neidentifikoval certifikát, certbot ani /etc/letsencrypt |
| Monitoring | Zabbix agent2 na portu 10050 |
| Claude Code spojení | V okamžiku průzkumu také loopback port 41871; nepovažuj jej za stálý aplikační port |
| Firewall | Neověřený; nevyvozuj jeho nepřítomnost z PATH běžného účtu |
| Repozitář | Při průzkumu nenalezen; URL nebyla v této konverzaci dodána |
| /opt/pcr-mmch a /srv/pcr-mmch | Při průzkumu neexistovaly |

### Důležitá oprava předchozích předpokladů

Apache zatím nelze považovat za nastavenou reverzní proxy aplikace. Existující výchozí web nevypínej ani nepřepisuj bez znalosti jeho použití. Překlad DNS byl ověřen z tohoto serveru; dostupnost z klientů PČR a MMCH se musí ověřit samostatně.

## 4. Doporučené kroky, jejichž provedení nebylo potvrzeno

Po průzkumu dostal uživatel následující příkazy pro root účet. **Nemáme potvrzení, že je skutečně spustil. Neopakuj je automaticky; nejprve zkontroluj výsledek.**

```bash
usermod -aG docker vyvojar
install -d -o vyvojar -g vyvojar -m 0750 /opt/pcr-mmch
install -d -o root -g root -m 0750 /srv/pcr-mmch
install -d -o root -g root -m 0700 /srv/pcr-mmch/backups
```

Bylo doporučeno nové přihlášení jako vyvojar a ověření pomocí id, docker ps -a a docker compose version. Členství ve skupině docker poskytuje faktickou možnost získat oprávnění root na hostiteli; nepopisuj tento účet jako izolovaný od správy serveru. Neměň Docker socket na obecně zapisovatelný a neuděluj plošné sudo bez hesla.

Zamýšlené rozdělení:

- /opt/pcr-mmch: projekt a konfigurace nasazení.
- /srv/pcr-mmch: trvalá data aplikace; podadresáře a jejich UID/GID určit podle skutečných kontejnerů.
- /srv/pcr-mmch/backups: místní příprava záloh; cílová kopie mimo server zatím není určena.

## 5. Co udělej jako první

1. Zjisti aktuálního uživatele, oprávnění, místo na disku a existenci výše uvedených adresářů. Ověř Docker CLI i přístup k démonu. Zkontroluj existující kontejnery před jakoukoliv manipulací.
2. Najdi existující projekt v určeném pracovním adresáři. Neskenuj zbytečně soukromé adresáře ostatních uživatelů. Pokud repozitář není k dispozici, požádej uživatele o jeho URL; nevymýšlej ji.
3. Pokud jde o soukromý repozitář, připrav pro stažení samostatný SSH deploy klíč pouze pro čtení. Nežádej vložení soukromého klíče nebo tokenu do chatu. Existující klíče zachovej. Uživatel přidá veřejný klíč do repozitáře. Před potvrzením nového SSH host key ověř fingerprint proti oficiálním údajům poskytovatele.
4. Klonuj až po ověření přístupu a obsahu cílového adresáře. U existujícího checkoutu zkontroluj Git stav, remote a větev. Nic neslučuj ani nepřepisuj naslepo.
5. Přečti dokumentaci a vypiš skutečné služby, runtime, databázi, porty, migrace, volumes, konfiguraci a způsob sestavení. Architekturu z tohoto exportu nepovažuj za zjištěný stav kódu.
6. Připrav konkrétní další krok podle výsledku: chybějící vývojové části versus připravené testovací nasazení. Pokračuj v úkolech, které nevyžadují chybějící informace.

## 6. Technické cíle pro dokončení projektu

Následující body vycházejí z dřívějšího technického zadání a mají se porovnat s repozitářem. Nejde o tvrzení, že už jsou implementované.

### Architektura a kontejnery

- Zachovat existující technologie. ASP.NET Core/.NET 10 a PostgreSQL byly navrženy jen jako výchozí možnost pro případ, že žádná architektura neexistuje; nepřepisovat kvůli tomu rozpracovanou aplikaci.
- Dockerfile, .dockerignore, oddělená konfigurace pro vývoj a server, .env.example bez tajemství.
- Aplikační port na hostiteli pouze na 127.0.0.1; konkrétní volný port zjistit a zdokumentovat. Databázi nepublikovat do okolní sítě.
- Apache má později přijímat klientské požadavky a předávat je aplikaci. Připravit samostatný návrh VirtualHostu s explicitním ServerName a HTTPS.
- Sladit maximální velikost nahrávky, celého předání a časové limity proxy i aplikace. Velká videa nezpracovávat celá v RAM.
- Trvale ukládat databázi, přílohy, PDF protokoly a případné klíče aplikace potřebné mezi restarty mimo zapisovatelnou vrstvu kontejneru.
- Healthchecky, řízené ukončení a restart, neprivilegovaný proces aplikace, správná oprávnění datových adresářů. Nepoužívat chmod 777.
- Explicitní databázové migrace a jednorázové založení administrátora bez pevného výchozího hesla.
- Runtime aplikace nesmí potřebovat veřejné cloudové služby; vývojové nástroje mají vlastní síťové požadavky.

### Předání a data

- Oprávnění vyhodnocovat na serveru i u každého stažení přílohy, nejen v rozhraní.
- Před předáním ověřit dokončení všech uploadů. Zabránit duplicitnímu předání i při opakovaném nebo souběžném požadavku.
- Vytvořit neměnný snímek předaných údajů a uložený PDF protokol s identifikací předání, přílohami, velikostmi a kontrolními součty SHA-256.
- Zamknutí pro PČR vynucovat serverem. Případné následné poznámky MMCH oddělit od původního obsahu.
- E-mailové avízo zpracovat přes trvalou frontu/outbox s opakováním. Výpadek SMTP nesmí ztratit předání. V e-mailu nepřenášet video ani údaje o přestupci.
- Vývojová avíza zachytávat lokálně, neposílat je skutečným adresátům.
- Ošetřit přerušení uploadu, dočasné soubory, nedostatek místa, neúplné přílohy a souběžné přenosy.
- Úložné názvy generovat interně, původní názvy držet jako metadata. Videa nesmějí být volně dostupná přes statické adresy.
- Standardní autentizační knihovny, odpovídající ochrana relací, audit významných akcí, logy bez tajemství a zbytečných osobních údajů.
- Pokud není kontrola škodlivého obsahu dostupná, evidovat to jako nevyřešenou provozní část. SHA-256 ani MIME kontrola nenahrazuje tuto službu.

### Uchování a mazání

Přesné pravidlo pro rok skartace zatím z této konverzace neznáme. Připravit kandidáty výmazu, dry-run, audit a možnost pozastavení. Automatický výmaz ponechat vypnutý do stanovení pravidla. Popsat také životnost dat v zálohách; výmaz v aplikaci není okamžitým výmazem všech záloh.

### Aktualizace a jiné město

- Verzovaný image s revizí zdrojového kódu; produkční konfigurace musí určovat konkrétní verzi nebo digest.
- Git push sám o sobě neznamená nasazení. Preferovat stažení hotového image z privátního registru, případně zdokumentovat sestavení na serveru jako samostatnou variantu.
- Pokud server nemůže k registru, připravit postup exportu/importu image. Dřívější stažení hello-world dokazuje pouze tehdejší dostupnost Docker Hubu.
- Před aktualizací obnovitelná záloha a kontrola kompatibility migrací. Návrat image není automaticky návrat databázového schématu.
- Samostatné nasazení pro jiné město: konfigurovat název, logo, barvy, organizace, URL, SMTP a úložiště. Oddělit databázi, soubory a tajemství. Sdílený multitenantní provoz není požadován.
- Nezavádět automatické produkční nasazování jako nevyžádanou součást této přípravy.

## 7. Chybějící podklady a rozhodnutí

| Potřebný údaj | Stav |
| --- | --- |
| URL repozitáře a zdrojová větev | Nedodáno v této konverzaci |
| Aktuální architektura a stav aplikace | Vyvíjí se, konkrétní stav nutno zjistit z kódu |
| Potvrzení změny skupiny vyvojar a vytvoření adresářů | Zatím chybí |
| Přístup do soukromého repozitáře / registru | Neověřen |
| Aktuální Docker služby, volumes a sítě | Neověřeny |
| HTTPS certifikát a jeho obnova | Neurčeno |
| SMTP a příjemci avíz | Neurčeno |
| Síťové povolení klientů PČR/MMCH a firewall | Neověřeno |
| Počet a velikost videí, objem za období, délka uchování | Neurčeno |
| Cíl záloh mimo server a požadavky na obnovu | Neurčeno |
| Přesné retenční pravidlo a oprávnění po předání | Prověřit zadání v projektu, doplnit chybějící rozhodnutí |

Interní adresa 10.0.19.4 sama neurčuje způsob vystavení certifikátu. Prověř interní PKI nebo schválený certifikát a způsob obnovy; případnou veřejnou CA posuzuj podle skutečně dostupné validační metody a správy DNS. Nepovažuj interní IP za důkaz, že veřejný certifikát není možný.

Kapacitu disku vypočti podle objemu nových dat a uchování, s rezervou na dočasné uploady, image, databázi a zálohy. Z 8 GB RAM a 110 GB volného prostoru nelze bez provozních předpokladů garantovat dostatečnost pro ostrý provoz.

## 8. Ověření před nasazením a dokumentace

Připrav nebo doplň README a dokumenty DEPLOYMENT, SERVER_REQUIREMENTS, BACKUP_RESTORE a OPERATIONS podle konvencí projektu.

Ověř přiměřeně stavu aplikace:

1. Sestavení, Compose konfiguraci a spuštění na oddělených testovacích datech.
2. Přihlášení, role, vytvoření záznamu, upload, odeslání, protokol, přístup MMCH a avízo.
3. Zákaz neoprávněných přístupů a změn po předání podle potvrzených pravidel.
4. Souběžné/opakované odeslání, nedokončené uploady a výpadek SMTP.
5. Zachování dat po znovuvytvoření kontejnerů a obnovu zálohy v odděleném prostředí.
6. Retenční dry-run bez skutečného mazání.

Testy prováděj se syntetickými údaji. Nepoužívej docker compose down -v ani plošný prune jako běžný krok aktualizace. Nenahrávej skutečné policejní záznamy do vývojové konverzace nebo repozitáře.

## 9. Rozsah první navazující práce

Nyní je zadáno převzetí kontextu, ověření prostředí a připojení existujícího projektu. Nepovažuj tento export za pokyn k okamžitému ostrému nasazení, změně SSH/firewallu, výměně výchozího webu, výmazu dat nebo zpřístupnění aplikace na internetu.

Připrav lokální soubory konfigurace a konkrétní proveditelný postup; změny systémových služeb a první spuštění na cílovém serveru proveď až podle dalšího pokynu uživatele. Nezaváděj opakované schvalování pro činnosti, které už uživatel následně výslovně zadá.

Na konci odpovědi uveď:

- Co jsi skutečně ověřil a případně změnil.
- Co je historický údaj nebo neověřený předpoklad.
- Co je připravené a co blokuje další krok.
- Přesné příkazy s uvedením prostředí a účtu, pokud je musí provést uživatel.
- Výsledky provedených testů; nepovažuj nedostupný test za úspěšný.
- Jediný nejbližší konkrétní krok, případně nezbytnou otázku na chybějící údaj.

## 10. Známé starší podklady

- PCR_MMCH_ZADANI_CLAUDE_CODE.md: dřívější technické zadání pro lokální vývoj a přenositelné nasazení, při přípravě tohoto exportu přečteno. Formulaci „server zatím není k dispozici“ nahrazuje stav v tomto dokumentu.
- PCR_MMCH_vizualni_prototyp_Chomutov.html: v historii zmiňovaný klikací prototyp; obsah nebyl při této přípravě znovu čten a není vložen do tohoto exportu. Vyhledej jej v projektu nebo si jej vyžádej, pokud je potřeba.

Tento soubor přenáší kontext a zadání. Neobsahuje zdrojový kód, provozní konfiguraci, tajemství ani samotný prototyp.
