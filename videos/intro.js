import { add, pose, rise, glide, mix, clamp, bytes } from '../player/motion.js';
import { jacket, indexImage, paletteImage, extraPalette } from '../parts/jacket.js';
import { requires } from '../data/facts.js';

// 場面の書き方
//   captions: [秒, 字幕] の並び。場面の長さは、この秒の合計になる (duration を書けば、そちらを使う)
//   setup(root, assets, scene): 部品を置き、render(t, at) を返す
//     t = 場面の頭からの秒、at = 字幕ごとの開始時刻。t だけから絵を決める (前の状態に頼らない)

const colors = ['#a1662b', '#a32430', '#1f8a3b', '#1d8c9b', '#7a2fa8', '#c0438a'];
const row = (i) => ({ x: 70 + i * 230, y: 60, w: 220 });

/** 横一列の 5 着。 */
function lineup(root, assets) {
  return assets.pictures.map((p, i) => add(root, 'img', { class: 'at', src: p.src, alt: '', ...row(i) }));
}

const problem = {
  id: 'problem',
  title: '色の数だけ増える容量',
  captions: [
    [2.2, '形は同じで、色だけが違う画像。'],
    [2.6, 'そのまま持つと、色の数だけ容量が増えます。'],
  ],
  setup(root, assets) {
    const { baseline } = assets.facts;
    const shirts = lineup(root, assets);
    const parts = shirts.map((_, i) => add(root, 'div', { class: 'at bar', x: row(i).x, y: 340, w: 230, h: 64, style: `background:${colors[i]}` }));
    const total = add(root, 'div', { class: 'at number', x: 70, y: 450 });
    const note = add(root, 'div', { class: 'at note', x: 74, y: 580, text: '512 × 512 の画像 5 枚を、それぞれ ASTC 8x8 で圧縮した Sprite の合計' });
    return (t, at) => {
      let sum = 0;
      shirts.forEach((e, i) => {
        const p = rise(t, 0.1 + i * 0.28, 0.6), q = glide(t, at[1] + i * 0.28, 0.45);
        pose(e, { y: mix(-60, 0, p), opacity: p });
        parts[i].style.clipPath = `inset(0 ${(1 - q) * 100}% 0 0)`;
        sum += q / 5;
      });
      total.textContent = bytes(baseline * sum);
      pose(total, { opacity: rise(t, at[1], 0.3) });
      pose(note, { opacity: rise(t, at[1] + 0.3, 0.5) });
    };
  },
};

const split = {
  id: 'split',
  title: 'インデックスとパレットに分ける',
  captions: [
    [2.6, 'Sprite Variant Compressor は、これを 2 つに分けます。'],
    [2.1, '絵の形は、1 枚のインデックスに。'],
    [2.3, '色は、1 色あたり 1 KB のパレットに。'],
  ],
  setup(root, assets) {
    const { facts, palettes } = assets;
    const box = { x: 130, y: 60, w: 500 };
    const index = indexImage(root, assets, box);
    const shirts = lineup(root, assets);
    const rows = palettes.map((p, i) => {
      const y = 50 + i * 124;
      const image = paletteImage(root, assets, { x: 820, y, w: 108 });
      image.draw(p);
      return { y, el: image.el, label: add(root, 'div', { class: 'at label', x: 956, y: y + 32, text: '1 KB' }) };
    });
    const name = add(root, 'div', { class: 'at label', x: 130, y: 580, text: 'インデックス 1 枚' });
    const size = add(root, 'div', { class: 'at note', x: 130, y: 630, text: bytes(facts.index) });
    return (t, at) => {
      const gather = glide(t, 0.7, 1.3), turn = glide(t, at[1] - 0.2, 0.9);
      shirts.forEach((e, i) => {
        const r = row(i), s = box.w / r.w;
        // 絵の中心を、インデックスの中心へ寄せる
        pose(e, {
          x: mix(0, box.x + box.w / 2 - r.x - r.w / 2, gather), y: mix(0, box.y + box.w / 2 - r.y - r.w / 2, gather),
          scale: mix(1, s, gather), opacity: i === 4 ? 1 - turn : 1 - glide(t, at[1] - 0.1, 0.3),
        });
      });
      pose(index, { opacity: gather >= 1 ? 1 : 0 });
      pose(name, { opacity: rise(t, at[1] + 0.3) });
      pose(size, { opacity: rise(t, at[1] + 0.5) });
      rows.forEach((r, i) => {
        const p = glide(t, at[2] - 0.2 + i * 0.13, 0.7);
        pose(r.el, { x: mix(-440 - 54, 0, p), y: mix(310 - r.y - 54, 0, p), scale: mix(0.3, 1, p), opacity: clamp(p * 4) });
        pose(r.label, { opacity: rise(t, at[2] + 0.5 + i * 0.13, 0.4) });
      });
    };
  },
};

