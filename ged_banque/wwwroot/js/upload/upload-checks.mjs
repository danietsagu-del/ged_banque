// The checks a publication form shows BEFORE the file is sent: the type recognised from the first bytes, the size against the limit,
// and the SHA-256 fingerprint computed in the browser (Web Crypto), which the server compares with its own hash of what it received.
// The browser never accepts more than the server: detectType mirrors ged_banque/Security/FileContentValidator.cs (same extensions, same
// signatures). The logic is pure (tested under Node); the DOM part at the end only applies it: textContent only, no inline style.

/** How many bytes of the file the type check reads (the server reads the same 16). */
export const HEADER_BYTES = 16;

/** The extensions the server accepts (ged_banque/Security/AllowedFileTypes.cs), with the family of their signature and their label. */
const FORMATS = Object.freeze({
  '.pdf': { family: 'pdf', label: 'PDF' },
  '.png': { family: 'png', label: 'Image PNG' },
  '.jpg': { family: 'jpeg', label: 'Image JPEG' },
  '.jpeg': { family: 'jpeg', label: 'Image JPEG' },
  '.gif': { family: 'gif', label: 'Image GIF' },
  '.docx': { family: 'zip', label: 'Document Word (.docx)' },
  '.xlsx': { family: 'zip', label: 'Classeur Excel (.xlsx)' },
  '.doc': { family: 'ole', label: 'Document Word (.doc)' },
  '.xls': { family: 'ole', label: 'Classeur Excel (.xls)' },
  '.mp3': { family: 'mp3', label: 'Audio MP3' },
  '.wav': { family: 'wav', label: 'Audio WAV' },
  '.mp4': { family: 'mp4', label: 'Vidéo MP4' }
});

/** What a family of signature is called when the content is not the one the name announces. */
const FAMILY_LABELS = Object.freeze({
  pdf: 'PDF', png: 'image PNG', jpeg: 'image JPEG', gif: 'image GIF', zip: 'archive ZIP (Word ou Excel récent)',
  ole: 'ancien document Office (.doc ou .xls)', mp3: 'audio MP3', wav: 'audio WAV', mp4: 'vidéo MP4'
});

export const MESSAGES = Object.freeze({
  empty: 'Le fichier est vide.',
  notAllowed: 'Type de fichier non autorisé.',
  unknownContent: 'Le contenu du fichier ne correspond pas à son type.',
  serverHash: 'Empreinte calculée par le serveur',
  hashing: 'calcul en cours…',
  hashSkipped: 'non calculée',
  office: "macros et structure vérifiées par le serveur à l'envoi",
  hashingSummary: "Calcul de l'empreinte en cours…"
});

/** The extensions whose container the server also opens (Security/OfficeContainerCheck.cs: macros, abnormal structure). */
const OFFICE_EXTENSIONS = Object.freeze(['.docx', '.xlsx', '.doc', '.xls']);

const startsWith = (bytes, signature, offset = 0) =>
  bytes.length >= offset + signature.length && signature.every((value, i) => bytes[offset + i] === value);
const ascii = (text) => Array.from(text, (c) => c.charCodeAt(0));

const PDF = ascii('%PDF-');
const PNG = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];
const JPEG = [0xff, 0xd8, 0xff];
const GIF87 = ascii('GIF87a');
const GIF89 = ascii('GIF89a');
const ZIP = [0x50, 0x4b, 0x03, 0x04];
const OLE = [0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1];
const ID3 = ascii('ID3');
const RIFF = ascii('RIFF');
const WAVE = ascii('WAVE');
const FTYP = ascii('ftyp');

