import { add, pose, rise, mix, clamp } from '../player/motion.js';
import { jacket } from '../parts/jacket.js';
import { areaMap } from '../parts/map.js';
import { win, text, button, field, toggle, menu, cursor, spot } from '../parts/unity.js';
import { packageUrl } from '../data/facts.js';

// 場面の書き方は intro.js の先頭を参照。Unity の画面の文言は Editor/SVCTexts.cs などと同じにする。

const setName = 'jacket.svcset';
const typed = (s, p) => s.slice(0, Math.round(s.length * clamp(p)));

const fit = {
  id: 'fit',
  title: '向いている画像',
  captions: [
    [4.4, 'Sprite Variant Compressor の基本的な使い方を紹介します。'],
    [6.0, '向いているのは、形が同じで色が違う画像。３色以上あると特に効果的です。'],
    [6.4, '形が大きく違う画像や、光の色が場所ごとに変わる背景には向きません。'],
  ],
  setup(root, assets) {
    const shirts = assets.pictures.map((p, i) => add(root, 'img', { class: 'at', src: p.src, alt: '', x: 70 + i * 230, y: 60, w: 220 }));
    const name = add(root, 'div', { class: 'at endname', x: 0, y: 400, w: 1280, text: '基本的な使い方' });
    const good = add(root, 'div', { class: 'at good', x: 70, y: 300, text: '○ 形が同じで、色が違う' });
    const bads = [['× 形が大きく違う', 70], ['× 光の色が場所ごとに変わる', 660]].map(([s, x]) => {
      const e = add(root, 'div', { class: 'at', x, y: 400, w: 560, h: 280 });
      add(e, 'div', { class: 'at bad', x: 0, y: 0, text: s });
      return e;
    });
    add(bads[0], 'img', { class: 'at', src: assets.pictures[0].src, alt: '', x: 0, y: 60, w: 210 });
    const other = add(bads[0], 'svg', { class: 'at', x: 250, y: 60, w: 210, h: 210, viewBox: '0 0 100 100' });
    add(other, 'path', { d: 'M30 10h40l8 80H56l-6-50-6 50H22z', fill: '#7b8794', stroke: '#1c1b2e', 'stroke-width': 3, 'stroke-linejoin': 'round' });
    [['#8fd0ff', '#eaf7ff', '#fff3b0', '#6fae5c', 32], ['#1a1f4b', '#e2794f', '#ffd9a0', '#3a3552', 60]].forEach(([top, bottom, sun, hill, y], i) => {
      const s = add(bads[1], 'svg', { class: 'at', x: i * 270, y: 60, w: 250, h: 188, viewBox: '0 0 160 120' });
      const g = add(s, 'linearGradient', { id: `usage-sky-${i}` });
      g.setAttribute('x2', 0);
      g.setAttribute('y2', 1);
      add(g, 'stop', { offset: 0, 'stop-color': top });
      add(g, 'stop', { offset: 1, 'stop-color': bottom });
      add(s, 'rect', { w: 160, h: 120, fill: `url(#usage-sky-${i})` });
      add(s, 'circle', { cx: 118, cy: y, r: 14, fill: sun });
      add(s, 'path', { d: 'M0 96q40-34 84-10t76-14v48H0z', fill: hill });
    });
    const note = add(bads[1], 'div', { class: 'at note', x: 0, y: 258, text: '※専用の「カラーシフト」で作れます' });
    return (t, at) => {
      shirts.forEach((e, i) => { const p = rise(t, 0.1 + i * 0.15, 0.6); pose(e, { y: mix(-50, 0, p), opacity: p }); });
      pose(name, { opacity: rise(t, 0.8) * (1 - rise(t, at[1] - 0.2, 0.3)) });
      pose(good, { y: mix(20, 0, rise(t, at[1] + 0.2)), opacity: rise(t, at[1] + 0.2) });
      bads.forEach((e, i) => { const p = rise(t, at[2] + 0.2 + i * 1.6); pose(e, { y: mix(24, 0, p), opacity: p }); });
      pose(note, { opacity: rise(t, at[2] + 2.8) });
    };
  },
};

