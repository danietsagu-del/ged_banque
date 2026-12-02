// PDF viewer core (contract: ged_banque-notes lots/a-viewer-contrat.md). Renders the PDF of a [data-ged-viewer] element with the
// self-hosted pdf.js, inside the scrolling container .ged-viewer__pages, and tells the page what was on screen through
// ged:viewer-ready, ged:read-progress and ged:viewer-error. No call to the server, no style beyond ged-viewer.css. If anything fails
// (a module that does not load, a file pdf.js cannot open or draw), the browser's own viewer is shown in a frame instead, once.

// Every file of the viewer is loaded with the hash of its own content (?v=..., given by the partial), so a release never mixes an
// old file with a new one; without the attributes, the plain addresses next to this module.
const PROGRESS = new URL('./progress.mjs', import.meta.url).href;
const PDFJS = new URL('../../lib/pdfjs/pdf.min.mjs', import.meta.url).href;
const WORKER = new URL('../../lib/pdfjs/pdf.worker.min.mjs', import.meta.url).href;
const FONTS = new URL('../../lib/pdfjs/standard_fonts/', import.meta.url).href;

/** Pages kept drawn on each side of the visible ones; the others keep only an empty frame of the right height. */
const KEEP_MARGIN = 3;

/** At most this many pixels in one canvas (a tall page on a dense screen would otherwise ask for tens of millions). */
const MAX_CANVAS_PIXELS = 16_000_000;

function emit(element, name, detail) {
  element.dispatchEvent(new CustomEvent(name, { bubbles: true, detail }));
}

function identity(element) {
  return {
    documentId: element.dataset.documentId,
    versionId: element.dataset.versionId,
    versionNumber: Number(element.dataset.versionNumber) || 0,
  };
}

/** The browser's own viewer in a frame, in place of the pages. */
function showFallbackFrame(element) {
  const frame = document.createElement('iframe');
  frame.className = 'ged-viewer__fallback';
  frame.src = element.dataset.src;
  frame.title = element.dataset.title || 'Document';
  element.querySelector('.ged-viewer__pages').replaceChildren(frame);
  const status = element.querySelector('.ged-viewer__status');
  if (status) status.textContent = '';
}

function distance(n, first, last) {
  return n < first ? first - n : n > last ? n - last : 0;
}

async function mount(element) {
  try {
    await run(element);
  } catch {
    // An unexpected failure anywhere: the same single fallback as every known one.
    element.gedFallBack?.('render');
    if (!element.gedFallBack) { showFallbackFrame(element); emit(element, 'ged:viewer-error', { ...identity(element), reason: 'render' }); }
  }
}

