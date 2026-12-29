// 「区画ごとの解像度」「色違いごとに形が違う部分」の項目。
import { rise, glide, mix, clamp } from '../player/motion.js';
import { topic } from '../parts/item.js';
import { C, blend, css, keep, make, noise, reader, resize, rgb, shade, slide, squeeze, step } from '../parts/figure.js';
import { face, jacketCut } from '../parts/samples.js';

const area = '区画ごとの解像度', own = '色違いごとに形が違う部分';

/** 顔の絵の、ブロック (8 画素四方) ごとの色の差。 */
const faceBlocks = () => keep('face blocks', () => {
  const p = reader(face(96)), out = [];
  for (let y = 0; y < 96; y += 8) for (let x = 0; x < 96; x += 8) {
    let lo = 999, hi = -1, solid = 0;
    for (let j = 0; j < 8; j++) for (let i = 0; i < 8; i++) { const q = p(x + i, y + j), l = q[0] * 0.3 + q[1] * 0.6 + q[2] * 0.1 + (q[3] ? 0 : 300); lo = Math.min(lo, l); hi = Math.max(hi, l); solid += q[3] ? 1 : 0; }
    if (solid) out.push({ x, y, gap: hi - lo });
  }
  return out;
});
const shrinkSimpleAreas = topic('shrinkSimpleAreas', area, '単純な箇所を縮小記録', 'オン', {
  f: ['単色やなめらかな箇所だけを、小さく縮めて記録する設定です。', '赤い枠が、縮めても見た目の変わらない箇所です。小さくして入れ、描くときに引き伸ばします。', '目や輪郭のような細かい箇所は、縮めずに、そのまま記録します。'],
  paint(g, t, at) {
    const S = 480, k = S / 96, p = glide(t, at[1] + 1.4, 1.2), img = face(96);
    g.pic('元の絵', img, 90, 180, S); g.text('記録する大きさ', 910, 154, { size: 26, align: 'center' });
    g.checker(670, 180, S, S);
    faceBlocks().forEach((b) => {
      const flat = b.gap < 14, s = flat ? mix(8, 3, p) : 8;
      g.img(img, 670 + (b.x + (8 - s) / 2) * k, 180 + (b.y + (8 - s) / 2) * k, s * k, s * k, { src: [b.x, b.y, 8, 8] });
      g.alpha(flat ? rise(t, at[1] + 0.2) : 0, () => { g.box(90 + b.x * k + 1.5, 180 + b.y * k + 1.5, 8 * k - 3, 8 * k - 3, C.shrunk, 3); g.box(670 + (b.x + (8 - s) / 2) * k, 180 + (b.y + (8 - s) / 2) * k, s * k, s * k, C.shrunk, 2); });
    });
  },
  c: 'この例では、容量が約１割減りました。平らな箇所では、圧縮の乱れも減っています。', compare: [['オフ', '30,572 B', '35.3 dB'], ['オン (既定)', '27,052 B', '57.5 dB']],
  k: 'ふだんはオンのままで構いません。',
  good: 'ベタ塗りの多い絵ほど、容量とメモリが減ります。描く負荷は変わりません。', bad: '縮めた箇所は、許した範囲で少しぼやけます。「詰めない」と「Full Rect」では使えません。', when: 'どうしても、ぼやけや段差が気になるときだけオフ。まずは「許容色変化量」を下げてみる。',
});

