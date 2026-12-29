// 複数の動画で使う数字と素材。容量・画質は assets/data.json (Tools/explainer/export_assets.cs の計測結果) から読む。

export const requires = { unity: 'Unity 6.3 以降', pipeline: 'URP用' };

export const packageUrl = 'https://github.com/yamara-mh/SpriteVariantCompressor.git?path=/Packages/com.yamara-mh.sprite-variant-compressor';

const url = (name) => new URL(`../assets/${name}`, import.meta.url).href;

async function get(name) {
  const r = await fetch(url(name));
  if (!r.ok) throw new Error(`${name} を読めません (${r.status})`);
  return r;
}

async function image(name) {
  const im = new Image();
  im.src = url(name);
  await im.decode();
  return im;
}

// 元画像は 504 × 512。下の 8 行は透明なので、絵 (pictures・diff) は上の 504 × 504 を切り出して正方形で扱う
export async function loadAssets() {
  const [data, palettes, uv, atlas, diff] = await Promise.all([
    get('data.json').then((r) => r.json()),
    get('palettes.bin').then((r) => r.arrayBuffer()).then((b) => new Uint8Array(b)),
    image('uv.png'), image('atlas.png'), image('diff.webp'),
  ]);
  const pictures = await Promise.all(data.names.map((n) => image(`${n}.webp`)));
  const c = new OffscreenCanvas(uv.width, uv.height).getContext('2d', { willReadFrequently: true });
  c.drawImage(uv, 0, 0);
  const px = c.getImageData(0, 0, uv.width, uv.height).data;
  // 画素ごとの、パレットのマスの番号
  const cells = new Uint16Array(uv.width * uv.height), G = data.grid;
  for (let i = 0; i < cells.length; i++)
    cells[i] = Math.round((px[i * 4] / 255) * (G - 1)) + G * Math.round((px[i * 4 + 1] / 255) * (G - 1));
  const size = data.paletteWidth ** 2 * 4;
  return {
    facts: data, pictures, atlas, diff, cells, size: uv.width, height: uv.height, grid: G,
    palettes: data.names.map((_, k) => palettes.slice(k * size, (k + 1) * size)),
  };
}
