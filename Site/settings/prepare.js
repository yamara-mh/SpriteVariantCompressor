// 「画像の前処理」の項目 (透明な外側を切り取るは basic.js)。
import { rise, glide, mix } from '../player/motion.js';
import { topic } from '../parts/item.js';
import { cropToContent } from './basic.js';
import { C, blend, css, keep, make, reader, resize, rgb, slide, step } from '../parts/figure.js';
import { jacketCut } from '../parts/samples.js';

const prepare = '画像の前処理';

const downscale = topic('downscale', prepare, '縮小率', '1', {
  f: ['元画像を、この割合に縮小してから作ります。1 なら、縮小しません。', '0.5 にすると、縦も横も半分になるので、画素の数は４分の１です。', '表示の大きさは変わらないので、その分だけ、ぼやけます。'],
  paint(g, t, at, a) {
    const v = step(t, [at[1] + 0.6, at[2] + 1.8], [1, 0.5, 0.25]), src = jacketCut(a, 3, [0.4, 0.28, 0.28], 120), n = 120 * v;
    g.slider('縮小率', v, String(v));
    g.pic('記録する大きさ', resize(src, n), 90 + 190 * (1 - v), 246 + 190 * (1 - v), 380 * v, 380 * v, { name: { size: v === 1 ? 26 : 22 } });
    g.box(90, 246, 380, 380, C.line, 3);
    g.arrow(510, 436, 630, 436);
    g.pic('描いた絵', resize(src, n), 670, 246, 380, 380, { smooth: true });
    g.text(`画素の数\n${v === 1 ? '100 %' : `約 ${Math.round(v * v * 100)} %`}`, 1150, 410, { align: 'center', size: 28 });
  },
  c: 'この例では、0.5 で容量が約半分になり、画質は約５dB 下がりました。', compare: [['0.25', '9,812 B', '13.9 dB'], ['0.5', '28,152 B', '19.8 dB'], ['1 (既定)', '55,944 B', '24.9 dB']],
  k: '画面に小さくしか映らない絵なら、下げても気づきにくくなります。',
  good: '画素の数が減り、容量もメモリも大きく減ります。', bad: '拡大記録した箇所を除いて、全体がぼやけます。', when: '元画像が、表示する大きさより大きいとき。配布サイズだけなら、先に「RDO」を試す。',
});

/** 細い線と文字のような模様。 */
const lines = () => keep('lines', () => make(64, 64, (x, y) => {
  const on = Math.abs(Math.hypot(x - 22, y - 24) - 15) < 0.8 || Math.abs(y - x * 0.35 - 34) < 0.8 || (x > 42 && x < 58 && y > 8 && y < 26 && (y % 5 === 0 || x === 43 || x === 57)) || (y > 50 && y < 60 && x > 34 && (x + y) % 6 < 2);
  return rgb(on ? '#2a2340' : y > 45 ? '#e8b98d' : '#f5e7d2');
}));
/** やり方ごとに半分にした絵。 */
const halved = (way) => keep(`half ${way}`, () => {
  const p = reader(lines()), avg = (x, y) => [0, 1, 2].map((i) => (p(x, y)[i] + p(x + 1, y)[i] + p(x, y + 1)[i] + p(x + 1, y + 1)[i]) / 4);
  return make(32, 32, (x, y) => {
    if (way === 'near') return p(x * 2, y * 2);
    const c = avg(x * 2, y * 2);
    if (way === 'area') return c;
    const k = way === 'fit' ? 0.9 : 0.45, around = [[-2, 0], [2, 0], [0, -2], [0, 2]].map(([i, j]) => avg(x * 2 + i, y * 2 + j));
    return c.map((v, i) => Math.min(255, Math.max(0, v + (v - around.reduce((s, q) => s + q[i] / 4, 0)) * k)));
  });
});
const downscaleMethod = topic('downscaleMethod', prepare, '縮小のしかた', '復元に合わせて強調', {
  f: ['縮小率を下げたときに、細かい線や輪郭を、どうやって残すかです。', '既定の「強調」は、描くときにぼける分だけ、先に輪郭をはっきりさせておきます。', '最近傍は、色を混ぜません。ドット絵向けで、ふつうの絵ではギザギザになります。'],
  paint(g, t, at) {
    [['fit', '強調 (既定)'], ['area', 'エリア平均法'], ['lan', 'Lanczos'], ['near', '最近傍']].forEach(([way, name], i) => {
      const x = 34 + i * 308, hot = (i === 0 && t > at[1] && t < at[2]) || (i === 3 && t > at[2]);
      g.alpha(rise(t, 0.2 + i * 0.3), () => {
        g.pic(name, halved(way), x + 62, 170, 164);
        g.arrow(x + 144, 342, x + 144, 378);
        g.img(halved(way), x, 386, 288, 288, { smooth: way !== 'near' });
        if (hot) g.box(x - 3, 383, 294, 294, C.shared, 7);
      });
    });
    g.text('縮小', 30, 252, { size: 22, color: C.soft });
  },
  c: 'この例では、「強調」は輪郭がくっきり残り、「エリア平均」は少しぼやけました。', compare: [['強調 (既定)', '28,152 B', '19.8 dB'], ['エリア平均', '23,708 B', '18.3 dB'], ['Lanczos', '24,680 B', '18.8 dB'], ['最近傍', '37,240 B', '21.7 dB']],
  k: 'ふつうの絵は既定のまま、ドット絵なら最近傍にします。',
  good: '絵に合ったものを選ぶと、縮小しても、ぼやけやにじみが目立ちにくくなります。', bad: '強調と Lanczos は、大きく拡大して映すと、輪郭に薄い縁取りが見えることがあります。', when: '縁取りが気になるなら、やわらかい「エリア平均法」。ドット絵は「最近傍」。',
});