/** 縮める段階ごとの、引き伸ばしたときの差 (ΔE) の見本。 */
const LEVELS = [[16, 0], [8, 0.8], [4, 1.8], [2, 6], [1, 20]];
const ramp = () => keep('ramp', () => make(16, 16, (x, y) => blend(rgb('#6d9fc6'), rgb('#e8cfa8'), clamp((x + y * 0.5) / 22)))) ;
const shrinkDeltaE = topic('shrinkDeltaE', area, '許容色変化量 (ΔE)', 'ΔE 2', {
  f: ['縮小記録で、引き伸ばしたときに、色がどれだけ変わってもよいかの基準です。', 'どの画素の色も、この値より変わらない中で、一番小さい大きさを選びます。', '大きくするほど、もっと縮められますが、ぼやけや段差が見えやすくなります。'],
  paint(g, t, at) {
    const v = slide(t, [at[2] + 0.6], [2, 22], 2.4), pick = LEVELS.reduce((b, [, d], i) => (d <= v ? i : b), 0);
    g.slider('許す差', v / 25, `ΔE ${v.toFixed(0)}`);
    LEVELS.forEach(([n, d], i) => {
      const x = 40 + i * 245, small = resize(ramp(), n);
      g.alpha(rise(t, 0.2 + i * 0.2), () => {
        g.text(`${n} × ${n}`, x + 110, 218, { align: 'center', size: 26 });
        g.img(small, x + 110 - n * 4, 312 - n * 4, n * 8);
        g.arrow(x + 110, 384, x + 110, 420);
        g.img(small, x, 428, 220, 150, { smooth: true });
        g.text(i ? `差 ${d}` : '元のまま', x + 110, 610, { align: 'center', size: 26, color: d <= v ? C.good : C.accent });
        if (i === pick && t > at[1] + 0.6) g.box(x - 6, 190, 232, 450, C.shrunk, 6);
      });
    });
  },
  c: 'この例では、25 まで上げても、減ったのは約８％で、ぼやけが目立ちました。', compare: [['ΔE 0', '30,572 B', '36.3 dB'], ['ΔE 3', '27,052 B', '57.5 dB'], ['ΔE 25', '24,964 B', '33.9 dB']],
  k: 'なだらかな箇所に段差が見えたら、1 くらいに下げてみましょう。',
  good: '大きくすると、多くの箇所を小さく記録できて、容量が減ります。', bad: '大きくすると、なだらかな箇所の段差やぼやけが、見えやすくなります。', when: '段差が見えたら下げる。塗りの単純な絵で、もっと減らしたいなら上げる。',
});

/** 色の段の付いたグラデーション。w = 段の太さ。 */
const banded = (w) => keep(`band ${w}`, () => make(96, 20, (x) => { const u = w ? (Math.floor(x / w) + 0.5) * w : x; return blend(rgb('#5f7fbd'), rgb('#f0b48f'), u / 96); }));
const shrinkMaxInfo = topic('shrinkMaxInfo', area, '縮小しない情報量', '4', {
  f: ['縮小記録から外す箇所を、「色がどれだけ動いているか」で決める基準です。', 'グラデーションを縮めると、圧縮でできた色の段が太く伸びて、目立つことがあります。', '下げるほど、グラデーションを縮めなくなって、段が目立ちにくくなります。'],
  paint(g, t, at) {
    const v = slide(t, [at[2] + 0.6], [10, 4], 1.8);
    g.slider('縮小しない情報量', v / 10, v > 9.8 ? '10 (見ない)' : v.toFixed(0));
    [['ほぼ単色', 0.4, 190], ['ゆるいグラデーション', 2.6, 350], ['はっきりしたグラデーション', 6.5, 510]].forEach(([name, info, y], i) => {
      const small = info <= v;
      const c = i === 0 ? keep('flat band', () => make(96, 20, () => rgb('#8fa9cf'))) : i === 1 ? keep(`soft ${small}`, () => make(96, 20, (x) => blend(rgb('#8fa9cf'), rgb('#a9b9cf'), (small ? (Math.floor(x / 24) + 0.5) * 24 : x) / 96))) : banded(small && t > at[1] ? 12 : 2);
      g.alpha(rise(t, 0.2 + i * 0.3), () => {
        g.text(`${name} (情報量 ${info})`, 60, y + 18, { size: 26 });
        g.img(c, 60, y + 42, 860, 92);
        g.text(small ? '縮小する' : '縮小しない', 960, y + 90, { color: small ? C.shrunk : C.good });
      });
    });
  },
  k: '空や肌の広いグラデーションに段が見えたら、下げてください。',
  good: '小さくすると、グラデーションの段や、まわりとの境目が、目立たなくなります。', bad: '小さくするほど縮める箇所が減って、容量が増えます。', when: '段が見えたら 2 くらいに下げる。0 では完全な単色だけ、10 では情報量を見ずに縮める。',
});