/** Pure: the family of signature the first bytes show, or 'unknown'. */
export function familyOf(bytes) {
  if (startsWith(bytes, PDF)) return 'pdf';
  if (startsWith(bytes, PNG)) return 'png';
  if (startsWith(bytes, JPEG)) return 'jpeg';
  if (startsWith(bytes, GIF87) || startsWith(bytes, GIF89)) return 'gif';
  if (startsWith(bytes, ZIP)) return 'zip';
  if (startsWith(bytes, OLE)) return 'ole';
  if (startsWith(bytes, ID3) || (bytes.length >= 2 && bytes[0] === 0xff && (bytes[1] & 0xe0) === 0xe0)) return 'mp3';
  if (startsWith(bytes, RIFF) && startsWith(bytes, WAVE, 8)) return 'wav';
  if (startsWith(bytes, FTYP, 4)) return 'mp4';
  return 'unknown';
}

/** Pure: the lower-case extension of a file name with its dot ('' when none). */
export function extensionOf(fileName) {
  const name = String(fileName ?? '');
  const dot = name.lastIndexOf('.');
  return dot < 0 ? '' : name.slice(dot).toLowerCase();
}

/**
 * Pure: what the first bytes say of the file, judged like the server does. `ok` is true only when the extension is one the server
 * accepts AND the signature is the one that extension announces (the ZIP and OLE families are told apart by the extension).
 * `family` is what the bytes are; `label` names the accepted type, or what was found otherwise.
 */
export function detectType(bytes, fileName) {
  const found = familyOf(bytes);
  const format = FORMATS[extensionOf(fileName)];
  if (!format) return { ok: false, family: found, label: '', reason: MESSAGES.notAllowed };
  if (format.family === found) return { ok: true, family: found, label: format.label, reason: '' };
  const detail = found === 'unknown' ? 'contenu non reconnu' : `contenu détecté : ${FAMILY_LABELS[found]}`;
  return { ok: false, family: found, label: '', reason: `${MESSAGES.unknownContent.replace(/\.$/, '')} (${detail}).` };
}

const UNITS = ['octets', 'Ko', 'Mo', 'Go'];

/** Pure: a size in French with a decimal comma and the octet units: 1 232 896 -> « 1,2 Mo ». */
export function formatSize(bytes) {
  if (!Number.isFinite(bytes) || bytes < 0) return '';
  if (bytes < 1024) return bytes === 1 ? '1 octet' : `${bytes} octets`;
  let value = bytes / 1024;
  let unit = 1;
  while (unit < UNITS.length - 1 && Math.round(value * 10) / 10 >= 1024) {
    value /= 1024;
    unit += 1;
  }
  const text = (Math.round(value * 10) / 10).toFixed(1).replace('.', ',').replace(/,0$/, '');
  return `${text} ${UNITS[unit]}`;
}

/** Pure: the size line. A size equal to the limit is accepted; an empty file never is. */
export function checkSize(size, limit) {
  if (size === 0) return { state: 'error', detail: MESSAGES.empty };
  const shown = formatSize(size);
  if (limit > 0 && size > limit) return { state: 'error', detail: `${shown} : dépasse le maximum de ${formatSize(limit)}` };
  return { state: 'ok', detail: limit > 0 ? `${shown} (maximum ${formatSize(limit)})` : shown };
}

/** Pure: the hexadecimal text of a digest (lower case, two digits per byte). */
export function toHex(arrayBuffer) {
  return Array.from(new Uint8Array(arrayBuffer), (b) => b.toString(16).padStart(2, '0')).join('');
}

/**
 * Pure: the lines of the panel for a file. `facts` = { name, size, limit, header (Uint8Array), hash } where hash is
 * { status: 'hashing' | 'done' | 'unavailable' | 'skipped', hex }. 'unavailable' is a browser without Web Crypto (or a digest that
 * failed): the server's own fingerprint stands.
 */
