// 「基本の設定」の項目。title・fallback は Docs/settings-basic.md と同じにする (Tools/explainer/check_items.mjs が照合する)。
// 比較の容量・画質は、Docs/images/item_*.png に書いてある値。
import { add, pose, rise, glide, mix, clamp } from '../player/motion.js';
import { indexImage, crop } from '../parts/jacket.js';
import { item, slider } from '../parts/item.js';

const auto = 'おまかせ', pack = '圧縮とパレット', prepare = '画像の前処理', optimize = '画像の最適加工';

const autoTune = item({
  id: 'autoTune', group: auto, title: '設定を自動で決める', fallback: 'オフ',
  steps: [
    ['figure', 7.0, '画像の特徴から設定を決めてビルドし、画質を確かめながら見直します。'],
    ['compare', 6.4, 'この例では、画質が 0.5 dB 下がり、容量は約４％減りました。', 'この例では、画質が 0.5 デシベル下がり、容量は約4パーセント減りました。'],
    ['cards', 7.0, 'どの項目を変えるか迷ったら、オンにしてみましょう。'],
  ],
  compare: [['オフ (既定)', '55,944 B', '24.5 dB'], ['オン (0.5 分)', '53,436 B', '24.0 dB']],
  good: '画像に合った設定を、手間なく選べます。', bad: '試す回数の分だけ、ビルドに時間がかかります。', when: 'どの項目を変えればよいか迷うとき。',
  figure(root, assets) {
    const shirt = add(root, 'img', { class: 'at', src: assets.pictures[0].src, alt: '', x: 60, y: 250, w: 250 });
    const boxes = [['特徴を調べる', 360, 330], ['ビルドする', 670, 330], ['画質を確かめる', 980, 330], ['設定を見直す', 825, 540]]
      .map(([s, x, y]) => add(root, 'div', { class: 'at flow', x, y, w: 250, h: 90, text: s }));
    const lines = add(root, 'svg', { class: 'at trace', x: 0, y: 0, w: 1280, h: 720, viewBox: '0 0 1280 720' });
    const path = (points) => add(lines, 'polyline', { points, pathLength: 1 });
    const links = [path('612,375 666,375'), path('922,375 976,375'), path('1105,422 1105,585 1079,585'), path('823,585 795,585 795,424')];
    const count = add(root, 'div', { class: 'at label center', x: 670, y: 220, w: 250 });
    return (t) => {
      pose(shirt, { opacity: rise(t, 0.1) });
      // 1 周 = ビルド → 確かめる → 見直す
      const lap = Math.max(0, t - 1.4) / 1.8, step = t < 1.4 ? 0 : 1 + Math.floor((lap % 1) * 3);
      boxes.forEach((e, i) => { pose(e, { opacity: rise(t, 0.3 + i * 0.25) }); e.classList.toggle('on', i === step); });
      links.forEach((e, i) => { e.style.strokeDashoffset = 1 - rise(t, 0.6 + i * 0.25, 0.4); });
      count.textContent = `${Math.min(3, 1 + Math.floor(lap))} 回目`;
      pose(count, { opacity: rise(t, 1.4, 0.3) });
    };
  },
});

const originalFidelity = item({
  id: 'originalFidelity', group: auto, title: 'オリジナル維持度', fallback: '100',
  steps: [
    ['figure', 7.6, '元画像の細部をどこまで守るかです。下げるほど、少し違う所どうしも使い回します。'],
    ['compare', 6.6, 'この例では、50 に下げると容量が約１割減り、輪郭の差が増えました。'],
    ['cards', 7.0, '少しずつ下げて、見た目が気にならない所で止めましょう。'],
  ],
  compare: [['0', '49,828 B', '23.8 dB'], ['50', '49,828 B', '23.6 dB'], ['100 (既定)', '55,944 B', '24.9 dB']],
  good: '下げるほど使い回せる所が増え、容量が減ります。', bad: '下げるほど、陰影や色味の細かな違いが失われます。', when: '容量を減らしたいとき。細部の違いが目立たない絵ほど下げられます。',
  figure(root, assets) {
    const set = slider(root, 340, 130, 600, 'オリジナル維持度');
    const w = 60, x = 128, y = 190, [p] = assets.pictures;
    const boxes = [[x, 260], [assets.size - x - w, 720]].map(([sx, left]) => crop(root, assets, p, { x: left, y: 300, w: 300, class: 'swatch shared' }, [sx, y, w], 60));
    const copy = crop(root, assets, p, { x: 720, y: 300, w: 300, class: 'swatch shared' }, [x, y, w], 60);
    const names = [add(root, 'div', { class: 'at label center', x: 200, y: 624, w: 420 }), add(root, 'div', { class: 'at label center', x: 660, y: 624, w: 420 })];
    const arrow = add(root, 'div', { class: 'at endname', x: 590, y: 400, w: 100, text: '→' });
    return (t) => {
      const v = Math.round(mix(100, 50, glide(t, 2.6, 1.6))), shared = rise(t, 4.3, 0.5);
      set(v / 100, String(v));
      names[0].textContent = shared ? '使い回す元' : '別々に記録';
      names[1].textContent = shared ? '左を反転して使い回す' : '別々に記録';
      copy.style.transform = 'scaleX(-1)';
      copy.style.opacity = shared;
      boxes.concat(copy).forEach((e) => e.style.setProperty('--c', shared ? 'var(--shared)' : 'var(--line)'));
      pose(arrow, { opacity: shared });
    };
  },
});

