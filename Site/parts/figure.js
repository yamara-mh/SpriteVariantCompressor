// 項目解説の図を描く道具。図は 1 枚の canvas に、時刻から毎回すべて描く (前の状態を持たない)。座標は舞台と同じ 1280 × 720。
import { add, clamp, mix, rise, glide } from '../player/motion.js';

export const C = {
  ink: '#1c1b2e', soft: '#5a5b72', line: '#c9ccda', paper: '#ffffff', stage: '#f9fafd', accent: '#a32430', good: '#1f7a3b',
  shared: '#d99a00', source: '#2a8c5a', magnified: '#2566c9', own: '#c0268a', shrunk: '#d62f2f', skin: '#f3d3b8', cloth: '#3f7fb5', wood: '#c98a4b',
};
const FONT = '"BIZ UDPGothic", "Hiragino Sans", "Noto Sans JP", "Yu Gothic UI", Meiryo, sans-serif';

/** times[i] を過ぎるごとに values[i + 1] へ移る値 (段階で変わる)。 */
export const step = (t, times, values) => values[times.filter((x) => t >= x).length];
/** 同じく、なめらかに動く値 (数字だけ)。 */
export const slide = (t, times, values, length = 0.8) => times.reduce((v, x, i) => mix(v, values[i + 1], glide(t, x, length)), values[0]);

const kept = new Map();
/** 同じ名前なら、前に作ったものを使い回す (計算の重い見本の画像に使う)。 */
export function keep(key, make) {
  if (!kept.has(key)) kept.set(key, make());
  return kept.get(key);
}

export const rgb = (hex) => [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16));
export const css = (c) => `rgb(${c.slice(0, 3).map((v) => Math.round(clamp(v, 0, 255))).join(' ')} / ${c[3] ?? 1})`;
export const blend = (a, b, p) => a.map((v, i) => mix(v, b[i], p));
export const shade = (c, d) => c.map((v) => v + d);
/** 位置で決まる乱数 (0〜1)。毎回同じ値になる。 */
export function noise(x, y = 0, seed = 0) {
  let h = Math.imul(x | 0, 374761393) ^ Math.imul(y | 0, 668265263) ^ Math.imul(seed + 1, 1274126177);
  h = Math.imul(h ^ (h >>> 13), 1103515245);
  return ((h ^ (h >>> 16)) >>> 0) / 4294967296;
}

/** 画素の絵。at(x, y) が [r, g, b, 不透明度 0〜1] を返す。 */
export function make(w, h, at) {
  const c = new OffscreenCanvas(w, h), ctx = c.getContext('2d', { willReadFrequently: true }), im = ctx.createImageData(w, h);
  for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) {
    const [r, g, b, a = 1] = at(x, y), o = (y * w + x) * 4;
    im.data[o] = r; im.data[o + 1] = g; im.data[o + 2] = b; im.data[o + 3] = a * 255;
  }
  ctx.putImageData(im, 0, 0);
  return c;
}

/** 絵の画素を読む関数 (端の外は端の色)。 */
export function reader(c) {
  const { width: w, height: h } = c, d = c.getContext('2d', { willReadFrequently: true }).getImageData(0, 0, w, h).data;
  return (x, y) => { const o = (clamp(y | 0, 0, h - 1) * w + clamp(x | 0, 0, w - 1)) * 4; return [d[o], d[o + 1], d[o + 2], d[o + 3] / 255]; };
}

/** 画像の一部 [左, 上, 幅] (0〜1) を n × n 画素にする。 */
export function cut(image, [x, y, w], n) {
  const c = new OffscreenCanvas(n, n), ctx = c.getContext('2d', { willReadFrequently: true }), s = image.naturalWidth ?? image.width;
  ctx.imageSmoothingQuality = 'high';
  ctx.drawImage(image, x * s, y * s, w * s, w * s, 0, 0, n, n);
  return c;
}

/** 大きさを変えた絵。 */
export function resize(c, w, h = w, smooth = true) {
  const o = new OffscreenCanvas(w, h), ctx = o.getContext('2d', { willReadFrequently: true });
  ctx.imageSmoothingEnabled = smooth;
  ctx.imageSmoothingQuality = 'high';
  ctx.drawImage(c, 0, 0, w, h);
  return o;
}