const install = {
  id: 'install',
  title: 'パッケージを入れる',
  captions: [
    [6.4, 'Package Manager を開き、＋から Install package from git URL を選びます。', 'パッケージマネージャーを開き、プラスから、ギットのユーアールエルで入れる項目を選びます。'],
    [5.2, 'パッケージの URL を貼り付けて、Install を押します。', 'パッケージのユーアールエルを貼り付けて、インストールを押します。'],
    [5.4, 'Unity 6.3 以降と、URP のプロジェクトで使えます。', 'ユニティ 6.3 以降と、ユーアールピーのプロジェクトで使えます。'],
  ],
  setup(root) {
    const w = win(root, 'Package Manager', 140, 40, 1000, 520);
    const plus = button(w, '+ ▾', 18, 58, 76);
    add(w, 'div', { class: 'at ufield', x: 700, y: 58, w: 282, h: 42 });
    const side = add(w, 'div', { class: 'at', x: 0, y: 116, w: 1000, h: 404, style: 'background:#2f2f2f' });
    const pack = add(side, 'div', { class: 'at', x: 0, y: 0, w: 1000, h: 404 });
    text(pack, 'Sprite Variant Compressor', 40, 36, 'big');
    text(pack, 'yamara-mh', 40, 84, 'small');
    button(pack, 'Samples', 40, 150, 150);
    text(pack, 'Jacket Demo', 40, 226);
    text(pack, '練習用のジャケット 5 色', 40, 262, 'small');
    button(pack, 'Import', 400, 230, 130);
    const chosen = 'Install package from git URL...';
    const list = menu(w, ['', '', chosen, ''], 18, 106, 440, chosen);
    const form = add(w, 'div', { class: 'at umenu', x: 18, y: 106, w: 900, h: 76 });
    const url = add(form, 'span', { class: 'at ufield', x: 14, y: 16, w: 730, h: 42 });
    const go = button(form, 'Install', 760, 16, 124, 42);
    const path = add(root, 'div', { class: 'at note', x: 140, y: 590, text: 'メニュー: Window → Package Management → Package Manager' });
    const readme = add(root, 'div', { class: 'at note', x: 140, y: 590, text: '※URL は README の「導入する」にあります' });
    const needs = ['Unity 6.3 以降', 'URP'].map((s, i) => add(root, 'div', { class: 'at good', x: 140 + i * 380, y: 584, text: `✓ ${s}` }));
    const mouse = cursor(root, [[2.0, 196, 120, true], [4.6, 380, 264, true], [8.9, 962, 185, true]], { until: 9.6 });
    return (t, at) => {
      const opened = t >= 2.1 && t < 4.7, asked = t >= 4.7 && t < 9.0;
      plus.classList.toggle('on', opened || asked);
      pose(list, { opacity: opened ? 1 : 0 });
      list.children[2].classList.toggle('chosen', t > 4.2);
      pose(form, { opacity: asked ? 1 : 0 });
      url.textContent = typed(packageUrl, (t - at[1] - 0.2) / 0.3);
      go.classList.toggle('on', t >= 8.9);
      pose(pack, { opacity: rise(t, 9.8, 0.5) });
      pose(path, { opacity: rise(t, 0.3) * (1 - rise(t, at[1] - 0.2, 0.3)) });
      pose(readme, { opacity: rise(t, at[1] + 0.3) * (1 - rise(t, at[2] - 0.1, 0.3)) });
      needs.forEach((e, i) => pose(e, { opacity: rise(t, at[2] + 0.3 + i * 0.7) }));
      mouse(t);
    };
  },
};

/** Project の窓にある 1 つのファイル。 */
function asset(parent, src, name, i) {
  const e = add(parent, 'div', { class: 'at uasset', x: 24 + (i % 6) * 194, y: 66, w: 180, h: 168, text: name });
  add(e, 'img', { src, alt: '' });
  return e;
}

const create = {
  id: 'create',
  title: '画像を選んでセットを作る',
  captions: [
    [5.0, '色違いの画像を、同じ大きさで用意してプロジェクトに入れます。'],
    [4.0, '色違いをまとめて選んで、右クリックします。'],
    [7.2, 'Create、Sprite Variant Compressor、Variant Set From Selection の順に選びます。', 'クリエイトの中から、画面の順番で、バリアントセット・フロム・セレクションを選びます。'],
    [5.4, 'すると .svcset というファイルができます。これが色違いのセットです。', 'すると、エスブイシーセットというファイルができます。これが色違いのセットです。'],
  ],
  setup(root, assets) {
    const w = win(root, 'Project', 40, 40, 1200, 260);
    const files = assets.pictures.map((p, i) => asset(w, p.src, `${assets.facts.names[i]}.png`, i));
    const made = asset(w, assets.pictures[0].src, setName, 5);
    const size = add(root, 'div', { class: 'at note', x: 64, y: 330, text: 'この例は、どれも 504 × 512' });
    const steps = [
      [['', 'Create　　　　　　▸', '', ''], 1, 150, 270],
      [['', 'Sprite Variant Compressor　▸', ''], 1, 424, 330],
      [['Variant Set From Selection', 'Build Preset'], 0, 812, 390],
    ].map(([items, i, x, y], k) => ({ el: menu(root, items, x, y, [270, 384, 390][k], items[i]), i }));
    const c = 9.0; // 3 番目の字幕の始まり
    const mouse = cursor(root, [[5.6, 130, 180, true], [7.0, 930, 180, true], [8.2, 150, 270, true], [c + 1.2, 290, 346, true], [c + 3.2, 610, 406, true], [c + 5.6, 960, 424, true]], { until: c + 6.4 });
    const mark = spot(root, 1026, 98, 196, 182);
    const what = add(root, 'div', { class: 'at label', x: 64, y: 400, text: '元画像の場所と、設定が入っています' });
    return (t, at) => {
      files.forEach((e, i) => {
        const p = rise(t, 0.3 + i * 0.25, 0.5);
        pose(e, { y: mix(60, 0, p), opacity: p });
        e.classList.toggle('on', t < at[3] && t >= 5.6 && (i === 0 || t >= 7.0));
      });
      pose(size, { opacity: rise(t, 1.9) * (1 - rise(t, at[1], 0.3)) });
      const open = [8.3, c + 1.3, c + 3.3], closed = t >= c + 5.8;
      steps.forEach((m, k) => {
        pose(m.el, { opacity: t >= open[k] && !closed ? 1 : 0 });
        m.el.children[m.i].classList.toggle('chosen', t >= [c + 1.0, c + 3.0, c + 5.4][k]);
      });
      const p = rise(t, at[3] + 0.1, 0.5);
      pose(made, { scale: mix(0.6, 1, p), opacity: p });
      made.classList.toggle('on', p > 0);
      mark(rise(t, at[3] + 0.5));
      pose(what, { opacity: rise(t, at[3] + 1.2) });
      mouse(t);
    };
  },
};

