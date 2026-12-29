// 「詰め方と共有」の項目。
import { rise, glide, mix, clamp } from '../player/motion.js';
import { topic } from '../parts/item.js';
import { C, blend, css, keep, make, noise, reader, rgb, shade, slide, step } from '../parts/figure.js';
import { jacketCut } from '../parts/samples.js';

const group = '詰め方と共有';

/** 上着を高さ b の帯に分け、絵のある区間だけを幅 W の画像に詰めたときの、区間の並び。 */
const diced = (a, b) => keep(`diced ${b}`, () => {
  const W = 504, runs = [];
  const solid = (x, y) => a.palettes[0][a.cells[y * a.size + x] * 4 + 3] > 8;
  for (let y = 0; y + 4 < 504; y += b) {
    const h = Math.min(b, 504 - y), on = Array.from({ length: a.size }, (_, x) => { for (let j = 0; j < h; j += 2) if (solid(x, y + j)) return true; return false; });
    for (let x = 0; x < a.size; x++) if (on[x]) { const s = x; while (x < a.size && on[x]) x++; runs.push({ x: s, y, w: x - s, h }); }
  }
  // 帯の中は、大きい区間から順に、空いている所へ入れる
  const rows = [];
  for (const r of [...runs].sort((p, q) => q.w - p.w)) {
    let row = rows.find((k) => k + r.w + 2 <= W);
    let i = rows.indexOf(row);
    if (i < 0) { rows.push(0); i = rows.length - 1; }
    r.tx = rows[i]; r.ty = i * (b + 2); rows[i] += r.w + 2;
  }
  return { runs, rows, height: rows.length * (b + 2) };
});
const diceBlockSize = topic('diceBlockSize', group, 'インデックスを詰める (ダイシング)', '16 px', {
  say: 'インデックスを詰める、ダイシング',
  f: ['透明な箇所を除いて、絵のある箇所だけを、隙間なく詰める設定です。', 'まず、絵を横長の帯に分けて、絵のある区間だけを取り出します。', 'それを詰めて１枚の画像にします。描くときは、元の位置に並べ直すので、見た目は同じです。', '帯の高さを大きくしすぎると、透明な箇所が多く残って、うまく詰まりません。'],
  paint(g, t, at, a) {
    const big = t > at[3] + 0.4, { runs, height } = diced(a, big ? 128 : 16), from = big ? at[3] + 1.2 : at[2] + 0.4, img = jacketCut(a, 3, [0, 0, 1], 504), X = 60, Y = 150, TX = 700;
    g.text(`帯の高さ ${big ? 128 : 16} px`, X + 252, 130, { align: 'center' });
    g.checker(X, Y, 504, 504);
    g.alpha(t < at[1] ? 1 : 0.28, () => g.img(img, X, Y, 504));
    const used = Math.min(504, height);
    g.alpha(rise(t, at[2]), () => {
      g.checker(TX, Y, 504, used); g.box(TX, Y, 504, used, C.ink, 3);
      g.text(`詰めた画像 (元の ${Math.round((height / 504) * 100)} %)`, TX + 252, 130, { align: 'center' });
    });
    runs.forEach((r, i) => {
      const p = glide(t, from + (i / runs.length) * 1.6, 0.7), x = mix(X + r.x, TX + r.tx, p), y = mix(Y + r.y, Y + r.ty, p), h = Math.min(r.h, 504);
      if (t < at[1]) return;
      g.img(img, x, y, r.w, h, { src: [r.x, r.y, r.w, r.h] });
      if (y < 690) g.box(x + 1, y + 1, r.w - 2, h - 2, '#7a3fd0', 1.5);
    });
  },
  c: 'この例では、16 px が一番小さくなりました。詰めないと、約 34 % 大きくなります。', compare: [['詰めない', '75,112 B', '23.8 dB'], ['16 px (既定)', '55,944 B', '24.9 dB'], ['128 px', '89,508 B', '24.7 dB']],
  k: 'ふだんは 16 ピクセルのままで、迷ったら「自動」にします。',
  good: '透明な部分の多い絵ほど、容量とメモリが減ります。', bad: '透明な部分の少ない絵では、かえって大きくなることがあります。頂点も増えます。', when: '背景のような、透明な箇所のない絵は 32 や「自動」を試す。',
});

