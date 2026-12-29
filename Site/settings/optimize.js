// 「画像の最適加工」の項目 (はぐれた画素を消す基準は basic.js)。
import { rise, glide, mix, clamp } from '../player/motion.js';
import { topic } from '../parts/item.js';
import { optimizeStrayDeltaE } from './basic.js';
import { C, blend, css, keep, make, noise, reader, rgb, shade, slide } from '../parts/figure.js';
import { jacketCut } from '../parts/samples.js';

const optimize = '画像の最適加工';

/** ざらつきのある塗り・線・グラデーション。cut = ならす強さ (0〜1)。 */
const rough = (cut) => keep(`rough ${cut}`, () => make(56, 36, (x, y) => {
  const n = noise(x, y, 9) - 0.5, line = Math.abs(y - 18 - Math.sin(x / 6) * 5) < 1.1;
  if (line) return rgb('#33222a');
  const weave = x > 38 && y > 20 ? ((x + y) % 4 < 2 ? 13 : -13) : 0; // 差の大きい柄。強くすると消える
  const base = y < 18 + Math.sin(x / 6) * 5 ? blend(rgb('#6fa7cf'), rgb('#b9d6e8'), x / 56) : rgb('#d99a6c');
  return shade(base, n * 34 * Math.max(0, 1 - cut * 2.4) + weave * clamp(1.6 - cut * 1.7));
}));

const optimizeEnabled = topic('optimizeEnabled', optimize, '最適加工を行う', 'オン', {
  f: ['ビルドの最初に、元画像をほんの少しだけ描き直して、圧縮しやすくする設定です。', 'ざらつきや小さな揺れが減ると、ブロックが似てくるので、使い回しや縮小が増えます。', '元の画像ファイルは変えません。オフにしても、下の項目の値は残ります。'],
  paint(g, t, at) {
    const on = t > at[1] + 0.4 && !(t > at[2] + 2.4);
    g.toggle('', on);
    g.pic('元画像', rough(0), 60, 236, 540);
    g.arrow(612, 410, 668, 410);
    g.pic(on ? 'ビルドに使う絵 (描き直した)' : 'ビルドに使う絵 (そのまま)', rough(on ? 0.4 : 0), 680, 236, 540);
    g.text('元のファイルは、そのまま', 330, 626, { align: 'center', size: 26, color: C.soft });
  },
  k: 'ふだんはオンのままにして、質感が消えたと感じたら、下の項目を弱めます。',
  good: 'ノイズや小さな揺れが減り、使い回せる箇所が増えて、容量が減ります。', bad: '細かい質感や、わざと付けたざらつきが、少し失われることがあります。', when: '元画像の画素を、できるだけそのまま残したいときだけオフ。',
});

const optimizeSmoothDeltaE = topic('optimizeSmoothDeltaE', optimize, '似た色をならす (ΔE)', 'ΔE 4', {
  f: ['となりの画素との色の差が、この値くらいまでなら、ノイズとみなして、ならします。', '線や、はっきりした模様は、差が大きいので残ります。', '上げすぎると、布の織り目のような質感まで消えて、のっぺりします。'],
  paint(g, t, at) {
    const v = Math.round(slide(t, [at[0] + 2.4, at[2] + 0.6], [0, 4, 12], 1.6) * 2) / 2;
    g.slider('ならす差', v / 12, `ΔE ${v}`);
    g.pic('元画像', rough(0), 60, 236, 560);
    g.pic('ならした絵', rough(v / 12), 660, 236, 560);
    g.alpha(rise(t, at[2] + 0.4), () => g.box(660 + 390, 436, 170, 158, C.accent, 6));
  },
  c: 'この例では、12 まで上げると、模様の細部が消えて、差が大きくなりました。', compare: [['0', '58,451 B', '25.2 dB'], ['4 (既定)', '58,995 B', '24.9 dB'], ['12', '56,831 B', '22.5 dB']],
  k: 'ざらつきの多い絵では上げ、質感を大事にしたい絵では下げます。',
  good: 'ノイズが消えて、圧縮の乱れが減り、ブロックの使い回しもされやすくなります。', bad: '細かい質感も、ならされます。上げすぎると、のっぺりします。', when: 'ざらついた絵で容量が減らないときに上げる。質感が消えたら下げる。0 で「しない」。',
});