/** インスペクタの上側 (どのタブでも同じ所)。 */
function inspector(root, x, y, w, h) {
  const e = win(root, 'Inspector', x, y, w, h);
  text(e, setName, 24, 56, 'big');
  const build = button(e, 'ビルド', 24, 108, w - 48, 54);
  return { el: e, build };
}

function tabs(e, w, active) {
  const half = (w - 60) / 2;
  const set = button(e, '✎ 設定とビルド', 24, 178, half, 48, 'tab settings'), result = button(e, '▦ 結果', 36 + half, 178, half, 48, 'tab');
  const pick = (k) => { set.classList.toggle('on', k === 0); result.classList.toggle('on', k === 1); };
  pick(active);
  return pick;
}

const build = {
  id: 'build',
  title: 'ビルドする',
  captions: [
    [4.6, 'できたファイルを選ぶと、Inspector に設定が出ます。', 'できたファイルを選ぶと、インスペクターに設定が出ます。'],
    [6.2, '最初は設定を変えずに「ビルド」を押すだけ。この例なら１５秒ほどで終わります。'],
    [5.6, '設定をあとから変えたときも、ビルドすると反映されます。'],
  ],
  setup(root, assets) {
    const { el: e, build: go } = inspector(root, 40, 30, 760, 660);
    const list = add(e, 'div', { class: 'at', x: 0, y: 186, w: 760, h: 200 });
    text(list, '▾ 元画像 (5)', 24, 0);
    assets.pictures.forEach((p, i) => add(list, 'img', { class: 'at', src: p.src, alt: '', x: 30 + i * 140, y: 40, w: 128 }));
    const rows = [['インデックスの圧縮', 'ASTC 8x8'], ['パレットの大きさ', '32 x 32'], ['縮小率', '1'], ['オリジナル維持度', '100']]
      .map(([n, v], i) => field(e, n, v, 24, 392 + i * 58, 712));
    const same = spot(e, 12, 380, 736, 246);
    const same2 = add(root, 'div', { class: 'at label', x: 840, y: 480, text: '既定のままで OK' });
    const info = add(root, 'div', { class: 'at', x: 840, y: 60, w: 400, h: 300 });
    const bar = add(info, 'div', { class: 'at', x: 0, y: 70, w: 380, h: 26, style: 'background:#c9ccda' });
    const done = add(bar, 'div', { class: 'at', x: 0, y: 0, w: 380, h: 26, style: 'background:var(--accent);transform-origin:0 0' });
    const state = add(info, 'div', { class: 'at label', x: 0, y: 8 });
    const pop = assets.pictures.map((p, i) => add(root, 'img', { class: 'at', src: p.src, alt: '', x: 836 + (i % 3) * 134, y: 176 + Math.floor(i / 3) * 134, w: 128 }));
    const mouse = cursor(root, [[6.6, 280, 164, true], [12.0, 520, 503, true], [14.0, 280, 164, true]]);
    return (t, at) => {
      const again = t >= 14.0, start = again ? 14.0 : 6.6, p = clamp((t - start) / (again ? 1.4 : 2.6));
      go.classList.toggle('on', (t >= 6.6 && t < 6.9) || (t >= 14.0 && t < 14.3));
      same(rise(t, at[1] + 0.2) * (1 - rise(t, at[2] - 0.3, 0.3)));
      pose(same2, { opacity: rise(t, at[1] + 0.2) * (1 - rise(t, at[2] - 0.3, 0.3)) });
      pose(info, { opacity: rise(t, 6.6, 0.3) });
      state.textContent = p >= 1 ? '完成' : 'ビルド中…';
      done.style.transform = `scaleX(${p})`;
      rows[0].textContent = t >= 12.0 ? 'ASTC 6x6' : 'ASTC 8x8';
      rows[0].style.outline = t >= 12.0 ? '3px solid #ffb300' : '';
      pop.forEach((x, i) => { const q = rise(t, 9.2 + i * 0.12, 0.4); pose(x, { scale: mix(0.7, 1, q), opacity: q * (again && p < 1 ? 0.3 : 1) }); });
      mouse(t);
    };
  },
};

