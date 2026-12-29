// 「パレットの学習」の項目。図のパレットは、上着の色から実際に小さく学習させたもの (parts/samples.js の learn)。
import { rise, glide, mix, clamp } from '../player/motion.js';
import { topic } from '../parts/item.js';
import { C, blend, css, keep, make, noise, reader, rgb, shade, slide, squeeze, step } from '../parts/figure.js';
import { colored, jacketCut, learn } from '../parts/samples.js';

const group = 'パレットの学習 (ふだんは触らなくてよい)';
const SPOT = [0.42, 0.3, 0.26];

/** 学習したパレットと、それで塗った絵を並べる。cases = [名前, 学習の設定]。 */
function compare(g, t, a, cases, { y = 170, slip = 0.35, from = 0.2, late = 0, pick } = {}) {
  const n = cases.length, w = n === 3 ? 250 : 300;
  cases.forEach(([name, opt], i) => {
    const x = 640 + (i - (n - 1) / 2) * (n === 3 ? 400 : 560) - w / 2, p = learn(a, opt);
    g.alpha(rise(t, from + i * 0.4), () => { g.text(name, x + w / 2, y - 26, { align: 'center', size: 28 }); g.img(p.image, x, y, w - 30, w - 30, {}); g.grid(x, y, w - 30, w - 30, p.n, p.n, '#ffffff44', 1); });
    g.alpha(rise(t, late + i * 0.3), () => { g.arrow(x + w / 2 - 15, y + w - 24, x + w / 2 - 15, y + w + 4, { width: 4 }); g.img(colored(a, JSON.stringify(opt), p, SPOT, slip).image, x, y + w + 10, w - 30); if (pick === i) g.box(x - 8, y - 8, w - 14, w * 2 + 6, C.good, 7); });
  });
}

const paletteRefinePasses = topic('paletteRefinePasses', group, 'パレットとインデックスの見直し回数', '1 回', {
  f: ['一度作ったパレットとインデックスを、もう一度、作り直す回数です。', '圧縮したあとの色で、ずれを測り直して、画素とパレットの色を置き直します。', '１回目で、色の境目のノイズが、はっきり減ります。2 回目からの効果は小さめです。'],
  paint(g, t, at, a) {
    const n = t < at[1] ? 0 : t < at[2] ? 1 : 1 + Math.floor(clamp((t - at[2]) / 1.4, 0, 2)), lap = Math.floor(Math.max(0, t - at[1]) / 1.1) % 3;
    [['パレットを作る', 70], ['圧縮して、ずれを測る', 260], ['画素と色を置き直す', 450]].forEach(([s, y], i) => g.card(s, 60, y + 80, 400, 110, { on: t > at[1] && lap === i, color: C.magnified }));
    g.arrow(260, 262, 260, 334); g.arrow(260, 452, 260, 524);
    g.line([[466, 585], [520, 585], [520, 206], [484, 206]], C.ink, 5); g.arrow(500, 206, 466, 206);
    g.pic(`見直し ${n} 回のあと`, colored(a, 'refine', learn(a, {}), SPOT, [0.75, 0.22, 0.17, 0.14][n]).image, 660, 190, 440);
  },
  c: 'この例では、１回で画質が 0.5 dB 上がりました。回数を増やしても、上がるとは限りません。', compare: [['0 回', '56,264 B', '24.4 dB'], ['1 回 (既定)', '55,944 B', '24.9 dB'], ['3 回', '55,852 B', '24.3 dB']],
  k: 'ふだんは１回で十分です。',
  good: '色の境目のノイズが、はっきり減ります。', bad: '１回ごとに、ビルドが約 2 秒延びます。', when: '仕上げのときに 2、3 回を試す。早く試したいだけなら 0。',
});

const somContrastWeight = topic('somContrastWeight', group, '明暗差の大きい境目を重視', '32', {
  f: ['明暗が大きく違う境目の色を、パレットの学習で、どれだけ重く扱うかです。', '重くすると、境目の色が、パレットの上で広い場所をもらえます。', '圧縮で読む位置が少しずれても、同じ色のマスに当たりやすくなります。'],
  paint(g, t, at, a) { compare(g, t, a, [['0', {}], ['32', { contrast: 5 }], ['64', { contrast: 14 }]], { late: at[1] }); },
  c: 'この例では、差は 0.2 dB ほどでした。輪郭のはっきりした絵ほど効きます。', compare: [['0', '56,264 B', '24.4 dB'], ['32 (既定)', '55,944 B', '24.5 dB'], ['64', '55,852 B', '24.3 dB']],
  k: 'ふだんは、さわらなくて構いません。',
  good: '輪郭のような、明暗差の大きい境目のノイズが減ります。', bad: '大きくしすぎると、グラデーションなどに使える場所が減ります。', when: '輪郭のまわりにノイズが出るときに上げる。グラデーションが荒れたら下げる。',
});

