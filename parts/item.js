// 項目解説の型。1 項目 = 1 場面で、字幕ごとに「図 (figure)・比較 (compare)・まとめ (cards)」のどれを映すかを選ぶ。
import { add, pose, rise, mix } from '../player/motion.js';

const CELL = 168; // 比較画像の 1 マス (Tools/explainer/cut_items.py)

/** 比較画像。cells は [設定, 容量, 画質] の並び (先頭の「全体」「元画像」は自動で付く)。 */
function compareView(parent, id, cells) {
  const heads = [['全体', '赤い枠を拡大'], ['元画像', ''], ...cells], n = heads.length;
  const gap = 14, w = Math.min(226, (1200 - gap * (n - 1)) / n), left = (1280 - (w * n + gap * (n - 1))) / 2;
  const src = new URL(`../assets/items/${id}.webp`, import.meta.url).href;
  const cell = (x, y, column, line) => {
    const box = add(parent, 'div', { class: 'at compare-cell', x, y, w, h: w });
    add(box, 'img', { class: 'at', src, alt: '', x: -column * w, y: -line * w, w: w * n, h: w * 2 });
    return box;
  };
  const columns = heads.map(([name, size, quality], i) => {
    const x = left + i * (w + gap), parts = [
      add(parent, 'div', { class: `at compare-name ${name.includes('既定') ? 'default' : ''}`, x, y: 108, w, text: name }),
      add(parent, 'div', { class: 'at compare-value', x, y: 142, w, text: quality ? `${size}\n画質 ${quality}` : size }),
      cell(x, 208, i, 0),
    ];
    return i < 2 ? parts : [...parts, cell(x, 208 + w + gap, i, 1)];
  });
  const note = add(parent, 'div', { class: 'at compare-note', x: left, y: 208 + w + gap + 30, w: w * 2, text: '下の段は、元画像との差。\n赤いほど違い、\n白いほど近い' });
  return (t) => {
    columns.forEach((parts, i) => parts.forEach((e, k) => pose(e, { opacity: rise(t, i * 0.18 + (k === 3 ? 0.9 : 0), 0.4) })));
    pose(note, { opacity: rise(t, 1.2, 0.4) });
  };
}

function cardsView(parent, { good, bad, when }) {
  const cards = [['良い点', good, 'good'], ['注意点', bad, 'bad'], ['変える目安', when, 'when']].filter(([, s]) => s).map(([name, s, kind], i, all) => {
    const h = 500 / all.length - 20, e = add(parent, 'div', { class: `at card ${kind}`, x: 60, y: 140 + i * (h + 20), w: 1160, h });
    add(e, 'strong', { text: name });
    add(e, 'span', { text: s });
    return e;
  });
  return (t) => cards.forEach((e, i) => { const p = rise(t, 0.1 + i * 0.7, 0.5); pose(e, { x: mix(30, 0, p), opacity: p }); });
}

/**
 * 項目の定義から場面を作る。
 *   id: 設定のフィールド名 (直リンク ?v=settings&item=id と、比較画像の名前)   title・fallback: 文書の見出しと既定値
 *   steps: [映すもの, 秒, 字幕, 読み上げる文] の並び
 *   figure(root, assets): render(t, at) を返す。t は場面の頭からの秒、at は字幕ごとの開始時刻
 */
export function item(def) {
  return {
    ...def,
    captions: def.steps.map(([, ...caption]) => caption),
    setup(root, assets) {
      add(root, 'div', { class: 'at item-title', x: 60, y: 28, text: def.title });
      if (def.fallback) add(root, 'div', { class: 'at item-default', x: 720, y: 36, w: 500, text: `既定: ${def.fallback}` });
      const layers = Object.fromEntries([...new Set(def.steps.map(([kind]) => kind))].map((kind) => {
        const el = add(root, 'div', { class: 'layer' });
        const make = { figure: () => def.figure(el, assets), compare: () => compareView(el, def.compareOf ?? def.id, def.compare), cards: () => cardsView(el, def) }[kind];
        return [kind, { el, render: make() }];
      }));
      return (t, at) => {
        const now = at.findLastIndex((a) => t >= a), kind = def.steps[now][0];
        let from = now;
        while (from > 0 && def.steps[from - 1][0] === kind) from--;
        for (const [k, layer] of Object.entries(layers)) {
          layer.el.hidden = k !== kind;
          if (k !== kind) continue;
          layer.el.style.opacity = from ? rise(t, at[from], 0.3) : 1;
          if (k === 'figure') layer.render(t, at); else layer.render(t - at[from]);
        }
      };
    },
  };
}

/** 値を動かして見せるつまみ。戻り値の関数に、今の値 (0〜1 の位置) と表示する文字を渡す。 */
export function slider(parent, x, y, w, name) {
  add(parent, 'div', { class: 'at label', x, y, text: name });
  add(parent, 'div', { class: 'at slider-line', x, y: y + 74, w, h: 10 });
  const knob = add(parent, 'div', { class: 'at slider-knob', x: x - 20, y: y + 59, w: 40, h: 40 });
  const value = add(parent, 'div', { class: 'at label right', x: x + w - 240, y, w: 240 });
  return (p, s) => { pose(knob, { x: p * w }); value.textContent = s; };
}