/** ブロック圧縮の見本: b 画素四方ごとに、2 色とその間の levels 段だけで描き直す (崩れ方の傾向を見せるための簡単な計算)。 */
export function squeeze(c, b, levels = 4) {
  const px = reader(c), { width: w, height: h } = c, ends = new Map();
  const light = (p) => p[0] * 0.3 + p[1] * 0.59 + p[2] * 0.11;
  const block = (bx, by) => {
    const key = by * w + bx;
    if (ends.has(key)) return ends.get(key);
    const all = [];
    for (let y = by; y < Math.min(h, by + b); y++) for (let x = bx; x < Math.min(w, bx + b); x++) all.push(px(x, y));
    all.sort((p, q) => light(p) - light(q));
    const n = Math.max(1, all.length >> 3), mean = (s) => s.reduce((m, p) => m.map((v, i) => v + p[i] / s.length), [0, 0, 0, 0]);
    const e = [mean(all.slice(0, n)), mean(all.slice(-n))];
    ends.set(key, e);
    return e;
  };
  return make(w, h, (x, y) => {
    const [lo, hi] = block(x - (x % b), y - (y % b)), a = light(lo), d = light(hi) - a;
    return blend(lo, hi, d < 1 ? 0.5 : Math.round(clamp((light(px(x, y)) - a) / d) * (levels - 1)) / (levels - 1));
  });
}