const somBlendSamples = topic('somBlendSamples', group, '境目の中間色も学習', '0.5', {
  f: ['となり合う 2 つの色の、「間の色」も、パレットに入れておく設定です。', '圧縮で読む位置がずれると、2 つの色の間にあるマスを読むことがあります。', 'そこに中間の色があれば、無関係な色が出ずに、自然に混ざって見えます。'],
  paint(g, t, at) {
    const k = glide(t, at[2] + 0.5, 1), A = rgb('#f3e6c8'), B = rgb('#1f5e74'), odd = [rgb('#b8324a'), rgb('#6fae4f'), rgb('#e0a83c')], N = 9;
    const cell = (i) => { const p = clamp((i - 2) / (N - 5)); const mid = blend(A, B, p); return i <= 2 ? A : i >= N - 3 ? B : blend(odd[(i - 3) % 3], mid, k); };
    g.text('パレットの、並んだマス', 640, 160, { align: 'center' });
    for (let i = 0; i < N; i++) { g.rect(100 + i * 120, 200, 116, 116, css(cell(i))); g.box(100 + i * 120, 200, 116, 116, C.line, 2); }
    g.text('色 A', 278, 346, { align: 'center', size: 26 }); g.text('色 B', 1000, 346, { align: 'center', size: 26 });
    const u = 3 + Math.floor(((t * 1.2) % 1) * 3);
    g.alpha(rise(t, at[1] + 0.3), () => g.arrow(158 + u * 120, 410, 158 + u * 120, 326, { color: C.accent }));
    g.alpha(rise(t, at[1] + 0.8), () => {
      const pic = keep(`edge ${Math.round(k * 10)}`, () => make(48, 12, (x, y) => (x < 22 ? A : x > 25 ? B : cell(3 + Math.floor(noise(x, y, 2) * 3)))));
      g.img(pic, 240, 440, 800, 200);
      g.text(k > 0.5 ? '自然に混ざる' : '境目に無関係な色が出る', 640, 668, { align: 'center', size: 28, color: k > 0.5 ? C.good : C.accent });
    });
  },
  c: 'この例では、１まで上げると、画質が 0.5 dB 下がりました。', compare: [['0', '55,852 B', '24.6 dB'], ['0.5 (既定)', '55,944 B', '24.5 dB'], ['1', '55,852 B', '24.0 dB']],
  k: 'ふだんは、さわらなくて構いません。',
  good: '境目に、無関係な色の点が出にくくなります。', bad: '多すぎると、本来の色の学習が薄まって、全体の画質が下がります。', when: '境目に変な色の点が見えたら、少し上げる。',
});

const somFinalSigma = topic('somFinalSigma', group, '学習の仕上げの細かさ', '0.6', {
  f: ['学習の最後に、どれくらい狭い範囲だけを、調整するかです。', '小さいほど、マスごとに色が細かく分かれて、たくさんの色を表せます。', '大きいと、となりと似た、なめらかな並びになり、表せる色は減ります。'],
  paint(g, t, at, a) { compare(g, t, a, [['0.3', { sigma: 0.3 }], ['0.6', { sigma: 0.6 }], ['4', { sigma: 2.6 }]], { late: at[1], slip: 0 }); },
  c: 'グラデーションの例です。色の少ない絵では、大きくしても、画質は下がりませんでした。', compare: [['0.3', '12,864 B', '30.4 dB'], ['0.6 (既定)', '12,864 B', '30.2 dB'], ['4', '14,248 B', '30.8 dB']],
  k: 'ふだんは、さわらなくて構いません。',
  good: '小さいほど、色を細かく分けて、たくさんの色を表せます。', bad: '小さすぎると、色の並びが乱れて、圧縮のずれでノイズが出やすくなります。', when: '色が足りないときに少し下げる。ざらつくときは少し上げる。',
});

