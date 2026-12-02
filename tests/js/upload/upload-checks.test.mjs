// Tests of the pure functions of the publication checks (node --test, no dependency). Run by DocumentViewerTests (xUnit).
import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  HEADER_BYTES, MESSAGES, familyOf, extensionOf, detectType, formatSize, checkSize, toHex, checksFor, shouldHash, summaryOf
} from '../../../ged_banque/wwwroot/js/upload/upload-checks.mjs';

const bytes = (...values) => new Uint8Array(values);
const text = (value) => new Uint8Array(Array.from(value, (c) => c.charCodeAt(0)));
const PNG = bytes(0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 0x00);
const JPEG = bytes(0xff, 0xd8, 0xff, 0xe0);
const ZIP = bytes(0x50, 0x4b, 0x03, 0x04, 0x14);
const OLE = bytes(0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1);
const MP4 = bytes(0, 0, 0, 0x18, 0x66, 0x74, 0x79, 0x70, 0x69, 0x73, 0x6f, 0x6d);
const WAV = text('RIFF\0\0\0\0WAVEfmt ');

test('the header is the 16 bytes the server reads', () => {
  assert.equal(HEADER_BYTES, 16);
});

test('every signature the server knows is recognised from the first bytes', () => {
  assert.equal(familyOf(text('%PDF-1.7 rest')), 'pdf');
  assert.equal(familyOf(PNG), 'png');
  assert.equal(familyOf(JPEG), 'jpeg');
  assert.equal(familyOf(text('GIF87a....')), 'gif');
  assert.equal(familyOf(text('GIF89a....')), 'gif');
  assert.equal(familyOf(ZIP), 'zip');
  assert.equal(familyOf(OLE), 'ole');
  assert.equal(familyOf(text('ID3')), 'mp3');
  assert.equal(familyOf(bytes(0xff, 0xfb, 0x90)), 'mp3');
  assert.equal(familyOf(WAV), 'wav');
  assert.equal(familyOf(MP4), 'mp4');
  assert.equal(familyOf(text('MZ\u0090\u0000 an executable')), 'unknown');
  assert.equal(familyOf(new Uint8Array(0)), 'unknown');
});

test('a signature cut short or slightly wrong is not recognised', () => {
  assert.equal(familyOf(text('%PDF')), 'unknown');
  assert.equal(familyOf(bytes(0x89, 0x50, 0x4e, 0x47)), 'unknown');
  assert.equal(familyOf(bytes(0xff, 0xd8)), 'unknown');
  assert.equal(familyOf(bytes(0xff, 0xc0)), 'unknown'); // 0xC0 & 0xE0 is not the MP3 frame sync
  assert.equal(familyOf(text('RIFF\0\0\0\0AVI ')), 'unknown');
  assert.equal(familyOf(text('RIFF\0\0\0\0WAV')), 'unknown');
});

test('the extension is the last one, lower-cased, with its dot', () => {
  assert.equal(extensionOf('Rapport.FINAL.PDF'), '.pdf');
  assert.equal(extensionOf('sans-extension'), '');
  assert.equal(extensionOf(''), '');
  assert.equal(extensionOf(undefined), '');
});

test('a file is accepted only when its extension is allowed and its bytes are the ones of that extension', () => {
  const accepted = [
    ['a.pdf', text('%PDF-1.4'), 'PDF'], ['a.PNG', PNG, 'Image PNG'], ['a.jpg', JPEG, 'Image JPEG'], ['a.jpeg', JPEG, 'Image JPEG'],
    ['a.gif', text('GIF89a'), 'Image GIF'], ['a.docx', ZIP, 'Document Word (.docx)'], ['a.xlsx', ZIP, 'Classeur Excel (.xlsx)'],
    ['a.doc', OLE, 'Document Word (.doc)'], ['a.xls', OLE, 'Classeur Excel (.xls)'], ['a.mp3', text('ID3'), 'Audio MP3'],
    ['a.wav', WAV, 'Audio WAV'], ['a.mp4', MP4, 'Vidéo MP4']
  ];
  for (const [name, content, label] of accepted) {
    assert.deepEqual(detectType(content, name), { ok: true, family: familyOf(content), label, reason: '' }, name);
  }
});

test('the extension decides which Office file a ZIP or an OLE container is', () => {
  assert.equal(detectType(ZIP, 'a.docx').label, 'Document Word (.docx)');
  assert.equal(detectType(ZIP, 'a.xlsx').label, 'Classeur Excel (.xlsx)');
  assert.equal(detectType(OLE, 'a.doc').label, 'Document Word (.doc)');
  assert.equal(detectType(OLE, 'a.xls').label, 'Classeur Excel (.xls)');
  // An old Office signature under a new Office name, or the reverse, is a mismatch for the server too.
  assert.equal(detectType(OLE, 'a.docx').ok, false);
  assert.equal(detectType(ZIP, 'a.doc').ok, false);
});

