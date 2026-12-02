// Tests of the pure reading-progress functions of the PDF viewer (node --test, no dependency). Run by JsUnitTests (xUnit).
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { initialState, measure, advance, pagesToKeep, SEEN_SHARE, STEP, END_TOLERANCE } from '../../../ged_banque/wwwroot/js/viewer/progress.mjs';

// Ten pages of 1000 px with a gap of 20: page n starts at (n - 1) * 1020.
const pages = (count = 10, height = 1000, gap = 20) => Array.from({ length: count }, (_, i) => ({ top: i * (height + gap), height }));
const total = (count = 10, height = 1000, gap = 20) => count * height + (count - 1) * gap;
const view = (scrollTop, clientHeight = 800, scrollHeight = total()) => ({ scrollTop, clientHeight, scrollHeight });

test('the constants are the ones of the contract', () => {
  assert.equal(SEEN_SHARE, 0.5);
  assert.equal(STEP, 0.01);
  assert.equal(END_TOLERANCE, 2);
  assert.deepEqual(initialState(), { maxFraction: 0, maxPageSeen: 0, reachedEnd: false, currentFraction: 0, currentPage: 0 });
});

test('the current fraction is the bottom of the visible area over the whole height', () => {
  assert.equal(measure(view(0), pages()).currentFraction, 800 / total());
  assert.equal(measure(view(1000), pages()).currentFraction, 1800 / total());
  assert.equal(measure(view(total() - 800), pages()).currentFraction, 1);
  assert.equal(measure(view(0, 800, 600), pages(1, 600)).currentFraction, 1);   // shorter than the screen: all of it is visible
  assert.equal(measure(view(-50), pages()).currentFraction, 800 / total());      // an elastic overscroll counts as the top
});

test('the current page is the most visible one, the first one on a tie', () => {
  assert.equal(measure(view(0), pages()).currentPage, 1);
  assert.equal(measure(view(700), pages()).currentPage, 2);   // 300 px of page 1, 480 of page 2
  assert.equal(measure(view(610), pages()).currentPage, 1);   // 390 of page 1, 390 of page 2: the first
  assert.equal(measure(view(0), []).currentPage, 0);
});

test('a page is seen once half of it, or half of the screen, was visible', () => {
  assert.equal(measure(view(0, 800), pages()).lastSeen, 1);            // page 1: 800 of 1000
  assert.equal(measure(view(0, 400), pages()).lastSeen, 1);            // 400 of 1000 visible: under half the page, but the whole 400-px screen
  assert.equal(measure(view(0, 400), pages(10, 1000, 0).map((p, i) => ({ ...p, top: i * 1000 + 300 }))).lastSeen, 0); // 100 px: under both halves
  assert.equal(measure(view(520, 1000), pages()).lastSeen, 2);         // page 2: 500 of 1000 visible = exactly half
  assert.equal(measure(view(521, 1000), pages()).lastSeen, 2);
  assert.equal(measure(view(519, 1000), pages()).lastSeen, 0);         // page 2: 499 visible, page 1: 481: both under both halves
  // A page taller than the screen: half of the SCREEN is enough.
  assert.equal(measure(view(0, 400), pages(3, 3000)).lastSeen, 1);
  assert.equal(measure(view(2800, 400), pages(3, 3000)).lastSeen, 1);  // 200 of page 1, 180 of page 2: 200 = half of the screen
  // A small page on a tall screen: half of the PAGE is enough (150 of 200 px, far from half of a 1000-px screen).
  assert.equal(measure(view(50, 1000), pages(1, 200)).lastSeen, 1);
  // A page of no height is never seen.
  assert.equal(measure(view(0), [{ top: 0, height: 0 }]).lastSeen, 0);
});

test('the end is visible when the bottom of the last page is on screen, within the tolerance', () => {
  const end = total() - 800;
  assert.equal(measure(view(end), pages()).endVisible, true);
  assert.equal(measure(view(end - END_TOLERANCE), pages()).endVisible, true);
  assert.equal(measure(view(end - END_TOLERANCE - 1), pages()).endVisible, false);
  assert.equal(measure(view(0), []).endVisible, false);
  assert.equal(measure(view(0, 800, 600), pages(1, 600)).endVisible, true);    // one short page: at once
});