const swap = {
  id: 'swap',
  title: 'パレットを替えると色が変わる',
  captions: [
    [3.3, 'インデックスは同じまま、パレットを替えると色が変わります。'],
    [2.7, '6 色目を足しても、増えるのは 1 KB だけ。'],
  ],
  setup(root, assets) {
    const all = [...assets.palettes, extraPalette(assets, 4, [2, 1, 0])];
    const A = { x: 50, y: 150, w: 370 }, P = { x: 500, y: 210, w: 250 }, R = { x: 810, y: 90, w: 430 };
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
    const chips = all.map((_, i) => add(root, 'div', { class: 'at chip', x: 800 + i * 76, y: 590, w: 56, h: 56, style: `background:${colors[i]}` }));
    const plus = add(root, 'div', { class: 'at label center', x: 440, y: 580, w: 370, text: '+ 1 KB' });
    return (t, at) => {
      const added = t >= at[1] + 0.3;
      const k = added ? 5 : Math.min(4, Math.floor(t / 0.62));
      palette.draw(all[k]);
      result.draw(all[k]);
      const from = added ? at[1] + 0.3 : k * 0.62;
      pose(palette.el, { scale: 1 + 0.06 * (1 - rise(t, from, 0.35)) });
      points.forEach((p, i) => {
        p.g.style.opacity = i === (k % points.length) ? 1 : 0;
        p.line.style.strokeDashoffset = 1 - glide(t, from, 0.45);
      });
      chips.forEach((c, i) => {
        c.classList.toggle('on', i === k);
        const p = i < 5 ? 1 : rise(t, at[1] + 0.1, 0.4);
        pose(c, { opacity: p, scale: mix(0.4, 1, p) });
      });
      pose(plus, { y: mix(20, 0, rise(t, at[1] + 0.3)), opacity: rise(t, at[1] + 0.3) });
    };
  },
};

const pack = {
  id: 'pack',
  title: 'インデックスもさらに詰める',
  captions: [
    [3.2, '似た絵の所は使い回し、細かい所は高い解像度で残します。'],
    [3.0, 'ワッペンなど、絵が違う所だけを別に持ちます。'],
  ],
  setup(root, assets) {
    const { facts, size } = assets;
    const picture = jacket(root, assets, { x: 60, y: 40, w: 640 });
    picture.draw(assets.palettes[0]);
    const svg = add(root, 'svg', { class: 'at', x: 60, y: 40, w: 640, h: 640, viewBox: `0 0 ${size} ${size}` });
    // 実際に作ったセットの区画。先頭の色違いで使うものだけを描く
    const used = facts.blocks.filter((b) => b.variants === 'all' || b.variants.split(',').includes('0'));
    const draw = (kind, list) => {
      const g = add(svg, 'g', { class: `blocks ${kind}` });
      for (const b of list) {
        add(g, 'rect', { x: b.imgX, y: b.imgY, w: b.w, h: b.h });
        if (kind === 'shared' && b.srcX >= 0) add(g, 'line', { x1: b.imgX, y1: b.imgY + b.h, x2: b.srcX, y2: size - b.srcY });
      }
      return g;
    };
    const groups = [
      ['magnified', '細かい所は高い解像度で', used.filter((b) => b.kind === 'magnified')],
      ['shared', '似た絵の所は使い回す', used.filter((b) => b.kind === 'shared')],
      ['own', '違う絵の所だけ別に持つ', used.filter((b) => b.variants !== 'all')],
    ].map(([kind, text, list]) => ({ g: draw(kind, list), kind, text }));
    const order = ['shared', 'magnified', 'own'];
    const legend = order.map((kind, i) => {
      const e = add(root, 'div', { class: `at label key ${kind}`, x: 760, y: 60 + i * 62 });
      e.textContent = groups.find((g) => g.kind === kind).text;
      return e;
    });
    const atlas = add(root, 'img', { class: 'at atlas', src: assets.atlas.src, alt: '', x: 760, y: 280, w: 330, h: 330 });
    const name = add(root, 'div', { class: 'at note', x: 760, y: 626, text: `実際のインデックス ${facts.atlas.join(' × ')}` });
    return (t, at) => {
      const start = { shared: 0.3, magnified: 1.3, own: at[1] };
      for (const g of groups) {
        const p = rise(t, start[g.kind], 0.5);
        g.g.style.opacity = p * (g.kind !== 'own' && t > at[1] ? mix(1, 0.25, rise(t, at[1], 0.4)) : 1);
      }
      order.forEach((kind, i) => pose(legend[i], { x: mix(24, 0, rise(t, start[kind])), opacity: rise(t, start[kind]) }));
      const p = glide(t, at[1] + 0.5, 0.8);
      pose(atlas, { x: mix(-200, 0, p), opacity: p });
      pose(name, { opacity: rise(t, at[1] + 1.1) });
    };
  },
};

const result = {
  id: 'result',
  title: '結果',
  captions: [
    [3.4, '5 色まとめて、元の約 2 割。画質の目安は、5 色とも元の圧縮以上です。'],
    [2.6, 'Unity 6.3 以降、URP 用のパッケージです。'],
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
    const share = add(first, 'div', { class: 'at number accent', x: 700, y: 440, text: `約 ${Math.round((facts.total / facts.baseline) * 100)}%` });
    add(last, 'div', { class: 'at endname', x: 0, y: 330, w: 1280, text: 'Sprite Variant Compressor' });
    add(last, 'div', { class: 'at label center', x: 0, y: 450, w: 1280, text: `${requires.unity} / ${requires.pipeline}` });
    const shirts = assets.pictures.map((p, i) => add(last, 'img', { class: 'at', src: p.src, alt: '', x: 190 + i * 180, y: 110, w: 180 }));
    return (t, at) => {
      const p = glide(t, 0.4, 1.2), out = glide(t, at[1] - 0.1, 0.4), ratio = mix(1, facts.total / facts.baseline, p);
      ours.style.width = `${W * ratio}px`;
      size.textContent = bytes(facts.baseline * ratio);
      pose(share, { opacity: rise(t, 1.4), y: mix(20, 0, rise(t, 1.4)) });
      pose(first, { opacity: 1 - out });
      pose(last, { opacity: glide(t, at[1] + 0.2, 0.4) });
      shirts.forEach((e, i) => pose(e, { y: mix(40, 0, rise(t, at[1] + 0.2 + i * 0.08)) }));
    };
  },
};

export const intro = {
  id: 'intro',
  title: '30秒でわかる',
  lead: '色違いの画像を小さくまとめるしくみを、30 秒で紹介します。',
  poster: 2,
  scenes: [problem, split, swap, pack, result],
};
