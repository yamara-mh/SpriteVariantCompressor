import { add, pose, rise, glide, mix, clamp, bytes } from '../player/motion.js';
import { jacket, indexImage, paletteImage, extraPalette, crop } from '../parts/jacket.js';
import { requires } from '../data/facts.js';

// 場面の書き方
//   captions: [秒, 字幕, 読み上げる文 (字幕と変えるときだけ)] の並び。場面の長さは、この秒の合計になる (duration を書けば、そちらを使う)
//   setup(root, assets, scene): 部品を置き、render(t, at) を返す
//     t = 場面の頭からの秒、at = 字幕ごとの開始時刻。t だけから絵を決める (前の状態に頼らない)
//   秒の目安: 1 秒あたり 7〜8 文字。絵の中で見る所が多い場面は、さらに足す

const colors = ['#a1662b', '#a32430', '#1f8a3b', '#1d8c9b', '#7a2fa8'];
const row = (i) => ({ x: 70 + i * 230, y: 60, w: 220 });

/** 横一列の 5 着。 */
function lineup(root, assets) {
  return assets.pictures.map((p, i) => add(root, 'img', { class: 'at', src: p.src, alt: '', ...row(i) }));
}

const problem = {
  id: 'problem',
  title: '色の数だけ増える容量',
  captions: [
    [3.8, 'Unity でデザインの少し違う色違い画像を複数利用するとき。'],
    [3.0, 'そのまま持つと色の数だけ容量が増えてしまいます。'],
    [3.8, 'そんなときは Sprite Variant Compressor を使うと効率的に記録できます。'],
  ],
  setup(root, assets) {
    const { baseline } = assets.facts;
    const shirts = lineup(root, assets);
    const parts = shirts.map((_, i) => add(root, 'div', { class: 'at bar', x: row(i).x, y: 340, w: 230, h: 64, style: `background:${colors[i]}` }));
    const total = add(root, 'div', { class: 'at number', x: 70, y: 450 });
    const note = add(root, 'div', { class: 'at note', x: 74, y: 580, text: '504 × 512 の画像 5 枚を、それぞれ ASTC 8x8 で圧縮した Sprite の合計' });
    const name = add(root, 'div', { class: 'at endname', x: 0, y: 420, w: 1280, text: 'Sprite Variant Compressor' });
    return (t, at) => {
      const out = glide(t, at[2] - 0.1, 0.5), p2 = rise(t, at[2] + 0.4, 0.7);
      let sum = 0;
      shirts.forEach((e, i) => {
        const p = rise(t, 0.1 + i * 0.3, 0.6), q = glide(t, at[1] + 0.1 + i * 0.32, 0.5);
        pose(e, { y: mix(-60, 0, p) + 50 * p2, opacity: p });
        parts[i].style.clipPath = `inset(0 ${(1 - q) * 100}% 0 0)`;
        parts[i].style.opacity = 1 - out;
        sum += q / 5;
      });
      total.textContent = bytes(baseline * sum);
      pose(total, { opacity: rise(t, at[1], 0.3) * (1 - out) });
      pose(note, { opacity: rise(t, at[1] + 0.3, 0.5) * (1 - out) });
      pose(name, { y: mix(30, 0, p2), opacity: p2 });
    };
  },
};

