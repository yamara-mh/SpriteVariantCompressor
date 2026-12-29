// 「圧縮とパレット」の項目 (インデックスの圧縮、パレットの大きさは basic.js)。
import { rise, glide, mix, clamp } from '../player/motion.js';
import { topic } from '../parts/item.js';
import { indexBlock, gridSize } from './basic.js';
import { C, blend, css, cut, keep, make, noise, rgb, shade, slide, squeeze, step } from '../parts/figure.js';
import { indexMap, jacketCut, ownBlocks, packedMap, paletteMap, repaint, room, roomPicture, shiftDone, shifted, shiftMap } from '../parts/samples.js';

const pack = '圧縮とパレット';

const noVariants = topic('noVariants', pack, '単純描画 (パレット不使用)', 'オフ', {
  f: ['色違いのない、１枚だけの絵を、パレットを使わずに描く設定です。', 'ふつうは、「どの色か」を書いたインデックスと、パレットの 2 つから描きます。', 'オンにすると、元の色のまま圧縮した絵を、そのまま描きます。パレットは要りません。'],
  paint(g, t, at, a) {
    const on = t > at[2] + 0.8, p = on ? rise(t, at[2] + 0.8) : 1, whole = jacketCut(a, 3, [0, 0, 1], 300);
    g.toggle('', on);
    g.alpha(p, () => {
      if (on) g.pic('元の色のまま圧縮した絵', keep('plain', () => squeeze(whole, 6, 4)), 250, 250, 320);
      else { g.pic('インデックス', indexMap(a), 100, 250, 320); g.text('+', 470, 410, { size: 60, align: 'center' }); g.pic('パレット', paletteMap(a, 3), 520, 330, 160); }
    });
    g.arrow(on ? 610 : 730, 410, 850, 410);
    g.pic('描いた絵', whole, 880, 250, 320, 320, { smooth: true });
  },
  c: 'この例では、容量が約３％減りましたが、画質も少し下がりました。', compare: [['オフ (既定)', '41,718 B', '24.2 dB'], ['オン', '40,484 B', '23.0 dB']],
  k: '色違いを作る予定がない絵だけで、オンにします。',
  good: 'パレットの分だけ小さくなります。透明な外側の切り取りや共有も、一緒に使えます。', bad: 'あとから色違いを足せません。足すには作り直しが必要です。', when: '画像が１枚だけで、今後も色違いを作らないとき。',
});