const optimizeFlatDeltaE = topic('optimizeFlatDeltaE', optimize, '平らな箇所を 1 色にそろえる (ΔE)', 'ΔE 0.5', {
  f: ['塗りつぶしの箇所に残った、目に見えないほどの揺れを、１色にそろえます。', 'グラフは、横１列の色の明るさです。揺れが基準より小さい箇所が、まっすぐになります。', '上げすぎると、とても薄いグラデーションまで、段になってしまいます。'],
  paint(g, t, at) {
    const v = slide(t, [at[1] + 1.6, at[2] + 0.6], [0, 0.5, 3], 1.2), N = 90;
    const raw = (i) => (i < 45 ? 0 : (i - 45) * 0.085) + (noise(i, 0, 4) - 0.5) * (i < 45 ? 0.8 : 0.25);
    const val = (i) => { if (i < 45) return v >= 0.4 ? 0 : raw(i); return v > 1.2 ? Math.floor((i - 45) / 15) * 1.27 + 0.6 : raw(i); };
    g.slider('平らとみなす揺れ', v / 3, `ΔE ${v.toFixed(1)}`);
    for (let i = 0; i < N; i++) g.rect(100 + i * 12, 210, 12.5, 130, css(shade(rgb('#c47a5a'), val(i) * 14)));
    g.text('塗りつぶし', 370, 372, { size: 26, align: 'center' });
    g.text('薄いグラデーション', 910, 372, { size: 26, align: 'center' });
    g.alpha(rise(t, at[1]), () => {
      g.line([[100, 660], [1180, 660]], C.line, 3);
      const Y = (d) => 610 - d * 42;
      g.line(Array.from({ length: N }, (_, i) => [106 + i * 12, Y(raw(i))]), '#b9c4da', 4);
      g.line(Array.from({ length: N }, (_, i) => [[100 + i * 12, Y(val(i))], [112 + i * 12, Y(val(i))]]).flat(), C.accent, 5);
      g.text('明るさ', 88, 560, { size: 24, align: 'right', color: C.soft });
    });
    g.text('※色の差を強めています', 40, 698, { size: 20, color: C.soft, weight: 400 });
  },
  k: 'ふだんは既定のままで十分です。薄いグラデーションに段が見えたら、下げてください。',
  good: '塗りつぶしの箇所が、きれいに１色になり、小さく記録できます。', bad: '上げすぎると、薄いグラデーションや狭いグラデーションが、段になって見えます。', when: 'ベタ塗りの絵で容量を減らしたいときに上げる。段が見えたら下げる。0 で「しない」。',
});