const reuseBlocks = topic('reuseBlocks', group, '類似ブロックを共有する', 'オン', {
  f: ['絵をブロックに分けて、同じ絵のブロックを、使い回す設定です。', '左右や上下の反転、90 度の回転をしたものも、同じとみなせます。', '図は、実際に作ったセットです。黄色のブロックは、緑のブロックを使い回して描いています。'],
  paint(g, t, at, a) {
    const S = 540, x = 60, y = 130, k = S / a.size, list = a.facts.blocks.filter((b) => b.kind === 'shared' && b.w >= 8);
    g.img(jacketCut(a, 3, [0, 0, 1], 504), x, y, S, S, { smooth: true });
    const p = rise(t, at[2], 0.8);
    g.alpha(Math.max(p, 0), () => list.forEach((b) => {
      g.box(x + b.imgX * k, y + b.imgY * k, b.w * k, b.h * k, C.shared, 3);
      g.box(x + b.srcX * k, y + (a.height - b.srcY - b.h) * k, b.w * k, b.h * k, C.source, 3);
    }));
    const src = keep('reuse', () => jacketCut(a, 3, [0.66, 0.62, 0.16], 80)), ctx = g.ctx;
    g.pic('元のブロック', src, 690, 170, 190);
    [['左右に反転', -1, 1, 0], ['上下に反転', 1, -1, 0], ['90 度回転', 1, 1, 1]].forEach(([name, sx, sy, r], i) => g.alpha(rise(t, at[1] + i * 0.5), () => {
      const cx = [1110, 785, 1110][i], cy = [265, 540, 540][i];
      ctx.save(); ctx.translate(cx, cy); ctx.rotate((r * Math.PI) / 2); ctx.scale(sx, sy); g.img(src, -95, -95, 190); ctx.restore();
      g.box(cx - 95, cy - 95, 190, 190, C.shared, 6);
      g.text(name, cx, cy - 121, { size: 26, align: 'center' });
    }));
    g.box(690, 170, 190, 190, C.source, 6);
  },
  c: '線対称な絵の例です。オンにすると、容量が約 3.5 分の１になりました。', compare: [['オフ', '66,815 B', '25.8 dB'], ['オン (既定)', '19,051 B', '29.5 dB']],
  k: 'ふだんはオンのままで構いません。得にならないときは、自動で共有しません。',
  good: 'ベタ塗り、繰り返し模様、対称な部分の多い絵ほど、容量が減ります。', bad: '許した誤差の分だけ、色が少し変わることがあります。', when: 'どうしても元画像どおりに描きたいときだけ、オフ。',
});