const colorMethod = topic('colorMethod', pack, '色違いの持ち方', '自動判定', {
  f: ['色違いを小さく持つ、2 つのやり方から選びます。既定では、絵を見て自動で決めます。', 'カラーパレットは、インデックス１枚と、色ごとのパレットで描きます。色数の少ない絵向けです。',
    'カラーシフトは、基準の絵１枚に、「カラーシフト区画」をかけて描きます。色の多い背景向けです。', 'カラーシフト区画では表せない箇所だけ、その絵専用のブロックを足します。'],
  paint(g, t, at, a) {
    const q = glide(t, at[2], 0.7);
    g.alpha(t < at[1] ? 1 : 1 - q, () => {
      const x = mix(60, 160, glide(t, at[1], 0.7));
      g.text('カラーパレット', x, 140, { size: 34 });
      g.pic('インデックス 1 枚', indexMap(a), x, 230, 250);
      [0, 1, 3].forEach((i, n) => g.alpha(rise(t, 0.4 + n * 0.25), () => {
        g.img(paletteMap(a, i), x + 290, 220 + n * 150, 110);
        g.alpha(glide(t, at[1], 0.7), () => { g.arrow(x + 420, 275 + n * 150, x + 520, 275 + n * 150); g.img(jacketCut(a, i, [0, 0, 1], 240), x + 550, 200 + n * 150, 150, 150, { smooth: true }); });
      }));
      g.text('パレット', x + 345, 194, { size: 26, align: 'center' });
    });
    if (t < at[1] + 0.7) g.alpha(1 - glide(t, at[1], 0.6), () => { g.text('カラーシフト', 720, 140, { size: 34 }); shift(g, t, 720, 230, 0.62); });
    g.alpha(q, () => { g.text('カラーシフト', 60, 140, { size: 34 }); shift(g, t - at[2], 60, 220, 1.1, t > at[3] ? rise(t, at[3] + 0.3) : 0); });
  },
  k: 'ふだんは自動判定のままで構いません。結果が荒れるときに、もう一方を試します。',
  good: 'パレットは、色違いが増えてもほとんど増えません。シフトは、色の多い絵でも荒れません。', bad: 'シフトは、大きさと構図が同じ絵だけで使えます (60 枚まで)。違う箇所が多いと、あまり減りません。', when: '衣装や小物の色替えはパレット。背景の昼・夕・夜や、季節違いはシフト。',
});
function shift(g, t, x, y, k, own = 0) {
  const w = 270 * k, h = w / 1.5;
  g.pic('基準の絵', roomPicture(0), x, y, w);
  [1, 2].forEach((n, i) => {
    const top = y + i * (h + 50 * k), m = shiftMap(n, 14);
    g.alpha(rise(t, 0.5 + i * 0.3), () => {
      g.text('×', x + w + 18 * k, top + h / 2, { size: 40 * k, align: 'center' });
      g.pic(i ? '' : 'カラーシフト区画', m, x + w + 38 * k, top + h * 0.2, w * 0.55, h * 0.6);
      g.arrow(x + w * 1.55 + 48 * k, top + h / 2, x + w * 1.55 + 95 * k, top + h / 2, { width: 4 });
      const px = x + w * 1.55 + 105 * k, s = w / room.w;
      g.pic(i ? '' : '描いた絵', own ? shiftDone(n, 14, 26) : shifted(n, 14), px, top, w);
      g.alpha(own, () => ownBlocks(n, 14, 26).forEach(([bx, by]) => g.box(px + bx * s, top + by * s, 8 * s, 8 * s, C.own, 2.5)));
    });
  });
}

const sharedTolerance = topic('sharedTolerance', pack, 'カラーシフトの許容誤差 (%)', '5', {
  f: ['カラーシフトで、どこを「その絵専用のブロック」にするかの基準です。', 'カラーシフト区画で描いた絵と元の絵を比べ、差がこの値を超えたブロックを、専用にします。', '小さくすると専用のブロックが増えて、星や数字、影の縁まで残ります。', '大きくすると専用のブロックが減って小さくなりますが、違いが消えていきます。'],
  paint(g, t, at) {
    const v = Math.round(slide(t, [at[2] + 0.6, at[3] + 0.4], [5, 2, 25], 1.4)), limit = v * 5, s = 380 / room.w, y = 260;
    g.slider('許容誤差', v / 40, `${v} %`);
    g.pic('元の夜の絵', roomPicture(2), 40, y, 380);
    g.pic('カラーシフト区画だけで描いた絵', shifted(2, 14), 450, y, 380);
    const on = t > at[1] + 1.4;
    g.pic(on ? '専用のブロックを足した絵' : '', on ? shiftDone(2, 14, limit) : shifted(2, 14), 860, y, 380);
    const own = ownBlocks(2, 14, limit);
    g.alpha(rise(t, at[1] + 1.4), () => {
      for (const [bx, by] of own) g.box(860 + bx * s, y + by * s, 8 * s, 8 * s, C.own, 3);
      g.bar('専用のブロック', own.length / 200, `${own.length} 個`, { y: 580, color: C.own });
    });
  },
  k: '時計の数字や星が消えるときは小さく、容量を減らしたいときは大きくします。',
  good: '小さくするほど、星や影の縁のような細かい違いが残ります。', bad: '小さくするほど専用のブロックが増え、容量が増えます。', when: '細かい違いが消えたら下げる。写真のような細かい柄の絵で、容量が減らないときは上げる。',
});

/** 朝・夜で影の濃さが違う地面 (dark = 影の濃さ、gain = 光の強さ)。 */
const ground = (name, dark, gain) => keep(`ground ${name}`, () => make(120, 90, (x, y) => {
  const s = clamp((1 - Math.hypot((x - 62) / 40, (y - 50) / 22)) * 4);
  return blend(rgb('#7fb04c'), rgb('#94c65c'), noise(x >> 2, y >> 2, 3)).map((v) => v * gain * (1 - s * dark));
}));