/** 斜めの輪郭。p = ならす度合い (0〜1)。 */
const slope = (p) => keep(`slope ${p}`, () => make(40, 30, (x, y) => {
  const hit = (u, v) => { const e = 24 - u * 0.42 + Math.sin(u / 7) * 2.4; return v > e + 2.2 ? 2 : v > e ? 1 : 0; };
  const colors = ['#dfe9f4', '#1f2030', '#b3324a'].map(rgb), hard = colors[hit(x + 0.5, y + 0.5)];
  const soft = [0, 0, 0];
  for (let j = 0; j < 4; j++) for (let i = 0; i < 4; i++) colors[hit(x + (i + 0.5) / 4, y + (j + 0.5) / 4)].forEach((v, n) => { soft[n] += v / 16; });
  return blend(hard, soft, p);
}));
const sourceAntialias = topic('sourceAntialias', prepare, '輪郭のギザギザをならす', '0', {
  f: ['元画像の輪郭が、階段のようにギザギザなときに、先にならしておく設定です。', '線に沿ってならすので、線の太さや、くっきりさは、ほとんど変わりません。'],
  paint(g, t, at) {
    const v = Math.round(slide(t, [at[0] + 2.2], [0, 100], 2.4) / 5) * 5;
    g.slider('ならす度合い', v / 100, String(v));
    g.pic('元画像', slope(0), 60, 236, 560);
    g.pic('ならした絵', slope(v / 100), 660, 236, 560);
  },
  pair: ['0 (既定)', '100'], c: 'ギザギザの絵を FSR 1 で大きく映した例です。先にならすと、輪郭がなめらかです。',
  k: 'ギザギザの目立つ絵だけ、25 から 50 くらいで試しましょう。',
  good: '大きく映したときに、輪郭や線がなめらかになります。', bad: 'もともとなめらかな絵に使うと、角や細かい模様が丸くなります。', when: '輪郭が階段状の絵を、大きく映すとき。0 で「しない」。',
});

