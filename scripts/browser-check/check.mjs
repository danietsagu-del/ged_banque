// Real-browser check of the pages that run JavaScript (plan 3.6). Run it against a staging site whose
// Security:ContentSecurityPolicy is "Enforce" (or "ReportOnly" and then read the "CSP violation" lines of the log):
// the browser blocks anything the policy forbids, so a PASS list with no "browser problems" is the acceptance proof.
//
//   cd scripts/browser-check && npm install
//   BASE_URL=https://ged.staging.banque.local ADMIN_EMAIL=... ADMIN_PASSWORD=... node check.mjs
//
// Optional: SETUP_LINK (a first-access link: the password is then chosen from ADMIN_PASSWORD), BROWSER_PATH (default: Edge),
// IGNORE_HTTPS_ERRORS=1 (internal certificate not trusted on this machine).
// It creates ONE document titled "Document de recette navigateur" (needs a dedicated space): delete it afterwards.
import { chromium } from 'playwright-core';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

const BASE = (process.env.BASE_URL || '').replace(/\/$/, '');
const EMAIL = process.env.ADMIN_EMAIL;
const PASSWORD = process.env.ADMIN_PASSWORD;
if (!BASE || !EMAIL || !PASSWORD) {
  console.error('BASE_URL, ADMIN_EMAIL and ADMIN_PASSWORD are required.');
  process.exit(2);
}

const results = [];
const problems = [];
const hosts = new Set();
const ok = (name, pass, detail = '') => results.push({ name, pass, detail });

const browser = await chromium.launch({
  executablePath: process.env.BROWSER_PATH || 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
  headless: true,
});
const context = await browser.newContext({ viewport: { width: 1280, height: 900 }, ignoreHTTPSErrors: process.env.IGNORE_HTTPS_ERRORS === '1' });
const page = await context.newPage();
page.on('console', (m) => { if (m.type() === 'error' || m.type() === 'warning') problems.push(`console ${m.type()}: ${m.text()}`); });
page.on('pageerror', (e) => problems.push(`pageerror: ${e.message}`));
page.on('request', (r) => hosts.add(new URL(r.url()).host));
page.on('requestfailed', (r) => problems.push(`requestfailed: ${r.url()} ${r.failure()?.errorText}`));

async function step(name, fn) {
  try { await fn(); } catch (e) { ok(name, false, String(e.message).split('\n')[0]); }
}

if (process.env.SETUP_LINK) {
  await step('set password', async () => {
    await page.goto(process.env.SETUP_LINK);
    await page.fill('#NouveauMotDePasse', PASSWORD);
    await page.fill('#ConfirmationMotDePasse', PASSWORD);
    await Promise.all([page.waitForLoadState('networkidle'), page.click('button[type=submit]')]);
    ok('set password', page.url().includes('/Account/Login'), page.url());
  });
}

await step('login eye toggle', async () => {
  await page.goto(`${BASE}/Account/Login`);
  await page.fill('#pwd', 'abc');
  const before = await page.getAttribute('#pwd', 'type');
  await page.click('#togglePwd');
  const after = await page.getAttribute('#pwd', 'type');
  ok('login eye toggle', before === 'password' && after === 'text', `${before} -> ${after}`);
});

await step('sign in', async () => {
  await page.fill('input[type=email]', EMAIL);
  await page.fill('#pwd', PASSWORD);
  await Promise.all([page.waitForLoadState('networkidle'), page.click('button[type=submit]')]);
  ok('sign in', !page.url().includes('/Account/Login'), page.url());
});

await step('supervision charts', async () => {
  await page.goto(`${BASE}/Supervision`);
  await page.waitForLoadState('networkidle');
  const drawn = await page.evaluate(() => (typeof Chart !== 'undefined'
    ? [...document.querySelectorAll('canvas')].map((c) => !!Chart.getChart(c)) : null));
  ok('supervision charts', Array.isArray(drawn) && drawn.length >= 1 && drawn.every(Boolean), JSON.stringify(drawn));
});

