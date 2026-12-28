// インデックスとパレットを描く部品。パッケージのシェーダーと同じく、画素ごとに「どのマスか」を読み、パレットから色を引く。
import { add } from '../player/motion.js';

function canvas(parent, size, { x, y, w, class: cls = '' }) {
  const c = add(parent, 'canvas', { class: `at ${cls}`, x, y, w, h: w });
  c.width = c.height = size;
  return c;
}

const unmultiply = (p, i, out, o) => {
  const a = p[i + 3];
  for (let n = 0; n < 3; n++) out[o + n] = a ? Math.min(255, (p[i + n] * 255) / a) : 0;
  out[o + 3] = a;
};

/** 色を付けた絵。戻り値の関数にパレットを渡すと描き直す (同じパレットなら何もしない)。 */
export function jacket(parent, assets, box) {
  const c = canvas(parent, assets.size, box), ctx = c.getContext('2d'), im = ctx.createImageData(assets.size, assets.size);
  const table = new Uint32Array(assets.grid ** 2), bytes = new Uint8ClampedArray(table.buffer), out = new Uint32Array(im.data.buffer);
  let drawn = null;
  return {
    el: c,
    draw(palette) {
      if (palette === drawn) return;
      drawn = palette;
      for (let i = 0; i < table.length; i++) unmultiply(palette, i * 4, bytes, i * 4);
      for (let i = 0; i < out.length; i++) out[i] = table[assets.cells[i]];
      ctx.putImageData(im, 0, 0);
    },
  };
}

/** インデックスの見た目 (マスの横の位置を明るさにした白黒)。透明な所は抜く。 */
export function indexImage(parent, assets, box) {
  const c = canvas(parent, assets.size, box), ctx = c.getContext('2d'), im = ctx.createImageData(assets.size, assets.size);
  const alpha = assets.palettes[0];
  for (let i = 0; i < assets.cells.length; i++) {
    const cell = assets.cells[i];
    im.data[i * 4] = im.data[i * 4 + 1] = im.data[i * 4 + 2] = ((cell % assets.grid) / (assets.grid - 1)) * 255;
    im.data[i * 4 + 3] = alpha[cell * 4 + 3];
  }
  ctx.putImageData(im, 0, 0);
  return c;
}

/** パレット (32 × 32 マス)。 */
export function paletteImage(parent, assets, box) {
  const G = assets.grid, c = canvas(parent, G, { ...box, class: `palette ${box.class ?? ''}` }), ctx = c.getContext('2d'), im = ctx.createImageData(G, G);
  let drawn = null;
  return {
    el: c,
    draw(palette) {
      if (palette === drawn) return;
      drawn = palette;
      for (let i = 0; i < G * G; i++) unmultiply(palette, i * 4, im.data, i * 4);
      ctx.putImageData(im, 0, 0);
    },
  };
}

/** 新しい色違いの例: 色違いで変わるマスだけ、赤・緑・青を入れ替えて作る。 */
export function extraPalette(assets, from, order) {
  const base = assets.palettes[from], out = base.slice();
  for (let i = 0; i < out.length; i += 4) {
    let spread = 0;
    for (let n = 0; n < 3; n++) {
      const v = assets.palettes.map((p) => p[i + n]);
      spread = Math.max(spread, Math.max(...v) - Math.min(...v));
    }
    const k = Math.min(1, spread / 60);
    for (let n = 0; n < 3; n++) out[i + n] = base[i + n] * (1 - k) + base[i + order[n]] * k;
  }
  return out;
}

/** 絵の一部 [左, 上, 幅] (元画像の座標) を、縦横 cells 個の画素にして見せる。 */
export function crop(parent, assets, picture, box, [x, y, w], cells) {
  const c = canvas(parent, cells, box), ctx = c.getContext('2d'), k = picture.naturalWidth / assets.size;
  ctx.imageSmoothingQuality = 'high';
  ctx.drawImage(picture, x * k, y * k, w * k, w * k, 0, 0, cells, cells);
  return c;
}
