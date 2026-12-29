'use strict';
// The difference of two texts as edits of whole lines, so that the cursor, folded blocks and breakpoints stay where
// they are when a file is formatted.

/** LSP text edits that turn `before` into `after`. */
function lineEdits(before, after) {
  const a = before.split('\n');
  const b = after.split('\n');
  let start = 0;
  while (start < a.length && start < b.length && a[start] === b[start]) start++;
  let endA = a.length;
  let endB = b.length;
  while (endA > start && endB > start && a[endA - 1] === b[endB - 1]) { endA--; endB--; }

  const edits = [];
  for (const [fromA, toA, fromB, toB] of hunks(a, b, start, endA, start, endB)) {
    edits.push(edit(a, b, fromA, toA, fromB, toB));
  }

  return edits;
}

/** Lines [fromA, toA) of `a` become lines [fromB, toB) of `b`. */
function edit(a, b, fromA, toA, fromB, toB) {
  let text = b.slice(fromB, toB).join('\n');
  if (toA < a.length) {
    // Up to the start of the next line, with the line break of the last replaced one.
    return { range: { start: { line: fromA, character: 0 }, end: { line: toA, character: 0 } }, newText: toB > fromB ? text + '\n' : '' };
  }

  const last = { line: a.length - 1, character: a[a.length - 1].length };
  if (toB > fromB && fromA < toA) {
    return { range: { start: { line: fromA, character: 0 }, end: last }, newText: text };
  }

  // Lines added after the last one, or the last ones removed: the line break before them goes with them.
  const start = { line: fromA - 1, character: a[fromA - 1].length };
  return { range: { start, end: last }, newText: toB > fromB ? '\n' + text : '' };
}

/** Myers' algorithm: the changed blocks, or one block for everything when the texts differ too much. */
function hunks(a, b, startA, endA, startB, endB) {
  const n = endA - startA;
  const m = endB - startB;
  if (n === 0 && m === 0) return [];
  const whole = [[startA, endA, startB, endB]];
  if (n === 0 || m === 0) return whole;

  const limit = Math.min(n + m, 1000);
  const offset = limit + 1;
  const v = new Int32Array(2 * limit + 3);
  const trace = [];
  let found = -1;
  for (let d = 0; d <= limit && found < 0; d++) {
    trace.push(v.slice(offset - d - 1, offset + d + 2));
    for (let k = -d; k <= d; k += 2) {
      let x = k === -d || (k !== d && v[offset + k - 1] < v[offset + k + 1]) ? v[offset + k + 1] : v[offset + k - 1] + 1;
      let y = x - k;
      while (x < n && y < m && a[startA + x] === b[startB + y]) { x++; y++; }
      v[offset + k] = x;
      if (x >= n && y >= m) { found = d; break; }
    }
  }

  if (found < 0) return whole;

  // Back from the end: every step is one removed or one added line.
  const result = [];
  let x = n;
  let y = m;
  for (let d = found; d > 0; d--) {
    const at = (k) => trace[d][k + d + 1];
    const k = x - y;
    const down = k === -d || (k !== d && at(k - 1) < at(k + 1));
    const previousK = down ? k + 1 : k - 1;
    const px = at(previousK);
    const py = px - previousK;
    const step = down ? [px, px, py, py + 1] : [px, px + 1, py, py];
    const next = result[0];
    if (next && next[0] === step[1] && next[2] === step[3]) {
      next[0] = step[0];
      next[2] = step[2];
    } else {
      result.unshift(step);
    }

    x = px;
    y = py;
  }

  return result.map(([a0, a1, b0, b1]) => [startA + a0, startA + a1, startB + b0, startB + b1]);
}

module.exports = { lineEdits };