/** 柄のブロック。d = 元との違いの大きさ。 */
const motif = (d) => keep(`motif ${d}`, () => make(16, 16, (x, y) => {
  const r = Math.hypot(x - 7.5, y - 7.5), c = Math.abs(r - 5) < 1.1 ? rgb('#e7bd5a') : rgb('#2f7f8c');
  return d > 8 && x > 9 && x < 14 && y > 1 && y < 6 ? rgb('#b8324a') : shade(c, d > 1 ? (noise(x, y, 2) - 0.5) * d * 6 + (d > 3 ? 7 : 0) : 0);
}));
const shareDeltaE = topic('shareDeltaE', group, '共有の許容誤差 (ΔE)', 'ΔE 3', {
  f: ['どれくらい似ていれば、「同じ絵のブロック」とみなすかの基準です。', '一番目立つ画素の差で判定します。１画素でも超えたら、使い回しません。', '上げると使い回しは増えますが、違う絵まで同じになって、細部が変わります。'],
  paint(g, t, at) {
    const v = slide(t, [at[2] + 0.6], [3, 24], 1.8);
    g.slider('許す差', v / 30, `ΔE ${v.toFixed(0)}`);
    g.pic('使い回す元', motif(0), 50, 290, 220);
    [2, 6, 22].forEach((d, i) => {
      const x = 400 + i * 290, ok = d <= v, show = rise(t, at[1] + 0.3 + i * 0.4);
      g.alpha(rise(t, 0.3 + i * 0.2), () => g.pic(`差 ${d}`, motif(d), x, 290, 220));
      g.alpha(show, () => {
        if (ok && d > 8) g.alpha(rise(t, at[2] + 2.2), () => g.img(motif(0), x, 290, 220));
        g.box(x - 3, 287, 226, 226, ok ? C.shared : '#9a9cad', 7);
        g.text(ok ? '使い回す' : '別に記録', x + 110, 552, { align: 'center', color: ok ? '#8a6200' : C.soft });
      });
    });
    g.alpha(rise(t, at[2] + 2.6), () => g.text('赤い模様が消える', 1090, 604, { align: 'center', size: 26, color: C.accent }));
  },
  c: 'この例では、0 だと使い回しが減って、容量が約 2.3 倍になりました。', compare: [['ΔE 0', '53,130 B', '25.3 dB'], ['ΔE 3 (既定)', '22,726 B', '26.3 dB'], ['ΔE 30', '22,726 B', '26.3 dB']],
  k: '容量を減らしたいときに、少しずつ上げます。',
  good: '大きくすると使い回しが増えて、容量が減ります。', bad: '大きくすると、少し違う絵どうしが同じになり、細部が変わって見えることがあります。', when: '少し違うだけのブロックが多いときに上げる。細部が変わって見えたら下げる。',
});

/** 右側のブロックごとの、左右を反転して重ねたときの差 (上着の実物から計算)。 */
const mirrorGaps = (a) => keep('mirror gaps', () => {
  const N = 252, p = reader(jacketCut(a, 3, [0, 0, 1], N)), axis = 254.5 / 2 / N * N, out = [], B = 9;
  for (let by = 0; by < N; by += B) for (let bx = Math.ceil(axis); bx < N; bx += B) {
    let worst = 0, inked = 0;
    for (let y = by; y < by + B; y++) for (let x = bx; x < bx + B; x++) {
      const q = p(x, y); if (q[3] < 0.5) continue;
      inked++;
      let best = 1e9;
      for (let j = -1; j <= 1; j++) for (let i = -1; i <= 1; i++) { const r = p(2 * axis - x + i, y + j); best = Math.min(best, r[3] < 0.5 ? 90 : Math.hypot(q[0] - r[0], q[1] - r[1], q[2] - r[2]) / 3.6); }
      worst = Math.max(worst, best);
    }
    if (inked > 8) out.push({ x: bx / N, y: by / N, w: B / N, gap: worst });
  }
  return { axis: axis / N, out };
});
const mirrorDeltaE = topic('mirrorDeltaE', group, '線対称の許容度 (ΔE)', 'ΔE 10', {
  f: ['線対称な絵で、反対側と、どれくらい違ってもよいかの基準です。', '絵を反転して重ね、差がこの値を超えた箇所だけを、「対称でない箇所」として別に記録します。', '残りは、反対側のブロックを反転して使い回します。黄色が、使い回した箇所です。', '上げすぎると、片側だけにある模様まで、反対側と同じ絵になってしまいます。'],
  paint(g, t, at, a) {
    const v = slide(t, [at[2] + 0.6, at[3] + 0.6], [3, 10, 45], 1.4), { axis, out } = mirrorGaps(a), S = 480, x = 400, y = 200;
    g.slider('許す差', v / 50, `ΔE ${v.toFixed(0)}`);
    const img = jacketCut(a, 3, [0, 0, 1], 504);
    g.img(img, x, y, S, S, { smooth: true });
    let used = 0;
    g.alpha(rise(t, at[1] + 0.8), () => out.forEach((b) => {
      const ok = b.gap <= v;
      if (ok) used++;
      g.rect(x + b.x * S, y + b.y * S, b.w * S - 1, b.w * S - 1, ok ? '#d99a0088' : '#a3243066');
    }));
    g.line([[x + axis * S, y - 6], [x + axis * S, y + S]], C.accent, 3);
    g.text('左側\n(使い回す元)', 230, 400, { align: 'center', size: 26 });
    g.alpha(rise(t, at[1] + 1), () => { g.text(`使い回し\n${Math.round((used / out.length) * 100)} %`, 1060, 340, { align: 'center', size: 32, color: '#8a6200' }); g.text(`別に記録\n${100 - Math.round((used / out.length) * 100)} %`, 1060, 490, { align: 'center', size: 32, color: C.accent }); });
  },
  c: 'この例では、30 まで上げると、片側だけの模様が崩れました。', compare: [['ΔE 3', '21,068 B', '32.0 dB'], ['ΔE 10 (既定)', '20,912 B', '28.7 dB'], ['ΔE 30', '19,892 B', '18.4 dB']],
  k: '片側だけの飾りが消えたり崩れたりしたら、下げてください。',
  good: '陰影や描き込みが少し違うだけの、袖やフリルも、使い回せます。', bad: '使い回した箇所は反対側の絵になるので、元の絵と少し違って見えます。', when: '左右の描き分けが消えたら下げる。0 で「使わない」。',
});

