// Převod dokumentů Markdown → PDF (A4, česky, zápatí s názvem, verzí a číslem strany).
// Použití (v obrazu Playwright, viz build.sh): node md2pdf.mjs <výstupní adresář> <verze> <soubor.md>...
// Direktiva v prvních řádcích dokumentu: <!-- pdf: landscape --> = A4 na šířku (např. tisknutelné tabulky).
// Relativní obrázky se načítají vzhledem k umístění .md (bez sítě – Chromium jen čte místní soubory).
import { marked } from 'marked';
import { chromium } from 'playwright-core';
import fs from 'node:fs/promises';
import path from 'node:path';

const [outDir, version, ...files] = process.argv.slice(2);
if (!outDir || !files.length) { console.error('Použití: md2pdf.mjs <výstup> <verze> <soubor.md>...'); process.exit(2); }
const esc = s => String(s).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' })[c]);
const today = new Intl.DateTimeFormat('cs-CZ', { day: 'numeric', month: 'numeric', year: 'numeric', timeZone: 'Europe/Prague' }).format(new Date());

const css = `
  * { box-sizing: border-box; }
  body { font-family: 'DejaVu Sans', 'Liberation Sans', Arial, sans-serif; font-size: 9.6pt; line-height: 1.42; color: #1e2b38; margin: 0; }
  h1 { font-size: 19pt; color: #1b4963; margin: 0 0 4mm; padding-bottom: 2mm; border-bottom: 3px solid #215b7c; }
  h2 { font-size: 13.5pt; color: #1b4963; margin: 7mm 0 2.5mm; border-bottom: 1px solid #b6d5e9; padding-bottom: 1mm; break-after: avoid; }
  h3 { font-size: 11pt; color: #215b7c; margin: 5mm 0 2mm; break-after: avoid; }
  h4 { font-size: 10pt; margin: 4mm 0 1.5mm; break-after: avoid; }
  p, ul, ol { margin: 0 0 2.4mm; } li { margin: 0.4mm 0; }
  a { color: #215b7c; text-decoration: none; }
  code { font-family: 'DejaVu Sans Mono', monospace; font-size: 8.4pt; background: #eef3f7; padding: 0 2px; border-radius: 2px; }
  pre { background: #f4f7fa; border: 1px solid #d5dfe7; border-left: 3px solid #5186aa; padding: 2.2mm 3mm; white-space: pre-wrap; word-break: break-word; break-inside: avoid; margin: 0 0 3mm; }
  pre code { background: none; padding: 0; font-size: 8pt; }
  table { border-collapse: collapse; width: 100%; margin: 0 0 3.5mm; font-size: 8.6pt; }
  thead { display: table-header-group; } tr { break-inside: avoid; }
  th, td { border: 1px solid #c3d0db; padding: 1.3mm 1.8mm; vertical-align: top; text-align: left; }
  th { background: #e4edf4; }
  td, th { overflow-wrap: break-word; } td code { white-space: normal; word-break: break-all; }
  /* Tisknutelné protokoly (A4 na šířku): tabulky s 5 sloupci # | Krok | Očekávaný výsledek | Výsledek | Podpis. */
  body.landscape table.steps { table-layout: fixed; }
  body.landscape table.steps th:nth-child(1) { width: 5%; } body.landscape table.steps th:nth-child(2) { width: 33%; }
  body.landscape table.steps th:nth-child(3) { width: 38%; } body.landscape table.steps th:nth-child(4) { width: 14%; }
  body.landscape table.steps th:nth-child(5) { width: 10%; } body.landscape table.steps td { height: 9mm; }
  blockquote { margin: 0 0 3mm; padding: 2mm 3mm; background: #fff8e6; border-left: 3px solid #f29400; }
  blockquote p:last-child { margin: 0; }
  img { max-width: 100%; }
  hr { border: 0; border-top: 1px solid #c3d0db; margin: 4mm 0; }
  .signature td { height: 11mm; }
  del { color: #7a8794; }
`;

const browser = await chromium.launch();
try {
  for (const file of files) {
    const md = await fs.readFile(file, 'utf8');
    const landscape = /<!--\s*pdf:\s*landscape\s*-->/.test(md.slice(0, 400));
    const title = (md.match(/^#\s+(.+)$/m)?.[1] ?? path.basename(file, '.md')).replace(/[*`]/g, '');
    const body = marked.parse(md, { gfm: true });
    const html = `<!doctype html><html lang="cs"><head><meta charset="utf-8"><base href="file://${path.dirname(path.resolve(file))}/">
      <title>${esc(title)}</title><style>${css}</style></head><body class="${landscape ? 'landscape' : ''}">${body}</body></html>`;
    const tmp = path.join('/tmp', `md2pdf-${path.basename(file, '.md')}.html`);
    await fs.writeFile(tmp, html);
    const page = await browser.newPage();
    await page.goto(`file://${tmp}`);
    await page.waitForLoadState('load');
    // Tabulky kroků (5 sloupců, první „#“) dostanou pevné šířky sloupců pro ruční vyplnění.
    await page.evaluate(() => document.querySelectorAll('table').forEach(t => {
      const h = [...t.querySelectorAll('thead th')].map(th => th.textContent.trim());
      if (h.length === 5 && h[0] === '#') t.classList.add('steps');
    }));
    const footer = `<div style="font-size:7px;width:100%;padding:0 12mm;color:#66778a;display:flex;justify-content:space-between;font-family:sans-serif">
      <span>${esc(title)} · PCR-MMCH ${esc(version)} · ${esc(today)}</span><span>Strana <span class="pageNumber"></span> z <span class="totalPages"></span></span></div>`;
    const out = path.join(outDir, path.basename(file, '.md') + '.pdf');
    await page.pdf({ path: out, format: 'A4', landscape, printBackground: true, displayHeaderFooter: true, headerTemplate: '<span></span>',
      footerTemplate: footer, margin: { top: '14mm', bottom: '15mm', left: '12mm', right: '12mm' }, tagged: true, outline: true });
    await page.close();
    await fs.rm(tmp);
    console.log(`  ${path.basename(out)}`);
  }
} finally {
  await browser.close();
}