const somIterations = topic('somIterations', group, '色の並べ方の学習回数', '50 回', {
  f: ['似た色がとなりに並ぶように、パレットを学習させる回数です。', 'はじめはばらばらの色が、くり返すうちに、似た色どうしで集まっていきます。'],
  paint(g, t, at, a) {
    const n = step(t, [1, 1.7, 2.4, 3.1, 3.8, at[1] + 0.5, at[1] + 1.4], [1, 2, 3, 4, 5, 6, 8, 12]), shown = { 1: 1, 2: 5, 3: 10, 4: 15, 5: 20, 6: 25, 8: 35, 12: 50 }[n];
    const p = keep(`iter ${n}`, () => learnPart(a, n));
    g.slider('学習回数', shown / 100, `${shown} 回`);
    g.pic('パレット', p.image, 160, 240, 400); g.grid(160, 240, 400, 400, 14, 14, '#ffffff33', 1);
    g.arrow(590, 440, 680, 440);
    g.pic('描いた絵', colored(a, `iter ${n}`, p, SPOT, 0.35).image, 710, 240, 400);
  },
  c: 'この例では、10 回だと 1.1 dB 下がり、100 回に増やしても変わりませんでした。', compare: [['10 回', '55,944 B', '24.1 dB'], ['50 回 (既定)', '55,944 B', '25.2 dB'], ['100 回', '55,852 B', '25.2 dB']],
  k: 'ふだんは、50 回のままで十分です。',
  good: '多いほど色の並びが安定して、画質が上がりやすくなります。', bad: '多いほど、ビルドに時間がかかります。', when: '色の多い絵を、丁寧に仕上げたいときに上げる。',
});
/** 学習の途中 (同じ始まりから n 回だけ進めたもの)。広げる幅は、最後まで学習するときの途中の値にする。 */
const learnPart = (a, n) => learn(a, { rounds: n, sigma: n >= 12 ? 0.6 : (14 / 2.2) * (0.6 / (14 / 2.2)) ** ((n - 1) / 11) });

const somSamples = topic('somSamples', group, '学習に使うピクセル数', '40,000', {
  f: ['絵の中から、学習に使う画素を、いくつ選ぶかです。', '少ないと、小さな飾りのような、まれな色を選びそこねることがあります。'],
  paint(g, t, at, a) {
    const few = 40, many = 900;
    [[few, 100, '少ない'], [many, 700, '多い']].forEach(([n, x, name], i) => {
      const p = learn(a, { samples: n }), S = 300;
      g.alpha(rise(t, 0.2 + i * 0.8), () => {
        g.text(name, x + 230, 130, { align: 'center' });
        g.img(jacketCut(a, 1, [0, 0.08, 0.84], 240), x, 160, S, S, { smooth: true });
        for (let k = 0; k < Math.min(n, 400); k++) g.rect(x + noise(k, 1, 1) * S - 2, 160 + noise(k, 2, 1) * S - 2, 5, 5, '#ffe14a');
        g.img(p.image, x + S + 20, 160, 140);
        g.text('パレット', x + S + 90, 324, { size: 24, align: 'center' });
      });
      g.alpha(rise(t, at[1] + 0.3 + i * 0.4), () => { g.img(colored(a, `samples ${n}`, p, SPOT, 0).image, x + 80, 480, 190); g.text(i ? '色が合う' : '色がずれる', x + 300, 575, { size: 28, color: i ? C.good : C.accent }); });
    });
  },
  c: 'この例では、差は、ほとんどありませんでした。', compare: [['5,000', '55,944 B', '24.8 dB'], ['40,000 (既定)', '55,944 B', '24.9 dB'], ['200,000', '55,852 B', '24.7 dB']],
  k: 'ふだんは、さわらなくて構いません。',
  good: '多いほど、まれな色まで正確に学習できます。', bad: '多いほど、ビルドに時間がかかります。', when: '大きな絵で、小さな飾りの色がおかしいときに上げる。',
});