const mirrorFlipExceptDiff = topic('mirrorFlipExceptDiff', group, '線対称は共有を前提とする', 'オフ', {
  f: ['線対称な絵で、反対側と違う大きな模様だけを残して、あとは全部そろえる設定です。', 'オンにすると、片側を反転した絵で、もう片側を置き換えます。', 'バッジや模様のような、大きく違う塊とそのまわりは、元の絵のまま残ります。'],
  paint(g, t, at, a) {
    const p = rise(t, at[1] + 0.8, 1), img = jacketCut(a, 3, [0, 0, 1], 504), S = 500, x = 390, y = 180, ctx = g.ctx, axis = 0.505;
    g.toggle('', p > 0);
    g.img(img, x, y, S, S, { smooth: true });
    g.alpha(p, () => {
      const w = axis * S * glide(t, at[1] + 0.8, 1.4);
      ctx.save();
      ctx.beginPath(); ctx.rect(x + axis * S, y, w, S); ctx.rect(x + 0.58 * S, y + 0.3 * S, 0.12 * S, 0.13 * S); ctx.clip('evenodd');
      ctx.clearRect(x + axis * S, y, w, S);
      ctx.translate(x + 2 * axis * S, y); ctx.scale(-1, 1); g.img(img, 0, 0, S, S, { smooth: true });
      ctx.restore();
    });
    g.line([[x + axis * S, y - 6], [x + axis * S, y + S]], C.accent, 3);
    g.alpha(rise(t, at[2]), () => { g.box(x + 0.58 * S, y + 0.3 * S, 0.12 * S, 0.13 * S, C.own, 6); g.text('違う塊は残す', 960, 340, { size: 28, color: C.own }); });
    g.alpha(p, () => { g.text('左を反転した絵', 960, 470, { size: 28, color: '#8a6200' }); });
  },
  c: 'この例では、容量が約９％減り、右側の小さな陰影の違いが消えました。', compare: [['オフ (既定)', '55,944 B', '25.2 dB'], ['オン', '50,820 B', '23.8 dB']],
  k: '左右でほとんど同じ服や小物を、もっと小さくしたいときに使います。',
  good: '小さな違いが消えるので、ほとんどのブロックを、反対側と使い回せます。', bad: '後の側の小さな描き分けは失われて、反対側と同じ見た目になります。', when: '「オリジナル維持度」を 50 以下にすると、自動でオンになる。',
});