class Pen {
  constructor(ctx) { this.ctx = ctx; }
  alpha(a, draw) {
    if (a <= 0) return;
    const { ctx } = this, before = ctx.globalAlpha;
    ctx.globalAlpha = before * Math.min(1, a);
    draw();
    ctx.globalAlpha = before;
  }
  rect(x, y, w, h, color) { this.ctx.fillStyle = color; this.ctx.fillRect(x, y, w, h); }
  box(x, y, w, h, color = C.ink, width = 4) { this.ctx.strokeStyle = color; this.ctx.lineWidth = width; this.ctx.strokeRect(x, y, w, h); }
  text(s, x, y, { size = 30, color = C.ink, align = 'left', weight = 700 } = {}) {
    const { ctx } = this;
    ctx.font = `${weight} ${size}px ${FONT}`;
    ctx.textAlign = align;
    ctx.textBaseline = 'middle';
    ctx.fillStyle = color;
    String(s).split('\n').forEach((line, i) => ctx.fillText(line, x, y + i * size * 1.45));
  }
  img(c, x, y, w, h = w, { smooth = false, src } = {}) {
    this.ctx.imageSmoothingEnabled = smooth;
    this.ctx.imageSmoothingQuality = 'high';
    if (src) this.ctx.drawImage(c, ...src, x, y, w, h); else this.ctx.drawImage(c, x, y, w, h);
  }
  line(points, color = C.ink, width = 4) {
    const { ctx } = this;
    ctx.beginPath();
    points.forEach(([x, y], i) => (i ? ctx.lineTo(x, y) : ctx.moveTo(x, y)));
    ctx.strokeStyle = color;
    ctx.lineWidth = width;
    ctx.lineJoin = 'round';
    ctx.stroke();
  }
  dot(x, y, r, color, edge) {
    const { ctx } = this;
    ctx.beginPath();
    ctx.arc(x, y, r, 0, 7);
    if (color) { ctx.fillStyle = color; ctx.fill(); }
    if (edge) { ctx.strokeStyle = edge; ctx.lineWidth = 4; ctx.stroke(); }
  }
  arrow(x1, y1, x2, y2, { p = 1, color = C.ink, width = 5 } = {}) {
    if (p <= 0) return;
    const x = mix(x1, x2, p), y = mix(y1, y2, p), a = Math.atan2(y2 - y1, x2 - x1);
    this.line([[x1, y1], [x - Math.cos(a) * 12, y - Math.sin(a) * 12]], color, width);
    const { ctx } = this;
    ctx.beginPath();
    ctx.moveTo(x, y);
    for (const s of [-1, 1]) ctx.lineTo(x - Math.cos(a + s * 0.45) * 24, y - Math.sin(a + s * 0.45) * 24);
    ctx.fillStyle = color;
    ctx.fill();
  }
  grid(x, y, w, h, nx, ny, color = '#ffffffaa', width = 1.5) {
    for (let i = 0; i <= nx; i++) this.line([[x + (w * i) / nx, y], [x + (w * i) / nx, y + h]], color, width);
    for (let i = 0; i <= ny; i++) this.line([[x, y + (h * i) / ny], [x + w, y + (h * i) / ny]], color, width);
  }
  checker(x, y, w, h, s = 20) {
    for (let j = 0; j * s < h; j++) for (let i = 0; i * s < w; i++) this.rect(x + i * s, y + j * s, Math.min(s, w - i * s), Math.min(s, h - j * s), (i + j) % 2 ? '#d6d8e0' : '#eceef3');
  }
  /** 手順の箱。 */
  card(s, x, y, w, h, { on = false, size = 28, color = C.ink } = {}) {
    const { ctx } = this;
    ctx.beginPath();
    ctx.roundRect(x, y, w, h, 10);
    ctx.fillStyle = on ? color : C.paper;
    ctx.fill();
    ctx.strokeStyle = on ? color : C.line;
    ctx.lineWidth = 4;
    ctx.stroke();
    const lines = String(s).split('\n').length;
    this.text(s, x + w / 2, y + h / 2 - ((lines - 1) * size * 1.45) / 2 + 2, { size, align: 'center', color: on ? '#fff' : C.ink });
  }
  /** 値のつまみ (図の上に置く)。p = 0〜1 の位置。 */
  slider(name, p, value, { x = 340, w = 600, y = 122 } = {}) {
    this.text(name, x, y);
    this.text(value, x + w, y, { align: 'right' });
    this.rect(x, y + 32, w, 10, C.line);
    this.rect(x, y + 32, w * clamp(p), 10, C.ink);
    this.dot(x + w * clamp(p), y + 37, 18, C.ink);
  }
  /** オン・オフ (図の上に置く)。 */
  toggle(name, on, { x = 640, y = 140 } = {}) {
    const { ctx } = this, w = 96;
    ctx.beginPath();
    ctx.roundRect(x - w / 2 - 80, y - 24, w, 48, 24);
    ctx.fillStyle = on ? C.good : '#9a9cad';
    ctx.fill();
    this.dot(x - 80 + (on ? 24 : -24), y, 18, '#fff');
    this.text(name || (on ? 'オン' : 'オフ'), x - 10, y);
  }
  /** 名前を上に付けた絵。 */
  pic(name, c, x, y, w, h = (w * c.height) / c.width, opt) {
    if (name) this.text(name, x + w / 2, y - 26, { size: 26, align: 'center', ...opt?.name });
    this.img(c, x, y, w, h, opt);
  }
  /** 横棒。p = 0〜1 の長さ。右に値を書く。 */
  bar(name, p, value, { x = 340, y = 640, w = 560, h = 34, color = C.magnified } = {}) {
    this.text(name, x - 20, y + h / 2 + 2, { size: 26, align: 'right' });
    this.rect(x, y, w, h, '#e6e8f0');
    this.rect(x, y, w * clamp(p), h, color);
    this.text(value, x + w + 20, y + h / 2 + 2, { size: 26 });
  }
  mark(ok, x, y, s = 26) {
    if (ok) this.dot(x, y, s, null, C.good);
    else for (const d of [-1, 1]) this.line([[x - s * 0.8, y - d * s * 0.8], [x + s * 0.8, y + d * s * 0.8]], C.accent, 7);
  }
}

/** 図を作る。paint(g, t, at, assets) は、図の頭からの秒 t の絵をすべて描く。sample が真なら「見本図」の断りを出す。 */
export function figure(paint, sample = true) {
  return (root, assets) => {
    const c = add(root, 'canvas', { class: 'at', x: 0, y: 0, w: 1280, h: 720 });
    c.width = 1920; c.height = 1080;
    const ctx = c.getContext('2d'), g = new Pen(ctx);
    return (t, at) => {
      ctx.setTransform(1.5, 0, 0, 1.5, 0, 0);
      ctx.globalAlpha = 1;
      ctx.clearRect(0, 0, 1280, 720);
      g.alpha(rise(t, 0, 0.4), () => paint(g, t, at, assets));
      if (sample) g.text('※しくみを表した図です', 1240, 698, { size: 20, color: C.soft, align: 'right', weight: 400 });
    };
  };
}
