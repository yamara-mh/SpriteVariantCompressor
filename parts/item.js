// 項目解説の型。1 項目 = 1 場面。最初に項目の名前を出して読み上げ、そのあとは字幕ごとに「図 (figure)・比較 (compare)・まとめ (cards)」のどれを映すかを選ぶ。
import { add, pose, rise, mix } from '../player/motion.js';
import { figure } from './figure.js';

/** 読み上げ用に、記号や略語を読みに変える。 */
const READ = [[/ASTC/g, 'エーエスティーシー'], [/(\d+)\s?x\s?(\d+)/g, '$1かける$2'], [/ΔE/g, 'デルタイー'], [/dB/g, 'デシベル'], [/px/g, 'ピクセル'], [/%/g, 'パーセント'],
  [/FSR 1/g, 'エフエスアールワン'], [/RDO/g, 'アールディーオー'], [/LZ4/g, 'エルゼットフォー'], [/uGUI/g, 'ユージーユーアイ'], [/waifu2x/g, 'ワイフツーエックス'], [/FLIP/g, 'フリップ'],
  [/Pixels Per Unit/g, 'ピクセルズ パー ユニット'], [/Physics Shape/g, 'フィジックス シェイプ'], [/Skinning Editor/g, 'スキニング エディター'], [/SpriteRenderer/g, 'スプライトレンダラー'], [/Sprite/g, 'スプライト'],
  [/URP/g, 'ユーアールピー'], [/Render Scale/g, 'レンダースケール'], [/Tight/g, 'タイト'], [/Full Rect/g, 'フルレクト'], [/PolygonCollider2D/g, 'ポリゴンコライダー'], [/Image/g, 'イメージ'], [/Mask/g, 'マスク'],
  [/SSIM/g, 'エスシム'], [/PSNR/g, 'ピーエスエヌアール'], [/ \(([^)]*)\)/g, '、$1'], [/\+(?=\d)/g, 'プラス'], [/１/g, '1'],
  [/(?<=[^\x00-\x7F]) | (?=[^\x00-\x7F])/g, '']]; // 日本語の前後の空白は、読みが途切れるので除く
export const speak = (s) => READ.reduce((v, [from, to]) => v.replace(from, to), s);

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

/** 大きな 2 枚の見比べ。names は左右の名前。 */
function pairView(parent, id, names) {
  const src = new URL(`../assets/items/${id}.webp`, import.meta.url).href, w = 600, h = 405;
  const parts = names.flatMap((name, i) => {
    const x = 30 + i * 620, box = add(parent, 'div', { class: 'at compare-cell', x, y: 190, w, h });
    add(box, 'img', { class: 'at', src, alt: '', x: -i * w, y: 0, w: w * 2, h });
    return [add(parent, 'div', { class: `at label ${name.includes('既定') ? 'bad' : ''}`, x, y: 130, text: name }), box];
  });
  return (t) => parts.forEach((e, i) => pose(e, { opacity: rise(t, (i >> 1) * 0.5, 0.4) }));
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

function nameView(parent, { group, title }) {
  add(parent, 'div', { class: 'at note center', x: 0, y: 250, w: 1280, text: group ?? '' });
  const big = add(parent, 'div', { class: 'at item-name', x: 40, y: 300, w: 1200, text: title });
  return (t) => pose(big, { y: mix(14, 0, rise(t, 0, 0.5)) }); // 止めたまま項目を移っても名前が読めるように、はじめから見せる
}

/**
 * 項目の定義から場面を作る。
 *   id: 設定のフィールド名 (直リンク ?v=settings&item=id と、比較画像の名前)   title・fallback: 文書の見出しと既定値
 *   say: 項目の名前の読み (書かなければ、見出しから単位のかっこを除いたもの)
 *   steps: [映すもの, 秒, 字幕, 読み上げる文] の並び。名前を出す時間は含めない
 *   figure(root, assets): render(t, at) を返す。t は名前を出し終えてからの秒、at は字幕ごとの開始時刻
 */
export function item(given) {
  const name = given.title.replace(/ \((ΔE|dB|px|%|分|画素)\)/g, '');
  const lead = Math.round((1.2 + name.length / 12) * 5) / 5; // 項目の名前だけを見せる秒数
  const def = { ...given, steps: [['name', lead, `${name}　について`, `${given.say ?? speak(name)}　について。`], ...given.steps] };
  return {
    ...def,
    captions: def.steps.map(([, seconds, text, spoken]) => [seconds, text, spoken ?? speak(text)]),
    setup(root, assets) {
      const heads = [add(root, 'div', { class: 'at item-title', x: 60, y: 28, text: def.title })];
      if (def.fallback) heads.push(add(root, 'div', { class: 'at item-default', x: 720, y: 36, w: 500, text: `既定: ${def.fallback}` }));
      const layers = Object.fromEntries([...new Set(def.steps.map(([kind]) => kind))].map((kind) => {
        const el = add(root, 'div', { class: 'layer' });
        const make = { name: () => nameView(el, def), figure: () => def.figure(el, assets), compare: () => compareView(el, def.compareOf ?? def.id, def.compare), pair: () => pairView(el, def.id, def.pair), cards: () => cardsView(el, def) }[kind];
        return [kind, { el, render: make() }];
      }));
      return (t, at) => {
        const now = at.findLastIndex((a) => t >= a), kind = def.steps[now][0];
        let from = now;
        while (from > 0 && def.steps[from - 1][0] === kind) from--;
        heads.forEach((e) => pose(e, { opacity: rise(t, lead, 0.3) }));
        for (const [k, layer] of Object.entries(layers)) {
          layer.el.hidden = k !== kind;
          if (k !== kind) continue;
          layer.el.style.opacity = from ? rise(t, at[from], 0.3) : 1;
          if (k === 'figure') layer.render(t - lead, at.slice(1).map((a) => a - lead)); else layer.render(t - at[from]);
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

/** 字幕の秒数の目安: 読む時間 + 絵を見る時間。 */
const seconds = (s, look) => Math.round((look + s.length / 7.5) * 5) / 5;

/**
 * 図を canvas で描く項目を、短く書くための形。
 *   f: 図に付ける字幕の並び   paint: 図 (parts/figure.js)   c: 比較画像の字幕 (compare か pair と一緒に)   k: まとめの字幕
 *   字幕は文字列か、[字幕, 読み上げる文]
 */
export function topic(id, group, title, fallback, { f, paint, real, c, k, ...rest }) {
  const line = (kind, s, look) => { const [text, spoken] = [s].flat(); return [kind, seconds(text, look), text, spoken]; };
  return item({
    id, group, title, fallback, ...rest,
    steps: [...f.map((s) => line('figure', s, 1.8)), ...(c ? [line(rest.pair ? 'pair' : 'compare', c, 2)] : []), line('cards', k, 2.4)],
    figure: figure(paint, !real),
  });
}