/** 左右で少し色の違う絵。even = そろえる度合い。 */
const twins = (limit) => keep(`twins ${limit}`, () => make(64, 40, (x, y) => {
  const left = x < 32, u = left ? x : 63 - x, d = Math.hypot(u - 17, y - 21);
  const part = d < 6 ? 2 : d < 15 ? 1 : 0, colors = ['#e9eef4', '#4a8fb8', '#e2b04a'], gap = [1, 1.8, 5][part];
  const c = rgb(colors[part]), side = left ? 1 : -1;
  return shade(c, gap <= limit ? 0 : side * gap * 3.4);
}));
const optimizeMirrorDeltaE = topic('optimizeMirrorDeltaE', optimize, '線対称の差をそろえる (ΔE)', 'ΔE 2', {
  f: ['左右、または上下が対称な絵で、対になる画素の色を、そろえる設定です。', '差がこの値以下なら、２つの間の色にします。左右が同じになり、使い回しやすくなります。', '差の大きい箇所は、描き分けとみなして、そのまま残します。'],
  paint(g, t, at) {
    const v = slide(t, [at[1] + 0.8], [0, 2], 1.4), pic = twins(Math.round(v * 5) / 5), p = reader(pic);
    g.slider('そろえる差', v / 6, `ΔE ${v.toFixed(1)}`);
    g.img(pic, 320, 210, 640, 400);
    g.line([[640, 200], [640, 620]], '#ffffff', 6); g.line([[640, 200], [640, 620]], C.accent, 3);
    [[17, 9, 270], [17, 21, 420]].forEach(([x, y, top], i) => {
      const l = p(x, y), r = p(63 - x, y), same = Math.abs(l[0] - r[0]) < 1;
      g.dot(325 + x * 10, 215 + y * 10, 9, null, '#fff'); g.dot(955 - x * 10, 215 + y * 10, 9, null, '#fff');
      g.rect(120, top, 70, 70, css(l)); g.rect(1090, top, 70, 70, css(r));
      g.text(same ? '左右が同じ' : '左右で違う', 1125, top + 96, { size: 24, align: 'center', color: same ? C.good : C.accent });
    });
    g.text('※色の差を強めています', 40, 698, { size: 20, color: C.soft, weight: 400 });
  },
  k: '左右対称に描いた服や顔で、あと少し減らしたいときに上げます。',
  good: '反対側のブロックを使い回しやすくなり、容量が減ります。', bad: '上げるほど、左右のわずかな陰影の違いが失われます。', when: '線対称な絵で、使い回しが少ないとき。線対称でない絵では、何もしません。0 で「しない」。',
});

const odd = [[4, 3], [11, 6], [6, 12], [13, 13], [2, 9], [9, 2]];
const optimizeRedrawPixels = topic('optimizeRedrawPixels', optimize, '外れた画素の描き直し (画素)', '3 画素', {
  f: ['ほんの数画素だけ違うせいで、使い回せないブロックを救う設定です。', '違う画素が、この数までなら描き直して、使い回せるようにします。', '上げるほど使い回しは増えますが、小さな点や線の端が、消えやすくなります。'],
  paint(g, t, at) {
    const v = Math.round(slide(t, [at[0] + 1.2, at[2] + 0.6], [0, 3, 8], 0.8));
    g.slider('描き直してよい数', v / 16, `${v} 画素`);
    [[0, 60], [2, 480], [6, 900]].forEach(([n, x], i) => {
      const fixed = n > 0 && v >= n && t > at[1], ok = n === 0 || fixed;
      const pic = keep(`redraw ${fixed ? 0 : n}`, () => make(16, 16, (px, py) => (!fixed && odd.slice(0, n).some(([a, b]) => a === px && b === py) ? rgb('#3b2a4a') : px + py * 0.6 > 17 ? rgb('#d7a24f') : rgb('#7fb39a'))));
      g.pic(['使い回す元', '2 画素だけ違う', '6 画素違う'][i], pic, x, 250, 320);
      g.grid(x, 250, 320, 320, 16, 16, '#ffffff44', 1);
      if (n) g.text(ok ? '→ 使い回せる' : '→ 別に記録', x + 160, 612, { align: 'center', color: ok ? C.good : C.accent });
      if (n && !fixed) odd.slice(0, n).forEach(([a, b]) => g.box(x + a * 20 - 3, 250 + b * 20 - 3, 26, 26, C.accent, 3));
    });
  },
  k: '目のハイライトのような、小さな点が消えたときは、下げてください。',
  good: '縮小や使い回しができるブロックが増えて、容量が減ります。', bad: '上げるほど、小さな点や線の端が消えやすくなります。', when: '容量をもう少し減らしたいときに上げる。小さな点が消えたら下げる。0 で「しない」。',
});