const report = {
  id: 'report',
  title: '容量と画質を確かめる',
  captions: [
    [4.4, '「結果」タブで、容量と画質を確かめます。'],
    [6.4, '容量比は、画像をそのまま圧縮したときの何％になったかです。この例では約２割。'],
    [6.8, '画質は「差」を見ます。プラスなら、そのまま圧縮したときより良い画質です。'],
  ],
  setup(root, assets) {
    const { facts } = assets, W = 1200;
    const { el: e } = inspector(root, 40, 20, W, 680);
    const pick = tabs(e, W, 0);
    const body = add(e, 'div', { class: 'at', x: 0, y: 240, w: W, h: 440 });
    const kb = (n) => `${(n / 1024).toFixed(1)} KB`, percent = (a, b) => `${((a / b) * 100).toFixed(1)} %`;
    text(body, '容量比', 24, 8, 'big');
    text(body, percent(facts.total, facts.baseline), 300, 8, 'big');
    [['', 'このセット', '目安', '比'], ['合計 (圧縮前)', kb(facts.total), kb(facts.baseline), percent(facts.total, facts.baseline)],
      ['配布時', kb(facts.distribution), kb(facts.baselineDistribution), percent(facts.distribution, facts.baselineDistribution)]]
      .forEach((r, k) => r.forEach((s, i) => text(body, s, [24, 300, 480, 660][i], 60 + k * 36, k ? '' : 'small')));
    ['色違い', 'FLIP', 'ASTC 8x8', '差'].forEach((s, i) => text(body, s, [24, 300, 480, 660][i], 192, 'small'));
    facts.names.forEach((n, k) => {
      const d = facts.quality[k] - facts.baselineQuality[k];
      [n, `${facts.quality[k].toFixed(2)} dB`, `${facts.baselineQuality[k].toFixed(2)} dB`, `${d >= 0 ? '+' : '−'}${Math.abs(d).toFixed(2)}`]
        .forEach((s, i) => text(body, s, [24, 300, 480, 660][i], 226 + k * 38, i === 3 && d >= 0 ? 'plus' : ''));
    });
    const size = spot(e, 12, 240, 460, 54), diff = spot(e, 640, 426, 140, 236);
    const say = [['約 2 割', 940, 290], ['5 色ともプラス', 880, 520]].map(([s, x, y]) => add(root, 'div', { class: 'at utext big', x, y, text: s, style: 'color:#ffd34d;font-size:40px' }));
    const mouse = cursor(root, [[1.6, 930, 222, true]], { until: 2.6 });
    return (t, at) => {
      pick(t >= 1.6 ? 1 : 0);
      pose(body, { opacity: rise(t, 1.7, 0.4) });
      size(rise(t, at[1] + 0.2) * (1 - rise(t, at[2] - 0.1, 0.3)));
      diff(rise(t, at[2] + 0.8));
      pose(say[0], { opacity: rise(t, at[1] + 1.6) });
      pose(say[1], { opacity: rise(t, at[2] + 2.4) });
      mouse(t);
    };
  },
};