/** 細かい柄を、そのままの大きさ・2 倍の大きさで圧縮したときの見え方 (簡単な計算)。 */
const detailAt = (a, spot, scale) => keep(`detail ${spot} ${scale}`, () => {
  const src = jacketCut(a, 3, spot, 48);
  return scale === 0 ? src : resize(squeeze(resize(src, 48 * scale), 8, 3), 48);
});
const magnifyComplexAreas = topic('magnifyComplexAreas', area, '複雑な箇所を拡大記録', 'オン', {
  f: ['細かい模様や文字のような、圧縮で崩れやすい箇所を、大きくして記録する設定です。', '圧縮は、決まった大きさのブロックごとに行うので、細かい柄ほど崩れます。', '先に大きくしておくと、同じブロックに入る柄が減って、崩れにくくなります。', '一度作って崩れを測り、よく直る箇所だけを選びます。その分、少し容量が増えます。'],
  paint(g, t, at, a) {
    const spot = [0.44, 0.4, 0.13], src = detailAt(a, spot, 0), show = rise(t, at[1] + 0.2), two = rise(t, at[2] + 0.2);
    g.pic('元の柄', src, 40, 280, 300);
    g.alpha(show, () => { g.text('そのまま圧縮', 520, 150, { align: 'center' }); g.img(src, 455, 180, 130); g.grid(455, 180, 130, 130, 3, 3, C.ink, 2.5); g.arrow(605, 245, 690, 245); g.img(detailAt(a, spot, 1), 710, 150, 220); g.text('崩れる', 960, 260, { color: C.accent }); });
    g.alpha(two, () => { g.text('大きくして圧縮', 520, 400, { align: 'center', color: C.magnified }); g.img(src, 390, 425, 260); g.grid(390, 425, 260, 260, 6, 6, C.ink, 2.5); g.box(390, 425, 260, 260, C.magnified, 5); g.arrow(660, 555, 700, 555); g.img(detailAt(a, spot, 2), 710, 430, 220); g.text('崩れにくい', 960, 540, { color: C.good }); });
  },
  c: 'この例では、容量が約４％増えて、細かい箇所の崩れが減りました。', compare: [['オフ', '53,784 B', '24.6 dB'], ['オン (既定)', '55,944 B', '24.9 dB']],
  k: '文字や細かい模様を守りたいなら、オンのままにします。',
  good: '細かい模様・文字・輪郭の多い箇所が、きれいになります。', bad: '大きくした箇所の容量が増えます (縦横２倍で４倍)。何度か作るので、ビルドも延びます。', when: '容量やビルドの速さを優先するときは、オフ。',
});