test('the maxima never go down and the end, once reached, stays', () => {
  let { state } = advance(initialState(), measure(view(3000), pages()), null);
  const high = state.maxFraction;
  ({ state } = advance(state, measure(view(0), pages()), null));
  assert.equal(state.maxFraction, high);
  assert.equal(state.maxPageSeen, 4);
  assert.equal(state.currentPage, 1);
  assert.equal(state.currentFraction, 800 / total());

  ({ state } = advance(state, measure(view(total() - 800), pages()), null));
  assert.equal(state.reachedEnd, true);
  assert.equal(state.maxFraction, 1);
  ({ state } = advance(state, measure(view(0), pages()), null));
  assert.equal(state.reachedEnd, true);
  assert.equal(state.maxFraction, 1);
});

test('the end sets the maximum share to 1 even when the measure says less', () => {
  const { state } = advance(initialState(), { currentFraction: 0.97, currentPage: 10, lastSeen: 10, endVisible: true }, null);
  assert.equal(state.maxFraction, 1);
});

test('the page is told on the first measure, on a step of the maximum, a new page, the end, or a new current page', () => {
  const base = { currentFraction: 0.2, currentPage: 2, lastSeen: 2, endVisible: false };
  const first = advance(initialState(), base, null);
  assert.equal(first.tell, true);
  const told = first.state;

  assert.equal(advance(told, base, told).tell, false);                                                 // nothing new
  assert.equal(advance(told, { ...base, currentFraction: 0.2 + STEP * 0.99 }, told).tell, false);      // under one step
  assert.equal(advance(told, { ...base, currentFraction: 0.2 + STEP }, told).tell, true);              // one step
  assert.equal(advance(told, { ...base, lastSeen: 3 }, told).tell, true);                              // a new page seen
  assert.equal(advance(told, { ...base, endVisible: true }, told).tell, true);                         // the end
  assert.equal(advance(told, { ...base, currentPage: 1, currentFraction: 0.1 }, told).tell, true);     // the current page changed
  assert.equal(advance(told, { ...base, currentFraction: 0.1 }, told).tell, false);                    // only going back up on the same page

  // Exactly one step (0.01 from 0, exact in binary arithmetic) is told; the end is told even when the share grew by less than a step.
  const atZero = advance(initialState(), { currentFraction: 0, currentPage: 1, lastSeen: 1, endVisible: false }, null).state;
  assert.equal(advance(atZero, { currentFraction: STEP, currentPage: 1, lastSeen: 1, endVisible: false }, atZero).tell, true);
  const almost = { maxFraction: 0.995, maxPageSeen: 10, reachedEnd: false, currentFraction: 0.995, currentPage: 10 };
  assert.equal(advance(almost, { currentFraction: 0.996, currentPage: 10, lastSeen: 10, endVisible: false }, almost).tell, false);
  assert.equal(advance(almost, { currentFraction: 0.996, currentPage: 10, lastSeen: 10, endVisible: true }, almost).tell, true);

  const ended = advance(told, { ...base, endVisible: true }, told).state;
  assert.equal(advance(ended, { ...base, endVisible: true }, ended).tell, false);                      // the end is told once
});

test('the pages kept drawn are the visible ones and three on each side, within the document', () => {
  assert.deepEqual(pagesToKeep(5, 6, 300), { from: 2, to: 9 });
  assert.deepEqual(pagesToKeep(1, 1, 300), { from: 1, to: 4 });
  assert.deepEqual(pagesToKeep(299, 300, 300), { from: 296, to: 300 });
  assert.deepEqual(pagesToKeep(5, 4, 300), { from: 2, to: 8 });            // a last page before the first: the first counts
  assert.deepEqual(pagesToKeep(2, 2, 3, 1), { from: 1, to: 3 });
  assert.deepEqual(pagesToKeep(0, 0, 300), { from: 0, to: -1 });           // nothing visible yet
  assert.deepEqual(pagesToKeep(1, 1, 0), { from: 0, to: -1 });             // no page
});
