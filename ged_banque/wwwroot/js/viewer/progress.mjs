// Reading progress of the PDF viewer, as PURE functions (no DOM): what the viewer measures goes in, the state and whether to
// tell the page go out. Tested alone (tests/js/viewer/progress.test.mjs). The progress comes from the browser: it is a
// measure of what was on screen, never a proof of reading.

/** A page counts as seen once half of it, or half of the visible area, was on screen. */
export const SEEN_SHARE = 0.5;

/** The maximum share read is told again once it grew by at least this much. */
export const STEP = 0.01;

/** Pixels of tolerance for "the bottom of the last page is visible" (rounding of the browser). */
export const END_TOLERANCE = 2;

/** The starting state: nothing read. */
export function initialState() {
  return { maxFraction: 0, maxPageSeen: 0, reachedEnd: false, currentFraction: 0, currentPage: 0 };
}

/**
 * What is on screen. `view` = { scrollTop, clientHeight, scrollHeight } of the scrolling container; `frames` = the pages in
 * order, each { top, height } in the coordinates of the scrolled content.
 */
export function measure(view, frames) {
  const top = Math.max(0, view.scrollTop);
  const bottom = top + Math.max(0, view.clientHeight);
  const total = Math.max(0, view.scrollHeight);
  const currentFraction = total <= view.clientHeight ? 1 : clamp(bottom / total);

  let currentPage = 0;
  let bestOverlap = 0;
  let lastSeen = 0;
  frames.forEach((frame, index) => {
    const overlap = Math.max(0, Math.min(bottom, frame.top + frame.height) - Math.max(top, frame.top));
    if (overlap > bestOverlap) { bestOverlap = overlap; currentPage = index + 1; }
    const seen = frame.height > 0
      && (overlap >= SEEN_SHARE * frame.height || overlap >= SEEN_SHARE * view.clientHeight);
    if (seen) lastSeen = index + 1;
  });

  const last = frames[frames.length - 1];
  const endVisible = last !== undefined && last.top + last.height <= bottom + END_TOLERANCE;
  return { currentFraction, currentPage, lastSeen, endVisible };
}

/**
 * The next state after a measure, and whether the page must be told: the maximum share grew by STEP or more, a new page was
 * seen, the end was reached, or the current page changed. The maxima never go down; the end, once reached, stays reached.
 * `told` is the state last sent to the page (null before the first event).
 */
export function advance(state, measured, told) {
  const reachedEnd = state.reachedEnd || measured.endVisible;
  const next = {
    maxFraction: reachedEnd ? 1 : Math.max(state.maxFraction, measured.currentFraction),
    maxPageSeen: Math.max(state.maxPageSeen, measured.lastSeen),
    reachedEnd,
    currentFraction: measured.currentFraction,
    currentPage: measured.currentPage,
  };

  const tell = told === null
    || next.maxFraction - told.maxFraction >= STEP
    || next.maxPageSeen > told.maxPageSeen
    || (next.reachedEnd && !told.reachedEnd)
    || next.currentPage !== told.currentPage;
  return { state: next, tell };
}

/** The pages to keep drawn: the visible ones and `margin` pages on each side (1-based, inclusive). */
export function pagesToKeep(firstVisible, lastVisible, pageCount, margin = 3) {
  if (pageCount <= 0 || firstVisible <= 0) return { from: 0, to: -1 };
  return { from: Math.max(1, firstVisible - margin), to: Math.min(pageCount, Math.max(firstVisible, lastVisible) + margin) };
}

function clamp(value) {
  return Math.min(1, Math.max(0, value));
}
