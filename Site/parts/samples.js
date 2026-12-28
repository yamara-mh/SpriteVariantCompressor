// 図に使う見本の絵。どれも同じ引数なら同じ絵になり、一度作ったら使い回す。
import { clamp } from '../player/motion.js';
import { blend, cut, keep, make, noise, reader, resize, rgb, squeeze } from './figure.js';

/** 上着の一部 [左, 上, 幅] (0〜1) を n × n 画素で。 */
export const jacketCut = (assets, i, area, n) => keep(`cut ${i} ${area} ${n}`, () => cut(assets.pictures[i], area, n));

/** インデックスを、マスの位置の色で塗った絵 (赤 = 横、緑 = 縦)。 */
export const indexMap = (assets) => keep('index', () => make(assets.size, assets.size, (x, y) => {
  const c = assets.cells[y * assets.size + x], G = assets.grid;
  return [((c % G) / (G - 1)) * 255, (Math.floor(c / G) / (G - 1)) * 255, 70, assets.palettes[0][c * 4 + 3] / 255];
}));

/** i 番目の色違いのパレット。 */
export const paletteMap = (assets, i) => keep(`palette ${i}`, () => make(assets.grid, assets.grid, (x, y) => {
  const p = assets.palettes[i], o = (y * assets.grid + x) * 4, a = p[o + 3] / 255 || 1;
  return [p[o] / a, p[o + 1] / a, p[o + 2] / a, 1];
}));

const W = 168, H = 112;
export const room = { w: W, h: H, clock: [98, 74, 26, 11], names: ['昼', '夕', '夜'] };

/** 部屋の絵の、光の当たっていない色。 */
function base(x, y) {
  const wood = rgb('#a9713f'), wall = rgb('#e6dcc6');
  if (x >= 18 && x < 70 && y >= 12 && y < 62) { // 窓
    const edge = x < 21 || x >= 67 || y < 15 || y >= 59 || (x >= 43 && x < 45) || (y >= 36 && y < 38);
    if (edge) return wood;
    const hill = 50 + Math.sin(x / 7) * 3;
    return y > hill ? rgb('#7fa86a') : blend(rgb('#9ccbe8'), rgb('#d9edf5'), (y - 12) / 40);
  }
  if (y > 92) return blend(wood, rgb('#8a5a30'), ((y - 92) >> 2) % 2 ? 0.5 : 0); // 床
  if (y > 84 && y <= 92 && x > 80 && x < 160) return rgb('#7d5230'); // 机
  if (x >= 96 && x < 126 && y >= 72 && y < 85) return x === 96 || x === 125 || y === 72 || y === 84 ? rgb('#4a4a55') : rgb('#23303c'); // 時計
  if (x >= 136 && x < 140 && y >= 62 && y <= 84) return rgb('#6b5a4a'); // ランプ
  if (y >= 44 && y < 62 && Math.abs(x - 138) < 6 + (y - 44) * 0.5) return rgb('#e9b872');
  if (x >= 98 && x < 146 && y >= 14 && y < 36) { // 額の絵
    if (x < 100 || x >= 144 || y < 16 || y >= 34) return rgb('#6e4a2c');
    return Math.hypot(x - 128, y - 24) < 5 ? rgb('#d95f4b') : y > 28 + Math.sin(x / 4) * 2 ? rgb('#5d8a74') : rgb('#efe3c8');
  }
  return blend(wall, rgb('#d8cbb0'), y / 92);
}

/** 時刻ごとの光 (掛ける量と足す色)。なだらかな所は、カラーシフト区画で表せる。 */
function light(k, x, y) {
  if (k === 0) return [1, [0, 0, 0]];
  const glow = clamp(1 - Math.hypot(x - 138, y - 54) / 62) ** 1.6, sun = clamp(1 - Math.hypot(x - 44, y - 60) / 110);
  if (k === 1) return [0.86, [38 * sun + 26, 2 * sun - 6, -46]];
  return [0.36 + glow * 0.55, [glow * 70 - 4, glow * 34, 22 - glow * 26]];
}