/** 1 画素ずれた線の 2 枚。 */
const wire = (s) => keep(`wire ${s}`, () => make(20, 20, (x, y) => (Math.abs(x - 6 - s - y * 0.35) < 1 ? rgb('#2b2238') : x > 6 + s + y * 0.35 ? rgb('#d6a266') : rgb('#6f9fc4'))));
const gapMap = (p) => keep(`gap ${p}`, () => {
  const a = reader(wire(0)), b = reader(wire(1));
  const soft = (r, x, y) => { const s = [0, 0, 0]; for (let j = -1; j <= 1; j++) for (let i = -1; i <= 1; i++) r(x + i, y + j).slice(0, 3).forEach((v, n) => { s[n] += v / 9; }); return s; };
  return make(20, 20, (x, y) => {
    const d = (u, v) => Math.hypot(u[0] - v[0], u[1] - v[1], u[2] - v[2]) / 260;
    return blend([255, 255, 255], [205, 25, 40], clamp(mix(d(a(x, y), b(x, y)), d(soft(a, x, y), soft(b, x, y)) * 0.35, p)));
  });
});
const noiseTolerance = topic('noiseTolerance', group, 'ノイズ許容度 (%)', '50 %', {
  f: ['ブロックを比べるときに、見た目に影響しない細かなずれを、どれだけ見逃すかです。', '手描きの絵では、線が１画素ずれているだけでも、画素ごとの差は大きくなります。', '上げると、こうしたずれを見逃して、同じ絵とみなします。'],
  paint(g, t, at) {
    const v = Math.round(slide(t, [at[2] + 0.6], [0, 100], 2) / 10) * 10;
    g.slider('見逃す度合い', v / 100, `${v} %`);
    g.pic('ブロック A', wire(0), 60, 260, 320); g.pic('ブロック B (1 画素ずれ)', wire(1), 420, 260, 320);
    g.alpha(rise(t, at[1] + 0.4), () => {
      g.pic('数える差 (赤いほど大きい)', gapMap(v / 100), 860, 260, 320); g.box(860, 260, 320, 320, C.line, 3);
      g.text(v >= 50 ? '→ 使い回せる' : '→ 別に記録', 1020, 622, { align: 'center', color: v >= 50 ? C.good : C.accent });
    });
  },
  c: 'この例では、50 ％にすると、容量が約２割減り、画質も上がりました。', compare: [['0 %', '55,193 B', '26.0 dB'], ['50 % (既定)', '42,885 B', '33.4 dB'], ['100 %', '42,885 B', '33.4 dB']],
  k: '左右の線が少しずれた手描きの絵で、使い回しが少ないときに上げます。',
  good: '１画素のずれや点のノイズがあっても使い回せて、容量が減ります。', bad: '大きくすると、細い線や点のような小さな違いまで、同じとみなします。', when: '細い線や点が消えたら下げる。カラーシフトの、専用ブロックの判定にも使われる。',
});