const split = {
  id: 'split',
  title: 'インデックスとパレットに分ける',
  captions: [
    [2.4, '１枚のインデックスで形を記録。'],
    [2.2, '色ごとに小さなパレットを記録。'],
  ],
  setup(root, assets) {
    const { palettes } = assets;
    const box = { x: 130, y: 60, w: 500 };
    const index = indexImage(root, assets, box);
    const shirts = lineup(root, assets);
    const rows = palettes.map((p, i) => {
      const y = 50 + i * 124;
      const image = paletteImage(root, assets, { x: 820, y, w: 108 });
      image.draw(p);
      return { y, el: image.el };
    });
    const name = add(root, 'div', { class: 'at label', x: 130, y: 580, text: 'インデックス 1 枚' });
    const names = add(root, 'div', { class: 'at label', x: 956, y: 330, text: '色ごとのパレット' });
    return (t, at) => {
      const gather = glide(t, 0.2, 1.1), turn = glide(t, 1.3, 0.7);
      shirts.forEach((e, i) => {
        const r = row(i), s = box.w / r.w;
        // 絵の中心を、インデックスの中心へ寄せる
        pose(e, {
          x: mix(0, box.x + box.w / 2 - r.x - r.w / 2, gather), y: mix(0, box.y + box.w / 2 - r.y - r.w / 2, gather),
          scale: mix(1, s, gather), opacity: i === 4 ? 1 - turn : 1 - glide(t, 1.3, 0.3),
        });
      });
      pose(index, { opacity: gather >= 1 ? 1 : 0 });
      pose(name, { opacity: rise(t, 1.6) });
      pose(names, { opacity: rise(t, at[1] + 0.7) });
      rows.forEach((r, i) => {
        const p = glide(t, at[1] + i * 0.13, 0.7);
        pose(r.el, { x: mix(-440 - 54, 0, p), y: mix(310 - r.y - 54, 0, p), scale: mix(0.3, 1, p), opacity: clamp(p * 4) });
      });
    };
  },
};

const swap = {
  id: 'swap',
  title: 'パレットを替えると色が変わる',
  captions: [
    [2.8, 'パレットを替えると色が変わります。'],
    [2.8, '小さなパレットで色を増やせます。'],
  ],
  setup(root, assets) {
    const all = [...assets.palettes, extraPalette(assets, 4, [2, 1, 0]), extraPalette(assets, 1, [0, 0, 1]), extraPalette(assets, 3, [0, 0, 0])];
    const A = { x: 60, y: 125, w: 370 }, P = { x: 510, y: 185, w: 250 }, R = { x: 810, y: 90, w: 430 };
    indexImage(root, assets, A);
    const palette = paletteImage(root, assets, P), result = jacket(root, assets, R);
    for (const [b, text] of [[A, 'インデックス'], [P, 'パレット'], [R, '表示される絵']])
      add(root, 'div', { class: 'at label center', x: b.x, y: 40, w: b.w, text });
    const svg = add(root, 'svg', { class: 'at', x: 0, y: 0, w: 1280, h: 720, viewBox: '0 0 1280 720' });
    // たどって見せる画素 (元画像の座標)
    const points = [[110, 290], [250, 150], [330, 185], [255, 95]].map(([x, y]) => {
      const cell = assets.cells[y * assets.size + x], G = assets.grid;
      const on = (b) => [b.x + (x / assets.size) * b.w, b.y + (y / assets.size) * b.w];
      const a = on(A), c = [P.x + ((cell % G + 0.5) / G) * P.w, P.y + ((Math.floor(cell / G) + 0.5) / G) * P.w], r = on(R);
      const g = add(svg, 'g', { class: 'trace' });
      const line = add(g, 'polyline', { points: [a, c, r].map((q) => q.join(',')).join(' '), pathLength: 1 });
      for (const q of [a, c, r]) add(g, 'circle', { cx: q[0], cy: q[1], r: 8 });
      return { g, line };
    });
    const chips = all.map((p, i) => {
      const c = paletteImage(root, assets, { x: 174 + i * 120, y: 580, w: 92, class: 'chip' });
      c.draw(p);
      return c.el;
    });
    return (t, at) => {
      // 前半は手持ちの 5 色を順に、後半は足した色を 1 つずつ
      const early = Math.min(4, Math.floor(t / 0.54)), late = Math.min(2, Math.floor((t - at[1] - 0.2) / 0.75));
      const k = late >= 0 ? 5 + late : early, from = late >= 0 ? at[1] + 0.2 + late * 0.75 : early * 0.54;
      palette.draw(all[k]);
      result.draw(all[k]);
      pose(palette.el, { scale: 1 + 0.06 * (1 - rise(t, from, 0.35)) });
      points.forEach((p, i) => {
        p.g.style.opacity = i === (k % points.length) ? 1 : 0;
        p.line.style.strokeDashoffset = 1 - glide(t, from, 0.45);
      });
      chips.forEach((c, i) => {
        c.classList.toggle('on', i === k);
        const p = i < 5 ? 1 : rise(t, at[1] + 0.2 + (i - 5) * 0.75, 0.4);
        pose(c, { opacity: p, scale: mix(0.4, 1, p) });
      });
    };
  },
};