const GAINS = [0.31, 0.16, 0.09, 0.052, 0.034, 0.024, 0.017, 0.013, 0.008, 0.004];
const magnifyLambda = topic('magnifyLambda', area, '拡大記録の基準', '0.02', {
  f: ['どれくらい効果があれば拡大記録にするか、の線引きです。', 'ブロックごとに、「直る崩れの量」を「増える容量」で割った、お得さを比べます。', '小さくするほど、少しの崩れでも拡大します。大きくすると、ひどい箇所だけになります。'],
  paint(g, t, at) {
    const v = Math.exp(slide(t, [at[2] + 0.6, at[2] + 2.8], [0.02, 0.01, 0.2].map(Math.log), 1.2)), H = (q) => (Math.log(q / 0.003) / Math.log(0.4 / 0.003)) * 370;
    g.slider('基準', (Math.log(v) - Math.log(0.01)) / Math.log(20), v.toFixed(v < 0.05 ? 3 : 2).replace(/0$/, ''));
    GAINS.forEach((q, i) => { const on = q >= v, h = H(q) * rise(t, 0.2 + i * 0.08); g.rect(170 + i * 100, 620 - h, 70, h, on ? C.magnified : '#c3c7d6'); });
    g.line([[150, 620], [1190, 620]], C.ink, 3);
    const y = 620 - H(v); g.line([[150, y], [1190, y]], C.accent, 5);
    g.text('お得さ', 136, 250, { size: 26, align: 'right' });
    g.text('ひどく崩れるブロック', 170, 656, { size: 24, color: C.soft }); g.text('ほとんど崩れないブロック', 1190, 656, { size: 24, color: C.soft, align: 'right' });
    g.text(`拡大するブロック: ${GAINS.filter((q) => q >= v).length} / ${GAINS.length}`, 860, 250, { color: C.magnified });
  },
  c: 'この例では、0.01 で容量が約 16 % 増え、0.2 では約４％減りました。', compare: [['0.01', '65,028 B', '25.1 dB'], ['0.02 (既定)', '55,944 B', '25.2 dB'], ['0.2', '53,784 B', '24.7 dB']],
  k: '線のにじみが気になれば 0.01、容量を優先するなら 0.05 くらいにします。',
  good: '小さくするほど、多くの箇所を拡大して、細部がきれいになります。', bad: '小さくするほど、容量が増えます。', when: '細かい箇所の崩れがまだ見えるなら下げる。容量を減らしたいなら 0.05 以上に上げる。',
});

const weave = (d) => keep(`weave ${d}`, () => make(24, 24, (x, y) => shade(rgb('#b98d6a'), ((x + y) % 4 < 2 ? 1 : -1) * d * 3.4)));
const magnifyPattern = topic('magnifyPattern', area, '繊細な模様を拡大記録', '50', {
  f: ['織り目や格子のような、１、2 画素ごとの細かい模様を見つけて、拡大記録する設定です。', 'こうした模様は、圧縮や縮小で、ある箇所とない箇所のまだらになりやすいためです。', '値を上げるほど、明暗の差がわずかな、うすい模様まで対象にします。'],
  paint(g, t, at) {
    const v = slide(t, [at[2] + 0.6], [50, 100], 2.2), limit = 4 * 2 ** ((50 - v) / 25);
    g.slider('拾う度合い', v / 100, `${v.toFixed(0)} (明暗差 ${limit.toFixed(1)} % から)`);
    [6, 2.4, 1.2].forEach((d, i) => {
      const x = 80 + i * 390, on = d >= limit, src = weave(d);
      g.pic(`明暗差 ${d} % の織り目`, on || t < at[1] ? src : keep(`mud ${d}`, () => make(24, 24, (px, py) => blend(rgb('#b98d6a'), reader(src)(px, py).slice(0, 3), noise(px >> 3, py >> 3, 4) > 0.5 ? 0.9 : 0.1))), x, 260, 320);
      g.box(x - 3, 257, 326, 326, on ? C.magnified : '#c3c7d6', 7);
      g.alpha(rise(t, at[1]), () => g.text(on ? '拡大して残す' : 'まだらになりやすい', x + 160, 622, { align: 'center', color: on ? C.magnified : C.soft }));
    });
    g.text('※明暗の差を強めています', 40, 698, { size: 20, color: C.soft, weight: 400 });
  },
  c: 'この例では、容量が約 12 % 増えて、つぶれていた織り目が残りました。', compare: [['0 (しない)', '27,641 B', '17.7 dB'], ['50 (既定)', '30,853 B', '18.0 dB'], ['100', '30,429 B', '18.1 dB']],
  k: '布や網目の模様が、まだらに消えたときに上げます。',
  good: '模様がつぶれたり、ある箇所とない箇所ができたりするのを防ぎます。', bad: '大きくしすぎると、布や木目のざらつきまで拡大して、容量が増えます。', when: 'うすい織り目が消えたら 75 へ。ざらつきまで拡大されたら 25 へ。0 で「しない」。',
});