export function checksFor(facts) {
  const type = detectType(facts.header ?? new Uint8Array(0), facts.name);
  const size = checkSize(facts.size, facts.limit);
  const hash = facts.hash ?? { status: 'unavailable' };

  let fingerprint;
  switch (hash.status) {
    case 'done': fingerprint = { state: 'ok', detail: hash.hex }; break;
    case 'hashing': fingerprint = { state: 'pending', detail: MESSAGES.hashing }; break;
    case 'skipped': fingerprint = { state: 'pending', detail: MESSAGES.hashSkipped }; break;
    default: fingerprint = { state: 'pending', detail: MESSAGES.serverHash };
  }

  const lines = [{ label: 'Type de fichier', state: type.ok ? 'ok' : 'error', detail: type.ok ? type.label : type.reason }];
  // The signature is all the browser can see of an Office file: the server also refuses macros and abnormal containers.
  if (OFFICE_EXTENSIONS.includes(extensionOf(facts.name))) {
    lines.push({ label: 'Contrôle du contenu Office', state: 'pending', detail: MESSAGES.office });
  }
  lines.push(
    { label: 'Taille', state: size.state, detail: size.detail },
    { label: 'Empreinte SHA-256', state: fingerprint.state, detail: fingerprint.detail }
  );
  return lines;
}

/**
 * Pure: the one short sentence the screen reader hears (the detailed list is not a live region). Empty for no lines; the digest in
 * progress has its own sentence; otherwise the counts of conforming, refused and server-side checks (zero groups left out).
 */
export function summaryOf(lines) {
  if (!lines || lines.length === 0) return '';
  if (lines.some((l) => l.label === 'Empreinte SHA-256' && l.detail === MESSAGES.hashing)) return MESSAGES.hashingSummary;
  const ok = lines.filter((l) => l.state === 'ok').length;
  const refused = lines.filter((l) => l.state === 'error').length;
  const server = lines.filter((l) => l.state === 'pending').length;
  const parts = [];
  if (ok > 0) parts.push(`${ok} ${ok > 1 ? 'conformes' : 'conforme'}`);
  if (refused > 0) parts.push(`${refused} ${refused > 1 ? 'refusés' : 'refusé'}`);
  if (server > 0) parts.push(`${server} ${server > 1 ? 'faits' : 'fait'} par le serveur`);
  return `Contrôles du fichier : ${parts.join(', ')}.`;
}

/**
 * Pure: whether a digest is worth computing: never for an empty file, one above the limit, or one whose type is already refused
 * (`typeOk` false): the form is refused anyway, so a 100 MB read would be wasted.
 */
export function shouldHash(size, limit, typeOk = true) {
  return typeOk && size > 0 && !(limit > 0 && size > limit);
}

const STATE_TEXT = Object.freeze({ ok: 'Conforme', error: 'Refusé', pending: 'En attente' });
const STATE_ICON = Object.freeze({
  ok: 'bi bi-check-circle-fill text-success', error: 'bi bi-x-circle-fill text-danger', pending: 'bi bi-hourglass-split text-secondary'
});

function render(body, summary, lines) {
  const text = summaryOf(lines);
  if (summary.textContent !== text) summary.textContent = text; // a live region is touched only when its sentence changes
  const list = document.createElement('ul');
  list.className = 'list-unstyled small mb-0';
  for (const line of lines) {
    const item = document.createElement('li');
    item.className = 'd-flex gap-2 align-items-baseline';
    const icon = document.createElement('i');
    icon.className = STATE_ICON[line.state];
    icon.setAttribute('aria-hidden', 'true');
    const hidden = document.createElement('span');
    hidden.className = 'visually-hidden';
    hidden.textContent = STATE_TEXT[line.state];
    const label = document.createElement('strong');
    label.textContent = line.label;
    const detail = document.createElement('span');
    detail.className = line.label === 'Empreinte SHA-256' && line.state === 'ok' ? 'font-monospace text-break' : 'text-break';
    detail.textContent = line.detail;
    item.append(icon, hidden, label, document.createTextNode(' : '), detail);
    list.append(item);
  }
  body.replaceChildren(list);
}