const DIGITS = { 1: ['.#', '##', '.#', '.#', '.#'], 2: ['###', '..#', '###', '#..', '###'], 0: ['###', '#.#', '#.#', '#.#', '###'], 5: ['###', '#..', '###', '..#', '###'], ':': ['.', '#', '.', '#', '.'] };
/** その時刻の絵にしかないもの (時計の数字、星、日ざしの形)。 */
function extra(k, x, y) {
  let cx = 100;
  for (const d of ['12:00', '15:20', '21:05'][k]) {
    const g = DIGITS[d], w = g[0].length;
    if (x >= cx && x < cx + w && y >= 76 && y < 81 && g[y - 76][x - cx] === '#') return [150, 255, 190];
    cx += w + 1;
  }
  if (k === 2 && x > 21 && x < 67 && y > 14 && y < 46 && (y < 36 || y >= 38) && (x < 43 || x > 44) && noise(x, y, 5) > 0.975) return [255, 250, 215];
  if (k === 0 && y > 94 && y < 108 && x > 34 + (y - 94) && x < 76 + (y - 94)) return [232, 188, 128];
  return null;
}

/** 部屋の絵 (0 = 昼、1 = 夕、2 = 夜)。 */
export const roomPicture = (k) => keep(`room ${k}`, () => make(W, H, (x, y) => {
  const own = extra(k, x, y);
  if (own) return own;
  const [gain, add] = light(k, x, y);
  return base(x, y).map((v, i) => clamp(v * gain + add[i], 0, 255));
}));

/** カラーシフト区画: cell 画素ごとに 1 点、昼の絵から k の絵への色の差を平均して持つ。 */
export const shiftMap = (k, cell) => keep(`shift ${k} ${cell}`, () => {
  const a = reader(roomPicture(0)), b = reader(roomPicture(k)), w = Math.ceil(W / cell) + 1, h = Math.ceil(H / cell) + 1;
  return make(w, h, (u, v) => {
    const sum = [0, 0, 0]; let n = 0;
    for (let y = Math.round((v - 0.5) * cell); y < (v + 0.5) * cell; y++) for (let x = Math.round((u - 0.5) * cell); x < (u + 0.5) * cell; x++) {
      if (x < 0 || y < 0 || x >= W || y >= H) continue;
      const p = a(x, y), q = b(x, y);
      for (let i = 0; i < 3; i++) sum[i] += (q[i] + 24) / (p[i] + 24);
      n++;
    }
    return n ? sum.map((s) => clamp((s / n) * 128, 0, 255)) : [128, 128, 128];
  });
});

/** 昼の絵にカラーシフト区画をかけて描いた絵。b = カラーシフト区画をブロック圧縮したときの一辺 (0 = しない)。 */
export const packedMap = (k, cell, b) => (b ? keep(`packed ${k} ${cell} ${b}`, () => squeeze(shiftMap(k, cell), b, 3)) : shiftMap(k, cell));
export const shifted = (k, cell, b = 0) => keep(`shifted ${k} ${cell} ${b}`, () => {
  const a = reader(roomPicture(0)), m = reader(packedMap(k, cell, b));
  return make(W, H, (x, y) => {
    const u = x / cell, v = y / cell, i = Math.floor(u), j = Math.floor(v), f = u - i, g = v - j;
    const s = blend(blend(m(i, j), m(i + 1, j), f), blend(m(i, j + 1), m(i + 1, j + 1), f), g);
    return a(x, y).slice(0, 3).map((c, n) => clamp((c + 24) * (s[n] / 128) - 24, 0, 255));
  });
});