const pack = {
  id: 'pack',
  title: 'さらに小さくする工夫',
  captions: [
    [3.2, 'さらに、絵の中で似た箇所を使い回したり、'],
    [5.0, '平坦な箇所は低解像度、複雑な箇所は高解像度で記録したり、'],
    [4.2, '色違い特有の箇所は別に持つといった工夫もしています。'],
  ],
  setup(root, assets) {
    const { facts, size } = assets;
    const picture = jacket(root, assets, { x: 40, y: 40, w: 640 });
    picture.draw(assets.palettes[0]);
    const svg = add(root, 'svg', { class: 'at', x: 40, y: 40, w: 640, h: 640, viewBox: `0 0 ${size} ${size}` });
    // 実際に作ったセットの区画。先頭の色違いで使うものだけを描く。step = 何番目の字幕で出すか
    // 幅が数画素だけの区画は、絵の外の点に見えるので省く
    const used = facts.blocks.filter((b) => b.w >= 8 && (b.variants === 'all' || b.variants.split(',').includes('0')));
    const X = 740;
    const groups = [
      { kind: 'low', step: 1, y: 112, text: '平坦な箇所は低解像度', list: used.filter((b) => b.kind === 'atlas') },
      { kind: 'magnified', step: 1, y: 162, text: '複雑な箇所は高解像度', list: used.filter((b) => b.kind === 'magnified') },
      { kind: 'shared', step: 0, y: 40, text: '似た箇所は使い回す', list: used.filter((b) => b.kind === 'shared') },
      { kind: 'own', step: 2, y: 494, text: '色違い特有の箇所は別に持つ', list: used.filter((b) => b.variants !== 'all') },
    ];
    for (const g of groups) {
      g.el = add(svg, 'g', { class: `blocks ${g.kind}` });
      for (const b of g.list) {
        add(g.el, 'rect', { x: b.imgX, y: b.imgY, w: b.w, h: b.h });
        if (g.kind === 'shared' && b.srcX >= 0) add(g.el, 'line', { x1: b.imgX, y1: b.imgY + b.h, x2: b.srcX, y2: assets.height - b.srcY });
      }
      g.key = add(root, 'div', { class: `at label key ${g.kind}`, x: X, y: g.y, text: g.text });
    }
    // 解像度の違いの見本 (元画像の一部。差が分かるように、粗さは強調してある)
    const low = crop(root, assets, assets.pictures[0], { x: X, y: 226, w: 200, class: 'swatch low' }, [172, 306, 44], 8);
    const high = crop(root, assets, assets.pictures[0], { x: X + 230, y: 226, w: 200, class: 'swatch magnified' }, [224, 176, 64], 50);
    const note = add(root, 'div', { class: 'at note', x: X, y: 434, text: '※違いを強調した図です' });
    // 色違いごとに絵が違う所
    const marks = assets.pictures.map((p, i) => crop(root, assets, p, { x: X + i * 100, y: 556, w: 92, class: 'swatch own' }, [376, 240, 88], 92));
    return (t, at) => {
      const now = t >= at[2] ? 2 : t >= at[1] ? 1 : 0;
      for (const g of groups) {
        const start = at[g.step] + 0.2 + (g.kind === 'magnified' ? 1.8 : 0), p = rise(t, start, 0.5);
        const next = g.step < now ? rise(t, at[g.step + 1], 0.4) : 0;
        g.el.style.opacity = p * (1 - next);
        pose(g.key, { x: mix(24, 0, p), opacity: p });
      }
      pose(low, { opacity: rise(t, at[1] + 0.4) });
      pose(high, { opacity: rise(t, at[1] + 2.2) });
      pose(note, { opacity: rise(t, at[1] + 2.4) });
      marks.forEach((m, i) => {
        const p = rise(t, at[2] + 0.6 + i * 0.2, 0.5);
        pose(m, { y: mix(20, 0, p), opacity: p });
      });
    };
  },
};