function mount(panel) {
  if (panel.dataset.gedMounted) return;
  panel.dataset.gedMounted = '1';
  const input = document.getElementById(panel.dataset.uploadChecksFor);
  const form = panel.closest('form');
  const field = form ? form.querySelector('input[name="EmpreinteClient"]') : null;
  if (!input || !form || !field) return;
  const limit = Number.parseInt(panel.dataset.maxBytes, 10) || 0;
  // The short sentence is the only live region (it is in the page from the start); the detailed list is a plain block.
  let summary = panel.querySelector('[data-upload-checks-summary]');
  if (!summary) {
    summary = document.createElement('p');
    summary.className = 'visually-hidden';
    summary.setAttribute('aria-live', 'polite');
    summary.setAttribute('data-upload-checks-summary', '');
    panel.append(summary);
  }
  const body = document.createElement('div');
  panel.append(body);
  const submitButtons = () => form.querySelectorAll('button[type="submit"], input[type="submit"]');
  let current = 0;
  let hashing = false;
  // The buttons this script disabled (never one that was already disabled): only those are given back.
  let disabledByUs = [];

  const setHashing = (value) => {
    hashing = value;
    if (value) {
      submitButtons().forEach((button) => {
        if (button.disabled) return;
        button.disabled = true;
        disabledByUs.push(button);
      });
    } else {
      disabledByUs.forEach((button) => { button.disabled = false; });
      disabledByUs = [];
    }
  };

  const clear = () => {
    field.value = '';
    body.replaceChildren();
    if (summary.textContent !== '') summary.textContent = '';
    setHashing(false);
  };

  async function inspect() {
    const run = ++current;
    field.value = '';
    const file = input.files && input.files.length > 0 ? input.files[0] : null;
    if (!file) {
      clear();
      return;
    }
    // A new file is a new announcement: blank the live region so a sentence equal to the previous file's is read again.
    if (summary.textContent !== '') summary.textContent = '';

    // After every await: a newer run owns the page, or the input was emptied without a change event (site.js does that for an
    // oversize file): then this run leaves nothing behind (panel, field and buttons are cleaned when this run is the current one).
    const abandoned = () => {
      if (run !== current) return true;
      if (input.files && input.files.length === 1 && input.files[0] === file) return false;
      clear();
      return true;
    };

    const facts = { name: file.name, size: file.size, limit, header: new Uint8Array(0), hash: { status: 'unavailable' } };
    const canHash = typeof crypto !== 'undefined' && crypto.subtle && typeof crypto.subtle.digest === 'function';
    // The submit buttons wait from the start, and are given back at once when the type turns out to be refused.
    setHashing(canHash && shouldHash(file.size, limit));

    try {
      facts.header = new Uint8Array(await file.slice(0, HEADER_BYTES).arrayBuffer());
    } catch {
      facts.header = new Uint8Array(0);
    }
    if (abandoned()) return;

    const willHash = canHash && shouldHash(file.size, limit, detectType(facts.header, file.name).ok);
    facts.hash = willHash ? { status: 'hashing' } : { status: canHash ? 'skipped' : 'unavailable' };
    if (!willHash) setHashing(false);
    render(body, summary, checksFor(facts));
    if (!willHash) return;

    try {
      const content = await file.arrayBuffer();
      if (abandoned()) return;
      const hex = toHex(await crypto.subtle.digest('SHA-256', content));
      if (abandoned()) return;
      field.value = hex;
      facts.hash = { status: 'done', hex };
    } catch {
      if (abandoned()) return;
      facts.hash = { status: 'unavailable' };
    }
    render(body, summary, checksFor(facts));
    setHashing(false);
  }

  input.addEventListener('change', inspect);
  // A form sent by the keyboard while the digest is still running waits for it.
  form.addEventListener('submit', (event) => { if (hashing) event.preventDefault(); });
  inspect();
}

if (typeof document !== 'undefined') document.querySelectorAll('[data-upload-checks-for]').forEach(mount);