const map = {
  id: 'map',
  title: '区画のマップを見る',
  captions: [
    [5.0, 'その下の「区画のマップ」では、どこにどんな工夫が使われたかが分かります。'],
    [8.4, '赤は低い解像度、青は高い解像度。緑と黄は使い回し、白は色違い特有の箇所です。'],
    [6.2, '画像を押すと、元画像、描画結果、差と切り替わります。'],
  ],
  setup(root, assets) {
    const e = win(root, '区画のマップ', 40, 30, 1200, 660), box = { x: 24, y: 58, w: 580 };
    const original = add(e, 'img', { class: 'at', src: assets.pictures[0].src, alt: '', ...box });
    const drawn = jacket(e, assets, box);
    drawn.draw(assets.palettes[0]);
    const wrong = add(e, 'img', { class: 'at', src: assets.diff.src, alt: '', ...box });
    const groups = areaMap(e, assets, box, 0);
    const keys = [['shrunk', '#ff2626', '縮小', '低い解像度で記録'], ['magnified', '#4c86ff', '拡大', '高い解像度で記録'], ['source', '#1ad933', '共有元', '使い回す元の絵'],
      ['reused', '#ffe61a', '共有先', '元の絵を使い回す箇所'], ['own', '#ffffff', '色違い特有', 'その色違いだけの絵']].map(([kind, color, name, about], i) => {
      const k = add(e, 'div', { class: 'at', x: 650, y: 76 + i * 78, w: 520, h: 60 });
      add(k, 'div', { class: 'at', x: 0, y: 6, w: 30, h: 30, style: `border:6px solid ${color}` });
      text(k, name, 52, 0, 'big');
      text(k, about, 250, 6);
      return { kind, k };
    });
    const none = text(e, '※このセットには、赤い枠はありません', 650, 470, 'small');
    const views = ['元画像', '描画結果', '元画像との差'].map((s, i) => button(e, s, 650 + i * 178, 560, 170, 50));
    const mouse = cursor(root, [[15.0, 330, 400, true], [17.2, 330, 400, true]]);
    return (t, at) => {
      const step = [0.2, 1.4, 2.8, 3.9, 5.4];
      keys.forEach(({ kind, k }, i) => {
        const p = rise(t, at[1] + step[i], 0.4), first = rise(t, 0.6 + i * 0.3, 0.5);
        pose(k, { x: mix(20, 0, p), opacity: p });
        // 最初は全部の枠を見せ、説明が始まったら、説明した色から順に出す
        const own = t < at[1] ? first : p * (t < at[1] + 7.2 ? (i === step.filter((s) => t >= at[1] + s).length - 1 ? 1 : 0.25) : 1);
        groups[kind].style.opacity = own * (t >= at[2] ? 0.5 : 1);
      });
      pose(none, { opacity: rise(t, at[1] + 0.8) });
      const view = t >= 17.2 ? 2 : t >= 15.0 ? 1 : 0;
      original.style.opacity = view === 0 ? 1 : 0;
      drawn.el.style.opacity = view === 1 ? 1 : 0;
      wrong.style.opacity = view === 2 ? 1 : 0;
      views.forEach((v, i) => { pose(v, { opacity: rise(t, at[2]) }); v.classList.toggle('on', i === view); });
      mouse(t);
    };
  },
};

/** 絵の一部の拡大。views は同じ大きさの絵 (幅 1 とみなす) で、[x, y] (0〜1) を中心に、幅 view 分を写す。 */
function zoomed(parent, x, y, size) {
  const e = add(parent, 'div', { class: 'at', x, y, w: size, h: size, style: 'overflow:hidden;background:#808080;border-radius:4px' });
  return { el: e, full: size * 4.6, move: (el, [cx, cy]) => pose(el, { x: size / 2 - cx * size * 4.6, y: size / 2 - cy * size * 4.6 }) };
}