/** インデックスの 1 列の値。細かなでこぼこを、n 回ならす。差が edge より大きい境目は残す。 */
const profile = (n, force = 0.25, edge = 0.24) => keep(`profile ${n} ${force} ${edge}`, () => {
  let v = Array.from({ length: 96 }, (_, i) => (i < 40 ? 0.25 + i * 0.004 : i < 48 ? 0.8 : 0.45 + (i - 48) * 0.004) + (noise(i, 0, 3) - 0.5) * 0.13);
  for (let k = 0; k < n; k++) v = v.map((x, i) => { const near = [v[i - 1], v[i + 1]].filter((q) => q != null && Math.abs(q - x) < edge); return near.length ? mix(x, near.reduce((s, q) => s + q, 0) / near.length, force) : x; });
  return v;
});
function mapView(g, v, name) {
  const wide = keep(`map ${name}`, () => make(96, 16, (x, y) => { const q = clamp(v[x] + (noise(x, y, 8) - 0.5) * 0.02); return [q * 255, q * 255, q * 255]; }));
  g.img(wide, 120, 250, 1040, 110); g.text('マップ', 104, 306, { size: 24, align: 'right' });
  g.img(keep(`packed map ${name}`, () => squeeze(wide, 8, 3)), 120, 376, 1040, 110); g.text('圧縮後', 104, 432, { size: 24, align: 'right' });
  g.line([[120, 670], [1160, 670]], C.line, 3);
  g.line(v.map((q, i) => [125 + i * 10.9, 670 - q * 170]), C.accent, 4);
  g.text('値', 104, 590, { size: 24, align: 'right' });
}
const smoothness = topic('smoothness', group, 'マップのなめらかさ', '0.0001', {
  f: ['インデックス (マップ) の、となり合う値を、どれくらいそろえるかです。', 'でこぼこが減ると、圧縮で崩れにくくなります。', 'そろえすぎると、細かい色の違いが、ぼやけてしまいます。'],
  paint(g, t, at) {
    const i = step(t, [at[1] + 0.6, at[2] + 0.6], [0, 1, 2]);
    g.slider('そろえる強さ', [0, 0.45, 1][i], ['0', '0.0001', '0.01'][i]);
    mapView(g, [profile(0), profile(12, 0.3), profile(50, 0.8, 9)][i], `s${i}`);
  },
  c: 'この例では、差は、ほとんどありませんでした。', compare: [['0', '12,864 B', '30.4 dB'], ['0.0001 (既定)', '12,864 B', '30.2 dB'], ['0.01', '14,248 B', '30.6 dB']],
  k: 'ふだんは、さわらなくて構いません。',
  good: '大きくすると、圧縮でマップが崩れにくくなります。', bad: '大きくしすぎると、細かい色の違いが、ぼやけます。', when: 'グラデーションがざらつくときに、少し上げる。',
});
const smoothIterations = topic('smoothIterations', group, 'なめらかにする回数', '30 回', {
  f: ['マップやパレットをなめらかにする計算を、何回くり返すかです。', '１回では、となりにしか伝わりません。くり返すほど、遠くまでなめらかになります。'],
  paint(g, t, at) {
    const n = Math.round(slide(t, [0.8, at[1] + 0.6], [0, 4, 30], 2.2));
    g.slider('回数', n / 100, `${n} 回`);
    mapView(g, profile(n, 0.2), `i${n}`);
  },
  c: 'この例では、差は、ほとんどありませんでした。', compare: [['0 回', '12,864 B', '30.4 dB'], ['30 回 (既定)', '12,864 B', '30.2 dB'], ['100 回', '12,864 B', '30.3 dB']],
  k: 'ふだんは、さわらなくて構いません。',
  good: '多いほど、なめらかさが、しっかり行き渡ります。', bad: '多いほど、ビルドに時間がかかります。', when: '「マップのなめらかさ」を上げても、ざらつきが残るときに増やす。',
});