const tile = (key, dot, k = 0) => keep(`tile ${key} ${dot} ${k}`, () => make(24, 24, (x, y) => {
  const c = shade(blend(rgb('#5f9e8a'), rgb('#8cc2ab'), (x + y) / 46), k);
  return dot && Math.hypot(x - 15, y - 9) < 2.4 ? blend(c, rgb('#fff3c4'), dot) : c;
}));
const optimizeSpotDeltaE = topic('optimizeSpotDeltaE', optimize, '共有で現れる点を薄める基準 (ΔE)', 'ΔE 8', {
  f: ['ブロックを使い回すと、元にあった小さな点が、別の場所にも現れることがあります。', 'まわりとの差が、この値以上の点を薄めて、無いはずの点を、目立たなくします。'],
  paint(g, t, at) {
    const v = slide(t, [at[1] + 0.8], [10, 8], 1), weak = Math.round(mix(1, 0.3, glide(t, at[1] + 1, 1.2)) * 10) / 10, y = 260, S = 300;
    g.slider('薄める差', (v - 1) / 9, v > 9.9 ? '10 (しない)' : `ΔE ${v.toFixed(0)}`);
    g.pic('使い回す元 (点がある)', tile('a', weak), 80, y, S);
    g.arrow(400, y + 150, 480, y + 150, { color: C.shared, p: rise(t, 1.2) });
    g.pic('別の場所 (本当は点がない)', tile('b', 0), 490, y, S);
    g.alpha(rise(t, 1.9), () => { g.pic('使い回して描くと', tile('a', weak), 900, y, S); g.box(900 + 150, y + 70, 80, 80, C.accent, 6); });
    g.arrow(810, y + 150, 885, y + 150, { p: rise(t, 1.7) });
    g.alpha(rise(t, at[1] + 1.4), () => g.text('元の側の点も、少し薄くなる', 230, 610, { size: 26, align: 'center', color: C.accent }));
  },
  k: '無いはずの点が見えたら、少しずつ下げてください。',
  good: '使い回しのせいで、無いはずの点が見えるのを防ぎます。', bad: '下げるほど、使い回す元の側の、小さな点や模様も薄くなります。', when: '余計な点が見えたら下げる。元の点が薄いと感じたら上げる。10 で「しない」。',
});

const optimizeSeamDeltaE = topic('optimizeSeamDeltaE', optimize, 'つなぎ目をなじませる基準 (ΔE)', 'ΔE 8', {
  f: ['ブロックを使い回すと、となりとの境目に、色のずれが見えることがあります。', 'ずれがこの値以上の境目で、色を少しずつ変えて、なじませます。'],
  paint(g, t, at) {
    const v = slide(t, [at[1] + 0.8], [10, 6], 1.2), p = Math.round(glide(t, at[1] + 1.2, 1.2) * 20) / 20, D = 26;
    const off = (x) => (x < 32 ? mix(0, (D / 2) * clamp((x - 14) / 18), p) : mix(D, D - (D / 2) * clamp((50 - x) / 18), p));
    g.slider('なじませるずれ', (v - 1) / 9, v > 9.9 ? '10 (しない)' : `ΔE ${v.toFixed(0)}`);
    g.img(keep(`seam ${p}`, () => make(64, 22, (x, y) => shade(blend(rgb('#7f9fce'), rgb('#6f8fc0'), y / 22), off(x)))), 160, 230, 960, 260);
    g.box(163, 233, 474, 254, C.ink, 3); g.box(643, 233, 474, 254, C.shared, 6);
    g.text('となりのブロック', 400, 200, { size: 26, align: 'center' }); g.text('使い回したブロック', 880, 200, { size: 26, align: 'center' });
    g.line(Array.from({ length: 129 }, (_, i) => [160 + i * 7.5, 640 - off(i / 2 - 0.01) * 4]), C.accent, 6);
    g.text('明るさ', 146, 600, { size: 24, align: 'right', color: C.soft });
  },
  k: '四角い継ぎはぎが見えたら、少しずつ下げてください。',
  good: 'ブロックの形をした境目が、見えにくくなります。', bad: '下げるほど、境目のまわりの色が元の絵から変わり、圧縮で縮みにくくなることがあります。', when: '四角い継ぎ目が見えるとき。10 で「しない」。',
});

export default [optimizeEnabled, optimizeSmoothDeltaE, optimizeFlatDeltaE, optimizeMirrorDeltaE, optimizeRedrawPixels, optimizeStrayDeltaE, optimizeSpotDeltaE, optimizeSeamDeltaE];