const fix = {
  id: 'fix',
  title: '違う箇所を順に直す',
  captions: [
    [6.4, '「差の大きい箇所を探す」を押すと、元画像と違って見える箇所を、大きい順に見せます。'],
    [5.0, '◀ ▶ で次の箇所へ。元画像、描画結果、差を並べて見比べます。', '左右の三角で次の箇所へ。元画像、描画結果、差を並べて見比べます。'],
    [7.0, 'その違いに効きそうな設定が、ボタンで並びます。押すと値が変わり、もう一度押すと戻ります。'],
    [6.6, '１か所だけ直すなら「この箇所だけ拡大記録する」。最後にビルドすると、反映されます。'],
  ],
  setup(root, assets) {
    const { el: e, build: go } = inspector(root, 40, 20, 1200, 680);
    const find = button(e, '差の大きい箇所を探す', 24, 186, 1152, 60);
    const body = add(e, 'div', { class: 'at', x: 0, y: 176, w: 1200, h: 504 });
    button(body, '◀', 24, 0, 60, 40);
    const count = text(body, '', 100, 2, 'big');
    const next = button(body, '▶', 200, 0, 60, 40);
    text(body, 'jacket_amber', 290, 4);
    // 見つけた所: 中心 (0〜1) と、どう違うか
    const spots = [[[0.83, 0.58], '細かい模様や線が薄くなっています。'], [[0.505, 0.425], '無かった点・ざらつきが付いています。'], [[0.645, 0.365], '細かい模様や線が薄くなっています。']];
    const views = ['元画像', '描画結果', '差 ×4'].map((s, i) => {
      const z = zoomed(body, 24 + i * 262, 54, 250);
      const drawn = i === 1 ? jacket(z.el, assets, { x: 0, y: 0, w: z.full }) : null;
      const el = drawn ? drawn.el : add(z.el, 'img', { class: 'at', src: (i ? assets.diff : assets.pictures[0]).src, alt: '', x: 0, y: 0, w: z.full });
      if (drawn) drawn.draw(assets.palettes[0]);
      text(body, s, 24 + i * 262, 308, 'small');
      return { ...z, el };
    });
    const whole = add(body, 'div', { class: 'at', x: 826, y: 54, w: 350, h: 350, style: 'background:#808080;border-radius:4px' });
    add(whole, 'img', { class: 'at', src: assets.pictures[0].src, alt: '', x: 0, y: 0, w: 350 });
    const frames = spots.map(([[x, y]]) => add(whole, 'div', { class: 'at', x: x * 350 - 32, y: y * 350 - 32, w: 64, h: 64 }));
    const why = text(body, '', 24, 346);
    const fixes = [['拡大記録の基準:  0.02 → 0.01'], ['インデックスの圧縮:  ASTC 8x8 → ASTC 6x6'], ['この箇所だけ拡大記録する']].map(([s], i) => ({ s, el: button(body, s, 24, 384 + i * 40, 774, 36) }));
    const mark = spot(e, 12, 554, 798, 122), done = text(body, '直そうとした箇所: 差が減りました', 826, 430);
    const mouse = cursor(root, [[2.0, 620, 236, true], [8.0, 270, 216, true], [13.6, 420, 618, true], [15.6, 420, 618, true], [19.6, 420, 658, true], [22.2, 280, 156, true]]);
    return (t, at) => {
      const found = t >= 2.4, k = t < 8.0 ? 0 : 1;
      find.classList.toggle('on', t >= 2.0 && t < 2.4);
      pose(find, { opacity: found ? 0 : 1 });
      pose(body, { opacity: rise(t, 2.5, 0.4) });
      next.classList.toggle('on', t >= 8.0 && t < 8.3);
      count.textContent = `${k + 1} / 12`;
      why.textContent = spots[k][1];
      const p = rise(t, 8.0, 0.4), c = [0, 1].map((n) => mix(spots[0][0][n], spots[1][0][n], p));
      views.forEach((v) => v.move(v.el, c));
      frames.forEach((f, i) => { f.style.border = i === k ? '4px solid #ffd91a' : '2px solid #fff'; });
      mark(rise(t, at[2] + 0.2) * (1 - rise(t, at[2] + 2.0, 0.3)));
      const on = [false, t >= 13.6 && t < 15.6, t >= 19.6];
      fixes.forEach(({ s, el }, i) => { el.classList.toggle('on', on[i]); el.textContent = (on[i] ? '✔ ' : '') + s; });
      go.classList.toggle('on', t >= 22.2 && t < 22.6);
      pose(done, { opacity: rise(t, 23.4, 0.4) });
      mouse(t);
    };
  },
};

const show = {
  id: 'show',
  title: 'シーンに置く',
  captions: [
    [5.6, 'プレビューとオリジナルをシーンに並べると、元画像と全色をすぐに見比べられます。'],
    [6.8, 'ゲームで使うときは、SpriteRenderer に Sprite Variant Renderer を付けます。', 'ゲームで使うときは、スプライトレンダラーに、スプライト・バリアント・レンダラーを付けます。'],
    [7.4, 'Variant Set にできたファイルを入れて、Variant の番号で色を選びます。', 'バリアントセットにできたファイルを入れて、バリアントの番号で色を選びます。'],
  ],
  setup(root, assets) {
    const scene = win(root, 'Scene', 40, 30, 560, 660), W = 600;
    const columns = ['元画像', '描画結果'].map((s, i) => text(scene, s, 110 + i * 230, 52, 'small'));
    const pairs = assets.pictures.map((p, i) => {
      const y = 82 + i * 113, left = add(scene, 'img', { class: 'at', src: p.src, alt: '', x: 100, y, w: 112 });
      const right = jacket(scene, assets, { x: 330, y, w: 112 });
      right.draw(assets.palettes[i]);
      return [left, right.el];
    });
    const one = jacket(scene, assets, { x: 60, y: 130, w: 440 });
    const first = win(root, 'Inspector', 640, 30, W, 300);
    text(first, setName, 24, 58, 'big');
    button(first, '▦ 結果', 24, 112, W - 48, 48, 'tab on');
    const third = (W - 64) / 3;
    const [preview] = ['シーンに\nプレビューを並べる', 'シーンに\nオリジナルを並べる', '手直し画像を\nインポート']
      .map((s, i) => button(first, s, 24 + i * (third + 8), 178, third, 76, 'lines'));
    const obj = win(root, 'Inspector', 640, 30, W, 660);
    text(obj, 'Jacket', 24, 56, 'big');
    text(obj, '▾ Sprite Renderer', 24, 116);
    field(obj, '　Sprite', '', 24, 156, W - 48);
    field(obj, '　Material', '', 24, 206, W - 48);
    const comp = add(obj, 'div', { class: 'at', x: 0, y: 280, w: W, h: 300 });
    text(comp, '▾ Sprite Variant Renderer', 24, 10);
    const set = field(comp, '　Variant Set', '', 24, 56, W - 48), variant = field(comp, '　Variant', '0', 24, 110, W - 48);
    const mark = spot(comp, 10, 0, W - 20, 170);
    const auto = [156, 206].map((y, i) => text(obj, ['jacket', 'jacket (自動で入る)'][i], 284, y + 6));
    const name = add(root, 'div', { class: 'at utext', x: 664, y: 560, text: '' });
    const mouse = cursor(root, [[1.4, 753, 246, true], [14.2, 1060, 387, true], [16.2, 1060, 441, true]], { until: 19.4 });
    return (t, at) => {
      const one1 = t >= at[1], put = t >= 14.2;
      preview.classList.toggle('on', t >= 1.4 && t < 1.7);
      pose(first, { opacity: one1 ? 0 : 1 });
      pose(obj, { opacity: one1 ? 1 : 0 });
      pairs.forEach((pair, i) => pair.forEach((e, k) => pose(e, { opacity: one1 ? 0 : rise(t, 1.7 + i * 0.2 + k * 0.1, 0.4) })));
      columns.forEach((e) => pose(e, { opacity: one1 ? 0 : rise(t, 1.6) }));
      const added = rise(t, at[1] + 1.8);
      pose(comp, { y: mix(30, 0, added), opacity: added });
      mark(rise(t, at[1] + 2.4) * (1 - rise(t, at[2] - 0.1, 0.3)));
      set.textContent = put ? setName : 'None';
      auto.forEach((e) => pose(e, { opacity: rise(t, 14.5) }));
      const k = t < 16.2 ? 0 : 1 + Math.min(3, Math.floor((t - 16.2) / 0.75));
      variant.textContent = String(k);
      one.draw(assets.palettes[k]);
      pose(one.el, { opacity: put ? rise(t, 14.4, 0.4) : 0 });
      name.textContent = `${k}: ${assets.facts.names[k]}`;
      pose(name, { opacity: rise(t, 16.2) });
      mouse(t);
    };
  },
};