const magnifyMode = topic('magnifyMode', area, '倍率の決め方', 'ブロック基準', {
  f: ['拡大記録するときに、何倍にするかの決め方です。', 'ブロック基準は、圧縮のブロックに、ちょうど収まる大きさにします。無駄が出ません。', '容量優先は、縮小率を下げた分だけを元に戻します。増える容量を抑えられます。'],
  paint(g, t, at, a) {
    [['ブロック基準', 22, at[1]], ['容量優先', 17.8, at[2]]].forEach(([name, n, when], i) => {
      const x = 130 + i * 600, S = 400, k = S / 24, y = 200, p = glide(t, when + 0.4, 1), w = mix(16, n, p) * k;
      g.alpha(i ? rise(t, at[2]) : 1, () => {
        g.text(name, x + S / 2, 150, { align: 'center' });
        g.rect(x, y, S, S, '#eceef4');
        g.rect(x, y, w + 2 * k, w + 2 * k, '#c9b38a'); // のりしろ
        g.img(jacketCut(a, 3, [0.6, 0.31, 0.1], 24), x + k, y + k, w, w);
        for (let q = 0; q <= 3; q++) { g.line([[x + (q * S) / 3, y], [x + (q * S) / 3, y + S]], C.ink, 3); g.line([[x, y + (q * S) / 3], [x + S, y + (q * S) / 3]], C.ink, 3); }
        g.text(`${mix(1, n / 16, p).toFixed(2)} 倍`, x + S / 2, 634, { align: 'center', color: C.magnified });
      });
    });
    g.text('マス = 圧縮のブロック', 1262, 640, { size: 22, align: 'right', color: C.soft });
  },
  c: '縮小率を下げた絵の例です。この例では、2 つの差は、ほとんどありませんでした。', compare: [['拡大記録なし', '20,752 B', '18.9 dB'], ['ブロック基準 (既定)', '28,152 B', '20.1 dB'], ['容量優先', '28,060 B', '20.3 dB']],
  k: '縮小率が 1 のときは、どちらを選んでも同じです。',
  good: 'ブロック基準は無駄が出ません。容量優先は、縮小で失った細かさだけを取り戻せます。', bad: 'ブロック基準は、容量優先より大きくなります。容量優先は、圧縮の崩れがあまり減りません。', when: '縮小率を 1 より下げていて、容量を抑えたいときに「容量優先」。',
});

const seamBlend = topic('seamBlend', area, '解像度の境目をなじませる度合い (%)', '100 %', {
  f: ['くっきりした箇所と、縮小してぼやけた箇所の境目を、なじませる度合いです。', '0 だと、細かさが急に変わって、四角い境目が見えることがあります。', '上げると、くっきりした側を、境目に近いほど少しずつ、ぼかします。'],
  paint(g, t, at) {
    const v = Math.round(slide(t, [at[2] + 0.4], [0, 100], 2) / 10) * 10;
    g.slider('なじませる度合い', v / 100, `${v} %`);
    const W = 96, tex = (x, y) => (noise(x, y, 6) - 0.5) * 26;
    const pic = keep(`sb ${v}`, () => make(W, 34, (x, y) => {
      const base = blend(rgb('#8fb6a0'), rgb('#b9d2b0'), y / 34); if (x >= 48) return base;
      const d = 48 - x, w = v / 100 * clamp(1 - d / 30);
      let soft = 0; for (let j = -1; j <= 1; j++) for (let i = -1; i <= 1; i++) soft += tex(x + i, y + j) / 9;
      return shade(base, mix(tex(x, y), soft * (1 - w * 0.9), w));
    }));
    g.img(pic, 80, 230, 1120, 390);
    g.text('ふつうのブロック (くっきり)', 360, 200, { size: 26, align: 'center' }); g.text('縮小したブロック (なめらか)', 920, 200, { size: 26, align: 'center', color: C.shrunk });
    g.alpha(rise(t, at[1] + 0.2) * (1 - 0.6 * rise(t, at[2] + 2)), () => g.line([[640, 218], [640, 632]], C.accent, 4));
  },
  c: 'この例では、上げるほど、画質の数字は少し下がりました。', compare: [['0 %', '12,864 B', '30.8 dB'], ['50 %', '14,248 B', '30.4 dB'], ['100 % (既定)', '12,864 B', '30.2 dB']],
  k: '見た目の自然さを優先するなら、100 のままにします。',
  good: '解像度が切り替わる段差が、目立たなくなります。線や輪郭は、にじみません。', bad: '境目の近くが少しなだらかになり、画質の数字は少し下がります。', when: '質感をできるだけ残したいときに下げる。',
});

