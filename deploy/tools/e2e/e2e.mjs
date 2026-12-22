// End-to-end průchod hlavních scénářů aplikace (PČR, MMCH, administrátor) se snímky obrazovek.
// Spouští ho run.sh v obrazu mcr.microsoft.com/playwright proti dočasné instanci se syntetickými daty.
// Výstup (/out): results.json, report.html, report.pdf, snimky/*.jpg. `--report-only` jen znovu vysází report z results.json.
import { chromium } from 'playwright-core';
import fs from 'node:fs/promises';
import path from 'node:path';
import crypto from 'node:crypto';
import zlib from 'node:zlib';

const APP = process.env.APP_URL ?? 'http://app:8080';
const MAIL = process.env.MAILPIT_URL ?? 'http://mailpit:8025';
const OUT = '/out';
const WORK = '/tmp/e2e';
const ADMIN = { user: process.env.E2E_ADMIN_USER, password: process.env.E2E_ADMIN_PASSWORD };
const VIEWPORT = { width: 1440, height: 860 };
const SURNAME = 'Zkušebníková';           // syntetický přestupce – nesmí se objevit v avízu
const SURNAME2 = 'Ukázkovský';            // druhý syntetický přestupce (0.14.0) – také ne v avízu
const newPassword = () => 'Tajne-' + crypto.randomUUID().replaceAll('-', '').slice(0, 16) + '-Q7';
const sha256 = buf => crypto.createHash('sha256').update(buf).digest('hex');

const res = { started: new Date().toISOString(), image: process.env.E2E_APP_IMAGE ?? '', app: {}, results: [] };
let shotNo = 0;

async function snap(page, id) {
  await page.waitForLoadState('networkidle').catch(() => {});
  const name = `${String(++shotNo).padStart(2, '0')}-${id}.jpg`;
  await page.screenshot({ path: path.join(OUT, 'snimky', name), type: 'jpeg', quality: 78, fullPage: true, animations: 'disabled', caret: 'hide' });
  return `snimky/${name}`;
}

/** Jedna kontrola: fn vrací text detailu (nebo vyhodí chybu). Snímky přidává přes ctx.shot(page). */
async function check(id, area, name, fn) {
  const r = { id, area, name, ok: false, detail: '', shots: [] };
  const ctx = { shot: async page => r.shots.push(await snap(page, id)) };
  try {
    r.detail = (await fn(ctx)) ?? '';
    r.ok = true;
  } catch (e) {
    r.detail = String(e?.message ?? e).split('\n')[0].slice(0, 400);
    for (const c of browser.contexts()) for (const p of c.pages()) { try { r.shots.push(await snap(p, `${id}-chyba`)); } catch {} break; }
  }
  res.results.push(r);
  console.log(`${r.ok ? 'OK  ' : 'CHYBA'} ${id} ${name}${r.ok ? '' : ' – ' + r.detail}`);
  return r.ok;
}
const expect = (cond, msg) => { if (!cond) throw new Error(msg); };