/** カラーシフト区画で描くと差が limit (0〜255) を超えるブロック [x, y] の並び (8 画素四方)。 */
export const ownBlocks = (k, cell, limit) => keep(`own ${k} ${cell} ${limit}`, () => {
  const a = reader(shifted(k, cell)), b = reader(roomPicture(k)), out = [];
  for (let y = 0; y < H; y += 8) for (let x = 0; x < W; x += 8) {
    let worst = 0;
    for (let j = 0; j < 8; j++) for (let i = 0; i < 8; i++) {
      const p = a(x + i, y + j), q = b(x + i, y + j);
      worst = Math.max(worst, (Math.abs(p[0] - q[0]) + Math.abs(p[1] - q[1]) + Math.abs(p[2] - q[2])) / 3);
    }
    if (worst > limit) out.push([x, y]);
  }
  return out;
});

/** 顔のアイコン風の絵 (n × n)。flip = 右側の描き分けを変える。 */
export const face = (n = 48) => keep(`face ${n}`, () => make(n, n, (px, py) => {
  const x = (px + 0.5) / n, y = (py + 0.5) / n, d = Math.hypot(x - 0.5, (y - 0.5) * 0.95);
  if (d > 0.47) return [0, 0, 0, 0];
  if (d > 0.435) return rgb('#3a2620');
  if (y < 0.36 + Math.abs(x - 0.42) * 0.35) return shadeHair(x, y);
  for (const e of [0.34, 0.66]) {
    if (Math.hypot((x - e) * 1.3, y - 0.57) < 0.085) return Math.hypot(x - e + 0.02, y - 0.54) < 0.026 ? [255, 255, 255] : rgb('#2b4a7a');
  }
  if (Math.abs(y - 0.76 + (x - 0.5) ** 2 * 1.5) < 0.012 && Math.abs(x - 0.5) < 0.09) return rgb('#a8513f');
  return blend(rgb('#f8dcc4'), rgb('#eabf9f'), clamp((x - 0.55) * 2));
}));
const shadeHair = (x, y) => blend(rgb('#8a4b2d'), rgb('#c47a48'), clamp(1 - Math.abs(x - 0.4 + y * 0.2) * 5));

/** 縮小してから、もとの大きさへ引き伸ばした絵。 */
export const blurred = (key, c, n, m = n) => keep(`blurred ${key} ${n} ${m}`, () => resize(resize(c, n, m), c.width, c.height));

/** 部屋の絵の、専用のブロックだけを本物の絵に差し替えたもの。 */
export const shiftDone = (k, cell, limit) => keep(`done ${k} ${cell} ${limit}`, () => {
  const a = reader(shifted(k, cell)), b = reader(roomPicture(k)), own = new Set(ownBlocks(k, cell, limit).map(([x, y]) => `${x} ${y}`));
  return make(W, H, (x, y) => (own.has(`${x - (x % 8)} ${y - (y % 8)}`) ? b : a)(x, y));
});

/** 上着を、手を加えたパレット (32 × 32 の canvas) で塗った絵の一部 [左, 上, 幅] (画素)。 */
export const repaint = (key, assets, palette, [X, Y, w]) => keep(`repaint ${key}`, () => {
  const p = reader(palette), G = assets.grid;
  return make(w, w, (x, y) => {
    const c = assets.cells[(Y + y) * assets.size + X + x], q = p(c % G, Math.floor(c / G));
    return [q[0], q[1], q[2], assets.palettes[0][c * 4 + 3] / 255];
  });
});

/** 上着の色 (3 つの色違いをまとめた 9 個の数) を読む。 */
const colorsAt = (assets, area, n) => {
  const p = [0, 1, 3].map((i) => reader(jacketCut(assets, i, area, n)));
  return (x, y) => { const q = p.map((r) => r(x, y)); return q[0][3] < 0.5 ? null : q.flatMap((c) => c.slice(0, 3)); };
};
const nearest = (cells, c) => {
  let best = 0, least = 1e12;
  for (let i = 0; i < cells.length; i++) { const m = cells[i]; let d = 0; for (let k = 0; k < 9; k++) d += (m[k] - c[k]) ** 2; if (d < least) { least = d; best = i; } }
  return best;
};