const sameSpotDeltaE = topic('sameSpotDeltaE', own, '同一箇所の許容誤差 (ΔE)', 'ΔE 5', {
  f: ['色違いの同じ場所を、共通のブロックで描くか、その色だけの専用にするかの基準です。', '共通のブロックで描いた色と、本当の色との差が、この値以下なら、共通のままにします。', '上げると専用のブロックが減りますが、うすい違いは、ほかの色違いに寄って見えます。'],
  paint(g, t, at, a) {
    const v = slide(t, [at[2] + 0.6], [5, 24], 2);
    g.slider('許す差', v / 30, `ΔE ${v.toFixed(0)}`);
    const base = (k, kind) => keep(`same ${k} ${kind}`, () => make(20, 20, (x, y) => {
      const col = k ? '#2f7f8c' : '#a5653a', d = Math.hypot(x - 10, y - 10), c = shade(rgb(col), (x + y) - 20);
      if (kind === 0) return k && Math.abs(x - y) < 1 ? shade(c, 9) : c;
      if (kind === 1) return k && d < 6 ? shade(c, -30) : c;
      return k && d < 6 ? rgb('#f0c14b') : c;
    }));
    [['ふちのにじみ', 3], ['うすい影', 16], ['星の模様', 60]].forEach(([name, d], i) => {
      const x = 70 + i * 410, ok = d <= v, show = rise(t, at[1] + 0.2 + i * 0.4);
      g.alpha(rise(t, 0.2 + i * 0.3), () => {
        g.text(`${name} (差 ${d})`, x + 160, 206, { align: 'center', size: 26 });
        g.img(base(0, i), x, 236, 150); g.img(ok && i && t > at[2] ? base(1, 9) && keep('same plain', () => make(20, 20, (px, py) => shade(rgb('#2f7f8c'), px + py - 20))) : base(1, i), x + 170, 236, 150);
        g.text('色 1', x + 75, 408, { align: 'center', size: 24, color: C.soft }); g.text('色 2', x + 245, 408, { align: 'center', size: 24, color: C.soft });
      });
      g.alpha(show, () => {
        const n = ok ? 1 : 2;
        for (let q = 0; q < n; q++) { g.rect(x + 160 - n * 55 + q * 110 + 5, 470, 100, 100, ok ? C.source : q ? C.own : C.source); }
        g.text(ok ? '共通の 1 つ' : '色 2 の専用を足す', x + 160, 604, { align: 'center', size: 28, color: ok ? C.source : C.own });
      });
    });
  },
  c: 'この例では、30 に上げると、容量が約３％減りました。', compare: [['ΔE 0', '55,944 B', '25.2 dB'], ['ΔE 5 (既定)', '55,944 B', '25.2 dB'], ['ΔE 30', '54,420 B', '24.8 dB']],
  k: '色違いにほかの色が混ざって見えたら、下げてください。',
  good: '見分けにくい違いで、専用のブロックが増えるのを防ぎます。', bad: '大きくすると、うすい違いが、ほかの色違いの絵に寄って見えることがあります。', when: '専用のブロックが多すぎるときに上げる。色違いだけの影や模様が消えたら下げる。',
});