const result = {
  id: 'result',
  title: '結果',
  captions: [
    [4.4, 'その結果、５色なら元画像の約２割で画質はASTC以上。'],
    [2.4, 'Sprite Variant Compressor'],
  ],
  setup(root, assets) {
    const { facts } = assets, W = 1140;
    const first = add(root, 'div', { class: 'at layer', y: 50 }), last = add(root, 'div', { class: 'at layer', y: 50 });
    add(first, 'div', { class: 'at label', x: 70, y: 70, text: `それぞれ圧縮 (${facts.baselineFormat.replace('_', ' ')})` });
    add(first, 'div', { class: 'at label right', x: 810, y: 70, w: 400, text: bytes(facts.baseline) });
    colors.slice(0, 5).forEach((c, i) => add(first, 'div', { class: 'at bar', x: 70 + (i * W) / 5, y: 130, w: W / 5, h: 76, style: `background:${c}` }));
    add(first, 'div', { class: 'at label', x: 70, y: 270, text: 'Sprite Variant Compressor' });
    const ours = add(first, 'div', { class: 'at bar ours', x: 70, y: 330, w: W, h: 76 });
    const size = add(first, 'div', { class: 'at number', x: 70, y: 440 });
    const share = add(first, 'div', { class: 'at number accent', x: 700, y: 440, text: `約 ${Math.round((facts.total / facts.baseline) * 10)} 割` });
    const quality = add(first, 'div', { class: 'at label', x: 74, y: 565, text: '画質は 5 色とも ASTC 8x8 以上' });
    const luck = add(first, 'div', { class: 'at note', x: 810, y: 570, w: 400, style: 'text-align:right', text: '※都合のいい例です' });
    add(last, 'div', { class: 'at endname', x: 0, y: 330, w: 1280, text: 'Sprite Variant Compressor' });
    add(last, 'div', { class: 'at label center', x: 0, y: 450, w: 1280, text: `※${requires.unity}　${requires.pipeline}` });
    const shirts = assets.pictures.map((p, i) => add(last, 'img', { class: 'at', src: p.src, alt: '', x: 190 + i * 180, y: 110, w: 180 }));
    return (t, at) => {
      const p = glide(t, 0.4, 1.2), out = glide(t, at[1] - 0.1, 0.4), ratio = mix(1, facts.total / facts.baseline, p);
      ours.style.width = `${W * ratio}px`;
      size.textContent = bytes(facts.baseline * ratio);
      pose(share, { opacity: rise(t, 1.4), y: mix(20, 0, rise(t, 1.4)) });
      pose(quality, { opacity: rise(t, 2.0) });
      pose(luck, { opacity: rise(t, 2.0) });
      pose(first, { opacity: 1 - out });
      pose(last, { opacity: glide(t, at[1] + 0.2, 0.4) });
      shirts.forEach((e, i) => pose(e, { y: mix(40, 0, rise(t, at[1] + 0.2 + i * 0.08)) }));
    };
  },
};

export const intro = {
  id: 'intro',
  title: '40秒でわかる',
  lead: '色違いの画像を小さくまとめるしくみを、40 秒で紹介します。',
  poster: 2,
  scenes: [problem, split, swap, pack, result],
};