await step('burger', async () => {
  await page.setViewportSize({ width: 600, height: 800 });
  const before = await page.evaluate(() => document.getElementById('gedSidebar').classList.contains('open'));
  await page.click('[data-toggle-sidebar]');
  const after = await page.evaluate(() => document.getElementById('gedSidebar').classList.contains('open'));
  ok('burger toggles the sidebar', before === false && after === true, `${before} -> ${after}`);
  await page.setViewportSize({ width: 1280, height: 900 });
});

await step('confirm dialog (button)', async () => {
  await page.goto(`${BASE}/Direction`);
  const rows = async () => page.locator('tbody tr').count();
  const before = await rows();
  let message = null;
  page.once('dialog', async (d) => { message = d.message(); await d.dismiss(); });
  await page.locator('[data-confirm]').first().click();
  await page.waitForTimeout(500);
  ok('confirm dialog (button)', message === 'Confirmer la suppression ?' && (await rows()) === before, `msg=${message}`);
});

let space = null;
await step('print link', async () => {
  space = (await page.locator('a[href^="/espace/"]').first().getAttribute('href')).split('?')[0].replace(/\/$/, '');
  await page.goto(`${BASE}${space}`);
  await page.evaluate(() => { window.__printed = 0; window.print = () => { window.__printed++; }; });
  const url = page.url();
  await page.evaluate(() => document.querySelector('[data-print]').click());
  const printed = await page.evaluate(() => window.__printed);
  ok('print link', printed === 1 && page.url() === url, `printed=${printed}`);
});

await step('document form', async () => {
  await page.goto(`${BASE}/Documents/Create`);
  await page.check('#visibiliteGroupes');
  const shown = await page.evaluate(() => !document.getElementById('blocGroupes').classList.contains('d-none'));
  await page.check('#visibiliteTous');
  const hidden = await page.evaluate(() => document.getElementById('blocGroupes').classList.contains('d-none'));
  await page.check('#visibiliteGroupes');
  const optionsBefore = await page.locator('#selecteurGroupe option').count();
  await page.selectOption('#selecteurGroupe', { index: 1 });
  const tags = await page.locator('#conteneurGroupes [data-id]').count();
  const inputs = await page.locator('#conteneurGroupes input[name=DirectionsAutoriseesIds]').count();
  await page.locator('#conteneurGroupes .btn-tag-retirer').first().click();
  const optionsAfter = await page.locator('#selecteurGroupe option').count();
  ok('document form', shown && hidden && tags === 1 && inputs === 1 && optionsAfter === optionsBefore, `options ${optionsBefore}->${optionsAfter}`);
});

for (const p of [`${space}/Importer`, `${space}/Archives`, '/DemandesAcces', '/User', '/Categorie', '/TypeDocument']) {
  await step(`page ${p}`, async () => {
    const response = await page.goto(`${BASE}${p}`);
    await page.waitForLoadState('networkidle');
    ok(`page ${p}`, response.status() === 200, String(response.status()));
  });
}

await step('font', async () => {
  await page.goto(`${BASE}/Documents`);
  await page.waitForLoadState('networkidle');
  const faces = await page.evaluate(async () => { await document.fonts.ready; return [...document.fonts].filter((f) => f.family.includes('Inter') && f.status === 'loaded').length; });
  ok('Inter font loaded from the site', faces >= 1, `faces loaded=${faces}`);
});

await step('upload size limit', async () => {
  // A 101 MB file is refused by the page itself, before anything is sent (the server limit is 100 MB).
  await page.goto(`${BASE}/Documents/Create`);
  let message = null;
  page.once('dialog', async (d) => { message = d.message(); await d.dismiss(); });
  const big = path.join(os.tmpdir(), 'ged-browser-check-big.pdf'); // a file path: Playwright refuses buffers over 50 MB
  fs.writeFileSync(big, '');
  fs.truncateSync(big, 101 * 1024 * 1024);
  try { await page.setInputFiles('input[type=file]', big); } finally { fs.unlinkSync(big); }
  await page.waitForTimeout(500);
  const kept = await page.evaluate(() => document.querySelector('input[type=file]').files.length);
  ok('upload size limit', !!message && message.includes('100 Mo') && kept === 0, `message=${message} filesKept=${kept}`);
});