const indexBlock = item({
  id: 'indexBlock', group: pack, title: 'インデックスの圧縮', fallback: 'ASTC 8x8',
  steps: [
    ['figure', 6.8, '全色で共通に使う「どこに何色を塗るか」の地図を、どれだけ強く圧縮するかです。'],
    ['figure', 7.6, '4x4 は 4 ピクセル四方、8x8 は 8 ピクセル四方を、同じ 16 バイトにまとめます。', '4かける4は 4ピクセル四方、8かける8は 8ピクセル四方を、同じ16バイトにまとめます。'],
    ['compare', 7.0, '数字が大きいほど小さくなりますが、細かい模様や色の境目が崩れやすくなります。'],
    ['cards', 7.2, '細かい柄が荒れたら 6x6 や 4x4 に、小さくしたいときは 10x10 などにします。', '細かい柄が荒れたら数字を小さく、容量を減らしたいときは数字を大きくします。'],
  ],
  compare: [['ASTC 4x4', '157,328 B', '26.4 dB'], ['ASTC 8x8 (既定)', '55,944 B', '24.5 dB'], ['ASTC 12x12', '46,692 B', '22.9 dB']],
  good: '数字を大きくするほど、容量が減ります。', bad: '数字を大きくするほど、色の境目のノイズやぼやけが出やすくなります。', when: '柄が荒れたら 6x6・4x4 へ。もっと小さくしたいなら 10x10・12x12 へ。',
  figure(root, assets) {
    const map = indexImage(root, assets, { x: 60, y: 140, w: 520 });
    const about = add(root, 'div', { class: 'at label', x: 660, y: 330, text: '明るさ = パレットのどのマスか' });
    // 24 ピクセル四方の拡大に、1 ブロックの大きさの線を重ねる
    const area = [358, 262, 24], zoom = add(root, 'canvas', { class: 'at palette', x: 700, y: 150, w: 432, h: 432 });
    zoom.width = zoom.height = area[2];
    zoom.getContext('2d').drawImage(map, area[0], area[1], area[2], area[2], 0, 0, area[2], area[2]);
    const k = 520 / assets.size, mark = add(root, 'div', { class: 'at uspot', x: 60 + area[0] * k - 6, y: 140 + area[1] * k - 6, w: 37, h: 37 });
    const grids = [4, 8, 12].map((n) => {
      const s = add(root, 'svg', { class: 'at grid', x: 700, y: 150, w: 432, h: 432, viewBox: '0 0 24 24' });
      for (let i = 0; i <= 24; i += n) { add(s, 'path', { d: `M${i} 0V24M0 ${i}H24` }); }
      return s;
    });
    const name = add(root, 'div', { class: 'at label center', x: 640, y: 604, w: 552 });
    return (t, at) => {
      const u = t - at[1], step = u < 2.4 ? 0 : u < 4.8 ? 1 : 2, n = [4, 8, 12][step], on = rise(u, 0, 0.4);
      pose(map, { opacity: rise(t, 0.1) });
      pose(about, { opacity: rise(t, 1.2) * (1 - rise(u, -0.3, 0.3)) });
      [zoom, mark, name].forEach((e) => pose(e, { opacity: on }));
      grids.forEach((g, i) => pose(g, { opacity: i === step ? on : 0 }));
      name.textContent = `${n}x${n}: この範囲で 16 B × ${(24 / n) ** 2} 個`;
    };
  },
});