/**
 * 小さなパレット (n × n マス) を、実際に学習させる。似た色が近くに並ぶ (まとめて更新する自己組織化マップ)。
 *   rounds: 学習の回数   sigma: 最後の、まわりへ広げる幅   samples: 使う画素の数   contrast: 明暗差の大きい画素の重み   middle: 境目の中間の色を足す割合
 */
export function learn(assets, { n = 14, rounds = 12, sigma = 0.6, samples = 900, contrast = 0, middle = 0, seed = 1 } = {}) {
  return keep(`learn ${[n, rounds, sigma, samples, contrast, middle, seed]}`, () => {
    const at = colorsAt(assets, [0, 0.08, 0.84], 90), data = [], weight = [];
    for (let i = 0; data.length < samples && i < samples * 6; i++) {
      const x = Math.floor(noise(i, 1, seed) * 89), y = Math.floor(noise(i, 2, seed) * 89), a = at(x, y), b = at(x + 1, y);
      if (!a) continue;
      const gap = b ? Math.hypot(...a.map((v, k) => v - b[k])) / 300 : 0;
      data.push(a); weight.push(1 + contrast * gap);
      if (b && gap > 0.25 && noise(i, 3, seed) < middle * 3) { data.push(a.map((v, k) => (v + b[k]) / 2)); weight.push(1); }
    }
    let cells = Array.from({ length: n * n }, (_, i) => data[Math.floor(noise(i, 7, seed) * data.length)].slice());
    for (let r = 0; r < rounds; r++) {
      const s = (n / 2.2) * (sigma / (n / 2.2)) ** (rounds > 1 ? r / (rounds - 1) : 0), sum = cells.map(() => new Float64Array(9)), mass = new Float64Array(n * n);
      data.forEach((c, i) => { const b = nearest(cells, c); mass[b] += weight[i]; for (let k = 0; k < 9; k++) sum[b][k] += c[k] * weight[i]; });
      cells = cells.map((old, i) => {
        const u = i % n, v = Math.floor(i / n), out = new Float64Array(9); let total = 1e-9;
        for (let j = 0; j < n * n; j++) {
          if (!mass[j]) continue;
          const d = (u - (j % n)) ** 2 + (v - Math.floor(j / n)) ** 2, h = Math.exp(-d / (2 * s * s));
          if (h < 1e-6) continue;
          total += h * mass[j]; for (let k = 0; k < 9; k++) out[k] += h * sum[j][k];
        }
        return total < 1e-3 ? old : Array.from(out, (x) => x / total);
      });
    }
    return { n, cells, image: make(n, n, (x, y) => cells[y * n + x].slice(3, 6)) };
  });
}

/** 学習したパレットで塗った絵の一部。slip = 圧縮で、読む位置がとなりのマスへずれる割合。error は元の絵との差の平均。 */
export const colored = (assets, key, palette, area, slip = 0) => keep(`colored ${key} ${area} ${slip}`, () => {
  const { n, cells } = palette, W = 60, at = colorsAt(assets, area, W);
  let error = 0, count = 0;
  const image = make(W, W, (x, y) => {
    const c = at(x, y);
    if (!c) return [0, 0, 0, 0];
    const b = nearest(cells, c);
    let u = b % n, v = Math.floor(b / n);
    if (noise(x, y, 11) < slip) { u = clamp(u + Math.round(noise(x, y, 12) * 2 - 1), 0, n - 1); v = clamp(v + Math.round(noise(x, y, 13) * 2 - 1), 0, n - 1); }
    const m = cells[v * n + u];
    error += Math.hypot(...m.slice(3, 6).map((q, k) => q - c[3 + k])); count++;
    return m.slice(3, 6);
  });
  return { image, error: error / Math.max(1, count) };
});