test('a name that announces another format than the bytes is refused, with what was found', () => {
  const renamed = detectType(PNG, 'a.pdf');
  assert.equal(renamed.ok, false);
  assert.equal(renamed.family, 'png');
  assert.equal(renamed.reason, 'Le contenu du fichier ne correspond pas à son type (contenu détecté : image PNG).');
  const executable = detectType(text('MZ\u0090\u0000'), 'evil.pdf');
  assert.equal(executable.ok, false);
  assert.equal(executable.reason, 'Le contenu du fichier ne correspond pas à son type (contenu non reconnu).');
  assert.equal(detectType(new Uint8Array(0), 'a.pdf').ok, false);
});

test('an extension the server does not accept is refused even when the bytes are known (no pptx, no exe, no extension)', () => {
  for (const name of ['a.pptx', 'a.exe', 'a.zip', 'a.txt', 'a', 'a.']) {
    const verdict = detectType(ZIP, name);
    assert.equal(verdict.ok, false, name);
    assert.equal(verdict.reason, MESSAGES.notAllowed, name);
  }
  assert.equal(detectType(text('%PDF-1.4'), 'a.pdf.exe').ok, false);
});

test('formatSize writes French sizes with a decimal comma', () => {
  assert.equal(formatSize(0), '0 octets');
  assert.equal(formatSize(1), '1 octet');
  assert.equal(formatSize(1023), '1023 octets');
  assert.equal(formatSize(1024), '1 Ko');
  assert.equal(formatSize(1536), '1,5 Ko');
  assert.equal(formatSize(1232896), '1,2 Mo');
  assert.equal(formatSize(104857600), '100 Mo');
  assert.equal(formatSize(1073741824), '1 Go');
  assert.equal(formatSize(1048575), '1 Mo'); // 1023,999 Ko rounds up to the next unit, never « 1024 Ko »
  assert.equal(formatSize(-1), '');
  assert.equal(formatSize(Number.NaN), '');
});

test('checkSize accepts the limit itself, refuses one byte more and always refuses an empty file', () => {
  const limit = 104857600;
  assert.deepEqual(checkSize(limit, limit), { state: 'ok', detail: '100 Mo (maximum 100 Mo)' });
  assert.deepEqual(checkSize(limit - 1, limit), { state: 'ok', detail: '100 Mo (maximum 100 Mo)' });
  assert.deepEqual(checkSize(limit + 1, limit), { state: 'error', detail: '100 Mo : dépasse le maximum de 100 Mo' });
  assert.deepEqual(checkSize(1232896, limit), { state: 'ok', detail: '1,2 Mo (maximum 100 Mo)' });
  assert.deepEqual(checkSize(0, limit), { state: 'error', detail: 'Le fichier est vide.' });
  assert.deepEqual(checkSize(0, 0), { state: 'error', detail: 'Le fichier est vide.' });
  assert.deepEqual(checkSize(5000, 0), { state: 'ok', detail: '4,9 Ko' }); // no limit given: only the size is shown
});

test('toHex gives two lower-case digits per byte', () => {
  assert.equal(toHex(new Uint8Array([0, 1, 15, 16, 255]).buffer), '00010f10ff');
  assert.equal(toHex(new ArrayBuffer(0)), '');
  assert.equal(toHex(new Uint8Array(32).fill(0xab).buffer).length, 64);
});

test('shouldHash skips an empty file and one above the limit', () => {
  assert.equal(shouldHash(1, 100), true);
  assert.equal(shouldHash(100, 100), true);
  assert.equal(shouldHash(101, 100), false);
  assert.equal(shouldHash(0, 100), false);
  assert.equal(shouldHash(500, 0), true);
});

const facts = (over = {}) => ({
  name: 'note.pdf', size: 1232896, limit: 104857600, header: text('%PDF-1.7'), hash: { status: 'done', hex: 'ab'.repeat(32) }, ...over
});
const labels = ['Type de fichier', 'Taille', 'Empreinte SHA-256'];

test('a good file gives three ok lines (the antivirus is not shown: the server scans at the send)', () => {
  const lines = checksFor(facts());
  assert.deepEqual(lines.map((l) => l.label), labels);
  assert.deepEqual(lines.map((l) => l.state), ['ok', 'ok', 'ok']);
  assert.equal(lines[0].detail, 'PDF');
  assert.equal(lines[1].detail, '1,2 Mo (maximum 100 Mo)');
  assert.equal(lines[2].detail, 'ab'.repeat(32));
});