const sharedMiddle = topic('sharedMiddle', pack, '中間の見た目の許容誤差 (%)', '140', {
  f: ['カラーシフトの許容誤差を、少しだけ超えたブロックを減らす設定です。', '基準の絵のその箇所を、色違いの中間の見た目に描き換えます。', 'すべての色違いの差が、この値に収まれば、専用のブロックは要りません。', '値は、カラーシフトの許容誤差に対する割合です。５ % なら、140 % で差７ % までです。'],
  paint(g, t, at) {
    const y = 250, w = 360, on = t > at[1] + 0.6;
    g.pic('昼: 影がうすい', ground('noon', 0.12, 1), 40, y, w);
    g.pic('夜: 影が濃い', ground('night', 0.3, 0.5), 880, y, w);
    g.alpha(on ? rise(t, at[1] + 0.6) : 0, () => {
      g.pic('中間の見た目 (基準の絵)', ground('middle', 0.21, 1), 460, y, w);
      g.arrow(450, y + 300, 330, y + 300);
      g.arrow(830, y + 300, 950, y + 300);
    });
    g.text(t > at[2] + 0.4 ? '専用のブロック 0 個' : '専用のブロック 1 個', 640, 620, { size: 34, align: 'center' });
  },
  k: 'ほかの時刻の影や雲が、うっすら見えるときは下げます。',
  good: '専用のブロックが減って、容量が減ります。差は色違いの間で分け合います。', bad: '大きくすると、ほかの色違いの影や雲がうっすら混ざり、基準の絵の画質も少し下がります。', when: '混ざりが気になるときは下げる (0 で使わない)。もっと小さくしたいときは、先にカラーシフトの許容誤差を上げる。',
});

const sharedMapCell = topic('sharedMapCell', pack, 'カラーシフト区画の間隔 (px)', '自動', {
  f: ['カラーシフトでは、「どこを、どんな色に変えるか」を、粗い区画で持ちます。', 'この区画の、点と点の間隔です。点の間の色は、なめらかにつないで描きます。', '間隔を狭くすると、細かい影や光まで表せます。ただし、半分にすると区画の数は４倍です。', '広げると区画は減りますが、専用のブロックが増えます。自動では、合計が一番小さくなる間隔を選びます。'],
  paint(g, t, at) {
    const cell = step(t, [at[2] + 0.8, at[3] + 0.6], [14, 6, 28]), map = shiftMap(2, cell), y = 240, w = 372, h = 248, s = w / room.w;
    g.slider('点の間隔', (cell - 6) / 22, `${cell} px`, { y: 116 });
    g.pic('基準の絵 (昼)', roomPicture(0), 30, y, w);
    g.alpha(rise(t, 0.8), () => { g.text('×', 427, y + h / 2, { size: 44, align: 'center' }); g.pic('カラーシフト区画 (夜)', map, 454, y, w, h); });
    g.alpha(rise(t, at[1] + 0.2), () => {
      for (let v = 0; v * cell < room.h; v++) for (let u = 0; u * cell < room.w; u++) { g.dot(30 + u * cell * s, y + v * cell * s, 4.5, '#fff'); g.dot(30 + u * cell * s, y + v * cell * s, 3, C.accent); }
    });
    g.alpha(rise(t, at[1] + 1.6), () => { g.text('＝', 852, y + h / 2, { size: 44, align: 'center' }); g.pic('描いた絵 (夜)', shifted(2, cell), 878, y, w); });
    g.alpha(rise(t, at[1] + 1.6), () => {
      const n = map.width * map.height, own = ownBlocks(2, cell, 25).length;
      g.bar('カラーシフト区画の点', n / 580, `${n} 個`, { y: 540 });
      g.bar('専用のブロック', own / 200, `${own} 個`, { y: 600, color: C.own });
    });
  },
  k: 'ふだんは自動のままにします。光や影の形がぼやけるときだけ、狭くしましょう。ASTC のブロックの倍数に合わせる必要はありません。',
  good: '狭くすると、細かい影や光の変化まで表せて、専用のブロックが減ります。全体が小さくなることもあります。', bad: '狭くすると、区画の数が増えます (間隔が半分で４倍)。', when: '影や明かりの形が違う絵は 6〜10、色味だけが違う絵は 20〜28。',
});