/** つなぎ目の見本 (左が元の絵、右が使い回すブロック)。 */
const joint = (kind) => keep(`joint ${kind}`, () => make(32, 16, (x, y) => {
  const right = x > 15, shift = right && kind === 1 ? 5 : 0, e = 9 + shift - Math.sin(x / 6) * 2;
  if (right && kind === 2 && Math.hypot(x - 24, y - 5) < 3) return rgb('#b8324a');
  const c = Math.abs(y - e) < 1.1 ? rgb('#2b2238') : rgb(y < e ? '#8bb8d6' : '#d6a266');
  return right && kind === 0 ? shade(c, 9 + (noise(x, y) - 0.5) * 14) : c;
}));
const shareByLines = topic('shareByLines', group, '線の途切れ・まとまった差で判定', 'オフ', {
  f: ['使い回してよいかを、画素ごとの細かな差ではなく、２つのことだけで決める設定です。', '１つ目は、つなぎ目で線や輪郭が途切れないか。２つ目は、まとまった違いがないかです。', '陰影のわずかな違いやノイズは見逃すので、使い回しが増えます。'],
  paint(g, t, at) {
    const on = t > at[1];
    g.toggle('', on);
    [['陰影が少し違う', true], ['線が途切れる', false], ['模様が違う', false]].forEach(([name, ok], i) => {
      const x = 40 + i * 410, pass = on && ok;
      g.alpha(rise(t, 0.3 + i * 0.3), () => {
        g.pic(name, joint(i), x, 270, 380); g.line([[x + 190, 262], [x + 190, 468]], '#fff', 3);
        g.box(x + 190, 270, 190, 190, pass ? C.shared : '#9a9cad', 6);
      });
      g.alpha(rise(t, i ? at[1] + i * 1.2 : at[1] + 0.4), () => { g.mark(ok, x + 120, 540, 24); g.text(ok ? '使い回す' : '使い回さない', x + 160, 541, { size: 28, color: ok ? C.good : C.accent }); });
    });
  },
  c: 'この例では、差はわずかでした。使い回せる箇所の多い絵ほど効きます。', compare: [['オフ (既定)', '55,944 B', '24.9 dB'], ['オン', '55,576 B', '24.7 dB']],
  k: '直接さわるより、「オリジナル維持度」を下げて、まとめて変えるのがおすすめです。',
  good: '陰影や色味が少し違うブロックも使い回せて、容量が減ります。', bad: '元画像の細かな違いが失われます。', when: '「オリジナル維持度」が 100 より小さいと、自動でオンになる。',
});

const shareClumpTolerance = topic('shareClumpTolerance', group, 'まとまった差の許容度', '0', {
  f: ['「線の途切れ・まとまった差で判定」のとき、どれくらいの塊までなら見逃すかです。', '0 では、小さな塊でも見逃しません。上げると、数画素の塊までは同じとみなします。'],
  paint(g, t, at) {
    const v = slide(t, [at[1] + 1.4], [0, 1], 2), limit = Math.floor(v * 5.12);
    g.slider('許容度', v, v.toFixed(1));
    g.text(`16 × 16 画素の中で、${limit} 画素まで見逃す`, 640, 208, { align: 'center', size: 28 });
    [2, 5, 14].forEach((n, i) => {
      const x = 90 + i * 400, ok = n <= limit;
      const pic = keep(`clump ${n}`, () => { const near = []; for (let y = 0; y < 16; y++) for (let q = 0; q < 16; q++) near.push([Math.hypot(q - 7.6, y - 8.3), q, y]); near.sort((p, q) => p[0] - q[0]); const on = new Set(near.slice(0, n).map(([, q, y]) => `${q} ${y}`)); return make(16, 16, (q, y) => (on.has(`${q} ${y}`) ? rgb('#b8324a') : rgb('#7fb39a'))); });
      g.pic(`違う塊が ${n} 画素`, pic, x, 290, 300); g.grid(x, 290, 300, 300, 16, 16, '#ffffff55', 1);
      g.box(x - 3, 287, 306, 306, ok ? C.shared : '#9a9cad', 7);
      g.text(ok ? '使い回す' : '別に記録', x + 150, 630, { align: 'center', color: ok ? '#8a6200' : C.soft });
    });
  },
  c: 'この例では、0.5 にすると、容量が約３％減りました。', compare: [['0 (既定)', '111,466 B', '27.2 dB'], ['0.5', '108,250 B', '29.4 dB'], ['1', '108,250 B', '29.4 dB']],
  k: 'ふだんは「オリジナル維持度」から自動で決まるので、さわらなくて構いません。',
  good: '大きくするほど使い回しが増えて、容量が減ります。', bad: '大きくするほど、飾りや模様の小さな違いが、失われやすくなります。', when: '維持度を下げたうえで、小さな飾りだけ残したいときに下げる。',
});