const code = {
  id: 'code',
  title: 'uGUI とスクリプト',
  captions: [
    [7.4, 'uGUI では「uGUI 用マテリアルも作る」をオンにしてビルドし、Sprite Variant Image を使います。', 'ユージーユーアイでは、専用のマテリアルも作る設定にしてビルドし、スプライト・バリアント・イメージを使います。'],
    [6.6, 'スクリプトからは、番号か、元画像の名前で色を替えられます。'],
  ],
  setup(root, assets) {
    const ui = add(root, 'div', { class: 'at layer' }), script = add(root, 'div', { class: 'at layer' });
    const a = win(ui, 'Inspector', 60, 60, 640, 240);
    text(a, setName, 24, 56, 'big');
    const check = toggle(a, 'uGUI 用マテリアルも作る', 24, 112);
    const go = button(a, 'ビルド', 24, 166, 592, 50);
    const b = win(ui, 'Inspector', 60, 340, 640, 260);
    text(b, 'Canvas の中の GameObject', 24, 56, 'big');
    text(b, '▾ Sprite Variant Image', 24, 110);
    field(b, '　Variant Set', setName, 24, 148, 592);
    field(b, '　Variant', '1', 24, 198, 592);
    const game = win(ui, 'Game', 760, 60, 460, 540);
    const icons = [0, 1, 2, 3].map((i) => {
      const e = add(game, 'div', { class: 'at', x: 40 + (i % 2) * 196, y: 90 + Math.floor(i / 2) * 206, w: 184, h: 184, style: 'background:#23243a;border:4px solid #8a8fb8;border-radius:16px' });
      add(e, 'img', { class: 'at', src: assets.pictures[i].src, alt: '', x: 8, y: 8, w: 160 });
      return e;
    });
    const mouse = cursor(ui, [[1.8, 98, 192, true], [3.2, 360, 250, true]], { until: 4.2 });
    const lines = add(script, 'div', { class: 'at code', x: 60, y: 90, w: 780, h: 490 });
    lines.innerHTML = 'using SpriteVariantCompressor;\n\nvar sv = GetComponent&lt;SpriteVariantRenderer&gt;();\n\n<i>// 番号で</i>\nsv.Variant = 2;\n\n<i>// 名前で</i>\nsv.SetVariant("jacket_teal");';
    const worn = jacket(script, assets, { x: 870, y: 130, w: 370 });
    const marks = [spot(script, 76, 348, 740, 54), spot(script, 76, 492, 740, 54)];
    return (t, at) => {
      pose(ui, { opacity: 1 - rise(t, at[1] - 0.1, 0.3) });
      pose(script, { opacity: rise(t, at[1] + 0.1, 0.3) });
      check(t >= 1.8);
      go.classList.toggle('on', t >= 3.2 && t < 3.5);
      pose(b, { y: mix(30, 0, rise(t, 4.0)), opacity: rise(t, 4.0) });
      icons.forEach((e, i) => pose(e, { opacity: rise(t, 4.8 + i * 0.2) }));
      const u = t - at[1], k = u < 1.6 ? 0 : u < 3.9 ? 2 : 3;
      worn.draw(assets.palettes[k]);
      pose(worn.el, { scale: k ? 1 + 0.04 * (1 - rise(u, k === 2 ? 1.6 : 3.9, 0.3)) : 1 });
      marks[0](k === 2 ? rise(u, 1.6, 0.3) : 0);
      marks[1](k === 3 ? rise(u, 3.9, 0.3) : 0);
      mouse(t);
    };
  },
};