const gridSize = item({
  id: 'gridSize', group: pack, title: 'パレットの大きさ', fallback: '32 × 32',
  steps: [
    ['figure', 6.6, '色違いごとに持つ色見本「パレット」の、１辺のマスの数です。'],
    ['figure', 5.4, 'マスが多いほど、細かな色の違いを表せますが、容量も増えます。'],
    ['compare', 6.8, 'この例では、16 だと、なめらかな所に細かなざらつきが出ました。'],
    ['cards', 7.4, '32 より大きくするときは、「インデックスの圧縮」も細かくしましょう。'],
  ],
  compare: [['16', '13,976 B', '31.1 dB'], ['32 (既定)', '12,864 B', '30.2 dB'], ['64', '22,080 B', '31.1 dB']],
  good: 'マスが多いほど、たくさんの色を正確に表せます。', bad: 'マスが多いほど容量が増え、インデックスの圧縮の影響も受けやすくなります。', when: '色が足りないときに大きく。圧縮は、32 を超えるなら 6x6 か 4x4、48 を超えるなら 4x4 に。',
  figure(root, assets) {
    const cells = assets.grid, source = new OffscreenCanvas(cells, cells), im = new ImageData(cells, cells), colors = assets.palettes[1];
    for (let i = 0; i < im.data.length; i += 4) {
      for (let n = 0; n < 3; n++) im.data[i + n] = colors[i + 3] ? (colors[i + n] * 255) / colors[i + 3] : 0;
      im.data[i + 3] = 255;
    }
    source.getContext('2d').putImageData(im, 0, 0);
    const columns = [[16, '1 KB'], [32, '4 KB'], [64, '16 KB']].map(([n, size], i) => {
      const x = 110 + i * 370, e = add(root, 'div', { class: 'at', x, y: 0, w: 320, h: 720 });
      const c = add(e, 'canvas', { class: 'at palette', x: 0, y: 190, w: 320, h: 320 });
      c.width = c.height = n;
      const ctx = c.getContext('2d');
      ctx.imageSmoothingQuality = 'high';
      ctx.drawImage(source, 0, 0, n, n);
      const g = add(e, 'svg', { class: 'at grid thin', x: 0, y: 190, w: 320, h: 320, viewBox: `0 0 ${n} ${n}` });
      for (let k = 0; k <= n; k++) add(g, 'path', { d: `M${k} 0V${n}M0 ${k}H${n}` });
      add(e, 'div', { class: 'at label center', x: 0, y: 130, w: 320, text: `${n} × ${n}` });
      return { e, size: add(e, 'div', { class: 'at label center', x: 0, y: 530, w: 320, text: `1 色 ${size}` }) };
    });
    const note = add(root, 'div', { class: 'at note center', x: 0, y: 610, w: 1280, text: '※圧縮しないときの容量。模様は 32 × 32 の実物から作った見本です' });
    return (t, at) => {
      columns.forEach(({ e, size }, i) => {
        const p = rise(t, [0.9, 0.2, 1.6][i]);
        pose(e, { y: mix(30, 0, p), opacity: p });
        pose(size, { opacity: rise(t, at[1] + 0.3 + i * 0.6) });
      });
      pose(note, { opacity: rise(t, at[1] + 0.3) });
    };
  },
});

const cropToContent = item({
  id: 'cropToContent', group: prepare, title: '透明な外側を切り取る', fallback: 'オフ',
  steps: [
    ['figure', 6.4, 'すべての色違いで完全に透明な外側を、切り取ってから作ります。'],
    ['figure', 5.4, '余白の多い画像ほど小さくなります。表示される位置は変わりません。'],
    ['cards', 7.4, 'Sprite の矩形を元画像と同じにしたいときは、オフのままにします。', 'スプライトの矩形を元画像と同じにしたいときは、オフのままにします。'],
  ],
  good: '透明な余白が多い画像では、容量が減ります。', bad: '画像の大きさが変わるので、Sprite の矩形やピクセル位置が元画像と同じになりません。', when: '余白の多い画像で、矩形を使わないとき。余白が少なければ、効果はほとんどありません。',
  figure(root, assets) {
    const x = 380, y = 130, W = 520, shirt = [150, 120, 220]; // 余白の多い画像の見本 (絵の左上と幅)
    const sheet = add(root, 'div', { class: 'at checker', x, y, w: W, h: W });
    const pictures = assets.pictures.map((p) => add(root, 'img', { class: 'at', src: p.src, alt: '', x: x + shirt[0], y: y + shirt[1], w: shirt[2] }));
    const box = contentOf(assets).map((v) => v * shirt[2]);
    const end = [shirt[0] + box[0], shirt[1] + box[1], W - shirt[0] - box[2], W - shirt[1] - box[3]];
    const frame = add(root, 'div', { class: 'at uspot', x, y, w: W, h: W });
    const names = ['切り取る前', '切り取ったあと'].map((s) => add(root, 'div', { class: 'at label', x: 930, y: 360, text: s }));
    const area = Math.round((((W - end[0] - end[2]) * (W - end[1] - end[3])) / W ** 2) * 100);
    const less = add(root, 'div', { class: 'at label', x: 930, y: 420, text: `広さは ${area} %` });
    const example = add(root, 'div', { class: 'at note', x: 60, y: 140, text: '余白の多い画像の例' });
    return (t, at) => {
      const k = Math.min(4, Math.floor(clamp((t - 0.6) / 2.4) * 5)), p = glide(t, 3.6, 1.2);
      pictures.forEach((e, i) => { e.style.opacity = i === k ? 1 : 0; });
      const [l, u, r, b] = end.map((v) => v * p);
      sheet.style.clipPath = `inset(${u}px ${r}px ${b}px ${l}px)`;
      Object.assign(frame.style, { left: `${x + l}px`, top: `${y + u}px`, width: `${W - l - r}px`, height: `${W - u - b}px` });
      names.forEach((e, i) => pose(e, { opacity: i === (p < 0.5 ? 0 : 1) ? 1 : 0 }));
      pose(less, { opacity: rise(t, at[1] + 0.4) });
      pose(example, { opacity: rise(t, 0.2) });
    };
  },
});