const sharedMapFormat = topic('sharedMapFormat', pack, 'カラーシフト区画の圧縮', '自動', {
  f: ['「カラーシフト区画」を、ASTC で圧縮するかを選びます。', '圧縮すると、4x4 で４分の１、8x8 で 16 分の１の大きさになります。', 'ただし、区画の１点のずれは、広い面に広がります。壁や床に、色のむらが出やすくなります。', '自動では、実際に描いて比べ、画質があまり下がらない形式だけを使います。'],
  paint(g, t, at) {
    [[0, '無圧縮', '1 点 4 B'], [4, 'ASTC 4x4', '4 分の 1'], [8, 'ASTC 8x8', '16 分の 1']].forEach(([b, name, size], i) => {
      const x = 40 + i * 410, pick = t > at[3] + 1.2 && i === 0;
      g.alpha(rise(t, i ? at[1] + (i - 1) * 0.8 : 0.2), () => {
        g.text(`${name}: ${size}`, x + 190, 136, { align: 'center', size: 28, color: pick ? C.good : C.ink });
        g.img(packedMap(2, 14, b), x + 60, 166, 260, 176);
      });
      g.alpha(rise(t, at[1] + 2 + i * 0.3), () => {
        g.arrow(x + 190, 352, x + 190, 396);
        g.img(shifted(2, 14, b), x, 404, 380);
        if (pick) g.box(x - 4, 400, 388, 262, C.good, 8);
      });
    });
  },
  k: 'ふだんは自動のままにします。容量を減らすなら、先に「カラーシフト区画の間隔」を広げましょう。',
  good: '数字を大きくするほど、カラーシフト区画が小さくなります。間隔を細かくしたときほど効きます。', bad: '壁や空のような、なだらかな箇所に、色のむらが出やすくなります。', when: '自動で困ったときだけ。同じ容量なら、無圧縮のまま間隔を広げる方が、きれいなことが多いです。',
});

const paletteFormat = topic('paletteFormat', pack, 'パレットの圧縮', 'ASTC 4x4', {
  f: ['色違いごとに持つ「パレット」を、どれだけ強く圧縮するかです。', '数字を大きくすると小さくなりますが、パレットの色が、少しずつずれます。'],
  paint(g, t, at, a) {
    [[0, '無圧縮', '4 KB'], [4, 'ASTC 4x4', '1 KB'], [8, 'ASTC 8x8', '256 B']].forEach(([b, name, size], i) => {
      const x = 70 + i * 410, p = b ? keep(`pf ${b}`, () => squeeze(paletteMap(a, 1), b, 4)) : paletteMap(a, 1);
      g.alpha(rise(t, 0.2 + i * 0.5), () => { g.text(`${name}: 1 色 ${size}`, x + 160, 130, { align: 'center', size: 28 }); g.img(p, x + 50, 160, 220); });
      g.alpha(rise(t, at[1] + 0.4 + i * 0.5), () => { g.arrow(x + 160, 388, x + 160, 428); g.img(repaint(`pf ${b}`, a, p, [270, 130, 130]), x + 40, 436, 240); });
    });
  },
  c: 'この例では、4x4 にすると容量が約 14 % 減り、画質は 0.6 dB 下がりました。', compare: [['無圧縮', '65,068 B', '25.5 dB'], ['4x4 (既定)', '55,944 B', '24.9 dB'], ['6x6', '55,428 B', '23.4 dB'], ['8x8', '54,468 B', '21.9 dB']],
  k: '色のずれが気になるときは、パレットを小さくして、無圧縮にする手もあります。',
  good: '数字を大きくするほど、パレットが小さくなります。', bad: '数字を大きくするほど、色が少しずつずれ、広いグラデーションに線が出ることがあります。', when: '色がずれて見えたら、「パレットの大きさ」を 16〜20 にして無圧縮へ。',
});