const useSkinning = topic('useSkinning', prepare, 'Skinning Editor のデータを使う', 'オフ', {
  f: ['元画像に付けたメッシュ・ボーン・ウェイトを、作る Sprite にも入れる設定です。', '元画像と同じボーンなので、今までのアニメーションが、そのまま使えます。'],
  paint(g, t, at, a) {
    const p = rise(t, at[0] + 2.4, 1), swing = t > at[1] ? Math.sin((t - at[1]) * 2.4) * 0.22 * rise(t, at[1]) : 0;
    [['元画像', 100, 1], ['作った Sprite', 730, p]].forEach(([name, x, on]) => {
      const whole = jacketCut(a, 3, [0, 0, 1], 440), y = 190, S = 440, ctx = g.ctx;
      g.text(name, x + S / 2, 150, { align: 'center' });
      const rot = swing * on, part = (sx, sw, px, r) => {
        ctx.save();
        ctx.translate(x + px * S, y + 0.36 * S); ctx.rotate(r); ctx.translate(-(x + px * S), -(y + 0.36 * S));
        g.img(whole, x + sx * S, y, sw * S, S, { src: [sx * 440, 0, sw * 440, 440] });
        g.alpha(on, () => {
          if (px === 0.5) { g.line([[x + S * 0.5, y + S * 0.72], [x + S * 0.5, y + S * 0.2]], C.shared, 9); g.dot(x + S * 0.5, y + S * 0.72, 12, C.shared); return; }
          const d = px < 0.5 ? -1 : 1;
          const mesh = [[px, 0.3], [px + d * 0.09, 0.34], [px + d * 0.12, 0.52], [px + d * 0.21, 0.72], [px + d * 0.03, 0.88], [px - d * 0.01, 0.6], [px, 0.3]].map(([u, v]) => [x + u * S, y + v * S]);
          g.line(mesh, '#ffffffcc', 3); g.line([mesh[1], mesh[5], mesh[2], mesh[4]], '#ffffffcc', 3);
          g.line([[x + px * S, y + 0.36 * S], [x + (px + d * 0.09) * S, y + 0.78 * S]], C.shared, 9); g.dot(x + px * S, y + 0.36 * S, 12, C.shared);
        });
        ctx.restore();
      };
      part(0.29, 0.42, 0.5, 0); part(0, 0.29, 0.27, -rot); part(0.71, 0.29, 0.73, rot);
    });
    g.arrow(570, 400, 700, 400, { p: rise(t, at[0] + 1.6) });
  },
  k: 'ボーンで動かすキャラクターの色違いを作るときに、オンにします。',
  good: '元画像用の SpriteSkin とアニメーションを、作り直さずに使えます。', bad: '複数の Sprite を入れたセットと、追加の色違いでは使えません。', when: '2D Animation で動かす絵のとき。データは、元画像を先頭から見て、最初に見つかったものを使う。',
});

const alignVariants = topic('alignVariants', prepare, '位置ズレを確認・補正', 'オン', {
  f: ['色違いの絵どうしの位置が、ずれていないかを調べて、合わせる設定です。', '少しずれているだけで、同じ場所の色が合わず、色ごとの専用のブロックが増えます。', 'ずれを見つけると、１枚目の位置に合わせて動かしてから作ります。'],
  paint(g, t, at, a) {
    const off = 0.045 * (1 - glide(t, at[2] + 0.8, 1.2)), S = 430, y = 170;
    [['1 枚目', 0, 40], ['2 枚目', 1, 440]].forEach(([name, i, x]) => {
      g.checker(x, y, 360, 360);
      g.pic(name, jacketCut(a, i ? 3 : 0, [0, 0, 1], S), x + (i ? off * 360 : 0), y + (i ? off * 200 : 0), 360, 360, { smooth: true, name: { size: 0.1 } });
      g.text(name, x + 180, 146, { size: 26, align: 'center' });
      g.line([[x + 183, y - 4], [x + 183, y + 364]], C.accent, 3);
    });
    g.alpha(rise(t, at[1]), () => {
      g.checker(850, y, 360, 360);
      g.alpha(1, () => g.img(jacketCut(a, 0, [0, 0, 1], S), 850, y, 360, 360, { smooth: true }));
      g.alpha(0.5, () => g.img(jacketCut(a, 3, [0, 0, 1], S), 850 + off * 360, y + off * 200, 360, 360, { smooth: true }));
      g.text('重ねた絵', 1030, 146, { size: 26, align: 'center' });
    });
    g.alpha(rise(t, at[1] + 0.6), () => g.bar('専用のブロック', off * 18 + 0.06, off > 0.01 ? '多い' : '少ない', { y: 600, color: C.own }));
  },
  c: 'この例では、オフだと色ごとのブロックが増え、容量が約２倍になりました。', compare: [['オン (既定)', '50,341 B', '24.8 dB'], ['オフ', '106,021 B', '25.6 dB']],
  k: 'わざと位置を変えている色違いでは、オフにしてください。',
  good: 'ずれた色違いがあっても、小さく、きれいに作れます。', bad: '動かした色違いは、元画像と比べて、表示される位置が少し変わります。', when: 'ふだんはオンのまま。位置の違いに意味がある色違いだけ、オフ。',
});

export default [downscale, downscaleMethod, sourceAntialias, cropToContent, useSkinning, alignVariants];
