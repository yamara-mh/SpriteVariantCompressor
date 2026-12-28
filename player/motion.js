// 場面を描くための小さな道具。どれも「時刻 → 値」の計算だけで、前の状態を持たない (どこへ飛んでも同じ絵になる)。

export const clamp = (v, lo = 0, hi = 1) => Math.min(hi, Math.max(lo, v));
export const mix = (a, b, p) => a + (b - a) * p;

/** start から length 秒かけて 0 → 1 (なめらかに止まる)。 */
export function rise(t, start, length = 0.6) {
  const p = clamp((t - start) / length);
  return 1 - (1 - p) ** 3;
}

/** start から length 秒かけて 0 → 1 (なめらかに始まり、なめらかに止まる)。 */
export function glide(t, start, length = 0.8) {
  const p = clamp((t - start) / length);
  return p < 0.5 ? 4 * p ** 3 : 1 - (-2 * p + 2) ** 3 / 2;
}

const SVG = 'http://www.w3.org/2000/svg';

/** 要素を作って親に足す。x・y・w・h は舞台 (1280 × 720) の座標。SVG の中の要素では、その SVG の座標。 */
export function add(parent, tag, { class: cls, text, x, y, w, h, ...attrs } = {}) {
  const svg = tag === 'svg' || parent instanceof SVGElement;
  const e = svg ? document.createElementNS(SVG, tag) : document.createElement(tag);
  if (cls) e.setAttribute('class', cls);
  if (text != null) e.textContent = text;
  for (const [k, v] of Object.entries(attrs)) e.setAttribute(k, v);
  if (!svg || tag === 'svg') {
    if (x != null) e.style.left = `${x}px`;
    if (y != null) e.style.top = `${y}px`;
    if (w != null) e.style.width = `${w}px`;
    if (h != null) e.style.height = `${h}px`;
  } else {
    for (const [k, v] of Object.entries({ x, y, width: w, height: h })) if (v != null) e.setAttribute(k, v);
  }
  parent.append(e);
  return e;
}

/** 位置のずれ・大きさ・濃さを付ける。 */
export function pose(e, { x = 0, y = 0, scale = 1, rotate = 0, opacity = 1 } = {}) {
  e.style.transform = `translate(${x}px, ${y}px) rotate(${rotate}deg) scale(${scale})`;
  e.style.opacity = opacity;
}

export const bytes = (n) => `${Math.round(n).toLocaleString('en-US')} B`;