const tune = {
  id: 'tune',
  title: '目的に合わせて調整する',
  captions: [
    [7.0, 'もっときれいに、もっと小さくしたいときは「画質を上げる」か「容量を減らす」を押します。'],
    [6.8, 'おすすめの項目を１つずつ聞かれるので、「はい」か「スキップ」で答えるだけです。'],
    [6.2, '「設定を自動で決める」をオンにすると、何度か試して、良い設定を選びます。'],
  ],
  setup(root) {
    const { el: e, build: go } = inspector(root, 40, 30, 1200, 660);
    tabs(e, 1200, 0);
    button(e, '▲ 画質を上げる', 24, 250, 376, 70, 'quality');
    const down = button(e, '▼ 容量を減らす', 412, 250, 376, 70, 'size');
    button(e, '？ ヘルプ ▾', 800, 250, 376, 70, 'help');
    const check = toggle(e, '設定を自動で決める', 24, 350);
    const more = add(e, 'div', { class: 'at', x: 24, y: 400, w: 700, h: 120 });
    field(more, '　試行時間 (分)', '5', 0, 0, 560);
    field(more, '　試行回数', '3', 0, 52, 560);
    const w = win(root, 'おすすめの設定項目', 330, 330, 700, 330);
    w.style.boxShadow = '0 10px 40px #000a';
    text(w, 'オリジナル維持度', 30, 66, 'big');
    text(w, '100 → 75', 30, 118, 'big');
    text(w, '共有が増え、RDO も強くなります。', 30, 176);
    const answers = ['はい', 'スキップ', 'やめる'].map((s, i) => button(w, s, 30 + i * 216, 250, 204, 54));
    const mouse = cursor(root, [[4.6, 640, 316, true], [11.4, 460, 606, true], [15.4, 80, 398, true], [17.2, 400, 164, true]]);
    const upMark = spot(e, 14, 242, 396, 86), downMark = spot(e, 402, 242, 396, 86);
    return (t, at) => {
      upMark(rise(t, 0.4) * (1 - rise(t, 2.6, 0.3)));
      downMark(rise(t, 2.6) * (1 - rise(t, 5.0, 0.3)));
      down.classList.toggle('on', t >= 4.6 && t < 4.9);
      const p = rise(t, 5.0, 0.4) * (1 - rise(t, 11.7, 0.3));
      pose(w, { scale: mix(0.95, 1, p), opacity: p });
      answers[0].classList.toggle('on', t >= 11.4);
      check(t >= 15.4);
      pose(more, { opacity: rise(t, 15.5) });
      go.classList.toggle('on', t >= 17.2 && t < 17.6);
      mouse(t);
    };
  },
};

const end = {
  id: 'end',
  title: 'まとめ',
  captions: [
    [5.2, '画像を選んで、ビルドして、シーンに置く。基本はこの３つです。'],
    [4.4, '項目ごとの詳しい説明は「各種項目解説」をご覧ください。'],
  ],
  setup(root, assets) {
    const steps = ['1. 選ぶ', '2. ビルド', '3. 置く'].map((s, i) => add(root, 'div', { class: 'at step', x: 100 + i * 380, y: 90, w: 320, h: 150, text: s }));
    const arrows = [0, 1].map((i) => add(root, 'div', { class: 'at label center', x: 420 + i * 380, y: 142, w: 60, text: '→' }));
    const shirts = assets.pictures.map((p, i) => add(root, 'img', { class: 'at', src: p.src, alt: '', x: 190 + i * 180, y: 300, w: 180 }));
    const name = add(root, 'div', { class: 'at endname', x: 0, y: 520, w: 1280, text: 'Sprite Variant Compressor' });
    return (t, at) => {
      steps.forEach((e, i) => { const p = rise(t, 0.2 + i * 1.1); pose(e, { y: mix(24, 0, p), opacity: p }); });
      arrows.forEach((e, i) => pose(e, { opacity: rise(t, 1.0 + i * 1.1) }));
      shirts.forEach((e, i) => { const p = rise(t, 3.2 + i * 0.1); pose(e, { y: mix(30, 0, p), opacity: p }); });
      pose(name, { opacity: rise(t, at[1] - 0.4) });
    };
  },
};

export const usage = {
  id: 'usage',
  title: '基本的な使い方',
  lead: '導入から表示までの流れです。Unity の画面は、要点だけに簡略化しています。',
  poster: 3,
  scenes: [fit, install, create, build, report, map, fix, show, code, tune, end],
};