async function newSession() {
  const ctx = await browser.newContext({ viewport: VIEWPORT, locale: 'cs-CZ', timezoneId: 'Europe/Prague', acceptDownloads: true });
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
async function forcedChange(page, temp) {
  await page.waitForURL(/ChangePassword/);
  const pw = newPassword();
  await page.getByLabel('Současné (dočasné) heslo').fill(temp);
  await page.getByLabel('Nové heslo', { exact: true }).fill(pw);
  await page.getByLabel('Nové heslo znovu').fill(pw);
  await page.getByRole('button', { name: 'Změnit heslo' }).click();
  await page.getByRole('link', { name: 'Pokračovat do aplikace' }).click();
  await page.waitForLoadState('networkidle');
  return pw;
}
async function upload(page, file) {
  await page.locator('#filesInput').setInputFiles(file);
  await page.locator('#uploadQueue .alertline, #uploadQueue .error').first().waitFor({ timeout: 120_000 });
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
// Archiv ZIP bez komprese (stored) s testovacím vzorkem EICAR – skládá se až za běhu, v repozitáři není celý.
function eicarZip() {
  const data = Buffer.from('X5O!P%@AP[4\\PZX54(P^)7CC)7}' + '$' + 'EICAR-STANDARD-ANTIVIRUS-TEST-FILE!' + '$' + 'H+H*');
  const name = Buffer.from('eicar.com');
  const crc = zlib.crc32(data);
  const lh = Buffer.alloc(30); lh.writeUInt32LE(0x04034b50, 0); lh.writeUInt16LE(20, 4); lh.writeUInt32LE(crc, 14);
  lh.writeUInt32LE(data.length, 18); lh.writeUInt32LE(data.length, 22); lh.writeUInt16LE(name.length, 26);
  const cd = Buffer.alloc(46); cd.writeUInt32LE(0x02014b50, 0); cd.writeUInt16LE(20, 4); cd.writeUInt16LE(20, 6); cd.writeUInt32LE(crc, 16);
  cd.writeUInt32LE(data.length, 20); cd.writeUInt32LE(data.length, 24); cd.writeUInt16LE(name.length, 28);
  const cdOffset = lh.length + name.length + data.length;
  const eocd = Buffer.alloc(22); eocd.writeUInt32LE(0x06054b50, 0); eocd.writeUInt16LE(1, 8); eocd.writeUInt16LE(1, 10);
  eocd.writeUInt32LE(cd.length + name.length, 12); eocd.writeUInt32LE(cdOffset, 16);
  return Buffer.concat([lh, name, data, cd, name, eocd]);
}
async function download(page, locator) {
  const [d] = await Promise.all([page.waitForEvent('download'), locator.click()]);
  const file = path.join(WORK, `dl-${crypto.randomUUID()}`);
  await d.saveAs(file);
  return { name: d.suggestedFilename(), buf: await fs.readFile(file) };
}
/** Stav odpovědi bez přesměrování (cookie relace stránky). */
async function rawGet(page, url) {
  const r = await page.request.get(url, { maxRedirects: 0, failOnStatusCode: false });
  return { status: r.status(), location: r.headers()['location'] ?? '', type: r.headers()['content-type'] ?? '' };
}
const denied = r => r.status !== 200;
async function makeVideo(label, seconds) {
  const p = await browser.newPage();
  const b64 = await p.evaluate(async ({ label, seconds }) => {
    const c = document.createElement('canvas'); c.width = 640; c.height = 360; document.body.appendChild(c);
    const g = c.getContext('2d');
    const rec = new MediaRecorder(c.captureStream(25), { mimeType: 'video/mp4;codecs=vp9', videoBitsPerSecond: 300_000 });
    const chunks = []; rec.ondataavailable = e => chunks.push(e.data);
    const start = performance.now();
    const draw = () => { const t = (performance.now() - start) / 1000;
      g.fillStyle = '#16324a'; g.fillRect(0, 0, 640, 360); g.fillStyle = '#c8d200'; g.fillRect(60 + t * 80, 220, 110, 44);
      g.fillStyle = '#fff'; g.font = 'bold 24px sans-serif'; g.fillText('SYNTETICKÝ ZÁZNAM – E2E TEST', 24, 46); g.font = '18px sans-serif'; g.fillText(label, 24, 76); };
    const timer = setInterval(draw, 40); draw(); rec.start(500);
    await new Promise(r => setTimeout(r, seconds * 1000)); await new Promise(r => { rec.onstop = r; rec.stop(); }); clearInterval(timer);
    const u = new Uint8Array(await new Blob(chunks).arrayBuffer()); let s = '';
    for (let i = 0; i < u.length; i += 0x8000) s += String.fromCharCode(...u.subarray(i, i + 0x8000));
    return btoa(s);
  }, { label, seconds });
  await p.close();
  return Buffer.from(b64, 'base64');
}

// ------------------------------------------------------------------------------------------
async function run() {
  const live = await (await fetch(`${APP}/health/live`)).json();
  const help = await (await fetch(`${APP}/Napoveda`)).text();
  const m = help.match(/organizacemi (.+?) \((.+?)\) a (.+?) \((.+?)\)\./);
  res.app = { version: live.version, revision: live.revision, S: m?.[2] ?? 'PČR', R: m?.[4] ?? 'MMCH' };
  const { S, R } = res.app;
  const v1 = path.join(WORK, 'e2e-kamera-1.mp4'), v2 = path.join(WORK, 'e2e-kamera-2.mp4'), bad = path.join(WORK, 'neni-video.mp4');
  await fs.writeFile(v1, await makeVideo('Kamera 1 · E2E (syntetická data)', 4));
  await fs.writeFile(v2, await makeVideo('Kamera 2 · E2E (syntetická data)', 3));
  await fs.writeFile(bad, 'Toto není video, jen text s příponou .mp4.\n'.repeat(50));
  const hashes = { 'e2e-kamera-1.mp4': sha256(await fs.readFile(v1)), 'e2e-kamera-2.mp4': sha256(await fs.readFile(v2)) };
  // Syntetický záznam Dahua (.dav, 0.14.0): hlavička rámce „DHAV“ + náhodná data (aplikace kontroluje jen hlavičku).
  const dav = path.join(WORK, 'e2e-dahua-kamera.dav');
  await fs.writeFile(dav, Buffer.concat([Buffer.from('DHAV'), Buffer.from([0xfd, 0, 0, 0, 0x10, 0, 0, 0]), crypto.randomBytes(256 * 1024)]));
  const davHash = sha256(await fs.readFile(dav));
  const st = {};   // sdílený stav mezi kroky

  // ---------- Nepřihlášený ----------
  const anon = await newSession();
  await check('AN-01', 'Nepřihlášený', 'Přihlašovací stránka, bezpečnostní hlavičky a cookie', async c => {
    const r = await anon.goto(`${APP}/Account/Login`);
    const h = r.headers();
    const want = { 'content-security-policy': /script-src 'self'/, 'x-frame-options': /DENY/, 'x-content-type-options': /nosniff/, 'referrer-policy': /no-referrer/ };
    for (const [k, re] of Object.entries(want)) expect(re.test(h[k] ?? ''), `hlavička ${k} chybí nebo neodpovídá: ${h[k]}`);
    expect(!/unsafe-inline/.test(h['content-security-policy']), 'CSP povoluje unsafe-inline');
    const cookies = await anon.context().cookies();
    const af = cookies.find(x => /Antiforgery|\.af$/i.test(x.name));
    const desc = cookies.map(x => `${x.name.replace(/\.AspNetCore\./, '')}: HttpOnly=${x.httpOnly}, SameSite=${x.sameSite}, Secure=${x.secure}`).join('; ');
    expect(af && af.httpOnly && af.sameSite === 'Strict', `antiforgery cookie: ${desc || 'žádná'}`);
    await c.shot(anon);
    return `CSP bez unsafe-inline, X-Frame-Options DENY, nosniff, Referrer-Policy no-referrer; ${desc} (Secure jen za HTTPS – zde vypnuto proměnnou Security__RequireHttpsCookies)`;
  });
  await check('AN-02', 'Nepřihlášený', 'Chráněné stránky a soubory vyžadují přihlášení', async () => {
    const urls = ['/Pcr/Cases', '/Mmch/Cases', '/Admin/Users', '/Napoveda/Navod/pcr'];
    const out = [];
    for (const u of urls) { const r = await rawGet(anon, APP + u); expect(r.status !== 200, `${u} vrátil 200 bez přihlášení`); out.push(`${u} → ${r.status}`); }
    return out.join('; ');
  });
  await check('AN-03', 'Nepřihlášený', 'Špatné heslo neprojde', async c => {
    await login(anon, ADMIN.user, 'spatne-heslo-' + crypto.randomUUID());
    expect(/Login/.test(anon.url()), 'po špatném hesle neproběhl návrat na přihlášení');
    await c.shot(anon);
    return 'zůstává na přihlášení s chybovou hláškou';
  });

  // ---------- Administrátor: první přihlášení, uživatelé ----------
  const admin = await newSession();
  await check('AD-01', 'Administrátor', 'První přihlášení s dočasným heslem vynutí změnu hesla', async c => {
    await login(admin, ADMIN.user, ADMIN.password);
    await admin.waitForURL(/ChangePassword/);
    await c.shot(admin);
    st.adminPw = await forcedChange(admin, ADMIN.password);
    await c.shot(admin);
    return 'přesměrováno na změnu hesla, nové heslo uloženo';
  });
  // Útvar PČR z číselníku (0.12.1) – založit, pokud ještě není.
  async function ensureUnit(name) {
    await admin.goto(`${APP}/Admin/Units`);
    if (await admin.locator('input[name="Name"]').evaluateAll((els, n) => els.some(e => e.value === n), name)) return;
    await admin.locator('#new-name').fill(name);
    await admin.getByRole('button', { name: 'Přidat útvar' }).click();
    await admin.waitForLoadState('networkidle');
  }
  async function createUser(u) {
    if (u.role === 'Pcr') await ensureUnit('Obvodní oddělení Zkušební (syntetické)');
    await admin.goto(`${APP}/Admin/Users/New`);
    await admin.getByLabel('Přihlašovací jméno').fill(u.userName);
    await admin.getByLabel('Celé jméno').fill(u.fullName);
    await admin.getByLabel('E-mail (volitelný)').fill(u.email);
    await admin.getByLabel('Role').selectOption(u.role);
    if (u.role === 'Pcr') {
      await admin.getByLabel('Útvar', { exact: true }).selectOption({ label: 'Obvodní oddělení Zkušební (syntetické)' });
      await admin.getByLabel('Služební číslo (volitelné)').fill('000999');
      await admin.getByLabel('Telefon (volitelný)').fill('+420 000 000 999');
    }
    for (const g of u.groups ?? []) await admin.getByLabel(g, { exact: true }).check();
    await admin.getByRole('button', { name: 'Založit uživatele' }).click();
    const secret = admin.locator('.secret');
    await secret.waitFor();
    return (await secret.textContent()).trim();
  }
  await check('AD-02', 'Administrátor', `Založení uživatelů ${S} a ${R} (role, skupiny, profil předávajícího)`, async c => {
    st.pcrTemp = await createUser({ userName: 'pcr.e2e', fullName: 'Petr Zkušební', email: 'pcr.e2e@example.invalid', role: 'Pcr' });
    st.pcr2Temp = await createUser({ userName: 'pcr2.e2e', fullName: 'Pavel Nepoužitý', email: 'pcr2.e2e@example.invalid', role: 'Pcr' });
    st.mmchTemp = await createUser({ userName: 'mmch.e2e', fullName: 'Eva Zkušební', email: 'mmch.e2e@example.invalid', role: 'Mmch',
      groups: ['Dopravní přestupky', 'Obecné a ostatní přestupky'] });
    await admin.locator('.secret').evaluateAll(els => els.forEach(e => { e.textContent = '•••••••••••••'; }));
    await c.shot(admin);
    await admin.goto(`${APP}/Admin/Users`);
    for (const u of ['pcr.e2e', 'pcr2.e2e', 'mmch.e2e']) expect(await admin.locator('tr', { hasText: u }).count() === 1, `${u} chybí v seznamu`);
    await c.shot(admin);
    return 'pcr.e2e, pcr2.e2e (Pcr), mmch.e2e (Mmch, obě skupiny); dočasné heslo zobrazeno jednou (na snímku zakryté)';
  });
  await check('AD-03', 'Administrátor', 'Přístup odepřen: administrátor nevidí obsah případů', async c => {
    await admin.goto(`${APP}/Pcr/Cases/New`);
    await admin.locator('#pristup-odepren').waitFor();
    await c.shot(admin);
    await admin.goto(`${APP}/Mmch/Cases`);
    await admin.locator('#pristup-odepren').waitFor();
    return '/Pcr/Cases/New i /Mmch/Cases → stránka Přístup odepřen';
  });
  // Podatelna (0.13.0): výchozí stav vypnuto, zapnutí s auditem, testovací e-mail s PDF do Mailpitu.
  const FILING = 'podatelna-e2e@example.invalid';
  async function mailpitWait(pred, what) {
    for (let i = 0; i < 45; i++) {
      const msgs = (await (await fetch(`${MAIL}/api/v1/messages?limit=200`)).json()).messages ?? [];
      const m = msgs.find(pred);
      if (m) return await (await fetch(`${MAIL}/api/v1/message/${m.ID}`)).json();
      await new Promise(r => setTimeout(r, 2000));
    }
    throw new Error(`${what} nedorazil(o) do Mailpitu`);
  }
  await check('AD-03A', 'Administrátor', 'Podatelna: výchozí stav vypnuto, zapnutí a testovací e-mail s PDF (Mailpit)', async c => {
    await admin.goto(`${APP}/Admin/Settings`);
    expect((await admin.locator('#podatelna-stav').innerText()).includes('Vypnuto'), 'podatelna není ve výchozím stavu vypnutá');
    await admin.getByLabel('E-mailová adresa podatelny').fill(FILING);
    await admin.getByLabel('Odesílat protokoly do podatelny').check();
    await admin.getByRole('button', { name: 'Uložit nastavení podatelny' }).click();
    await admin.locator('#podatelna-stav', { hasText: 'Zapnuto' }).waitFor();
    await admin.getByRole('button', { name: 'Odeslat testovací e-mail do podatelny' }).click();
    const full = await mailpitWait(m => (m.Subject ?? '').startsWith('TEST – ') && (m.To ?? []).some(t => t.Address === FILING), 'testovací e-mail');
    const pdf = (full.Attachments ?? []).filter(a => a.ContentType === 'application/pdf');
    expect(pdf.length === 1 && (full.Attachments ?? []).length === 1, `testovací e-mail má ${(full.Attachments ?? []).length} příloh`);
    await admin.goto(`${APP}/Admin/Audit`);
    expect((await admin.locator('main').innerText()).includes('Změna nastavení podatelny'), 'změna nastavení podatelny není v auditu');
    await admin.goto(`${APP}/Admin/Settings`);
    await c.shot(admin);
    return `zapnuto na ${FILING}; „${full.Subject}“ s přílohou ${pdf[0].FileName}; změna v auditu`;
  });

  // ---------- PČR ----------
  const pcr = await newSession();
  await check('PC-01', S, 'Přihlášení, změna dočasného hesla, přehled', async c => {
    await login(pcr, 'pcr.e2e', st.pcrTemp);
    st.pcrPw = await forcedChange(pcr, st.pcrTemp);
    await pcr.locator('#pocty').waitFor();
    await c.shot(pcr);
    return 'přehled s dlaždicemi';
  });
  await check('PC-02', S, 'Založení případu (krok 1 – údaje, dva přestupci: přidat / odebrat řádek)', async c => {
    await pcr.goto(`${APP}/Pcr/Cases/New`);
    await pcr.locator('input[name="Input.OffenseKind"][value="Traffic"]').check();
    await pcr.getByLabel('Číslo jednací (ČJ)').fill('E2E-1/2026');
    await pcr.getByLabel('Název případu').fill('E2E test – nedovolené stání (syntetické)');
    await pcr.locator('#Input_Offenders_0__Surname').fill(SURNAME);
    await pcr.locator('#Input_Offenders_0__GivenName').fill('Alena');
    await pcr.locator('#Input_Offenders_0__BirthDate').fill('1990-01-01');
    await pcr.getByLabel('Popis případu').fill('Syntetický popis pro E2E test.');
    // Přidat dalšího přestupce (odeslání formuláře bez uložení), vyplnit; přidat třetí řádek a odebrat ho.
    await pcr.getByRole('button', { name: /Přidat dalšího přestupce/ }).click();
    await pcr.locator('#Input_Offenders_1__Surname').waitFor();
    expect(await pcr.locator('#Input_Offenders_0__Surname').inputValue() === SURNAME, 'po přidání řádku zmizel první přestupce');
    await pcr.locator('#Input_Offenders_1__Surname').fill(SURNAME2);
    await pcr.locator('#Input_Offenders_1__GivenName').fill('Petr');
    await pcr.getByRole('button', { name: /Přidat dalšího přestupce/ }).click();
    await pcr.locator('#Input_Offenders_2__Surname').waitFor();
    await pcr.getByRole('button', { name: 'Odebrat přestupce 3' }).click();
    await pcr.locator('#Input_Offenders_1__Surname').waitFor();
    expect(await pcr.locator('.offender-row').count() === 2, 'po odebrání nezůstaly 2 řádky přestupců');
    expect(await pcr.locator('#Input_Offenders_1__Surname').inputValue() === SURNAME2, 'druhý přestupce se ztratil');
    expect(await pcr.getByLabel('Popis případu').inputValue() === 'Syntetický popis pro E2E test.', 'popis se při přidání řádku ztratil');
    await c.shot(pcr);
    await pcr.getByRole('button', { name: /Uložit a pokračovat/ }).click();
    await pcr.waitForURL(/\/Videos/);
    st.pcrCaseUrl = pcr.url().replace(/\/Videos.*$/, '');
    return `případ se 2 přestupci uložen: ${st.pcrCaseUrl.replace(APP, '')}`;
  });
  await check('PC-03', S, 'Upload: soubor, který není video (magické bajty), je odmítnut', async c => {
    await pcr.locator('#filesInput').setInputFiles(bad);
    await pcr.locator('#uploadQueue .error').first().waitFor({ timeout: 60_000 });
    const msg = (await pcr.locator('#uploadQueue .error').first().innerText()).trim();
    await c.shot(pcr);
    await pcr.reload();
    return `odmítnuto: „${msg}“`;
  });
  await check('PC-04', S, 'Upload dvou videí (streamovaně, SHA-256) a údaje o záznamu', async c => {
    await upload(pcr, v1);
    await upload(pcr, v2);
    const details = pcr.locator('details').first();
    await details.locator('summary').click();
    await details.locator('input[name="recordedAt"]').fill('2026-07-01T10:30');
    await details.locator('input[name="source"]').fill('Kamera 1, Zkušební ulice');
    await details.getByRole('button', { name: /Uložit údaje o záznamu/ }).click();
    await pcr.waitForLoadState('networkidle');
    const body = await pcr.locator('main').innerText();
    for (const f of Object.keys(hashes)) expect(body.includes(f), `${f} chybí v seznamu příloh`);
    await c.shot(pcr);
    return `2 videa nahrána (${Object.entries(hashes).map(([f, h]) => `${f} ${h.slice(0, 12)}…`).join(', ')})`;
  });
  await check('PC-04A', S, 'Antivir: ZIP s testovacím vzorkem EICAR je zachycen, zablokuje odeslání a jde odebrat', async c => {
    const file = path.join(WORK, 'test-eicar.zip');
    await fs.writeFile(file, eicarZip());
    await upload(pcr, file);
    const row = pcr.locator('.fileitem', { hasText: 'test-eicar.zip' });
    const text = await row.innerText();
    expect(/Zavirovaný/.test(text) && /Eicar/i.test(text), `ZIP s EICAR nebyl zachycen: ${text}`);
    await c.shot(pcr);
    await pcr.goto(`${st.pcrCaseUrl}/Review`);
    const review = await pcr.locator('main').innerText();
    expect(/zachytila antivirová kontrola/.test(review), 'rekapitulace neupozorňuje na zavirovaný soubor');
    await pcr.goto(`${st.pcrCaseUrl}/Videos`);
    await pcr.locator('.fileitem', { hasText: 'test-eicar.zip' }).getByRole('button', { name: 'Odebrat' }).click();
    await pcr.waitForLoadState('networkidle');
    expect(await pcr.locator('.fileitem', { hasText: 'test-eicar.zip' }).count() === 0, 'zavirovaný soubor nejde odebrat');
    return `zachyceno: ${text.match(/Antivir: [^\n]*/)?.[0] ?? 'Zavirovaný'}; po odebrání lze pokračovat`;
  });
  await check('PC-05', S, 'Souběžné dvojí odeslání vytvoří jediné předání', async c => {
    const p2 = await pcr.context().newPage();
    for (const p of [pcr, p2]) { await p.goto(`${st.pcrCaseUrl}/Review`); await p.locator('#Confirm').check(); }
    await c.shot(pcr);
    const btn = p => p.getByRole('button', { name: `Odeslat na ${R}` });
    const [r1, r2] = await Promise.all([pcr.waitForNavigation().then(() => 'ok', e => e.message), p2.waitForNavigation().then(() => 'ok', e => e.message), btn(pcr).click(), btn(p2).click()]);
    await pcr.waitForLoadState('networkidle'); await p2.waitForLoadState('networkidle');
    const texts = [await pcr.locator('main').innerText(), await p2.locator('main').innerText()];
    expect(!texts.some(t => /Internal Server Error|Došlo k chybě/.test(t)), 'jedna z odpovědí je chyba serveru');
    const nums = new Set(texts.flatMap(t => t.match(/PRE-\d{4}-\d{6}/g) ?? []));
    await c.shot(p2);
    await p2.close();
    await pcr.goto(st.pcrCaseUrl);
    st.handover = (await pcr.locator('main').innerText()).match(/PRE-\d{4}-\d{6}/)?.[0];
    expect(st.handover, 'v detailu chybí číslo předání');
    expect(nums.size <= 1, `vznikla různá čísla předání: ${[...nums].join(', ')}`);
    await c.shot(pcr);
    return `obě odeslání doběhla (${r1}/${r2}); jediné předání ${st.handover}`;
  });
  await check('PC-06', S, 'Předávací protokol PDF ke stažení', async () => {
    const d = await download(pcr, pcr.getByRole('link', { name: /Stáhnout předávací protokol/ }));
    expect(d.buf.subarray(0, 5).toString() === '%PDF-', 'stažený soubor není PDF');
    await fs.writeFile(path.join(OUT, 'protokol-e2e-synteticky.pdf'), d.buf);
    return `${d.name}, ${d.buf.length.toLocaleString('cs-CZ')} B (uložen jako protokol-e2e-synteticky.pdf)`;
  });
  await check('PC-07', S, 'Po odeslání je případ zamčený (úpravy a upload nelze)', async c => {
    const out = [];
    for (const suffix of ['/Edit', '/Videos', '/Review']) {
      await pcr.goto(st.pcrCaseUrl + suffix);
      const editable = await pcr.locator('#filesInput, input[name="Input.Title"], #Confirm:not([disabled])').count();
      expect(editable === 0, `${suffix} stále nabízí úpravu`);
      out.push(`${suffix} → ${pcr.url().replace(APP, '')}`);
    }
    await c.shot(pcr);
    return out.join('; ');
  });
  await check('PC-08', S, `Přístup odepřen na stránky ${R} a stažení návodu ${S}`, async c => {
    await pcr.goto(`${APP}/Mmch/Cases`);
    await pcr.locator('#pristup-odepren').waitFor();
    await c.shot(pcr);
    await pcr.goto(`${APP}/`);
    const d = await download(pcr, pcr.locator('#navod-ikona'));
    expect(/^Navod-.+-v\d+\.\d+\.\d+\.pdf$/.test(d.name) && d.buf.subarray(0, 5).toString() === '%PDF-', `návod: ${d.name}`);
    const other = await rawGet(pcr, `${APP}/Napoveda/Navod/mmch`);
    expect(other.status === 404, `návod jiné role vrátil ${other.status}`);
    return `Přístup odepřen OK; návod ${d.name} (${d.buf.length.toLocaleString('cs-CZ')} B); návod MMCH → 404`;
  });
  // druhý případ (obecný) pro přehled MMCH
  await check('PC-09', S, 'Druhý případ (Obecný a ostatní) – celý průvodce, video + záznam Dahua .dav', async () => {
    await pcr.goto(`${APP}/Pcr/Cases/New`);
    await pcr.locator('input[name="Input.OffenseKind"][value="General"]').check();
    await pcr.getByLabel('Číslo jednací (ČJ)').fill('E2E-2/2026');
    await pcr.getByLabel('Název případu').fill('E2E test – rušení nočního klidu (syntetické)');
    await pcr.getByLabel('Příjmení').fill('Vzorová');
    await pcr.getByRole('button', { name: /Uložit a pokračovat/ }).click();
    await pcr.waitForURL(/\/Videos/);
    await upload(pcr, v2);
    await upload(pcr, dav);   // záznam Dahua – stejný upload a antivirová kontrola jako u videa
    expect((await pcr.locator('main').innerText()).includes('e2e-dahua-kamera.dav'), 'soubor .dav chybí v seznamu příloh');
    await pcr.goto(pcr.url().replace(/\/Videos.*$/, '/Review'));
    await pcr.locator('#Confirm').check();
    await pcr.getByRole('button', { name: `Odeslat na ${R}` }).click();
    await pcr.waitForLoadState('networkidle');
    return (await pcr.locator('main').innerText()).match(/PRE-\d{4}-\d{6}/)?.[0] ?? 'odesláno';
  });

  // ---------- MMCH ----------
  const mmch = await newSession();
  await check('MM-01', R, 'Přihlášení, přehled a seznam přijatých případů', async c => {
    await login(mmch, 'mmch.e2e', st.mmchTemp);
    st.mmchPw = await forcedChange(mmch, st.mmchTemp);
    await mmch.locator('#pocty').waitFor();
    await c.shot(mmch);
    await mmch.goto(`${APP}/Mmch/Cases`);
    const rows = await mmch.locator('tr', { hasText: 'E2E-1/2026' }).count();
    expect(rows === 1, `případ E2E-1/2026 je v seznamu ${rows}×`);
    const row = await mmch.locator('tr', { hasText: 'E2E-1/2026' }).innerText();
    expect(row.includes('a další 1'), `v přehledu chybí „a další 1“: ${row}`);
    await c.shot(mmch);
    // Hledání podle druhého přestupce.
    await mmch.goto(`${APP}/Mmch/Cases?q=${encodeURIComponent(SURNAME2)}`);
    expect(await mmch.locator('tr', { hasText: 'E2E-1/2026' }).count() === 1, 'hledání podle druhého přestupce nenašlo E2E-1/2026');
    return 'E2E-1/2026 v seznamu právě jednou, „a další 1“, nalezen i podle druhého přestupce';
  });
  await check('MM-02', R, 'Detail, přehrání a stažení videa (SHA-256 shodné s nahraným)', async c => {
    await mmch.locator('tr', { hasText: 'E2E-1/2026' }).getByRole('link').first().click();
    await mmch.waitForLoadState('networkidle');
    st.mmchDetail = mmch.url().split('?')[0];
    await c.shot(mmch);
    await mmch.goto(`${st.mmchDetail}?tab=videa`);
    const link = mmch.locator('main').getByRole('link', { name: 'Stáhnout', exact: true }).first();
    st.videoUrl = new URL(await link.getAttribute('href'), APP).href;
    const d = await download(mmch, link);
    expect(Object.values(hashes).includes(sha256(d.buf)), `SHA-256 staženého ${d.name} neodpovídá nahranému`);
    await mmch.getByRole('link', { name: 'Přehrát' }).first().click();
    await mmch.waitForLoadState('networkidle');
    const ok = await mmch.locator('video').first().evaluate(v => new Promise(r => { v.muted = true; v.onloadeddata = () => r(v.error === null); v.onerror = () => r(false); v.load(); setTimeout(() => r(v.readyState >= 2), 8000); }));
    expect(ok, 'video se v prohlížeči nenačetlo');
    await c.shot(mmch);
    return `staženo ${d.name}, SHA-256 ${sha256(d.buf).slice(0, 16)}… shodné; přehrání v prohlížeči OK`;
  });
  await check('MM-02A', R, 'Detail se všemi přestupci; záznam Dahua .dav jen ke stažení (bez přehrání), SHA-256 shodné', async c => {
    await mmch.goto(st.mmchDetail);
    const main = await mmch.locator('main').innerText();
    expect(main.includes(`${SURNAME.toUpperCase()} Alena`) && main.includes(`${SURNAME2.toUpperCase()} Petr`), 'detail neukazuje oba přestupce');
    await mmch.goto(`${APP}/Mmch/Cases`);
    await mmch.locator('tr', { hasText: 'E2E-2/2026' }).getByRole('link').first().click();
    await mmch.waitForLoadState('networkidle');
    await mmch.goto(`${mmch.url().split('?')[0]}?tab=videa`);
    const item = mmch.locator('main li, main .fileitem, main tr', { hasText: 'e2e-dahua-kamera.dav' }).last();
    const text = await item.innerText();
    expect(/Smart Player/.test(await mmch.locator('main').innerText()), 'chybí poznámka o přehrávači Dahua Smart Player');
    expect(await item.getByRole('link', { name: 'Přehrát' }).count() === 0, '.dav nabízí přehrání');
    const link = item.getByRole('link', { name: 'Stáhnout', exact: true });
    const r = await rawGet(mmch, new URL(await link.getAttribute('href'), APP).href);
    expect(r.status === 200 && r.type.startsWith('application/octet-stream'), `stažení .dav: ${r.status} ${r.type}`);
    const d = await download(mmch, link);
    expect(sha256(d.buf) === davHash, 'SHA-256 staženého .dav neodpovídá nahranému');
    await c.shot(mmch);
    return `${d.name}: application/octet-stream, bez přehrání, SHA-256 ${davHash.slice(0, 16)}… shodné (${text.split('\n')[0]})`;
  });
  await check('MM-03', R, 'Potvrzení převzetí a interní evidence (eSPIS, poznámka)', async c => {
    await mmch.goto(st.mmchDetail);
    await mmch.getByRole('button', { name: /Potvrdit převzetí/ }).click();
    await mmch.waitForLoadState('networkidle');
    await mmch.locator('.tag.green', { hasText: 'Převzato' }).first().waitFor();
    await mmch.locator('#EspisNumber').fill('ESPIS-E2E-0001');
    await mmch.locator('#Note').fill('Syntetická interní poznámka E2E.');
    await mmch.getByRole('button', { name: 'Uložit interní údaje' }).click();
    await mmch.waitForLoadState('networkidle');
    await mmch.reload();
    expect(await mmch.locator('#EspisNumber').inputValue() === 'ESPIS-E2E-0001', 'eSPIS se neuložil');
    await c.shot(mmch);
    return 'stav Převzato, eSPIS ESPIS-E2E-0001 uložen';
  });
  await check('MM-04', R, 'Změna druhu přestupku (oprava s důvodem)', async c => {
    const form = mmch.locator('#druh-prestupku');
    await form.locator('#OffenseKindReason').fill('E2E: jde o přestupek proti veřejnému pořádku (syntetické).');
    await form.getByRole('button', { name: /Opravit na/ }).click();
    await mmch.waitForLoadState('networkidle');
    const txt = await mmch.locator('#druh-prestupku').innerText();
    expect(/Obecn/.test(txt), `druh se nezměnil: ${txt.slice(0, 120)}`);
    await c.shot(mmch);
    return 'Dopravní → Obecný a ostatní (údaj PČR v protokolu zůstává)';
  });
  await check('MM-05', R, 'Změna data skartace a seznam K výmazu', async c => {
    const t = new Date(Date.now() + 86_400_000);
    const iso = t.toLocaleDateString('sv-SE', { timeZone: 'Europe/Prague' });
    await mmch.locator('#NewShredDate').fill(iso);
    await mmch.getByRole('button', { name: 'Změnit datum skartace' }).click();
    await mmch.waitForLoadState('networkidle');
    const shown = (await mmch.locator('#datum-skartace').innerText()).replace(/\s/g, '');
    const [y, mo, d] = iso.split('-').map(Number);
    expect(shown === `${d}.${mo}.${y}`, `datum skartace je „${shown}“, čekáno ${d}.${mo}.${y}`);
    await c.shot(mmch);
    await mmch.goto(`${APP}/Mmch/Skartace`);
    expect((await mmch.locator('main').innerText()).includes(st.handover), `${st.handover} není v seznamu K výmazu`);
    await c.shot(mmch);
    res.shredCandidate = st.handover;
    return `datum skartace ${shown}; ${st.handover} v seznamu K výmazu`;
  });

  // ---------- Přímé URL ke stažení videa (oprávnění) ----------
  await check('BZ-01', 'Bezpečnost', 'Přímá URL videa: PČR, admin i nepřihlášený nedostanou soubor', async () => {
    const anon2 = await newSession();
    const out = [];
    for (const [who, p] of [[S, pcr], ['Admin', admin], ['nepřihlášený', anon2]]) {
      const r = await rawGet(p, st.videoUrl);
      expect(denied(r), `${who} dostal video (${r.status} ${r.type})`);
      out.push(`${who} → ${r.status}${r.location ? ' ' + r.location.replace(APP, '').split('?')[0] : ''}`);
    }
    const ok = await rawGet(mmch, st.videoUrl);
    expect(!denied(ok), `${R} video nedostal (${ok.status})`);
    out.push(`${R} → ${ok.status} ${ok.type}`);
    await anon2.context().close();
    return out.join('; ');
  });
  await check('BZ-02', 'Bezpečnost', `PČR nevidí interní evidenci ${R} ani detail ${R}`, async c => {
    await pcr.goto(st.mmchDetail);
    await pcr.locator('#pristup-odepren').waitFor();
    await pcr.goto(st.pcrCaseUrl);
    const t = await pcr.locator('main').innerText();
    expect(!t.includes('ESPIS-E2E-0001') && !t.includes('Syntetická interní poznámka'), 'PČR vidí interní údaje MMCH');
    await c.shot(pcr);
    return 'detail MMCH → Přístup odepřen; v detailu PČR není eSPIS ani poznámka';
  });

  // ---------- Administrátor: hesla, smazání, audit, avíza, skartace ----------
  await check('AD-04', 'Administrátor', `Reset hesla uživatele ${R} → nové přihlášení s vynucenou změnou`, async c => {
    await admin.goto(`${APP}/Admin/Users`);
    await admin.locator('tr', { hasText: 'mmch.e2e' }).getByRole('link').first().click();
    await admin.getByRole('button', { name: 'Resetovat heslo' }).click();
    const secret = admin.locator('.secret'); await secret.waitFor();
    const temp = (await secret.textContent()).trim();
    await secret.evaluate(e => { e.textContent = '•••••••••••••'; });
    await c.shot(admin);
    const m2 = await newSession();
    await login(m2, 'mmch.e2e', st.mmchPw);
    expect(/Login/.test(m2.url()), 'staré heslo po resetu stále platí');
    await login(m2, 'mmch.e2e', temp);
    await forcedChange(m2, temp);
    await c.shot(m2);
    await m2.context().close();
    return 'staré heslo neplatí, dočasné vynutí změnu';
  });
  await check('AD-05', 'Administrátor', 'Dobrovolná změna vlastního hesla (pravidla ZoKB) a přihlášení novým heslem', async c => {
    await admin.goto(`${APP}/Account/ChangePassword`);
    await admin.getByLabel('Nové heslo', { exact: true }).fill('kratke');
    await c.shot(admin);
    const pw = newPassword();
    await admin.getByLabel(/Současné/).fill(st.adminPw);
    await admin.getByLabel('Nové heslo', { exact: true }).fill(pw);
    await admin.getByLabel('Nové heslo znovu').fill(pw);
    await admin.getByRole('button', { name: 'Změnit heslo' }).click();
    await admin.locator('.alert-success').waitFor();
    const a2 = await newSession();
    await login(a2, ADMIN.user, pw);
    expect(!/Login|ChangePassword/.test(a2.url()), 'přihlášení novým heslem selhalo');
    await a2.context().close();
    st.adminPw = pw;
    await admin.goto(`${APP}/`);
    if (/Login/.test(admin.url())) await login(admin, ADMIN.user, pw);   // změna hesla mohla ukončit relace
    return 'heslo změněno, nové funguje';
  });
  await check('AD-06', 'Administrátor', 'Smazání uživatele bez vazeb (úplně) a s vazbami (anonymizace)', async c => {
    const del = async (login_) => {
      await admin.goto(`${APP}/Admin/Users`);
      await admin.locator('tr', { hasText: login_ }).getByRole('link').first().click();
      const note = await admin.locator('#smazat-uzivatele').innerText();
      await admin.locator('#smazat-uzivatele summary').click();
      await admin.locator('#ConfirmUserName').fill(login_);
      await c.shot(admin);
      await admin.getByRole('button', { name: 'Ano, smazat uživatele' }).click();
      await admin.waitForLoadState('networkidle');
      return /smaže se úplně/.test(note) ? 'úplně' : /anonymizuje/.test(note) ? 'anonymizace' : '?';
    };
    const a = await del('pcr2.e2e');
    const b = await del('pcr.e2e');
    await c.shot(admin);
    await admin.goto(`${APP}/Admin/Users`);
    const list = await admin.locator('main').innerText();
    expect(!list.includes('pcr2.e2e') && !list.includes('pcr.e2e'), 'smazaný login je stále v seznamu');
    expect(a === 'úplně' && b === 'anonymizace', `režim smazání: pcr2=${a}, pcr=${b}`);
    await c.shot(admin);
    return 'pcr2.e2e smazán úplně; pcr.e2e (má případy) anonymizován';
  });
  await check('AD-07', 'Administrátor', 'Auditní log, filtr a export CSV', async c => {
    await admin.goto(`${APP}/Admin/Audit`);
    await c.shot(admin);
    const d = await download(admin, admin.getByRole('link', { name: /Export CSV/ }));
    const csv = d.buf.toString('utf8');
    const lines = csv.trim().split(/\r?\n/);
    expect(lines.length > 20, `CSV má jen ${lines.length} řádků`);
    expect(csv.includes(st.handover), 'CSV neobsahuje číslo předání');
    expect(csv.includes('Smazaný uživatel'), 'CSV nezobrazuje anonymizovaného uživatele');
    return `${d.name}: ${lines.length - 1} událostí, obsahuje ${st.handover} a „Smazaný uživatel (původně …)“`;
  });
  await check('AD-08', 'Administrátor', 'Fronta avíz a doručená avíza (Mailpit) bez osobních údajů', async c => {
    let msgs = [];
    for (let i = 0; i < 45; i++) {
      msgs = (await (await fetch(`${MAIL}/api/v1/messages?limit=200`)).json()).messages ?? [];
      if (msgs.some(m => (m.Subject ?? '').startsWith('Nové předání') && (m.Subject ?? '').includes(st.handover))) break;
      await new Promise(r => setTimeout(r, 2000));
    }
    const av = msgs.find(m => (m.Subject ?? '').startsWith('Nové předání') && (m.Subject ?? '').includes(st.handover));
    expect(av, `avízo s ${st.handover} nedorazilo (zpráv v Mailpitu: ${msgs.length})`);
    const full = await (await fetch(`${MAIL}/api/v1/message/${av.ID}`)).json();
    const body = `${full.Subject}\n${full.Text}\n${full.HTML}`;
    expect(!body.includes(SURNAME) && !body.includes(SURNAME2), 'avízo obsahuje příjmení přestupce');
    expect(!(full.Attachments ?? []).length, 'avízo má přílohu');
    const to = (full.To ?? []).map(x => x.Address).join(', ');
    await admin.goto(`${APP}/Admin/Outbox`);
    await c.shot(admin);
    return `${msgs.length} e-mailů v Mailpitu; avízo „${full.Subject}“ → ${to}; bez přílohy a bez jména přestupce`;
  });
  await check('AD-08A', 'Administrátor', `Podatelna: zapečetěný PDF protokol bez videí, stav v detailu ${R}`, async c => {
    const full = await mailpitWait(m => (m.Subject ?? '').startsWith('Předávací protokol ' + st.handover) && (m.To ?? []).some(t => t.Address === FILING), 'protokol do podatelny');
    const atts = full.Attachments ?? [];
    expect(atts.length === 1 && atts[0].ContentType === 'application/pdf' && atts[0].FileName === `${st.handover}.pdf`,
      `příloha: ${atts.map(a => `${a.FileName} (${a.ContentType})`).join(', ') || 'žádná'}`);
    expect(full.Subject.includes(' – ČJ '), 'předmět bez ČJ');
    await mmch.goto(st.mmchDetail);
    await mmch.locator('#podatelna-stav', { hasText: 'Odesláno' }).waitFor();
    await mmch.locator('#podatelna').scrollIntoViewIfNeeded();
    await c.shot(mmch);
    await admin.goto(`${APP}/Admin/Settings`);
    await admin.getByLabel('Odesílat protokoly do podatelny').uncheck();
    await admin.getByRole('button', { name: 'Uložit nastavení podatelny' }).click();
    await admin.locator('#podatelna-stav', { hasText: 'Vypnuto' }).waitFor();
    return `„${full.Subject}“ → ${FILING}, jediná příloha ${atts[0].FileName} (${atts[0].Size} B); detail ${R}: Odesláno; podatelna opět vypnuta`;
  });
  await check('SK-01', 'Skartace', 'Skartační přehled administrátora v režimu dry-run', async c => {
    await admin.goto(`${APP}/Admin/Retention`);
    const t = await admin.locator('main').innerText();
    expect(/dry-run|jen vypisuje|nemaže/i.test(t), 'přehled neuvádí režim dry-run');
    await c.shot(admin);
    return 'režim: ' + (t.match(/[^\n]*(dry-run|jen vypisuje|nemaže)[^\n]*/i)?.[0] ?? '').trim().slice(0, 160);
  });
  await check('AD-09', 'Administrátor', 'Stažení návodu administrátora z horní lišty', async () => {
    await admin.goto(`${APP}/`);
    const d = await download(admin, admin.locator('#navod-ikona'));
    expect(d.buf.subarray(0, 5).toString() === '%PDF-', 'není PDF');
    return `${d.name}, ${d.buf.length.toLocaleString('cs-CZ')} B`;
  });
  await check('MM-06', R, `Stažení návodu ${R} a Přístup odepřen na stránky ${S}`, async c => {
    await mmch.goto(`${APP}/`);
    if (/Login/.test(mmch.url())) { await login(mmch, 'mmch.e2e', st.mmchPw); }
    const r = await rawGet(mmch, `${APP}/Napoveda/Navod/mmch`);
    await mmch.goto(`${APP}/Pcr/Cases/New`);
    const deniedShown = await mmch.locator('#pristup-odepren, #Input_UserName, [name="Input.UserName"]').count();
    await c.shot(mmch);
    expect(deniedShown > 0, 'stránka PČR se MMCH zobrazila');
    return `návod MMCH → ${r.status} ${r.type}; /Pcr/Cases/New → Přístup odepřen`;
  });
}

// ------------------------------------------------------------------------------------------
const esc = s => String(s).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' })[c]);
async function report() {
  const r = JSON.parse(await fs.readFile(path.join(OUT, 'results.json'), 'utf8'));
  const ok = r.results.filter(x => x.ok).length, all = r.results.length;
  const rows = r.results.map(x => `<tr class="${x.ok ? 'ok' : 'ko'}"><td class="mono">${esc(x.id)}</td><td>${esc(x.area)}</td><td>${esc(x.name)}</td>
    <td class="st">${x.ok ? 'OK' : 'CHYBA'}</td><td>${esc(x.detail)}</td></tr>`).join('');
  const shots = r.results.filter(x => x.shots.length).map(x => `<section class="shot"><h3>${esc(x.id)} – ${esc(x.name)}</h3>
    ${x.shots.map(s => `<figure><img src="${esc(s)}" alt=""><figcaption>${esc(s)}</figcaption></figure>`).join('')}</section>`).join('');
  const html = `<!doctype html><html lang="cs"><head><meta charset="utf-8"><title>E2E test – PCR-MMCH ${esc(r.app.version)}</title><style>
    body{font-family:'DejaVu Sans',Arial,sans-serif;font-size:10pt;color:#1e2b38;margin:16px} h1{color:#1b4963;font-size:18pt} h2{color:#1b4963;border-bottom:2px solid #b6d5e9}
    table{border-collapse:collapse;width:100%} td,th{border:1px solid #cfd9e2;padding:4px 6px;vertical-align:top;text-align:left} th{background:#eef3f7}
    tr.ok .st{color:#1d7a33;font-weight:700} tr.ko .st{color:#b3261e;font-weight:700} tr.ko{background:#fdecea} .mono{font-family:monospace;white-space:nowrap}
    .shot{break-inside:avoid-page} figure{margin:6px 0 14px} img{max-width:100%;max-height:230mm;border:1px solid #cfd9e2} figcaption{font-size:8pt;color:#66778a}
  </style></head><body>
  <h1>End-to-end test – PCR-MMCH ${esc(r.app.version)}</h1>
  <p>Image <b class="mono">${esc(r.image)}</b> (revize ${esc(r.app.revision ?? '')}), spuštěno ${esc(new Date(r.started).toLocaleString('cs-CZ', { timeZone: 'Europe/Prague' }))}.
  Dočasné izolované prostředí (PostgreSQL a úložiště v tmpfs, interní síť, Mailpit), <b>jen syntetická data</b>. Prohlížeč Chromium (Playwright 1.57).</p>
  <p><b>Výsledek: ${ok} z ${all} kontrol v pořádku${ok === all ? '' : ` – ${all - ok} CHYB`}.</b></p>
  <table><tr><th>ID</th><th>Oblast</th><th>Scénář</th><th>Výsledek</th><th>Detail</th></tr>${rows}</table>
  <h2>Snímky obrazovek</h2>${shots}</body></html>`;
  await fs.writeFile(path.join(OUT, 'report.html'), html);
  const b = await chromium.launch();
  const p = await b.newPage();
  await p.goto(`file://${OUT}/report.html`);
  await p.pdf({ path: path.join(OUT, 'report.pdf'), format: 'A4', printBackground: true, margin: { top: '12mm', bottom: '12mm', left: '10mm', right: '10mm' } });
  await b.close();
}

let browser;
if (process.argv.includes('--report-only')) {
  await report();
} else {
  await fs.rm(WORK, { recursive: true, force: true });
  await fs.mkdir(WORK, { recursive: true });
  browser = await chromium.launch({ args: ['--lang=cs-CZ'], env: { ...process.env, LANG: 'cs_CZ.UTF-8', LANGUAGE: 'cs' } });
  try {
    await run();
  } catch (e) {
    res.results.push({ id: 'XX-00', area: 'Běh', name: 'Neočekávaná chyba běhu', ok: false, detail: String(e?.message ?? e).slice(0, 400), shots: [] });
  } finally {
    await browser.close();
    res.finished = new Date().toISOString();
    await fs.writeFile(path.join(OUT, 'results.json'), JSON.stringify(res, null, 2));
    await fs.rm(WORK, { recursive: true, force: true });
  }
  process.exitCode = res.results.every(x => x.ok) ? 0 : 1;
}
