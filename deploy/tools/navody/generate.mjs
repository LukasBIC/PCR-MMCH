// Generátor obrázkových návodů (PDF, A4, česky) pro role PČR, MMCH a administrátora.
// Spouští ho generate.sh v obrazu mcr.microsoft.com/playwright proti dočasné instanci aplikace se syntetickými daty.
// Knihovny: playwright-core (Apache-2.0) – prohlížeč, snímky a sazba PDF (tisk Chromia); pdf-lib (MIT) – metadata PDF.
import { chromium } from 'playwright-core';
import { PDFDocument } from 'pdf-lib';
import fs from 'node:fs/promises';
import path from 'node:path';

const APP = process.env.APP_URL ?? 'http://app:8080';
const OUT = '/out';
const WORK = '/tmp/navody';
const ONLY = (process.env.NAVODY_ROLE ?? '').trim();
const ADMIN = { user: process.env.NAVODY_ADMIN_USER, password: process.env.NAVODY_ADMIN_PASSWORD };
const VIEWPORT = { width: 1440, height: 860 };

/** Nové heslo syntetických účtů – náhodné, nikam se neukládá ani nevypisuje. Splňuje pravidla ZoKB
 *  (12+ znaků, 3 ze 4 skupin) a neobsahuje login ani jméno účtů návodu (ukazka, Ukázkový, Vzorová …). */
const newPassword = () => 'Tajne-' + crypto.randomUUID().replaceAll('-', '').slice(0, 16) + '-Q7';

// ------------------------------------------------------------------------------------------
// Obsah návodů: kapitoly → kroky (text + snímek). Plní se během průchodu aplikací.
// ------------------------------------------------------------------------------------------
const guides = {
  pcr: { title: 'Návod pro uživatele {S}', subtitle: 'Založení případu, přiložení videí a odeslání na {R}', chapters: [] },
  mmch: { title: 'Návod pro pracovníky {R}', subtitle: 'Přijaté případy, videa, převzetí a interní evidence', chapters: [] },
  admin: { title: 'Návod pro administrátora', subtitle: 'Uživatelé, skupiny, audit, skartační přehled a fronta avíz', chapters: [] },
};
function chapter(role, title, intro = '') {
  const c = { title, intro, steps: [] };
  guides[role].chapters.push(c);
  return (stepTitle, text, img) => c.steps.push({ title: stepTitle, text, img });
}

let shotNo = 0;
/**
 * Snímek obrazovky se zvýrazněním. mark = prvky, kam kliknout (oranžový rámeček, u více prvků s čísly),
 * mask = prvky, jejichž text se zakryje (dočasná hesla), area = výřez (jinak viditelná část okna).
 */
async function shot(page, { mark = [], mask = [], area = null } = {}) {
  await page.waitForLoadState('networkidle').catch(() => {});
  // Výřez se fotí z celé stránky (od začátku), jinak viditelné okno posunuté na první zvýrazněný prvek.
  await page.evaluate(() => window.scrollTo(0, 0));
  if (!area && mark.length) await mark[0].first().evaluate(e => e.scrollIntoView({ block: 'center' }));
  for (const m of mask) await m.evaluateAll(els => els.forEach(e => { e.textContent = '•••••••••••••'; }));
  const boxes = [];
  for (const m of mark) {
    const b = await m.first().boundingBox();
    if (!b) throw new Error(`Zvýrazňovaný prvek není vidět: ${m}`);
    boxes.push(b);
  }
  await page.evaluate(boxes => {
    boxes.forEach((b, i) => {
      const d = document.createElement('div');
      d.className = 'navody-mark';
      Object.assign(d.style, {
        position: 'absolute', left: `${b.x + window.scrollX - 6}px`, top: `${b.y + window.scrollY - 6}px`,
        width: `${b.width + 12}px`, height: `${b.height + 12}px`, border: '4px solid #E4572E', borderRadius: '10px',
        boxShadow: '0 0 0 5px rgba(228,87,46,.22)', zIndex: 2147483646, pointerEvents: 'none', boxSizing: 'border-box',
      });
      document.body.appendChild(d);
      if (boxes.length > 1) {
        const n = document.createElement('div');
        n.className = 'navody-mark';
        n.textContent = String(i + 1);
        Object.assign(n.style, {
          position: 'absolute', left: `${b.x + window.scrollX - 20}px`, top: `${b.y + window.scrollY - 20}px`, width: '28px', height: '28px',
          borderRadius: '50%', background: '#E4572E', color: '#fff', font: '700 16px/28px sans-serif', textAlign: 'center',
          zIndex: 2147483647, pointerEvents: 'none', boxShadow: '0 1px 3px rgba(0,0,0,.4)',
        });
        document.body.appendChild(n);
      }
    });
  }, boxes);

  let clip;
  if (area) {
    const a = await area.first().boundingBox();
    if (!a) throw new Error(`Výřez není vidět: ${area}`);
    const width = await page.evaluate(() => document.documentElement.scrollWidth);
    const x = Math.max(0, a.x - 18), y = Math.max(0, a.y - 18);
    clip = { x, y, width: Math.min(width - x, a.width + 36), height: a.height + 36 };
  }
  const file = path.join(WORK, `shot-${String(++shotNo).padStart(3, '0')}.jpg`);
  await page.screenshot({ path: file, type: 'jpeg', quality: 82, fullPage: !!clip, clip, animations: 'disabled', caret: 'hide' });
  await page.evaluate(() => document.querySelectorAll('.navody-mark').forEach(e => e.remove()));
  return file;
}

// ------------------------------------------------------------------------------------------
// Pomocné kroky v aplikaci
// ------------------------------------------------------------------------------------------
async function newSession(browser) {
  const ctx = await browser.newContext({ viewport: VIEWPORT, deviceScaleFactor: 1.25, locale: 'cs-CZ', timezoneId: 'Europe/Prague', acceptDownloads: true });
  ctx.setDefaultTimeout(20_000);
  return ctx.newPage();
}