await step('double click sends one request and disables the button', async () => {
  const pdf = path.join(os.tmpdir(), 'ged-browser-check-dbl.pdf');
  fs.writeFileSync(pdf, '%PDF-1.4\n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj\n2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj\n3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]>>endobj\ntrailer<</Root 1 0 R>>\n%%EOF\n');
  const countRows = async () => {
    await page.goto(`${BASE}${space}?MotCle=${encodeURIComponent('Double clic recette')}`);
    await page.waitForLoadState('networkidle');
    return page.locator('tbody tr', { hasText: 'Double clic recette' }).count();
  };
  const before = await countRows();
  await page.goto(`${BASE}${space}/Create`);
  await page.fill('#Titre', 'Double clic recette');
  await page.selectOption('#DirectionId', { index: 1 });
  if ((await page.locator('#selectCategorie option').count()) > 1) await page.selectOption('#selectCategorie', { index: 1 });
  await page.setInputFiles('input[type=file]', pdf);
  // The form posts into a hidden frame so that this page stays alive: after a DOUBLE click exactly ONE request must leave and the button must be disabled.
  await page.evaluate(() => {
    const frame = document.createElement('iframe');
    frame.name = 'sink';
    frame.style.display = 'none';
    document.body.appendChild(frame);
    document.querySelector('form[data-submit-once]').target = 'sink';
  });
  let posts = 0;
  const count = (r) => { if (r.method() === 'POST' && r.url().endsWith('/Create')) posts++; };
  page.on('request', count);
  await page.dblclick('button.btn-primary:has-text("Publier")');
  await page.waitForTimeout(1500);
  page.off('request', count);
  const disabledWhileSending = await page.locator('form[data-submit-once] button[type=submit]').first().isDisabled();
  const created = (await countRows()) - before;
  ok('double click sends one request and disables the button', posts === 1 && disabledWhileSending && created === 1, `posts=${posts} disabled=${disabledWhileSending} created=${created}`);
});

await step('pdf preview', async () => {
  const pdf = path.join(os.tmpdir(), 'ged-browser-check.pdf');
  fs.writeFileSync(pdf, '%PDF-1.4\n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj\n2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj\n3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]>>endobj\ntrailer<</Root 1 0 R>>\n%%EOF\n');
  await page.goto(`${BASE}${space}/Create`);
  await page.fill('#Titre', 'Document de recette navigateur');
  await page.selectOption('#DirectionId', { index: 1 });
  if ((await page.locator('#selectCategorie option').count()) > 1) await page.selectOption('#selectCategorie', { index: 1 });
  await page.setInputFiles('input[type=file]', pdf);
  await Promise.all([page.waitForLoadState('networkidle'), page.click('button.btn-primary:has-text("Publier")')]);
  await page.locator('a[href*="/Details"]').first().click();
  await page.waitForLoadState('networkidle');
  await page.locator('a[href*="/Previsualiser"]').first().click();
  await page.waitForLoadState('networkidle');
  // The document viewer (pdf.js) draws the pages itself; its fallback is the browser's own viewer in a frame.
  await page.waitForSelector('[data-ged-viewer] canvas, .ged-viewer__fallback', { timeout: 20000 });
  const viewer = await page.evaluate(() => ({
    canvases: document.querySelectorAll('[data-ged-viewer] canvas').length,
    fallback: Boolean(document.querySelector('.ged-viewer__fallback')),
  }));
  ok('pdf viewer draws the document', viewer.canvases > 0 && !viewer.fallback, JSON.stringify(viewer));
  const src = await page.locator('[data-ged-viewer]').getAttribute('data-src');
  const response = await page.request.get(new URL(src, BASE).toString());
  ok('pdf preview stream served', response.status() === 200 && (response.headers()['content-type'] || '').includes('pdf'),
    `${response.status()} ${response.headers()['content-type']}`);
});

const own = new URL(BASE).host;
ok('no request left the site', [...hosts].every((h) => h === own), [...hosts].join(','));

for (const r of results) console.log(`${r.pass ? 'PASS' : 'FAIL'}  ${r.name}  ${r.detail}`);
console.log('--- browser problems (console errors/warnings, CSP violations, failed requests):');
for (const p of problems) console.log('  ' + p.slice(0, 250));
await browser.close();
process.exit(results.every((r) => r.pass) && problems.length === 0 ? 0 : 1);