const shareLooseness = topic('shareLooseness', group, 'ずれ・陰影の緩さ', '0', {
  f: ['ブロック全体の明るさや色味が、どれくらい違っても使い回すかの設定です。', '上げるほど、許す差の上限が、最大で２倍まで広がります。', '面のずれは、つなぎ目をなじませる処理で、目立たなくなります。'],
  paint(g, t, at) {
    const v = slide(t, [at[1] + 0.6], [0, 1], 1.8), limit = 1 + v;
    g.slider('緩さ', v, v.toFixed(1));
    g.pic('使い回す元', tone(0), 60, 250, 220);
    [0.7, 1.6, 3].forEach((d, i) => {
      const x = 400 + i * 290, ok = d <= limit;
      g.pic(['少し暗い', 'もう少し暗い', 'かなり暗い'][i], tone(d), x, 250, 220);
      g.box(x - 3, 247, 226, 226, ok ? C.shared : '#9a9cad', 7);
      g.text(ok ? '使い回す' : '別に記録', x + 110, 508, { align: 'center', color: ok ? '#8a6200' : C.soft });
      g.rect(x + 80, 660 - d * 32, 60, d * 32, ok ? C.shared : '#b9bccb');
    });
    g.line([[380, 660], [1220, 660]], C.line, 3);
    g.line([[380, 660 - limit * 32], [1220, 660 - limit * 32]], C.accent, 5);
    g.text('許す差の上限', 366, 660 - limit * 32, { size: 26, align: 'right', color: C.accent });
  },
  c: 'この例では、1 にすると、容量が約１割減りました。', compare: [['0 (既定)', '36,350 B', '22.4 dB'], ['0.5', '35,354 B', '22.6 dB'], ['1', '32,654 B', '22.6 dB']],
  k: 'ふだんは「オリジナル維持度」から自動で決まるので、さわらなくて構いません。',
  good: '大きくするほど使い回しが増えて、容量が減ります。', bad: '大きくするほど、陰影の違いが失われやすくなります。', when: '維持度を下げたうえで、陰影だけは守りたいときに下げる。',
});
const tone = (d) => keep(`tone ${d}`, () => make(16, 16, (x, y) => shade(blend(rgb('#79aecb'), rgb('#a9cfe2'), (x + y) / 30), -d * 26)));

/** 反対側の絵から、違う塊のまわりだけ元の絵へ戻す様子。 */
const mirrorBlendWidth = topic('mirrorBlendWidth', group, '塊のまわりのなじませ幅 (px)', '4 px', {
  f: ['使い回した箇所と、元の絵のまま残した塊との境目を、なじませる幅です。', '0 だと、境目で急に切り替わります。広げるほど、ゆるやかに移ります。'],
  paint(g, t, at) {
    const w = Math.round(slide(t, [at[1] + 0.4, at[1] + 2.6], [4, 0, 16], 0.9));
    const own = (x, y) => { const d = Math.hypot(x - 40, y - 15) - 8; return d <= 0 ? 1 : w ? clamp(1 - d / w) : 0; };
    g.slider('なじませる幅', w / 16, `${w} px`);
    const pic = keep(`mb ${w}`, () => make(80, 30, (x, y) => {
      const star = Math.abs(x - 40) + Math.abs(y - 15) < 6; if (star) return rgb('#f0c14b');
      return blend(rgb('#4f86ad'), rgb('#7fb3d3'), own(x, y));
    }));
    g.img(pic, 120, 230, 1040, 390);
    g.box(120 + 32 * 13, 230 + 7 * 13, 16 * 13, 16 * 13, C.own, 5);
    g.text('元の絵のまま残した塊', 640, 200, { size: 26, align: 'center', color: C.own });
    g.text('反対側を使い回した箇所', 280, 652, { size: 26, align: 'center', color: '#8a6200' });
    g.line(Array.from({ length: 81 }, (_, x) => [120 + x * 13, 600 - own(x, 15) * 70]), '#ffffff', 5);
  },
  c: 'この例では、どの幅でも、容量はほとんど変わりませんでした。', compare: [['0 px', '49,024 B', '23.7 dB'], ['4 px (既定)', '49,828 B', '24.0 dB'], ['16 px', '49,340 B', '23.8 dB']],
  k: '塊のまわりに境目が見えたら、少し広げてみましょう。',
  good: '広げると、塊とまわりの境目が目立たなくなります。', bad: '広げるほど、元の絵の色が、塊のまわりに広く残ります。', when: '「線対称は共有を前提とする」がオンで、模様のまわりに段差が見えるとき。',
});