/** 上着の柄から切り出した 8 画素のブロックの並び。to = 置き換え先の番号と、置き換わる ΔE。 */
const RDO = [[0.22, 0.5], [0.62, 0.35], [0.25, 0.52, 0, 0.6], [0.45, 0.33], [0.45, 0.416, 3, 0.9], [0.7, 0.5, 0, 2], [0.29, 0.62], [0.45, 0.5, 3, 2.6]];
const rdoDeltaE = topic('rdoDeltaE', pack, 'RDO (LZ4 向け) (ΔE)', 'ΔE 1', {
  say: 'アールディーオー、エルゼットフォー向け',
  f: ['ダウンロードの大きさを減らすために、増えてよい色の誤差です。', '見た目の近いブロックを、前にあるブロックと、まったく同じデータに置き換えます。', '同じデータは、LZ4 という圧縮で「前と同じ」と短く書けるので、小さくなります。', '大きくすると置き換えが増えますが、ブロックの形が見えやすくなります。'],
  paint(g, t, at, a) {
    const v = slide(t, [at[1] + 0.8, at[3] + 0.6], [0, 1, 3], 1), W = 128;
    g.slider('許す誤差', v / 10, `ΔE ${v.toFixed(1)}`);
    let used = 0;
    RDO.forEach(([sx, sy, to, need], i) => {
      const same = to != null && v >= need, [ux, uy] = same ? RDO[to] : [sx, sy], x = 60 + i * 146, n = same ? to : i;
      g.img(jacketCut(a, 1, [ux, uy, 0.03], 8), x, 236, W);
      for (let k = 0; k < 8; k++) g.rect(x + k * 16, 378, 15, 40, css([noise(k, n, 1) * 180 + 40, noise(k, n, 2) * 150 + 70, noise(k, n, 3) * 180 + 60]));
      if (same) { g.box(x - 3, 233, W + 6, 190, C.shared, 7); g.text(`${to + 1} と同じ`, x + 64, 446, { size: 24, align: 'center', color: '#8a6200' }); } else g.text(`${i + 1}`, x + 64, 446, { size: 24, align: 'center' });
      used += same ? 0.12 : 1;
    });
    g.text('データ', 40, 208, { size: 24, color: C.soft });
    g.alpha(rise(t, at[2] + 0.3), () => g.bar('LZ4 で圧縮後', used / 8, `${Math.round((used / 8) * 100)} %`, { y: 560, w: 620 }));
  },
  c: 'この例では、１にすると配布サイズが約６％、３では約 19 % 減りました。', compare: [['0', '配布 44,770 B', '24.0 dB'], ['1 (既定)', '配布 41,898 B', '24.4 dB'], ['3', '配布 36,383 B', '23.5 dB']],
  k: 'ダウンロードを軽くしたいときに、2 くらいまでを目安に上げます。',
  good: '配布サイズ (LZ4 で圧縮したアセットバンドル) が小さくなります。', bad: '上げるほど画質が下がります。実行時のメモリは変わりません。PC 向けにも効きません。', when: '配布サイズを減らしたいとき。2 を超えると、なめらかな箇所でブロックが見えやすくなります。',
});