/** 絵のある範囲 [左, 上, 右, 下] (0〜1)。 */
function contentOf({ cells, size, palettes }) {
  let [l, u, r, b] = [size, size, 0, 0];
  for (let i = 0; i < size * size; i++) {
    if (!palettes.some((p) => p[cells[i] * 4 + 3] > 8)) continue;
    const x = i % size, y = (i / size) | 0;
    l = Math.min(l, x); r = Math.max(r, x + 1); u = Math.min(u, y); b = Math.max(b, y + 1);
  }
  return [l, u, r, b].map((v) => v / size);
}

const optimizeStrayDeltaE = item({
  id: 'optimizeStrayDeltaE', group: optimize, title: 'はぐれた画素を消す基準 (ΔE)', fallback: 'ΔE 80',
  steps: [
    ['figure', 6.4, 'まわりのどの色とも違う、１画素だけの点を消す基準です。'],
    ['figure', 6.6, '下げるほど、目立たない点まで消します。ごみのような点が消え、にじみも防げます。'],
    ['figure', 5.8, 'ただし下げすぎると、瞳の光や星のような、残したい点まで消えます。'],
    ['cards', 6.6, '小さなごみが残るときに、少しずつ下げてみましょう。'],
  ],
  good: 'ごみのような点が消え、圧縮で周りがにじむのも防げます。', bad: '下げすぎると、瞳のハイライトや星など、意図した点も消えます。', when: '小さなごみが残るときに下げる。大事な点が消えるときは上げる (100 で「しない」)。',
  figure(root) {
    const set = slider(root, 340, 124, 600, '消す基準 (ΔE)');
    const W = 34, H = 14, colors = { bg: '#c98a4b', edge: '#2a1c16', skin: '#f3d3b8', white: '#ffffff', iris: '#3a6ea8', pupil: '#142238' };
    const c = add(root, 'canvas', { class: 'at palette', x: 130, y: 270, w: 1020, h: 420 });
    c.width = W; c.height = H;
    const ctx = c.getContext('2d'), dot = (x, y, color) => { ctx.fillStyle = color; ctx.fillRect(x, y, 1, 1); };
    // [x, y, 色, 消える基準]。左は塗りつぶしの中のごみ、右は瞳
    const dust = [[3, 3, '#0d0a12', 80], [11, 10, '#101820', 80], [13, 4, '#6d7f93', 45], [6, 9, '#7a6a80', 45], [9, 6, '#a5653a', 25], [2, 11, '#dba468', 25]];
    const light = [24, 7, '#7fa9d6', 30];
    const eye = ['....eeeeee....', '..eewwwwwwee..', '.ewwwiiiiwwwe.', '.ewwiippiiwwe.', '.ewwippppiwwe.', '..ewiippiiwe..', '...eewiiwee...', '.....eeee.....'];
    const names = [['塗りつぶしの中のごみ', 130], ['瞳の光 (残したい点)', 660]].map(([s, x]) => add(root, 'div', { class: 'at note', x, y: 232, text: s }));
    let drawn = null;
    return (t, at) => {
      const v = Math.round(mix(100, 80, glide(t, 2.4, 0.8)) - 40 * glide(t, at[1] + 1.0, 2.0) - 20 * glide(t, at[2] + 1.0, 1.4));
      set((v - 10) / 90, v === 100 ? '100 (しない)' : String(v));
      pose(names[1], { opacity: 1 });
      if (v === drawn) return;
      drawn = v;
      ctx.fillStyle = colors.bg;
      ctx.fillRect(0, 0, 16, H);
      ctx.clearRect(16, 0, 1, H);
      ctx.fillStyle = colors.skin;
      ctx.fillRect(17, 0, W - 17, H);
      eye.forEach((line, y) => [...line].forEach((k, x) => { if (k !== '.') dot(18 + x, 3 + y, colors[{ e: 'edge', w: 'white', i: 'iris', p: 'pupil' }[k]]); }));
      for (const [x, y, color, limit] of [...dust, light]) if (v > limit) dot(x, y, color);
    };
  },
});

export const basic = [autoTune, originalFidelity, indexBlock, gridSize, cropToContent, optimizeStrayDeltaE];