const shiftShare = topic('shiftShare', group, '1 画素ずらした共有', 'オン', {
  say: 'いち画素ずらした共有',
  f: ['手描きの絵では、左右で線が１画素だけずれていることが、よくあります。', 'そのまま反転して使い回すと、つなぎ目で線が食い違ってしまいます。', 'オンにすると、１画素ずらした位置からも読んで、線をそろえて使い回します。'],
  paint(g, t, at) {
    const on = t > at[2] + 0.8, s = glide(t, at[2] + 0.8, 0.6), ctx = g.ctx;
    g.toggle('', on);
    // 上半分は元の絵、下半分は使い回すブロック
    const half = keep('shift half', () => make(24, 8, (x, y) => (Math.abs(x - 11.5) < 1.6 ? rgb('#2b2238') : x < 11 ? rgb('#8bb8d6') : rgb('#d6a266'))));
    const draw = (x, name, show) => g.alpha(show, () => {
      g.text(name, x + 240, 196, { align: 'center', size: 26 });
      g.img(half, x, 230, 480, 160);
      ctx.save(); ctx.beginPath(); ctx.rect(x, 390, 480, 160); ctx.clip();
      g.rect(x, 390, 30, 160, '#8bb8d6'); g.img(half, x + 20 * (1 - s), 390, 480, 160); if (s > 0) g.rect(x + 470, 390, 10, 160, '#d6a266'); ctx.restore();
      g.box(x, 230, 480, 160, C.ink, 3); g.box(x, 390, 480, 160, C.shared, 6);
      g.dot(x + 240, 390, 46, null, s > 0.9 ? C.good : C.accent);
    });
    draw(400, 'つなぎ目を拡大した箇所', 1);
    g.text('となりの絵', 386, 310, { size: 26, align: 'right' }); g.text('使い回した絵', 386, 470, { size: 26, align: 'right', color: '#8a6200' });
    g.text(s > 0.9 ? '1 画素ずらして読むと、線がつながる' : '線が 1 画素食い違う', 640, 610, { align: 'center', color: s > 0.9 ? C.good : C.accent });
  },
  c: 'この例では、容量はほぼ同じで、画質が 0.6 dB 上がりました。', compare: [['オン (既定)', '25,596 B', '34.0 dB'], ['オフ', '25,556 B', '33.4 dB']],
  k: 'ふだんはオンのままで構いません。',
  good: '対称の中心が少しずれた絵でも、線をそろえて左右を使い回せます。', bad: '使い回す元のとなりのブロックが、縮小や拡大の対象になりにくくなります。', when: '変える必要はほとんどない。比べたいときだけオフ。',
});

export default [diceBlockSize, reuseBlocks, shareDeltaE, mirrorDeltaE, mirrorFlipExceptDiff, noiseTolerance, shareByLines, shareClumpTolerance, shareLooseness, mirrorBlendWidth, shiftShare];