async function login(page, user, password) {
  await page.goto(`${APP}/Account/Login`);
  await page.getByLabel('Uživatelské jméno').fill(user);
  await page.getByLabel('Heslo', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Přihlásit se' }).click();
  await page.waitForLoadState('networkidle');
}

async function changePassword(page, temp) {
  const pw = newPassword();
  await page.waitForURL(/ChangePassword/);
  await page.getByLabel('Současné (dočasné) heslo').fill(temp);
  await page.getByLabel('Nové heslo', { exact: true }).fill(pw);
  await page.getByLabel('Nové heslo znovu').fill(pw);
  return pw;
}

/** Nahraje soubor přes průvodce (upload.js) a počká na znovunačtení stránky; chybu nahrávání ohlásí. */
async function upload(page, file) {
  await page.locator('#filesInput').setInputFiles(file);
  await page.locator('#uploadQueue .alertline').waitFor({ timeout: 120_000 });
  const errors = await page.locator('#uploadQueue .error').allInnerTexts();
  if (errors.length) throw new Error(`Nahrání selhalo: ${errors.join(' | ')}`);
  await page.waitForEvent('load', { timeout: 30_000 });
  await page.waitForLoadState('networkidle');
  await waitScanned(page);
}

// Antivir (0.12.0): po nahrání soubor „Kontroluje se“ – počkat, až kontrola doběhne (stránka bez [data-scan-pending]).
async function waitScanned(page, timeoutS = 180) {
  for (let i = 0; i < timeoutS / 3; i++) {
    if (await page.locator('[data-scan-pending]').count() === 0) return;
    await page.waitForTimeout(3000);
    try { await page.reload(); await page.waitForLoadState('networkidle'); } catch { /* souběh s automatickým obnovením stránky */ }
  }
  throw new Error('Antivirová kontrola nedoběhla včas');
}

async function makeVideo(browser, label, seconds) {
  const p = await browser.newPage();
  const b64 = await p.evaluate(async ({ label, seconds }) => {
    const c = document.createElement('canvas');
    c.width = 640; c.height = 360;
    document.body.appendChild(c);
    const g = c.getContext('2d');
    const rec = new MediaRecorder(c.captureStream(25), { mimeType: 'video/mp4;codecs=vp9', videoBitsPerSecond: 350_000 });
    const chunks = [];
    rec.ondataavailable = e => chunks.push(e.data);
    const start = performance.now();
    const draw = () => {
      const t = (performance.now() - start) / 1000;
      const grd = g.createLinearGradient(0, 0, 0, 360);
      grd.addColorStop(0, '#1d3b52'); grd.addColorStop(1, '#0d1b26');
      g.fillStyle = grd; g.fillRect(0, 0, 640, 360);
      g.fillStyle = '#3c4f5e'; g.fillRect(0, 250, 640, 110);
      g.fillStyle = '#d8dde2'; for (let x = -40; x < 680; x += 80) g.fillRect(x + ((t * 60) % 80), 302, 44, 6);
      g.fillStyle = '#c8d200'; g.fillRect(80 + t * 90, 222, 120, 46);
      g.fillStyle = '#ffffff'; g.font = 'bold 26px sans-serif'; g.fillText('SYNTETICKÝ ZÁZNAM – UKÁZKA', 24, 46);
      g.font = '18px sans-serif'; g.fillText(label, 24, 76);
      g.font = '16px monospace'; g.fillText(`01.07.2026 10:30:${String(Math.floor(t)).padStart(2, '0')}`, 450, 340);
    };
    const timer = setInterval(draw, 40);
    draw();
    rec.start(500);
    await new Promise(r => setTimeout(r, seconds * 1000));
    await new Promise(r => { rec.onstop = r; rec.stop(); });
    clearInterval(timer);
    const u = new Uint8Array(await new Blob(chunks).arrayBuffer());
    let s = '';
    for (let i = 0; i < u.length; i += 0x8000) s += String.fromCharCode(...u.subarray(i, i + 0x8000));
    return btoa(s);
  }, { label, seconds });
  await p.close();
  return Buffer.from(b64, 'base64');
}

/** Názvy organizací a verze z běžící aplikace (tedy z její konfigurace). */
async function appInfo() {
  const live = await (await fetch(`${APP}/health/live`)).json();
  const help = await (await fetch(`${APP}/Napoveda`)).text();
  const m = help.match(/organizacemi (.+?) \((.+?)\) a (.+?) \((.+?)\)\./);
  const t = help.match(/<title>[^|]*\| (.+?) · (.+?)<\/title>/);
  if (!m || !t) throw new Error('Z nápovědy nelze přečíst názvy organizací.');
  return { version: live.version, revision: live.revision, sender: m[1], senderShort: m[2], recipient: m[3], recipientShort: m[4], appTitle: t[1], city: t[2] };
}

// ------------------------------------------------------------------------------------------
// Průchod aplikací se syntetickými daty
// ------------------------------------------------------------------------------------------
async function run(browser, info) {
  const S = info.senderShort, R = info.recipientShort;
  const tmpVideo = n => path.join(WORK, n);
  await fs.writeFile(tmpVideo('ukazka-kamera-1.mp4'), await makeVideo(browser, 'Kamera 1 · Ukázková ulice (syntetická data)', 6));
  await fs.writeFile(tmpVideo('ukazka-kamera-2.mp4'), await makeVideo(browser, 'Kamera 2 · Vzorové náměstí (syntetická data)', 4));
  // Syntetický záznam Dahua (.dav): hlavička rámce „DHAV“ + výplň (aplikace kontroluje jen hlavičku).
  const davBytes = new Uint8Array(128 * 1024);
  davBytes.set([0x44, 0x48, 0x41, 0x56, 0xfd, 0, 0, 0, 0x10]);
  for (let i = 12; i < davBytes.length; i++) davBytes[i] = (i * 31) & 0xff;
  await fs.writeFile(tmpVideo('ukazka-dvr-dahua.dav'), davBytes);

  // --- Přihlášení (společné všem návodům) ---
  const anon = await newSession(browser);
  await anon.goto(`${APP}/Account/Login`);
  const loginShot = await shot(anon, { mark: [anon.getByLabel('Uživatelské jméno'), anon.getByLabel('Heslo', { exact: true }), anon.getByRole('button', { name: 'Přihlásit se' })] });
  const loginHelpShot = await shot(anon, { mark: [anon.locator('.login-help a')], area: anon.locator('.login-panel') });
  await anon.context().close();

  const admin = await newSession(browser);
  await login(admin, ADMIN.user, ADMIN.password);
  await admin.waitForURL(/ChangePassword/);
  const changeShot = await shot(admin, { mark: [admin.getByLabel('Současné (dočasné) heslo'), admin.getByLabel('Nové heslo', { exact: true }), admin.getByLabel('Nové heslo znovu')] });
  await changePassword(admin, ADMIN.password);
  await admin.getByRole('button', { name: 'Změnit heslo' }).click();
  await admin.getByRole('link', { name: 'Pokračovat do aplikace' }).click();
  await admin.waitForLoadState('networkidle');

  // Horní lišta: nápověda, návod PDF, změna hesla (snímek z přehledu administrátora – lišta je u všech rolí stejná).
  const headerShot = await shot(admin, { mark: [admin.locator('#napoveda-ikona'), admin.locator('#navod-ikona'), admin.locator('#zmenit-heslo')], area: admin.locator('.topbar') });
  // Změna hesla z menu: pravidla ZoKB s ukazatelem splnění (rozepsané slabé heslo – nic se neukládá).
  await admin.goto(`${APP}/Account/ChangePassword`);
  await admin.getByLabel('Nové heslo', { exact: true }).fill('kratke-heslo');
  const rulesShot = await shot(admin, { mark: [admin.locator('#pravidla-hesla')], area: admin.locator('main') });
  // Stránka „Přístup odepřen“: administrátor otevře stránku určenou PČR.
  await admin.goto(`${APP}/Pcr/Cases/New`);
  await admin.locator('#pristup-odepren').waitFor();
  const deniedShot = await shot(admin, { mark: [admin.locator('#odepreno-uzivatel')] });
  await admin.goto(`${APP}/`);

  for (const role of ['pcr', 'mmch', 'admin']) {
    const step = chapter(role, 'Přihlášení', `Aplikace běží v prohlížeči na adrese, kterou vám sdělí správce. Je dostupná jen z povolené sítě.`);
    step('Přihlaste se', `Zadejte <b>(1)</b> přihlašovací jméno a <b>(2)</b> heslo, které vám předal správce, a zvolte <b>(3) Přihlásit se</b>.
      Po opakovaných neúspěšných pokusech se účet na čas zablokuje. Každé přihlášení se zaznamenává do auditu.`, loginShot);
    step('Při prvním přihlášení změňte dočasné heslo', `Aplikace vás hned po přihlášení vyzve ke změně dočasného hesla: <b>(1)</b> dočasné heslo,
      <b>(2)</b> nové heslo a <b>(3)</b> nové heslo znovu. Heslo musí mít aspoň 12 znaků, aspoň 3 ze 4 skupin (malá, velká písmena,
      číslice, speciální znaky), nesmí obsahovat váš login ani jméno a nesmí být stejné jako posledních 5 hesel – u formuláře
      se průběžně odškrtává, co je splněno. Potvrďte tlačítkem <b>Změnit heslo</b>. Heslo později změníte odkazem <b>Změnit heslo</b> pod svým jménem vpravo nahoře.`, changeShot);
    step('Horní lišta: nápověda, návod a změna hesla', `<b>(1) ?</b> otevře nápovědu pro vaši roli, <b>(2)</b> ikona stažení stáhne tento
      <b>návod PDF</b> (vždy pro vaši roli a aktuální verzi aplikace) a <b>(3) Změnit heslo</b> pod vaším jménem otevře změnu hesla.`, headerShot);
    step('Pravidla hesla', `Pravidla podle vyhlášky o kybernetické bezpečnosti jsou vypsaná u formuláře a během psaní se odškrtávají (zelená = splněno,
      červená = nesplněno). Shodu s posledními 5 hesly ověří aplikace při uložení. Po změně hesla vás aplikace odhlásí na ostatních zařízeních
      a pošle e-mail „Vaše heslo bylo změněno“ – pokud jste heslo neměnili, ihned kontaktujte správce.`, rulesShot);
    step('Přístup odepřen', `Když otevřete stránku určenou jiné roli, zobrazí se <b>Přístup odepřen</b> s informací, pod jakým účtem jste přihlášeni
      a pro koho je stránka určena. Pokus se zaznamená do auditu. Pokračujte tlačítkem <b>Zpět na přehled</b>, nebo <b>Přihlásit se jako jiný uživatel</b>.`, deniedShot);
    step('Nápověda je dostupná i před přihlášením', `Odkaz <b>Nápověda k přihlášení a časté dotazy</b> pod přihlašovacím formulářem vede na nápovědu:
      zapomenuté heslo, certifikát a import kořenové certifikační autority, formáty a limity videí a kontakt na podporu.`, loginHelpShot);
  }

  // --- Administrátor: uživatelé ---
  const admUsers = chapter('admin', 'Uživatelé a role', `Administrátor spravuje účty a provoz, ale k obsahu případů (údaje o přestupci, videa, protokoly) přístup nemá.`);
  await admin.goto(`${APP}/`);
  admUsers('Přehled správy systému', `Dlaždice ukazují <b>(1)</b> aktivní uživatele podle rolí, počet předaných případů (bez obsahu), auditní události za 24 hodin,
    stav fronty avíz (při selhání červeně) a skartace po termínu. Pod nimi je provozní stav (databáze, úložiště, volné místo), poslední auditní události
    a <b>bezpečnostně významné změny účtů</b>. Upozornění se objeví, když nejsou nastaveni bezpečnostní příjemci nebo když skupina ${R} nemá nikoho s e-mailem
    pro avíza o předání. Nápovědu a návod PDF otevřete ikonami <b>(2)</b> v horní liště.`,
    await shot(admin, { mark: [admin.locator('.grid.stats'), admin.locator('#napoveda-ikona')] }));

  await admin.goto(`${APP}/Admin/Users`);
  admUsers('Seznam uživatelů', `V menu <b>Uživatelé a role</b> zvolte <b>Přidat uživatele</b>.`,
    await shot(admin, { mark: [admin.getByRole('link', { name: 'Přidat uživatele' })] }));

  // Útvar PČR z číselníku (0.12.1) – založit, pokud ještě není.
  async function ensureUnit(name) {
    await admin.goto(`${APP}/Admin/Units`);
    if (await admin.locator('input[name="Name"]').evaluateAll((els, n) => els.some(e => e.value === n), name)) return;
    await admin.locator('#new-name').fill(name);
    await admin.getByRole('button', { name: 'Přidat útvar' }).click();
    await admin.waitForLoadState('networkidle');
  }
  async function createUser(u) {
    if (u.unit) await ensureUnit(u.unit);
    await admin.goto(`${APP}/Admin/Users/New`);
    await admin.getByLabel('Přihlašovací jméno').fill(u.userName);
    await admin.getByLabel('Celé jméno').fill(u.fullName);
    await admin.getByLabel('E-mail (volitelný)').fill(u.email);
    await admin.getByLabel('Role').selectOption(u.role);
    if (u.unit) {
      await admin.getByLabel('Útvar', { exact: true }).selectOption({ label: u.unit });
      await admin.getByLabel('Služební číslo (volitelné)').fill(u.serviceNumber);
      await admin.getByLabel('Telefon (volitelný)').fill(u.phone);
    }
    for (const gName of u.groups ?? []) await admin.getByLabel(gName, { exact: true }).check();
    const formShot = u.shot ? await shot(admin, u.shot(admin)) : null;
    await admin.getByRole('button', { name: 'Založit uživatele' }).click();
    const secret = admin.locator('.secret');
    await secret.waitFor();
    const temp = (await secret.textContent()).trim();
    const doneShot = u.shotDone ? await shot(admin, { mark: [secret], mask: [secret], area: admin.locator('main') }) : null;
    return { temp, formShot, doneShot };
  }

  await ensureUnit('Obvodní oddělení Ukázkov (syntetické)');
  admUsers(`Útvary ${S}`, `V menu <b>Útvary ${S}</b> vede administrátor číselník útvarů: <b>(1)</b> nový útvar přidá, existující přejmenuje nebo deaktivuje
    (útvar se nemaže). Útvar se přiřazuje uživatelům ${S} a uvádí se v předávacím protokolu. Při zapnuté viditelnosti podle útvaru vidí uživatelé ${S}
    rozpracované i odeslané případy celého svého útvaru (videozáznamy po odeslání nikdy); jiné útvary je nevidí. Upozornění ukáže uživatele ${S} bez útvaru.`,
    await shot(admin, { mark: [admin.locator('#novy-utvar')], area: admin.locator('main') }));

  const pcrUser = { userName: 'pcr.ukazka', fullName: 'Petr Ukázkový', email: 'pcr.ukazka@example.invalid', role: 'Pcr',
    unit: 'Obvodní oddělení Ukázkov (syntetické)', serviceNumber: '000001', phone: '+420 000 000 001',
    shot: p => ({ mark: [p.getByLabel('Role'), p.locator('.form-subhead').first(), p.getByRole('button', { name: 'Založit uživatele' })], area: p.locator('main') }),
    shotDone: true };
  const pcrCreated = await createUser(pcrUser);
  admUsers(`Nový uživatel ${S} s profilem předávajícího`, `Vyplňte přihlašovací a celé jméno, e-mail a <b>(1)</b> roli. U uživatelů ${S} vyplňte
    <b>(2) profil předávajícího</b> (útvar z číselníku, služební číslo, telefon) – uvádí se v předávacím protokolu; útvar určuje i to, čí případy uživatel vidí. Uložte tlačítkem <b>(3) Založit uživatele</b>.`, pcrCreated.formShot);
  admUsers('Předejte dočasné heslo', `Po založení se <b>jednou</b> zobrazí dočasné heslo (na snímku zakryté). Předejte ho uživateli bezpečnou cestou;
    při prvním přihlášení si ho musí změnit. Založení účtu je bezpečnostně významná změna – odejde o něm avízo bezpečnostním příjemcům.`, pcrCreated.doneShot);

  const mmchUser = { userName: 'mmch.ukazka', fullName: 'Eva Vzorová', email: 'mmch.ukazka@example.invalid', role: 'Mmch',
    groups: ['Dopravní přestupky', 'Obecné a ostatní přestupky'],
    shot: p => ({ mark: [p.getByLabel('Role'), p.locator('#mmch-groups')], area: p.locator('main') }) };
  const mmchCreated = await createUser(mmchUser);
  admUsers(`Nový uživatel ${R} se skupinami`, `U uživatelů ${R} zvolte <b>(1)</b> roli a zaškrtněte <b>(2) skupiny</b>: Dopravní přestupky, Obecné a ostatní přestupky,
    případně obě. Uživatel vidí jen případy druhu svých skupin; bez skupiny nevidí žádný případ.`, mmchCreated.formShot);

  await admin.goto(`${APP}/Admin/Users`);
  const mmchRow = admin.locator('tr', { hasText: 'mmch.ukazka' });
  admUsers('Kontrola v seznamu', `V seznamu vidíte roli a u uživatelů ${R} jejich skupiny. Kliknutím na uživatele otevřete jeho kartu.`,
    await shot(admin, { mark: [mmchRow] }));
  await mmchRow.getByRole('link').first().click();
  await admin.waitForLoadState('networkidle');
  admUsers('Karta uživatele', `V kartě uživatele změníte údaje, roli a skupiny (<b>Uložit změny</b>), <b>resetujete heslo</b> (zvýrazněno; uživatel dostane nové dočasné heslo).
    U účtu zablokovaného po neúspěšných pokusech se zobrazí i tlačítko <b>Odblokovat</b>. Karta <b>Avíza, která dostává</b> ukazuje, jaké e-maily
    uživatel dostává (podle role, skupin a e-mailu). Odcházejícího pracovníka deaktivujte, nebo účet smažte (viz další krok). Změna role nebo skupin uživatele do minuty odhlásí a odejde o ní bezpečnostní avízo.`,
    await shot(admin, { mark: [admin.getByRole('button', { name: 'Resetovat heslo' })] }));
  admUsers('Avíza uživatele a smazání účtu', `Karta <b>(1) Avíza, která dostává</b> ukazuje, jaké e-maily uživatel dostává: avízo o novém předání
    podle skupin (nejvýše jedno na případ), avízo po přeřazení případu do jeho skupiny, týdenní souhrn ke skartaci a upozornění na změnu hesla;
    upozorní i na chybějící e-mail nebo skupinu. <b>(2) Smazat uživatele</b> vyžaduje napsat login. Účet bez vazeb se smaže úplně; účet s vazbami
    (případy, předání, převzetí, audit) se <b>anonymizuje</b> – login „smazany-…“, jméno „Smazaný uživatel“, bez e-mailu, hesla a skupin, trvale
    zablokovaný; v auditu se zobrazí jako „Smazaný uživatel (původně …)“. Sebe ani posledního aktivního administrátora smazat nelze.`,
    await shot(admin, { mark: [admin.locator('#aviza-uzivatele'), admin.locator('#smazat-uzivatele')], area: admin.locator('.detail-side') }));

  // --- PČR ---
  const pcr = await newSession(browser);
  await login(pcr, pcrUser.userName, pcrCreated.temp);
  await changePassword(pcr, pcrCreated.temp);
  await pcr.getByRole('button', { name: 'Změnit heslo' }).click();
  await pcr.getByRole('link', { name: 'Pokračovat do aplikace' }).click();
  await pcr.waitForLoadState('networkidle');

  const pcrStart = chapter('pcr', 'Přehled případů', '');
  pcrStart('Přehled po přihlášení', `Nahoře jsou <b>(1)</b> dlaždice Rozpracované, Celkem odesláno, Převzato ${R} a Dosud nepřevzato – kliknutím
    na dlaždici otevřete seznam s filtrem. Nový případ založíte v menu vlevo položkou <b>(2) Nové předání</b>. Pod dlaždicemi jsou poslední případy
    s datem skartace. Nápovědu otevřete ikonou <b>(3) ?</b> v horní liště, návod PDF ikonou stažení vedle ní.`,
    await shot(pcr, { mark: [pcr.locator('#pocty'), pcr.locator('nav.nav').getByRole('link', { name: 'Nové předání' }), pcr.locator('#napoveda-ikona')] }));

  const s1 = chapter('pcr', 'Krok 1 – Údaje o případu', 'Průvodce má tři kroky. Rozpracovaný případ se ukládá a můžete se k němu vrátit z přehledu.');
  await pcr.goto(`${APP}/Pcr/Cases/New`);
  await pcr.locator('input[name="Input.OffenseKind"][value="Traffic"]').check();
  await pcr.getByLabel('Číslo jednací (ČJ)').fill('UKAZKA-1/2026');
  await pcr.getByLabel('Název případu').fill('Nedovolené stání – ukázkový případ');
  await pcr.locator('#Input_Offenders_0__Surname').fill('Modelová');
  await pcr.locator('#Input_Offenders_0__GivenName').fill('Alena');
  await pcr.locator('#Input_Offenders_0__BirthDate').fill('1990-01-01');
  await pcr.getByLabel('Popis případu').fill('Syntetický popis pro návod.');
  await pcr.getByRole('button', { name: /Přidat dalšího přestupce/ }).click();
  await pcr.locator('#Input_Offenders_1__Surname').fill('Ukázkový');
  await pcr.locator('#Input_Offenders_1__GivenName').fill('Petr');
  s1('Zvolte druh přestupku a vyplňte údaje', `<b>(1) Druh přestupku</b> – Dopravní, nebo Obecný a ostatní – je povinný a nic není předvybráno.
    Podle druhu případ uvidí příslušná skupina ${R}; po odeslání ho nezměníte. Vyplňte <b>(2)</b> číslo jednací a název případu.
    <b>(3) Datum skartace</b> nezadáváte – určí se automaticky při odeslání (datum odeslání + lhůta podle nastavení).
    U <b>(4) přestupce</b> je povinné příjmení, jméno a datum narození jsou volitelné; v aplikaci se zobrazí jako „PŘÍJMENÍ Jméno“.
    Je-li přestupců víc, přidejte další řádek tlačítkem <b>Přidat dalšího přestupce</b>; nadbytečný řádek odstraníte tlačítkem
    <b>Odebrat</b> (alespoň jeden přestupce zůstává). Přidání a odebrání řádku se uloží až s celým formulářem. Popis je volitelný. Pokračujte tlačítkem <b>(5) Uložit a pokračovat na videozáznamy</b>.`,
    await shot(pcr, { mark: [pcr.locator('.kind-choice'), pcr.getByLabel('Číslo jednací (ČJ)'), pcr.locator('#datum-skartace'), pcr.locator('.offender'), pcr.getByRole('button', { name: /Uložit a pokračovat/ })], area: pcr.locator('main') }));
  await pcr.getByRole('button', { name: /Uložit a pokračovat/ }).click();
  await pcr.waitForURL(/\/Videos/);
  const caseUrl = pcr.url().replace(/\/Videos.*$/, '');

  const s2 = chapter('pcr', 'Krok 2 – Videozáznamy a přílohy', '');
  s2('Vyberte soubory', `Klikněte do <b>vyznačené oblasti</b> a vyberte jeden nebo více souborů, nebo je sem přetáhněte – videozáznamy
    záznamy z kamerových systémů Dahua (.dav) nebo archiv ZIP (bez hesla). Povolené formáty a limity velikosti jsou uvedeny přímo v oblasti. Během nahrávání nechte stránku otevřenou.`, await shot(pcr, { mark: [pcr.locator('#dropzone')], area: pcr.locator('main') }));
  for (const f of ['ukazka-kamera-1.mp4', 'ukazka-kamera-2.mp4', 'ukazka-dvr-dahua.dav']) await upload(pcr, tmpVideo(f));
  await pcr.waitForLoadState('networkidle');
  const details = pcr.locator('details').first();
  await details.locator('summary').click();
  await details.locator('input[name="recordedAt"]').fill('2026-07-01T10:30');
  await details.locator('input[name="source"]').fill('Kamera 1, Ukázková ulice');
  await details.locator('textarea[name="note"], input[name="note"]').first().fill('Syntetická poznámka k záznamu');
  s2('Doplňte údaje o záznamu (volitelné)', `Nahrané soubory se zkontrolují (typ, úplnost, SHA-256) a projdou antivirovou kontrolou:
    stav <b>Kontroluje se</b> se po chvíli změní na <b>Čistý</b>. <b>Zavirovaný</b> soubor (i šifrovaný archiv) je zablokovaný – odeberte ho. U každého videa rozbalte <b>Údaje o záznamu</b>
    a doplňte <b>(1)</b> datum a čas pořízení, zdroj záznamu a poznámku. Délku aplikace zjistí sama; když to nejde, zadáte ji ručně.
    Údaje uložte tlačítkem <b>(2) Uložit údaje o záznamu</b> – objeví se v předávacím protokolu.`,
    await shot(pcr, { mark: [details.locator('.field').first(), details.getByRole('button', { name: /Uložit údaje o záznamu/ })], area: pcr.locator('main') }));
  await details.getByRole('button', { name: /Uložit údaje o záznamu/ }).click();
  await pcr.waitForLoadState('networkidle');
  s2('Pokračujte na rekapitulaci', `Když jsou všechny soubory nahrané a ve stavu <b>Čistý</b>, zvolte <b>Pokračovat na rekapitulaci</b>.`,
    await shot(pcr, { mark: [pcr.getByRole('link', { name: /Pokračovat na rekapitulaci/ })] }));

  const s3 = chapter('pcr', 'Krok 3 – Kontrola a odeslání', '');
  await pcr.goto(`${caseUrl}/Review`);
  s3('Zkontrolujte a odešlete', `Zkontrolujte údaje, druh přestupku a seznam videí. <b>(1)</b> Potvrďte správnost údajů a souhlas s uzamčením případu a zvolte
    <b>(2) Odeslat na ${R}</b> (aktivní, až jsou všechny soubory nahrané a zkontrolované antivirem).
    Odesláním vznikne předávací protokol (PDF) s číslem předání a kontrolními součty a ${R} dostane e-mailové avízo bez osobních údajů a bez videí.`,
    await shot(pcr, { mark: [pcr.locator('#Confirm'), pcr.getByRole('button', { name: `Odeslat na ${R}` })], area: pcr.locator('main') }));
  await pcr.locator('#Confirm').check();
  await pcr.getByRole('button', { name: `Odeslat na ${R}` }).click();
  await pcr.waitForLoadState('networkidle');
  const after = chapter('pcr', 'Po odeslání', `Odeslaný případ je zamčený: údaje, druh přestupku ani videa už nezměníte. Videa po odeslání nelze přehrát ani stáhnout.`);
  after('Protokol a stav převzetí', `V detailu odeslaného případu najdete číslo předání, stav převzetí ${R}, datum skartace určené při odeslání
    a <b>předávací protokol (PDF)</b> ke stažení. Samostatné potvrzení o převzetí se nevytváří – převzetí poznáte podle stavu „Převzato“.
    Na poslední straně protokolu je vlevo dole <b>QR kód</b>, který po přihlášení otevře detail předání v aplikaci, a vpravo dole místo
    pro elektronickou pečeť (pokud ji provozovatel nastavil; ověření v Adobe Acrobat Reader popisuje nápověda).
    Údaje předávajícího (útvar, služební číslo, telefon) jsou v protokolu z profilu, který vyplňuje správce – o opravu požádejte před odesláním.`,
    await shot(pcr, { mark: [pcr.getByRole('link', { name: /Stáhnout předávací protokol/ })], area: pcr.locator('main') }));
  await pcr.goto(`${APP}/Pcr/Cases`);
  after('Historie předání', `V menu <b>Historie předání</b> jsou všechny vaše odeslané případy s datem a stavem převzetí.`,
    await shot(pcr, { area: pcr.locator('main') }));

  // Další syntetické případy pro přehled MMCH (obecný přestupek).
  for (const [cj, title] of [['UKAZKA-2/2026', 'Rušení nočního klidu – ukázka'], ['UKAZKA-3/2026', 'Znečištění veřejného prostranství – ukázka']]) {
    await pcr.goto(`${APP}/Pcr/Cases/New`);
    await pcr.locator('input[name="Input.OffenseKind"][value="General"]').check();
    await pcr.getByLabel('Číslo jednací (ČJ)').fill(cj);
    await pcr.getByLabel('Název případu').fill(title);
    await pcr.getByLabel('Příjmení').fill('Vzorová');
    await pcr.getByLabel('Jméno', { exact: true }).fill('Bára');
    await pcr.getByRole('button', { name: /Uložit a pokračovat/ }).click();
    await pcr.waitForURL(/\/Videos/);
    await upload(pcr, tmpVideo('ukazka-kamera-2.mp4'));
    await pcr.goto(pcr.url().replace(/\/Videos.*$/, '/Review'));
    await pcr.locator('#Confirm').check();
    await pcr.getByRole('button', { name: `Odeslat na ${R}` }).click();
    await pcr.waitForLoadState('networkidle');
  }
  await pcr.context().close();

  // --- MMCH ---
  const mmch = await newSession(browser);
  await login(mmch, mmchUser.userName, mmchCreated.temp);
  await changePassword(mmch, mmchCreated.temp);
  await mmch.getByRole('button', { name: 'Změnit heslo' }).click();
  await mmch.getByRole('link', { name: 'Pokračovat do aplikace' }).click();
  await mmch.waitForLoadState('networkidle');

  const m1 = chapter('mmch', 'Přehled a seznam případů', `Vidíte jen případy druhu svých skupin (Dopravní přestupky, Obecné a ostatní přestupky). Případy „Neurčeno“
    (z doby před zavedením druhu) vidí obě skupiny. Skupiny přiřazuje správce aplikace.`);
  m1(`Přehled ${R}`, `<b>(1)</b> Vaše skupiny (pod nadpisem stránky). <b>(2)</b> Dlaždice Nepřevzaté, Převzaté a Celkem případů – kliknutím otevřete
    seznam s filtrem; pod číslem „Celkem“ je rozpad podle druhu. <b>(3)</b> Dlaždice K výmazu do 30 dní – zvýrazní se, když nějaké případy jsou
    (s počtem po termínu).
    Pod dlaždicemi jsou poslední předané případy. <b>(4)</b> Obsazení úložiště je v levém panelu nad verzí. Nápovědu otevřete ikonou <b>(5) ?</b>, návod PDF ikonou stažení vedle ní.
    Pokud nemáte žádnou skupinu, uvidíte místo případů upozornění – obraťte se na správce.`,
    await shot(mmch, { mark: [mmch.locator('#podtitulek'), mmch.locator('#pocty'), mmch.locator('#karta-k-vymazu'), mmch.locator('#uloziste'), mmch.locator('#napoveda-ikona')] }));
  await mmch.goto(`${APP}/Mmch/Cases`);
  m1('Přijaté případy', `Hledejte <b>(1)</b> podle ČJ, čísla předání, eSPIS, názvu, přestupce nebo roku data skartace a filtrujte <b>(2)</b> podle stavu a druhu přestupku.
    Sloupec <b>Druh</b> ukazuje platný druh případu. Kliknutím na řádek otevřete detail.`,
    await shot(mmch, { mark: [mmch.locator('input[name="q"]'), mmch.locator('#druh')], area: mmch.locator('main') }));
  await mmch.goto(`${APP}/Mmch/Skartace`);
  m1('K výmazu', `Datum skartace se určí při odeslání (datum odeslání + lhůta podle nastavení), ${R} ho může v detailu změnit. Stránka ukazuje případy vašich skupin po termínu a s termínem do 30 dní;
    souhrn chodí i e-mailem jednou týdně. Po termínu případ <b>automaticky vymaže systém</b> – videa, protokol, evidenci i historii.
    Nepřevzatý případ se nevymaže, dokud převzetí nepotvrdíte. Data zůstávají v zálohách serveru do jejich expirace.`,
    await shot(mmch, { area: mmch.locator('main') }));
  await mmch.goto(`${APP}/Mmch/Cases`);

  const m2 = chapter('mmch', 'Detail, videa a převzetí', '');
  await mmch.locator('tr', { hasText: 'UKAZKA-1/2026' }).getByRole('link').first().click();
  await mmch.waitForLoadState('networkidle');
  const detailUrl = mmch.url().split('?')[0];
  m2('Detail případu', `V detailu jsou údaje od ${S} (přestupce jako „PŘÍJMENÍ Jméno“ s datem narození), <b>(1)</b> druh přestupku, datum skartace
    a <b>(2) předávací protokol PDF</b>. QR kód vlevo dole na poslední straně protokolu otevře detail předání v aplikaci; vpravo dole je elektronická
    pečeť (pokud ji provozovatel nastavil). Videa a přílohy najdete na záložce <b>Soubory</b>.`,
    await shot(mmch, { mark: [mmch.locator('.detail-head .tag', { hasText: 'Dopravní' }), mmch.getByRole('link', { name: /Předávací protokol/ }).first()] }));
  await mmch.goto(`${detailUrl}?tab=videa`);
  const play = mmch.getByRole('link', { name: 'Přehrát' }).first();
  await play.click();
  await mmch.waitForLoadState('networkidle');
  await mmch.locator('video').first().evaluate(v => new Promise(r => { v.muted = true; v.currentTime = 2; v.onseeked = r; setTimeout(r, 3000); }));
  m2('Přehrání a stažení videa', `Video MP4 nebo MOV přehrajete přímo v prohlížeči (<b>Přehrát</b>), každý soubor můžete <b>(1) stáhnout</b>;
    archiv ZIP a záznam Dahua (.dav) se jen stahují – soubor .dav otevřete přehrávačem Dahua (Smart Player). Přehrát a stáhnout jde jen soubor ve stavu <b>Čistý</b> (po antivirové kontrole).
    Kontrolní součet SHA-256 v protokolu ověří, že soubor je beze změny. Každé zobrazení a stažení se zaznamenává do auditu.`,
    await shot(mmch, { mark: [mmch.getByRole('link', { name: 'Stáhnout' }).first()] }));
  await mmch.goto(detailUrl);
  const receive = mmch.getByRole('button', { name: `Potvrdit převzetí ${R}` });
  m2('Potvrďte převzetí', `V části <b>Zpracování ${R}</b> můžete rovnou vyplnit číslo eSPIS a zvolit <b>Potvrdit převzetí ${R}</b>.
    Avízo o případu dostávají e-mailem členové skupiny podle druhu přestupku (nejvýše jedno na případ); po přeřazení do vaší skupiny přijde avízo „zařazeno do vaší skupiny“.`,
    await shot(mmch, { mark: [receive] }));
  await receive.click();
  await mmch.waitForLoadState('networkidle');
  m2('Převzetí je zapsané', `Převzetí se zapíše s časem a jménem přebírajícího – je vidět v detailu případu, v historii a v auditu.
    Samostatné PDF potvrzení se nevytváří (potvrzení z dřívějších verzí najdete v historii případu).`,
    await shot(mmch, { mark: [mmch.locator('.tag.green', { hasText: 'Převzato' }).first()] }));

  const m3 = chapter('mmch', `Interní evidence ${R}`, `Interní údaje vidí jen ${R}; ${S} je nevidí. Současnou úpravu dvěma lidmi aplikace pozná a druhé uložení odmítne.`);
  await mmch.locator('#EspisNumber').fill('ESPIS-UKAZKA-0001');
  await mmch.locator('#Note').fill('Syntetická interní poznámka.');
  m3('Číslo eSPIS a poznámka', `Vyplňte <b>(1)</b> číslo eSPIS a poznámku a uložte tlačítkem <b>(2) Uložit interní údaje</b>.`,
    await shot(mmch, { mark: [mmch.locator('#EspisNumber'), mmch.getByRole('button', { name: 'Uložit interní údaje' })] }));
  await mmch.getByRole('button', { name: 'Uložit interní údaje' }).click();
  await mmch.waitForLoadState('networkidle');
  m3('Oprava druhu přestupku', `Pokud ${S} zvolila nesprávný druh, může ho opravit člen skupiny, kam případ právě patří: vyplňte <b>povinný důvod</b>
    a zvolte <b>Opravit</b>. Případ tím přejde do druhé skupiny – pokud v ní nejste, přestanete ho vidět. Údaj ${S} v protokolu zůstává,
    oprava se zapíše do historie a auditu. Případ „Neurčeno“ zařadí kdokoli z ${R} volbou <b>Zařadit jako</b>.`,
    await shot(mmch, { mark: [mmch.locator('#druh-prestupku')] }));
  m3('Změna data skartace', `Datum skartace změníte výběrem nového data v kalendáři (nejdříve zítra) a tlačítkem <b>Změnit datum skartace</b>.
    Údaj v protokolu zůstává, změna (kdo, kdy, staré a nové datum) se zapíše do historie a auditu. ${S} změnu nevidí.`,
    await shot(mmch, { mark: [mmch.locator('#datum-skartace-form')] }));
  await mmch.context().close();

  // --- Administrátor: audit, skartace, avíza ---
  const admOps = chapter('admin', 'Audit, skartace a avíza', '');
  await admin.goto(`${APP}/Admin/Audit`);
  admOps('Auditní log', `Filtrujte podle operace, uživatele, objektu a data. <b>(1) Export CSV</b> (včetně druhu přestupku) otevřete v Excelu,
    <b>(2) Tisk</b> připraví tiskovou verzi. Audit nelze upravit ani smazat.`,
    await shot(admin, { mark: [admin.getByRole('link', { name: /Export CSV/ }), admin.getByRole('link', { name: /Tisk/ })] }));
  await admin.goto(`${APP}/Admin/Retention`);
  admOps('Skartační přehled', `Počty případů po termínu, do 30 dní, pozastavených a nepřevzatých, režim a poslední běh skartační úlohy – bez obsahu případů.
    U případu lze skartaci <b>pozastavit</b> s důvodem. Výmaz provádí jen denní úloha (bez tlačítka); dokud ji správce serveru nezapne,
    jen vypisuje do logu, co by vymazala.`,
    await shot(admin, { area: admin.locator('main') }));
  await admin.goto(`${APP}/Admin/Outbox`);
  admOps('Fronta avíz', `Stav e-mailových avíz o předání a bezpečnostních avíz. Zvýrazněná karta ukazuje <b>příjemce avíz podle skupin</b>:
    avízo o předání dostane každý aktivní uživatel ${R} s e-mailem ve skupině podle druhu přestupku (nejvýše jeden e-mail na případ).
    Skupina bez takových uživatelů použije záložní adresy z konfigurace a přehled správy systému na to upozorní.
    Selhané avízo po opravě nastavení odešlete znovu tlačítkem <b>Zkusit znovu</b>.`,
    await shot(admin, { mark: [admin.locator('.card').filter({ hasText: 'Příjemci avíz o předání' }).first()] }));
  await admin.goto(`${APP}/Admin/Settings`);
  admOps('Nastavení – podatelna', `V menu <b>Nastavení</b> zapnete <b>(1) odesílání předávacích protokolů do podatelny</b> a zadáte její e-mailovou adresu.
    Po odeslání případu ${S} pak odejde na tuto adresu e-mail se <b>zapečetěným PDF protokolem</b> (předmět s číslem předání a ČJ) – bez videí.
    Výchozí stav je <b>vypnuto</b>; případy odeslané v době vypnutí se nedoposílají. E-mail jde přes frontu avíz s opakováním, výsledek
    (odesláno / chyba) je v auditu, v seznamu na této stránce a v detailu případu u ${R}. Tlačítkem <b>(2) Odeslat testovací e-mail do podatelny</b>
    ověříte doručení bez skutečného případu (předmět „TEST –“, testovací PDF). Každá změna nastavení se zapíše do auditu.`,
    await shot(admin, { mark: [admin.getByLabel('Odesílat protokoly do podatelny'), admin.locator('#podatelna-test')], area: admin.locator('main') }));
  await admin.context().close();
}

// ------------------------------------------------------------------------------------------
// Sazba PDF
// ------------------------------------------------------------------------------------------
const esc = s => String(s).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' })[c]);

async function dataUrl(file) {
  const ext = path.extname(file).toLowerCase();
  const mime = ext === '.svg' ? 'image/svg+xml' : ext === '.png' ? 'image/png' : 'image/jpeg';
  return `data:${mime};base64,${(await fs.readFile(file)).toString('base64')}`;
}

async function renderGuide(browser, role, info, logo) {
  const g = guides[role];
  const fill = s => s.replaceAll('{S}', info.senderShort).replaceAll('{R}', info.recipientShort);
  const title = fill(g.title);
  const date = new Intl.DateTimeFormat('cs-CZ', { day: 'numeric', month: 'long', year: 'numeric' }).format(new Date());
  let n = 0;
  const chapters = [];
  for (const [ci, c] of g.chapters.entries()) {
    const steps = [];
    for (const s of c.steps) {
      steps.push(`<section class="step"><h3><span class="no">${++n}</span>${esc(s.title)}</h3><p>${s.text}</p>
        ${s.img ? `<img src="${await dataUrl(s.img)}" alt="">` : ''}</section>`);
    }
    // Nadpis kapitoly drží s prvním krokem (nezůstane sám dole na straně).
    const head = `<h2>${ci + 1}. ${esc(c.title)}</h2>${c.intro ? `<p class="intro">${esc(c.intro)}</p>` : ''}`;
    chapters.push(`<section class="chapter"><div class="keep">${head}${steps[0] ?? ''}</div>${steps.slice(1).join('')}</section>`);
  }
  const toc = g.chapters.map((c, i) => `<li>${i + 1}. ${esc(c.title)}</li>`).join('');
  const html = `<!doctype html><html lang="cs"><head><meta charset="utf-8"><title>${esc(title)} – ${esc(info.appTitle)}</title><style>
    @page { size: A4; margin: 16mm 15mm 18mm; }
    * { box-sizing: border-box; }
    body { font-family: 'DejaVu Sans', 'Liberation Sans', Arial, sans-serif; font-size: 10.5pt; color: #1e2b38; line-height: 1.45; margin: 0; }
    .cover { height: 250mm; display: flex; flex-direction: column; justify-content: space-between; page-break-after: always; }
    .cover .logo { height: 34mm; margin-top: 18mm; }
    .cover .logo img { height: 100%; }
    .cover h1 { font-size: 26pt; color: #1b4963; margin: 14mm 0 4mm; line-height: 1.2; }
    .cover .sub { font-size: 13pt; color: #44576a; margin: 0 0 10mm; }
    .cover .app { font-size: 12pt; font-weight: 700; color: #215b7c; }
    .cover .orgs { color: #44576a; margin-top: 2mm; }
    .cover table { border-collapse: collapse; margin-top: 12mm; font-size: 10.5pt; }
    .cover td { padding: 1.5mm 6mm 1.5mm 0; vertical-align: top; }
    .cover td:first-child { color: #66778a; }
    .cover .toc { margin-top: 10mm; } .cover .toc ol { list-style: none; padding: 0; margin: 2mm 0 0; columns: 2; }
    .cover .note { font-size: 9pt; color: #66778a; border-top: 1px solid #cfd9e2; padding-top: 3mm; }
    .bar { height: 3mm; background: linear-gradient(90deg, #215b7c 0 60%, #c8d200 60% 80%, #f29400 80%); border-radius: 1.5mm; }
    h2 { font-size: 16pt; color: #1b4963; border-bottom: 2px solid #b6d5e9; padding-bottom: 2mm; margin: 0 0 4mm; }
    .chapter { margin-top: 9mm; } .chapter:first-of-type { margin-top: 0; }
    h2 { break-after: avoid; } .keep { break-inside: avoid; }
    .intro { color: #44576a; margin: 0 0 4mm; }
    .step { break-inside: avoid; margin: 0 0 7mm; }
    .step h3 { font-size: 12pt; margin: 0 0 1.5mm; display: flex; align-items: center; gap: 3mm; color: #1e2b38; }
    .step .no { display: inline-block; min-width: 8mm; height: 8mm; line-height: 8mm; border-radius: 4mm; background: #215b7c; color: #fff; text-align: center; font-size: 11pt; }
    .step p { margin: 0 0 2.5mm; }
    .step img { display: block; max-width: 100%; max-height: 102mm; margin: 0 auto; border: 1px solid #cfd9e2; border-radius: 2mm; }
  </style></head><body>
  <section class="cover">
    <div>
      <div class="bar"></div>
      <div class="logo"><img src="${await dataUrl(logo)}" alt=""></div>
      <h1>${esc(title)}</h1>
      <p class="sub">${esc(fill(g.subtitle))}</p>
      <div class="app">${esc(info.appTitle)}</div>
      <div class="orgs">${esc(info.sender)} (${esc(info.senderShort)}) → ${esc(info.recipient)} (${esc(info.recipientShort)})</div>
      <table>
        <tr><td>Verze aplikace</td><td><b>${esc(info.version)}</b>${info.revision ? ` <span style="color:#66778a">(${esc(info.revision)})</span>` : ''}</td></tr>
        <tr><td>Datum vydání návodu</td><td><b>${esc(date)}</b></td></tr>
      </table>
      <div class="toc"><b>Obsah</b><ol>${toc}</ol></div>
    </div>
    <div class="note">Snímky obrazovek obsahují výhradně <b>syntetická (smyšlená) data</b>. Místa, kam kliknout, jsou zvýrazněna oranžovým rámečkem;
      čísla v textu odpovídají číslům u rámečků. Aktuální nápovědu najdete v aplikaci pod ikonou <b>?</b> v horní liště.</div>
  </section>
  ${chapters.join('')}
  </body></html>`;

  const htmlFile = path.join(WORK, `navod-${role}.html`);
  await fs.writeFile(htmlFile, html);
  const page = await browser.newPage();
  await page.goto(`file://${htmlFile}`);
  await page.waitForLoadState('load');
  const footer = `<div style="font-size:8px;width:100%;padding:0 15mm;color:#66778a;display:flex;justify-content:space-between;font-family:sans-serif">
    <span>${esc(title)} · ${esc(info.appTitle)} · verze ${esc(info.version)}</span><span>Strana <span class="pageNumber"></span> z <span class="totalPages"></span></span></div>`;
  const pdfBytes = await page.pdf({ format: 'A4', printBackground: true, displayHeaderFooter: true, headerTemplate: '<span></span>', footerTemplate: footer,
    margin: { top: '16mm', bottom: '18mm', left: '15mm', right: '15mm' }, preferCSSPageSize: true, tagged: true, outline: true });
  await page.close();

  const pdf = await PDFDocument.load(pdfBytes);
  pdf.setTitle(`${title} – ${info.appTitle}`, { showInWindowTitleBar: true });
  pdf.setSubject(fill(g.subtitle));
  pdf.setAuthor(info.recipient);
  pdf.setKeywords(['návod', info.senderShort, info.recipientShort, `verze ${info.version}`]);
  pdf.setLanguage('cs-CZ');
  pdf.setCreator('PCR-MMCH generátor návodů (Playwright, pdf-lib)');
  pdf.setProducer('pdf-lib');
  const out = path.join(OUT, `navod-${role}.pdf`);
  await fs.writeFile(out, await pdf.save());
  return { out, pages: pdf.getPageCount() };
}

// ------------------------------------------------------------------------------------------
await fs.rm(WORK, { recursive: true, force: true });
await fs.mkdir(WORK, { recursive: true });
const logo = process.env.NAVODY_LOGO;
const info = await appInfo();
// Formát polí type=date (dd.mm.rrrr) řídí jazyk prohlížeče, ne jen locale kontextu.
const browser = await chromium.launch({ args: ['--lang=cs-CZ'], env: { ...process.env, LANG: 'cs_CZ.UTF-8', LANGUAGE: 'cs' } });
try {
  try {
    await run(browser, info);
  } catch (e) {
    // Diagnostika: adresa, hláška a snímek poslední stránky (jen syntetická data) do výstupního adresáře.
    for (const ctx of browser.contexts()) for (const p of ctx.pages()) {
      const alert = await p.locator('.alert, .field-validation-error, .validation-summary-errors').allInnerTexts().catch(() => []);
      console.error(`Stránka: ${p.url()} ${alert.join(' | ')}`);
      await p.screenshot({ path: path.join(OUT, 'navody-chyba.png') }).catch(() => {});
    }
    throw e;
  }
  for (const role of Object.keys(guides)) {
    if (ONLY && ONLY !== role) continue;
    const { out, pages } = await renderGuide(browser, role, info, logo);
    console.log(`  ${path.basename(out)}: ${pages} stran, ${(await fs.stat(out)).size.toLocaleString('cs-CZ')} B`);
  }
} finally {
  await browser.close();
  await fs.rm(WORK, { recursive: true, force: true });
}