const sizeTarget = topic('sizeTarget', pack, '配布時の容量の目標 (%)', '0 = 決めない', {
  f: ['単純描画のときに、配布サイズを、目安の何％にしたいかを決めます。', '目標に収まるまで、「RDO」を自動で少しずつ強めます。', '崩れが目立つ手前で止まるので、低すぎる値には届かないことがあります。'],
  paint(g, t, at) {
    const target = slide(t, [at[2] + 0.6], [70, 40]), tries = [100, 88, 78, 69, 61, 55], x = 180, k = 3.7;
    g.slider('目標', target / 100, `${Math.round(target)} %`);
    const n = Math.min(target > 65 ? 3 : 5, t < at[2] ? Math.floor(Math.max(0, t - at[1]) / 0.7) : 3 + Math.floor(Math.max(0, t - at[2] - 1.6) / 0.7));
    tries.forEach((v, i) => {
      if (i > Math.max(0, n)) return;
      const last = i === n, ok = v <= target;
      g.rect(x + i * 160, 610 - v * k, 110, v * k, last ? (ok ? C.good : C.magnified) : '#b9c4da');
      g.text(`${v} %`, x + i * 160 + 55, 610 - v * k - 22, { size: 26, align: 'center' });
      g.text(`RDO ${(i * 0.4).toFixed(1)}`, x + i * 160 + 55, 636, { size: 24, align: 'center', color: C.soft });
    });
    g.line([[140, 610 - target * k], [1150, 610 - target * k]], C.shared, 6);
    if (n === 5) g.text('ここで止まる', 180 + 5 * 160 + 55, 330, { size: 26, align: 'center', color: C.accent });
  },
  k: '背景のような絵では、縮小するより、こちらの方が細部が残ります。',
  good: '解像度を下げずに、狙った配布サイズにできます。', bad: '小さくなるのは配布サイズだけです。実行時のメモリは変わりません。', when: '色違いのない背景の、配布サイズを決めたいとき。メモリも減らすなら「縮小率」を下げる。',
});

const uniformBlockDeltaE = topic('uniformBlockDeltaE', pack, '単色とみなす色の差 (ΔE)', 'ΔE 1', {
  f: ['色の差がわずかなブロックを、１色で塗りつぶす基準です。', '１色のブロックは、どれも同じデータになるので、LZ4 で圧縮したあとが小さくなります。', '上げすぎると、なめらかなグラデーションが、段になって見えます。'],
  paint(g, t, at) {
    const v = slide(t, [at[0] + 1.8, at[2] + 0.4], [0, 1, 5], 1.2), q = Math.round(v * 2) / 2, NX = 9, NY = 4;
    g.slider('単色とみなす差', v / 5, `ΔE ${v.toFixed(1)}`);
    const low = rgb('#e9bd96'), high = rgb('#b9785a'), spread = (bx, by) => (by < 2 ? 0.4 + noise(bx, by, 3) * 0.5 : 1.5 + ((bx * 7 + by) % 5) * 0.75);
    const pic = keep(`uni ${q}`, () => make(NX * 8, NY * 8, (x, y) => {
      const bx = x >> 3, by = y >> 3, flat = spread(bx, by) <= q, px = flat ? bx * 8 + 3.5 : x;
      const c = by < 2 ? rgb('#4b86b8') : blend(low, high, px / (NX * 8));
      return flat ? c : shade(c, (noise(x, y) - 0.5) * (by < 2 ? 9 : 5));
    }));
    const s = 104, x0 = 172, y0 = 216;
    g.img(pic, x0, y0, NX * s, NY * s);
    let n = 0;
    for (let by = 0; by < NY; by++) for (let bx = 0; bx < NX; bx++) {
      const flat = spread(bx, by) <= q;
      if (flat) n++;
      g.box(x0 + bx * s + 3, y0 + by * s + 3, s - 6, s - 6, flat ? C.shared : '#ffffff66', flat ? 6 : 2);
    }
    g.text(`1 色にしたブロック: ${n} / ${NX * NY}`, 640, 668, { align: 'center', size: 28 });
  },
  c: 'この例では、５にすると配布サイズが約８％減り、画質は１dB 下がりました。', compare: [['ΔE 0', '配布 7,270 B', '28.1 dB'], ['ΔE 1 (既定)', '配布 7,253 B', '28.1 dB'], ['ΔE 5', '配布 6,650 B', '27.1 dB']],
  k: 'グラデーションに段が見えたら下げ、塗りの多い絵なら少し上げてみます。',
  good: '上げるほど１色のブロックが増え、配布サイズが小さくなります。', bad: '上げすぎると、なめらかなグラデーションが段になって見えます。', when: 'ベタ塗りの多い絵で、配布サイズを減らしたいとき。段が見えたら下げる。',
});

export default [indexBlock, noVariants, colorMethod, sharedTolerance, sharedMiddle, sharedMapCell, sharedMapFormat, gridSize, paletteFormat, rdoDeltaE, sizeTarget, uniformBlockDeltaE];