/** 使っているマスと、使っていないマスのあるパレット。w = となりとそろえる強さ。 */
const holes = (w) => keep(`holes ${w}`, () => {
  const N = 12, used = (x, y) => noise(x, y, 21) > 0.42, truth = (x, y) => shade(blend(blend(rgb('#a5313c'), rgb('#e8b45c'), x / 11), blend(rgb('#23485e'), rgb('#7fc0b8'), x / 11), y / 11), (noise(x, y, 5) - 0.5) * 36);
  let v = Array.from({ length: N * N }, (_, i) => { const x = i % N, y = Math.floor(i / N); return used(x, y) ? truth(x, y) : [noise(x, y, 1) * 255, noise(x, y, 2) * 255, noise(x, y, 3) * 255]; });
  if (w) for (let k = 0; k < 60; k++) v = v.map((c, i) => {
    const x = i % N, y = Math.floor(i / N), near = [[x + 1, y], [x - 1, y], [x, y + 1], [x, y - 1]].filter(([p, q]) => p >= 0 && q >= 0 && p < N && q < N).map(([p, q]) => v[q * N + p]);
    const m = near.reduce((s, p) => s.map((z, n) => z + p[n] / near.length), [0, 0, 0]);
    return used(x, y) ? blend(truth(x, y), m, w) : m;
  });
  return { image: make(N, N, (x, y) => v[y * N + x]), used };
});
const paletteSmoothness = topic('paletteSmoothness', group, 'パレットのなめらかさ', '0.001', {
  f: ['パレットの、となり合うマスの色を、どれくらいそろえるかです。', '使われていないマス (点の箇所) も、まわりの色でうまるので、ずれても目立ちません。', '大きくしすぎると、使っているマスの色まで混ざって、色がずれます。'],
  paint(g, t, at) {
    const i = step(t, [at[1] + 0.6, at[2] + 0.6], [0, 1, 2]), { image, used } = holes([0, 0.02, 0.6][i]), S = 440;
    g.slider('そろえる強さ', [0, 0.45, 1][i], ['0', '0.001', '0.1'][i]);
    g.pic('パレット', image, 160, 230, S);
    for (let y = 0; y < 12; y++) for (let x = 0; x < 12; x++) if (!used(x, y)) g.dot(160 + (x + 0.5) * S / 12, 230 + (y + 0.5) * S / 12, 4, '#fff', null);
    const p = reader(image), q = reader(holes(0).image);
    g.pic('読む位置がずれたときの色', keep(`slip ${i}`, () => make(48, 48, (x, y) => {
      let u = Math.floor(x / 4), v = Math.floor(y / 4);
      if (!used(u, v)) { for (const [a, b] of [[1, 0], [-1, 0], [0, 1], [0, -1], [1, 1]]) if (used(u + a, v + b) && u + a >= 0 && u + a < 12 && v + b >= 0 && v + b < 12) { u += a; v += b; break; } }
      if (noise(x, y, 31) < 0.16) { u = clamp(u + (noise(x, y, 32) > 0.5 ? 1 : -1), 0, 11); return p(u, v); }
      return i < 2 ? q(u, v) : p(u, v);
    })), 700, 230, S);
  },
  c: 'この例では、差は 0.6 dB ほどでした。', compare: [['0', '12,864 B', '29.5 dB'], ['0.001 (既定)', '12,864 B', '29.8 dB'], ['0.1', '12,864 B', '30.1 dB']],
  k: 'ふだんは、さわらなくて構いません。',
  good: '大きくすると、使われていないマスの色が自然になり、ずれたときのノイズが目立ちません。', bad: '大きくしすぎると、色が正確に再現されにくくなります。', when: '変な色の点が出るときに少し上げる。色がくすんだら下げる。',
});

const seedTries = topic('seedTries', group, '種を試す数', '3', {
  f: ['学習は、始め方の「運」で、結果が少し変わります。', 'そこで、始め方を変えて何通りか作り、元画像に一番近いものを使います。', '最初の 2 つがほとんど同じなら、残りは試さずに終わります。'],
  paint(g, t, at, a) {
    const cases = [1, 2, 3].map((seed) => [`${seed} 通り目`, { seed, rounds: 6 }]);
    const scores = cases.map(([, o]) => colored(a, JSON.stringify(o), learn(a, o), SPOT, 0.35).error), best = scores.indexOf(Math.min(...scores));
    compare(g, t, a, cases, { late: 1.6, pick: t > at[1] + 1.4 ? best : -1 });
    if (t > at[1] + 1.4) g.text('一番近い', 640 + (best - 1) * 400 - 15, 698, { align: 'center', size: 24, color: C.good });
  },
  k: 'ふだんは 3 のままにします。4 より増やしても、あまり良くなりません。',
  good: '運の悪い並び方を引いたときの、画質の落ち込みを防げます。', bad: '１つ試すごとに、ビルドが約１秒延びます。', when: '早く試したいときだけ 1 に。色の少ない絵や、グラデーションの絵で効く。',
});

const seed = topic('seed', group, '乱数の種', '1', {
  f: ['学習の始め方を決める番号です。同じ番号なら、毎回同じ結果になります。', '番号を変えると、パレットの並び方が変わって、画質も少し変わります。'],
  paint(g, t, at, a) { compare(g, t, a, [['種 1', { seed: 1 }], ['種 2', { seed: 2 }], ['種 3', { seed: 3 }]], { late: 1.2 }); },
  c: 'この例では、種によって、画質が 0.8 dB ほど違いました。', compare: [['1 (既定)', '55,944 B', '24.9 dB'], ['2', '56,312 B', '25.5 dB'], ['3', '55,144 B', '24.7 dB']],
  k: '結果がいまひとつのときに、番号を変えて作り直してみましょう。',
  good: '番号を変えるだけで、少し良くなることがあります。', bad: '作り直すと、見た目がわずかに変わることがあります。どの番号が良いかは、絵によります。', when: '「種を試す数」が 1 のときや、ほかの設定を決めたあとの仕上げに。',
});

export default [paletteRefinePasses, somContrastWeight, somBlendSamples, somFinalSigma, somIterations, somSamples, smoothness, smoothIterations, paletteSmoothness, seedTries, seed];