test('no antivirus line is shown whatever the file is', () => {
  for (const f of [facts(), facts({ header: PNG }), facts({ size: 0 }), facts({ size: 200000000 }), facts({ hash: { status: 'hashing' } })]) {
    assert.equal(checksFor(f).some((l) => l.label === 'Analyse antivirus'), false);
  }
});

test('a wrong type, an oversized and an empty file give error lines', () => {
  const renamed = checksFor(facts({ header: PNG }));
  assert.equal(renamed[0].state, 'error');
  assert.match(renamed[0].detail, /contenu détecté : image PNG/);
  assert.equal(renamed[1].state, 'ok');

  const big = checksFor(facts({ size: 104857601, hash: { status: 'skipped' } }));
  assert.equal(big[1].state, 'error');
  assert.equal(big[2].state, 'pending');
  assert.equal(big[2].detail, 'non calculée');

  const empty = checksFor(facts({ size: 0, header: new Uint8Array(0), hash: { status: 'skipped' } }));
  assert.equal(empty[0].state, 'error');
  assert.equal(empty[1].state, 'error');
  assert.equal(empty[1].detail, 'Le fichier est vide.');
});

test('the fingerprint line says it is being computed, then that the server computes it when Web Crypto is missing', () => {
  assert.deepEqual(checksFor(facts({ hash: { status: 'hashing' } }))[2], { label: 'Empreinte SHA-256', state: 'pending', detail: 'calcul en cours…' });
  assert.deepEqual(checksFor(facts({ hash: { status: 'unavailable' } }))[2], { label: 'Empreinte SHA-256', state: 'pending', detail: 'Empreinte calculée par le serveur' });
  assert.equal(checksFor(facts({ hash: undefined }))[2].detail, 'Empreinte calculée par le serveur');
});

test('a header that is not read yet is judged as unknown content, never accepted', () => {
  assert.equal(checksFor(facts({ header: undefined }))[0].state, 'error');
});

test('an Office file gets a pending line for the checks only the server can make, and its type line stays ok on the signature', () => {
  const cases = [['a.docx', ZIP], ['a.XLSX', ZIP], ['a.doc', OLE], ['a.xls', OLE]];
  for (const [name, header] of cases) {
    const lines = checksFor(facts({ name, header }));
    assert.deepEqual(lines.map((l) => l.label), ['Type de fichier', 'Contrôle du contenu Office', 'Taille', 'Empreinte SHA-256'], name);
    assert.equal(lines[0].state, 'ok', name);
    assert.deepEqual(lines[1], { label: 'Contrôle du contenu Office', state: 'pending', detail: "macros et structure vérifiées par le serveur à l'envoi" }, name);
  }
});

test('no other type gets the Office line', () => {
  for (const [name, header] of [['a.pdf', text('%PDF-1.4')], ['a.png', PNG], ['a.jpg', JPEG], ['a.gif', text('GIF89a')], ['a.mp3', text('ID3')], ['a.wav', WAV], ['a.mp4', MP4], ['a.pptx', ZIP], ['a.zip', ZIP]]) {
    assert.equal(checksFor(facts({ name, header })).some((l) => l.label === 'Contrôle du contenu Office'), false, name);
  }
});

test('shouldHash does not hash a file whose type is refused', () => {
  assert.equal(shouldHash(100, 1000, false), false);
  assert.equal(shouldHash(100, 1000, true), true);
  assert.equal(shouldHash(100, 1000), true);
  assert.equal(shouldHash(0, 1000, true), false);
  assert.equal(shouldHash(2000, 1000, true), false);
});

test('the summary is one short sentence with the counts, zero groups left out', () => {
  // pdf: type ok, size ok, fingerprint ok = 3 ok.
  assert.equal(summaryOf(checksFor(facts())), 'Contrôles du fichier : 3 conformes.');
  assert.equal(summaryOf(checksFor(facts({ name: 'a.docx', header: ZIP }))), 'Contrôles du fichier : 3 conformes, 1 fait par le serveur.');
  assert.equal(summaryOf(checksFor(facts({ header: PNG }))), 'Contrôles du fichier : 2 conformes, 1 refusé.');
  assert.equal(summaryOf(checksFor(facts({ header: PNG, size: 0 }))), 'Contrôles du fichier : 1 conforme, 2 refusés.');
  assert.equal(summaryOf(checksFor(facts({ hash: { status: 'unavailable' } }))), 'Contrôles du fichier : 2 conformes, 1 fait par le serveur.');
});

test('while the digest runs the summary says so, and an empty panel has no sentence', () => {
  assert.equal(summaryOf(checksFor(facts({ hash: { status: 'hashing' } }))), "Calcul de l'empreinte en cours…");
  assert.equal(summaryOf([]), '');
  assert.equal(summaryOf(undefined), '');
});