/** 色違いだけにある部分の見本: 星・うすい染み・ボタン・小さな点の、色の差 (0〜1)。 */
const FW = 72, FH = 36;
const gapAt = (x, y) => {
  const a = Math.atan2(y - 16, x - 17), r = Math.hypot(x - 17, y - 16), star = 8 + 4 * Math.cos(a * 5 + 1.6);
  if (r < star + 1.2) return clamp((star + 1.2 - r) / 2.4) * 0.85;
  if (Math.hypot((x - 55) / 1.5, y - 24) < 6) return 0.14;
  if (Math.hypot(x - 46, y - 8) < 2.6) return 0.55;
  return [[36, 28], [37, 28], [62, 7], [33, 5], [33, 6], [5, 31]].some(([p, q]) => p === x && q === y) ? 0.6 : 0.01;
};
const found = (limit, least, grow) => keep(`found ${limit} ${least} ${grow}`, () => {
  const id = (x, y) => y * FW + x, on = new Uint8Array(FW * FH), seen = new Uint8Array(FW * FH), mask = new Uint8Array(FW * FH), wide = new Uint8Array(FW * FH);
  for (let y = 0; y < FH; y++) for (let x = 0; x < FW; x++) on[id(x, y)] = gapAt(x, y) > limit ? 1 : 0;
  for (let s = 0; s < on.length; s++) {
    if (!on[s] || seen[s]) continue;
    const part = [s]; seen[s] = 1;
    for (let i = 0; i < part.length; i++) { const x = part[i] % FW, y = (part[i] - x) / FW; for (const [u, v] of [[x + 1, y], [x - 1, y], [x, y + 1], [x, y - 1]]) if (u >= 0 && v >= 0 && u < FW && v < FH && on[id(u, v)] && !seen[id(u, v)]) { seen[id(u, v)] = 1; part.push(id(u, v)); } }
    if (part.length >= least) part.forEach((i) => { mask[i] = 1; });
  }
  const blocks = new Set();
  for (let y = 0; y < FH; y++) for (let x = 0; x < FW; x++) {
    let hit = 0;
    for (let j = -grow; j <= grow && !hit; j++) for (let i = -grow; i <= grow; i++) if (x + i >= 0 && x + i < FW && y + j >= 0 && y + j < FH && mask[id(x + i, y + j)]) { hit = 1; break; }
    wide[id(x, y)] = hit; if (hit) blocks.add(`${x - (x % 6)} ${y - (y % 6)}`);
  }
  return { mask, wide, blocks: [...blocks].map((b) => b.split(' ').map(Number)) };
});
const variantPic = () => keep('variant pic', () => make(FW, FH, (x, y) => { const g = gapAt(x, y), c = rgb('#2f7f8c'); return g === 0.6 ? rgb('#9fd0d6') : g === 0.55 ? rgb('#e0a83c') : g === 0.14 ? shade(c, -20) : blend(c, rgb('#f3cf5a'), g / 0.85); }));
function gaps(g, limit, least, grow, reveal) {
  const x = 40, y = 200, { mask, wide, blocks } = found(limit, least, grow), k = 8.2, x2 = 660;
  g.pic('この色違いの絵', variantPic(), x, y + 30, FW * k, FH * k);
  g.alpha(reveal, () => {
    g.text('「違う」とみなした箇所', x2 + (FW * k) / 2, y + 4, { size: 26, align: 'center' });
    g.rect(x2, y + 30, FW * k, FH * k, '#eef0f5');
    for (let i = 0; i < wide.length; i++) if (wide[i]) g.rect(x2 + (i % FW) * k, y + 30 + Math.floor(i / FW) * k, k + 0.4, k + 0.4, mask[i] ? C.own : '#e7a3cf');
    blocks.forEach(([bx, by]) => { g.box(x2 + bx * k, y + 30 + by * k, 6 * k, 6 * k, C.ink, 2.5); g.box(x + bx * k, y + 30 + by * k, 6 * k, 6 * k, '#ffffff', 2.5); });
    g.bar('専用のブロック', blocks.length / 72, `${blocks.length} 個`, { y: 600, color: C.own });
  });
}
const differenceThreshold = topic('differenceThreshold', own, '違いとみなす色の差', '0.3', {
  f: ['その色違いにだけある部分を、色の差で見つけるときの基準です。', 'ほかの色違いから予想した色と、この値より離れた画素を、「違う」とみなします。', '下げると、うすい染みまで拾います。上げると、はっきりした模様だけになります。'],
  paint(g, t, at) {
    const v = step(t, [at[2] + 0.6, at[2] + 2.8], [0.3, 0.1, 0.7]);
    g.slider('色の差', v / 0.9, String(v));
    gaps(g, v, 8, 1, rise(t, at[1] + 0.3));
  },
  c: 'この例では、0.02 にすると専用のブロックが増えて、容量が約２倍になりました。', compare: [['0.02', '110,096 B', '24.3 dB'], ['0.3 (既定)', '55,944 B', '24.5 dB'], ['0.9', '50,612 B', '23.1 dB']],
  k: '色違いだけのうすい模様が消えたときに、少し下げます。',
  good: '小さくすると、うすい違いも正確に残せます。大きくすると、容量が減ります。', bad: '小さくすると専用のブロックが増えます。大きくすると、うすい違いが混ざって見えます。', when: 'うすい模様が、ほかの色と混ざって見えたら下げる。',
});
const differenceMinPixels = topic('differenceMinPixels', own, '小さな差を無視 (px)', '8 px', {
  f: ['「違う」とされた画素のかたまりが、小さすぎるときに、ノイズとみなして無視する基準です。', '1 にすると、１画素の点のためにも、専用のブロックを作ってしまいます。', '上げすぎると、ボタンのような、必要な小さな模様まで無視されます。'],
  paint(g, t, at) {
    const v = step(t, [at[1] + 0.6, at[2] + 0.6], [8, 1, 40]);
    g.slider('無視する大きさ', Math.log2(v) / 8, `${v} px 未満`);
    gaps(g, 0.3, v, 1, rise(t, 0.6));
  },
  c: 'この例では、1 で容量が約 28 % 増え、256 では約 11 % 減りました。', compare: [['1 px', '71,784 B', '24.7 dB'], ['8 px (既定)', '55,944 B', '24.9 dB'], ['256 px', '49,776 B', '24.3 dB']],
  k: 'その色だけの小さな模様が消えたら、下げてください。',
  good: '大きくすると、ノイズのような点で、専用のブロックが作られなくなります。', bad: '大きくしすぎると、ボタンやマークのような小さな模様も無視されます。', when: 'ざらついた絵で専用のブロックが多いときに上げる。小さな模様が消えたら下げる。',
});
const differenceDilate = topic('differenceDilate', own, '差の周りの余白 (px)', '2 px', {
  f: ['見つけた「違う箇所」を、この幅だけ外へ広げます。', 'ふちの、にじんだ部分まで専用のブロックに入るので、境目がきれいになります。', '広げすぎると、専用のブロックが増えて、容量が増えます。'],
  paint(g, t, at) {
    const v = Math.round(slide(t, [at[1] + 0.4, at[2] + 0.4], [0, 2, 8], 1.2));
    g.slider('広げる幅', v / 8, `${v} px`);
    gaps(g, 0.3, 8, v, rise(t, 0.6));
  },
  c: 'この例では、0 で容量が約５％減り、8 では約２％増えました。', compare: [['0 px', '52,964 B', '24.9 dB'], ['2 px (既定)', '55,944 B', '24.9 dB'], ['8 px', '57,264 B', '24.9 dB']],
  k: '模様のふちに、ほかの色のにじみが残るときに、少し上げます。',
  good: 'ふちのにじみまで入って、模様の境目がきれいになります。', bad: '大きくすると、専用のブロックが増えて、容量が増えます。', when: '模様のふちが汚れて見えたら上げる。',
});

export default [shrinkSimpleAreas, shrinkDeltaE, shrinkMaxInfo, magnifyComplexAreas, magnifyLambda, magnifyPattern, magnifyMode, seamBlend, sameSpotDeltaE, differenceThreshold, differenceMinPixels, differenceDilate];