async function run(element) {
  const pagesBox = element.querySelector('.ged-viewer__pages');
  const status = element.querySelector('.ged-viewer__status');
  const cleanups = [];
  let failed = false;
  let pdf = null;

  // When the core cannot do it: once, and everything of the core stops.
  const fallBack = (reason) => {
    if (failed) return;
    failed = true;
    for (const stop of cleanups) stop();
    if (pdf) pdf.destroy();
    showFallbackFrame(element);
    emit(element, 'ged:viewer-error', { ...identity(element), reason });
  };
  element.gedFallBack = fallBack;

  let progress;
  let pdfjs;
  try {
    progress = await import(element.dataset.progressModule || PROGRESS);
    pdfjs = await import(element.dataset.pdfjsModule || PDFJS);
    pdfjs.GlobalWorkerOptions.workerSrc = element.dataset.pdfjsWorker || WORKER;
  } catch {
    fallBack('worker');
    return;
  }

  // One plain request for the whole file (no byte ranges, no streaming): partial answers were seen aborted by the browser
  // (an empty 204, Chromium 157). The server serves these bytes as plain bytes to a script (ServedFile.DisplayedType).
  let sizes;
  try {
    pdf = await pdfjs.getDocument({
      url: element.dataset.src, isEvalSupported: false, standardFontDataUrl: FONTS, disableRange: true, disableStream: true,
      verbosity: pdfjs.VerbosityLevel.ERRORS, // pdf.js's own warnings (a repaired file...) are not the page's problems
    }).promise;
    // The real size of EVERY page before anything is measured: an estimate could tell the end before it was on screen. A page
    // whose size cannot be read takes the size of a readable one (it will stay blank); none readable at all = the file fails.
    const read = await Promise.all(Array.from({ length: pdf.numPages }, (_, i) => pdf.getPage(i + 1)
      .then((page) => { const v = page.getViewport({ scale: 1 }); return { width: v.width, height: v.height }; }, () => null)));
    const known = read.find((size) => size !== null);
    if (!known) throw new Error('no readable page');
    sizes = read.map((size) => size ?? known);
  } catch (error) {
    fallBack(error && error.name === 'PasswordException' ? 'password' : 'load');
    return;
  }
  if (failed) return;

  const pageCount = pdf.numPages;
  const frames = sizes.map((_, i) => {
    const frame = document.createElement('div');
    frame.className = 'ged-viewer__frame';
    frame.dataset.page = String(i + 1);
    frame.setAttribute('role', 'img');
    frame.setAttribute('aria-label', `Page ${i + 1} sur ${pageCount}`);
    return frame;
  });
  pagesBox.replaceChildren(...frames);

  let width = 0;
  const layout = () => {
    const style = getComputedStyle(pagesBox);
    const inner = pagesBox.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight);
    width = Math.max(1, Math.floor(inner));
    frames.forEach((frame, i) => {
      frame.style.width = `${width}px`;
      frame.style.height = `${Math.round(width * sizes[i].height / sizes[i].width)}px`;
    });
  };
  layout();

  // The pages wanted now, nearest to the visible ones first. Drawing always takes the first wanted page not drawn at the current
  // width, and checks again after each await that it is still wanted, at that width, before showing it.
  const drawnAt = new Map();     // page -> width it was drawn at
  let wanted = [];
  let keep = { from: 0, to: -1 };
  let drawing = false;
  const draw = async () => {
    if (drawing || failed) return;
    drawing = true;
    try {
      for (;;) {
        if (failed) return;
        const n = wanted.find((p) => drawnAt.get(p) !== width);
        if (n === undefined) return;
        const drawWidth = width;
        let page;
        try {
          page = await pdf.getPage(n);
        } catch {
          drawnAt.set(n, drawWidth); // an unreadable page stays blank: never retried in a loop
          continue;
        }
        const natural = page.getViewport({ scale: 1 });
        let ratio = window.devicePixelRatio || 1;
        const cssHeight = drawWidth * natural.height / natural.width;
        const area = drawWidth * cssHeight * ratio * ratio;
        if (area > MAX_CANVAS_PIXELS) ratio *= Math.sqrt(MAX_CANVAS_PIXELS / area);
        const viewport = page.getViewport({ scale: (drawWidth / natural.width) * ratio });
        const canvas = document.createElement('canvas');
        canvas.className = 'ged-viewer__page';
        canvas.width = Math.floor(viewport.width);
        canvas.height = Math.floor(viewport.height);
        const context = canvas.getContext('2d');
        if (!context) { fallBack('render'); return; }
        try {
          await page.render({ canvasContext: context, viewport }).promise;
        } catch {
          if (drawnAt.size === 0) { fallBack('render'); return; }
          drawnAt.set(n, drawWidth);
          continue;
        }
        if (failed) return;
        // No longer wanted, or drawn for an older width: dropped (the page frees its drawing state).
        if (n < keep.from || n > keep.to || drawWidth !== width) {
          page.cleanup();
          continue;
        }
        frames[n - 1].replaceChildren(canvas);
        drawnAt.set(n, drawWidth);
      }
    } finally {
      drawing = false;
    }
  };

  // What is on screen: the progress (only while the viewer is visible), and which pages to keep drawn.
  let state = progress.initialState();
  let told = null;
  let scheduled = false;
  const update = () => {
    scheduled = false;
    if (failed || pagesBox.clientHeight === 0 || document.visibilityState === 'hidden') return;

    // Positions in the scrolled content, measured on screen (whatever ancestor is positioned).
    const boxTop = pagesBox.getBoundingClientRect().top + pagesBox.clientTop;
    const boxes = frames.map((frame) => {
      const rect = frame.getBoundingClientRect();
      return { top: rect.top - boxTop + pagesBox.scrollTop, height: rect.height };
    });
    const view = { scrollTop: pagesBox.scrollTop, clientHeight: pagesBox.clientHeight, scrollHeight: pagesBox.scrollHeight };
    const result = progress.advance(state, progress.measure(view, boxes), told);
    state = result.state;
    if (result.tell) {
      told = state;
      emit(element, 'ged:read-progress', { ...identity(element), pageCount, ...state });
    }

    const visible = boxes
      .map((box, i) => (box.top + box.height > view.scrollTop && box.top < view.scrollTop + view.clientHeight ? i + 1 : 0))
      .filter((n) => n > 0);
    const first = visible[0] || 1;
    const last = visible[visible.length - 1] || first;
    keep = progress.pagesToKeep(first, last, pageCount, KEEP_MARGIN);
    for (const [n] of drawnAt) {
      if (n < keep.from || n > keep.to) {
        frames[n - 1].replaceChildren();
        drawnAt.delete(n);
        pdf.getPage(n).then((page) => page.cleanup(), () => {});
      }
    }
    wanted = [];
    for (let n = keep.from; n <= keep.to; n++) wanted.push(n);
    wanted.sort((a, b) => distance(a, first, last) - distance(b, first, last) || a - b);
    draw();
  };
  const schedule = () => {
    if (!scheduled && !failed) { scheduled = true; requestAnimationFrame(update); }
  };

  pagesBox.addEventListener('scroll', schedule, { passive: true });
  cleanups.push(() => pagesBox.removeEventListener('scroll', schedule));
  document.addEventListener('visibilitychange', schedule);
  cleanups.push(() => document.removeEventListener('visibilitychange', schedule));

  // Any size change: a new width lays the frames out again (and redraws them); a new height changes what is visible.
  let lastWidth = -1;
  const resized = new ResizeObserver(() => {
    if (pagesBox.clientWidth !== lastWidth) {
      lastWidth = pagesBox.clientWidth;
      layout();
    }
    schedule();
  });
  resized.observe(pagesBox);
  cleanups.push(() => resized.disconnect());

  // A move to a screen of another density redraws at the new density.
  const watchDensity = () => {
    const query = matchMedia(`(resolution: ${window.devicePixelRatio || 1}dppx)`);
    const changed = () => { drawnAt.clear(); schedule(); watchDensity(); };
    query.addEventListener('change', changed, { once: true });
    cleanups.push(() => query.removeEventListener('change', changed));
  };
  watchDensity();

  element.gedViewer = {
    pageCount,
    /** Shows page n at the top of the container, at once (no smooth scrolling). */
    goToPage(n) {
      if (failed) return;
      const page = Math.min(pageCount, Math.max(1, Math.trunc(Number(n)) || 1));
      const boxTop = pagesBox.getBoundingClientRect().top + pagesBox.clientTop;
      pagesBox.scrollTop += frames[page - 1].getBoundingClientRect().top - boxTop - parseFloat(getComputedStyle(pagesBox).paddingTop);
      schedule();
    },
  };

  if (status) status.textContent = '';
  emit(element, 'ged:viewer-ready', { ...identity(element), pageCount });
  schedule();
}

for (const element of document.querySelectorAll('[data-ged-viewer]')) {
  if (element.dataset.gedMounted) continue; // the module included twice mounts each viewer once
  element.dataset.gedMounted = 'true';
  mount(element);
}
