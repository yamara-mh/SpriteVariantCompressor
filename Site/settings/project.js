// 「プロジェクト共通の設定」の項目。
import { rise, glide, mix, clamp } from '../player/motion.js';
import { topic } from '../parts/item.js';
import { C, blend, css, keep, make, noise, reader, resize, rgb, shade, slide, squeeze, step } from '../parts/figure.js';
import { face, jacketCut } from '../parts/samples.js';

const draw = '描き方', sprite = 'Sprite', material = 'いっしょに作るマテリアル', measure = '画質の目安と測り方', careful = 'ビルドの丁寧さ';

/** FSR 1 の拡大に似せた見本: なめらかに拡大してから、まわりの明暗の範囲の中で境目を立てる。 */
const crisp = (key, c, k) => keep(`crisp ${key} ${k}`, () => {
  const w = c.width * k, big = reader(resize(c, w, c.height * k)), src = reader(c);
  return make(w, c.height * k, (x, y) => {
    const p = big(x, y), u = Math.floor(x / k), v = Math.floor(y / k), light = (c) => (c[0] * 0.3 + c[1] * 0.59 + c[2] * 0.11 - 300) * c[3];
    let lo = p, hi = p;
    for (let j = -1; j <= 1; j++) for (let i = -1; i <= 1; i++) { const q = src(u + i, v + j); if (light(q) < light(lo)) lo = q; if (light(q) > light(hi)) hi = q; }
    const d = light(hi) - light(lo);
    if (d < 24) return p;
    const at = (light(p) - light(lo)) / d, to = clamp((at - 0.5) * 1.9 + 0.5);
    return p.map((q, n) => clamp(q + (hi[n] - lo[n]) * (to - at), 0, n === 3 ? 1 : 255));
  });
});
const small = () => face(28);

const filterMode = topic('filterMode', draw, 'フィルターモード', 'バイリニア', {
  f: ['画面に映すときに、画素と画素の間を、どう描くかです。', 'ポイントは、近い１画素をそのまま描きます。くっきりするので、ドット絵向けです。', 'バイリニアは、近くの４画素を混ぜて、なめらかに描きます。', 'FSR 1 は、まわりの 12 画素から線の向きを調べて、輪郭に沿って混ぜます。'],
  paint(g, t, at) {
    const src = small(), S = 330;
    [['ポイント', 1, '読み込み 1 + 1 回'], ['バイリニア', 2, '4 + 4 回'], ['FSR 1', 3, '12 + 12 回']].forEach(([name, i, cost], n) => {
      const x = 60 + n * 410, hot = t > at[i] && (i === 3 || t < at[i + 1]);
      g.alpha(rise(t, 0.2 + n * 0.3), () => {
        g.pic(name, n === 2 ? crisp('face', src, 8) : src, x, 190, S, S, { smooth: n > 0 });
        g.text(cost, x + S / 2, 566, { align: 'center', size: 26, color: C.soft });
        if (hot) g.box(x - 12, 178, S + 24, S + 24, C.shared, 6);
      });
    });
    g.text('読み込みは「インデックス + パレット」の回数', 640, 626, { align: 'center', size: 26, color: C.soft });
  },
  c: 'ドット絵の例です。ポイントの方が、元の絵に近くなりました。', compare: [['バイリニア (既定)', '5,583 B', '16.3 dB'], ['ポイント', '5,583 B', '20.3 dB']],
  k: 'ふつうの絵はバイリニア、ドット絵はポイント、拡大して映す絵は FSR 1 にします。',
  good: 'ポイントはくっきりして軽く、FSR 1 は拡大しても、線や境目がぼけにくくなります。', bad: 'ポイントは画素の形が目立ちます。FSR 1 は、拡大した箇所の読み込みが３倍になります。', when: '縮小率を下げたときや、画面に大きく映すときに FSR 1。',
});

const easuUse = topic('easuUse', draw, 'FSR 1 を使う条件', 'バイリニアと使い分ける', {
  f: ['フィルターモードが FSR 1 のときに、どこを FSR 1 で描くかの決め方です。', '既定では、四角形ごとに両方で描いてみて、元画像に近い方を選びます。', '輪郭は FSR 1、小さな文字や細かい模様はバイリニア、のように分かれます。', '「常に使う」にすると、等倍や、少し縮小して映す箇所も FSR 1 になります。'],
  paint(g, t, at, a) {
    const S = 480, x = 400, y = 180, all = t > at[3] + 0.6, N = 8;
    g.text(all ? '常に使う' : 'バイリニアと使い分ける', 640, 140, { align: 'center' });
    g.img(jacketCut(a, 3, [0.35, 0.27, 0.34], 240), x, y, S, S, { smooth: true });
    g.alpha(rise(t, at[1] + 0.4), () => {
      for (let j = 0; j < N; j++) for (let i = 0; i < N; i++) {
        const fine = (i >= 2 && i <= 3 && j % 2 === 1) || (i >= 5 && j >= 1 && j <= 4 && i + j < 11), fsr = all || !fine, p = rise(t, at[1] + 0.4 + (i + j) * 0.12);
        g.alpha(p, () => { g.rect(x + i * 60 + 2, y + j * 60 + 2, 56, 56, fsr ? '#2566c955' : '#d99a0055'); g.box(x + i * 60 + 3, y + j * 60 + 3, 54, 54, fsr ? C.magnified : C.shared, 3); });
      }
      g.text('FSR 1', 1010, 330, { color: C.magnified }); g.rect(960, 312, 34, 34, C.magnified);
      if (!all) { g.text('バイリニア', 1010, 420, { color: '#8a6200' }); g.rect(960, 402, 34, 34, C.shared); }
    });
  },
  k: 'ふだんは既定のままにします。選んだ結果を入れても、データは増えません。',
  good: '小さな文字や細かい模様がにじまず、輪郭はくっきりします。', bad: '四角形ごとに選ぶので、１つの四角形の中では使い分けられません。「常に使う」は一番重くなります。', when: '「拡大記録には使わない」「一定以下の倍率で使う」は、使い分けの結果が合わないときに。',
});

const easuMaxScale = topic('easuMaxScale', draw, 'FSR 1 を使う倍率', '0.99', {
  f: ['「一定以下の倍率で使う」を選んだときの、境目の値です。', '倍率は、画面の１画素に、絵の画素がいくつ入るかです。1 が等倍、0.5 なら 2 倍に拡大です。', 'この値以下の箇所を FSR 1 で、それより細かい箇所を、バイリニアで描きます。'],
  paint(g, t, at) {
    const v = slide(t, [at[2] + 0.4, at[2] + 2.4], [0.99, 0.6, 1], 1);
    g.slider('使う倍率', v, v.toFixed(2));
    [['大きく拡大', 0.4], ['縮小記録した箇所', 0.5], ['少し拡大', 0.8], ['等倍', 1], ['縮小して表示', 1.5]].forEach(([name, s], i) => {
      const x = 44 + i * 244, fsr = s <= v + 1e-6, n = Math.round(8 * s);
      g.alpha(rise(t, 0.2 + i * 0.25), () => {
        g.text(name, x + 108, 226, { align: 'center', size: 26 });
        g.rect(x, 260, 216, 216, '#e9ecf4');
        g.grid(x, 260, 216, 216, n, n, C.ink, 2.5);
        g.text(`倍率 ${s}`, x + 108, 508, { align: 'center', size: 26 });
        g.alpha(rise(t, at[2]), () => g.card(fsr ? 'FSR 1' : 'バイリニア', x + 8, 550, 200, 66, { on: fsr, color: C.magnified, size: 26 }));
      });
    });
    g.text('マス = 絵の画素 (枠の大きさは、画面で同じ)', 640, 660, { align: 'center', size: 24, color: C.soft });
  },
  k: '等倍でも境目をくっきりさせたいときだけ、1 にします。',
  good: '元の画像が、すでに縮小されたものなら、1 にすると、境目がはっきりします。', bad: '等倍の箇所は見た目がほとんど変わらず、読み込みだけ増えることがあります。', when: '拡大の大きい箇所だけに絞って軽くしたいなら、0.6 くらいに下げる。',
});

const leaveFsrToScreen = topic('leaveFsrToScreen', draw, '画面全体の FSR 1 に任せる', 'オフ', {
  f: ['画面を小さく描いてから、全体を FSR 1 で拡大する設定のゲームに向けた項目です。', 'そのままだと、絵ごとの FSR 1 と、画面全体の FSR 1 が、2 回かかります。', 'オンにすると、絵はバイリニアで軽く描いて、くっきりさせるのは最後の１回だけにします。'],
  paint(g, t, at) {
    const on = t > at[2] + 0.6, src = small();
    g.toggle('', on);
    [['絵を描く', src, 60, 230], ['小さな画面', null, 480, 200], ['拡大した画面', null, 840, 360]].forEach(([name, c, x, w], i) => g.alpha(rise(t, 0.2 + i * 0.5), () => {
      const y = 380 - w / 2;
      g.text(name, x + w / 2, y - 40, { align: 'center', size: 28 });
      if (i) g.rect(x - 14, y - 14, w + 28, w + 28, '#22253a');
      if (i === 0) g.img(on ? src : crisp('face', src, 8), x, y, w, w, { smooth: true });
      else g.img(i === 1 || on ? crisp('face', src, 8) : crisp('twice', keep('twice src', () => crisp('face', src, 2)), 4), x, y, w, w, { smooth: true });
    }));
    g.arrow(310, 380, 450, 380); g.arrow(706, 380, 810, 380);
    g.card(on ? 'バイリニア' : 'FSR 1', 280, 440, 190, 70, { on: !on, color: C.magnified, size: 26 });
    g.card('FSR 1', 690, 440, 126, 70, { on: true, color: C.magnified, size: 26 });
    g.alpha(rise(t, at[1] + 0.3), () => g.text(on ? 'くっきりさせるのは 1 回だけ' : '2 回かかって、輪郭が硬くなる', 640, 640, { align: 'center', color: on ? C.good : C.accent }));
  },
  k: 'URP の Render Scale が 1 未満で、拡大の方法が FSR 1 のときだけ、オンにします。',
  good: '輪郭が硬くなりすぎるのを防ぎ、絵ごとの読み込みも減ります。', bad: '画面の解像度より大きく引き伸ばした絵は、オフのときより、ぼけます。', when: 'それ以外の画面では自動で絵ごとの FSR 1 に切り替わるので、オンのままでも使える。',
});

const upscaleHint = topic('upscaleHint', draw, 'waifu2x の参考度合い', '50', {
  f: ['イラスト向けの拡大 AI「waifu2x」で２倍にした絵を、手本として参考にする度合いです。', '手本に近く描けるように、記録する画素の色を、少しだけ調整します。', '大きく映したときの輪郭が、なめらかになります。計算は、この PC の中だけで行います。'],
  paint(g, t, at) {
    const v = Math.round(slide(t, [at[2] + 0.4], [0, 50], 1.6) / 10) * 10, src = small();
    g.slider('参考度合い', v / 100, String(v));
    g.pic('元画像', src, 60, 300, 200);
    g.arrow(280, 400, 370, 400); g.alpha(rise(t, 0.8), () => { g.pic('手本 (2 倍に拡大)', crisp('face', face(56), 4), 390, 250, 330, 330, { smooth: true }); });
    g.arrow(740, 400, 830, 400, { p: rise(t, at[1] + 0.2) });
    g.alpha(rise(t, at[1] + 0.8), () => {
      const plain = keep('plain big', () => resize(src, 224)), pa = reader(plain), pb = reader(crisp('face', face(56), 4));
      g.pic('大きく映したとき', keep(`hint ${v}`, () => make(224, 224, (x, y) => blend(pa(x, y), pb(x, y), v / 100 * 0.9))), 850, 230, 370, 370, { smooth: true });
    });
  },
  k: 'イラストなら 50 のまま、写真のような絵なら 0 でも構いません。',
  good: '大きく映したときの輪郭や線が、高い解像度で描いたものに近づきます。容量は、ほぼ同じです。', bad: '大きくしすぎると、等倍で見たときに、元画像からわずかに離れます。ビルドが数秒延びます。', when: '画面に大きく映す絵は上げ、等倍でしか映さない絵は下げる。ポイントでは使わない。',
});

const snapPaletteCoords = topic('snapPaletteCoords', draw, 'パレットの位置を丸める', 'オン', {
  f: ['インデックスが指すパレットの位置を、一番近いマスの真ん中に、丸めて読む設定です。', '圧縮で位置が少しずれても、同じマスに入っていれば、正しい色に戻ります。', 'オフにすると、マスの間の色も混ぜて使えるので、グラデーションがなめらかになります。'],
  paint(g, t, at) {
    const on = !(t > at[2] + 0.6), N = 6, S = 420, x0 = 90, y0 = 210, u = 2.5, v = 2.5, slip = rise(t, at[1] + 0.2);
    const cell = (i, j) => blend(blend(rgb('#d9675a'), rgb('#f1cf7a'), i / 5), blend(rgb('#3d5a92'), rgb('#7fc6b2'), i / 5), j / 5);
    g.toggle('', on);
    for (let j = 0; j < N; j++) for (let i = 0; i < N; i++) g.rect(x0 + i * 70, y0 + j * 70, 69, 69, css(cell(i, j)));
    const px = x0 + (u + 0.34 * slip) * 70, py = y0 + (v - 0.28 * slip) * 70, cx = x0 + u * 70, cy = y0 + v * 70;
    g.box(x0 + 2 * 70, y0 + 2 * 70, 70, 70, '#fff', 6);
    if (on && slip > 0) g.arrow(px, py, cx, cy, { p: rise(t, at[1] + 1), color: '#fff', width: 4 });
    g.dot(px, py, 9, '#fff', C.ink);
    g.text('指す位置', px + 26, py - 34, { size: 24, color: '#fff' });
    g.text('パレット', x0 + S / 2, 664, { align: 'center', size: 26 });
    g.text('描いた色', 760, 250, { size: 26 });
    const f = (n) => cell(clamp(2 + n * 0.34 * slip, 0, 5), clamp(2 - n * 0.28 * slip, 0, 5));
    g.rect(620, 220, 120, 60, css(on ? cell(2, 2) : f(1)));
    g.text('グラデーションを描くと', 900, 372, { align: 'center', size: 26 });
    g.img(keep(`snap ${on}`, () => make(280, 60, (x) => { const q = (x / 279) * 5; return blend(rgb('#d9675a'), rgb('#f1cf7a'), (on ? Math.round(q) : q) / 5); })), 620, 400, 560, 150);
    g.text(on ? '段になりやすい' : 'なめらか', 900, 590, { align: 'center', color: on ? C.accent : C.good });
    g.text(on ? 'ずれても正しい色' : '圧縮のずれが、色に少し出る', 900, 640, { align: 'center', color: on ? C.good : C.accent });
  },
  c: 'この例では、オフにすると、画質の数字は下がりました。絵によって合う方が違います。', compare: [['オン (既定)', '12,864 B', '30.2 dB'], ['オフ', '12,864 B', '28.5 dB']],
  k: '輪郭や模様の多い絵はオン、大半がグラデーションの絵はオフを試します。',
  good: 'オンは、圧縮のずれに強く、色が正確に戻ります。描くのも少し軽くなります。', bad: 'オンでは、なめらかなグラデーションや半透明のぼかしが、段になることがあります。', when: '空や光のぼかしに段が見えたらオフ。そのとき「パレットの大きさ」は 48 以下に。',
});

const noPadding = topic('noPadding', draw, 'のりしろを用いない (ポイント推奨)', 'オフ', {
  f: ['詰めた画像の、区間のまわりに付ける、１画素の余白「のりしろ」を、なくす設定です。', 'のりしろがないと、バイリニアでは、となりに詰めた別の絵の色が、にじんで入ります。', 'ポイントでは混ぜないので、のりしろがなくても、見た目は変わりません。'],
  paint(g, t, at) {
    const on = t > at[1], point = t > at[2] + 0.4, k = 26;
    g.toggle('', on);
    const bands = [['#4f8fbf', 14], ['#d9675a', 11], ['#e2b04a', 13]];
    let y = 200;
    g.text('詰めた画像', 300, 172, { align: 'center', size: 26 });
    bands.forEach(([c, w], i) => {
      const h = 4 * k, pad = on ? 0 : 14, col = rgb(c);
      if (!on) g.rect(90, y, w * k + pad * 2, h + pad * 2, css(shade(col, 45)));
      g.rect(90 + pad, y + pad, w * k, h, c);
      y += h + pad * 2 + (on ? 0 : 4);
    });
    g.text(on ? '' : 'うすい色の箇所が、のりしろ', 300, 640, { align: 'center', size: 24, color: C.soft });
    g.arrow(530, 380, 630, 380);
    g.text('描いた絵 (赤い区間のふち)', 910, 172, { align: 'center', size: 26 });
    g.rect(670, 210, 480, 380, '#d9675a');
    g.alpha(on && !point ? rise(t, at[1] + 0.5) : 0, () => { g.rect(670, 210, 480, 16, '#947b8c'); g.rect(670, 574, 480, 16, '#dd8c52'); });
    g.text(on ? (point ? 'ポイント: 変わらない' : 'バイリニア: ふちに細い筋') : 'ふちまで正しい色', 910, 630, { align: 'center', color: on && !point ? C.accent : C.good });
  },
  c: 'この例では、容量が約９％減り、画質は 0.2 dB 下がりました。', compare: [['オフ (既定)', '55,944 B', '24.5 dB'], ['オン', '50,716 B', '24.3 dB']],
  k: 'ドット絵をポイントで描くときは、オンにします。',
  good: '余白の分だけ、容量が減ります。目安は 5〜10 % です。', bad: 'バイリニアでは、区間の境目に、細い筋が出ることがあります。', when: '「フィルターモード」がポイントのとき。ポイントでは、はじめからオン。',
});

const pixelsPerUnit = topic('pixelsPerUnit', sprite, 'Pixels Per Unit を指定', 'オフ', {
  f: ['シーンの１目盛り (1 ユニット) に、絵の画素をいくつ並べるかを、自分で決める設定です。', 'オフなら、先頭の元画像と同じ値を使うので、同じ大きさで置けます。', '数を小さくすると大きく、大きくすると小さく表示されます。画素の数は変わりません。'],
  paint(g, t, at, a) {
    const v = slide(t, [at[2] + 0.4, at[2] + 2.4], [100, 60, 200], 1), S = (504 / v) * 90;
    g.slider('Pixels Per Unit', (v - 20) / 230, v.toFixed(0));
    for (let i = 0; i <= 12; i++) g.line([[100 + i * 90, 190], [100 + i * 90, 660]], C.line, 2);
    for (let i = 0; i <= 5; i++) g.line([[100, 660 - i * 90], [1180, 660 - i * 90]], C.line, 2);
    const h = Math.min(S, 760);
    g.ctx.save(); g.ctx.beginPath(); g.ctx.rect(0, 186, 1280, 480); g.ctx.clip();
    g.img(jacketCut(a, 3, [0, 0, 1], 504), 640 - h / 2, 660 - h * 0.93, h, h, { smooth: true }); g.ctx.restore();
    g.line([[100, 672], [190, 672]], C.accent, 6); g.text('1 ユニット', 200, 684, { size: 24, color: C.accent });
  },
  k: '元画像と同じ大きさで置くなら、オフのままにします。',
  good: '元画像と違う大きさで、シーンに置けます。', bad: '元画像の Sprite と、大きさがそろわなくなります。', when: 'ほかの絵と基準をそろえたいとき。',
});

const pivot = topic('pivot', sprite, 'ピボット', '元画像と同じ', {
  f: ['絵を置く位置と、回転の中心になる点です。', '真ん中にすると、その場で回ります。', '下の端にすると、足元を中心に傾きます。立っているキャラクター向けです。'],
  paint(g, t, at, a) {
    const p = glide(t, at[2] + 0.2, 0.8), px = 0.505, py = mix(0.5, 0.88, p), S = 400, X = 640, Y = mix(420, 600, p), ctx = g.ctx;
    g.line([[180, Y], [1100, Y]], C.line, 3); g.line([[X, 150], [X, 680]], C.line, 3);
    ctx.save(); ctx.translate(X, Y); ctx.rotate(Math.sin(Math.max(0, t - at[1]) * 1.8) * 0.4); g.img(jacketCut(a, 3, [0, 0, 1], 504), -px * S, -py * S, S, S, { smooth: true }); ctx.restore();
    g.dot(X, Y, 14, C.accent, '#fff');
    g.text(p > 0.5 ? 'ピボット: 下' : 'ピボット: 中央', X + 260, Y - 30, { color: C.accent });
  },
  k: '元画像から置き換えるなら、そのままにしておくと、位置がずれません。',
  good: '置く位置や回転の中心を、元画像と変えられます。', bad: '元画像の Sprite と、位置がずれます。', when: '足元や手元を中心に動かしたいとき。',
});

const meshType = topic('meshType', sprite, 'メッシュの形', 'Tight', {
  f: ['絵を、どんな形の板に貼って描くかです。', 'Tight は、絵のある箇所だけを、小さな四角形に分けて描きます。', 'Full Rect は、透明な箇所も含めて、１枚の四角形で描きます。'],
  paint(g, t, at, a) {
    const S = 440, y = 190, rows = keep('tight rows', () => { const out = []; for (let b = 0; b < 504; b += 24) { let s = -1; for (let x = 0; x <= a.size; x += 4) { let on = false; if (x < a.size) for (let j = 0; j < 24 && b + j < a.height; j += 3) if (a.palettes[0][a.cells[(b + j) * a.size + x] * 4 + 3] > 8) on = true; if (on && s < 0) s = x; if (!on && s >= 0) { out.push([s, b, x - s, 24]); s = -1; } } } return out; });
    [['Tight', 120, at[1]], ['Full Rect', 720, at[2]]].forEach(([name, x, when], i) => {
      g.text(name, x + S / 2, 150, { align: 'center' });
      g.checker(x, y, S, S);
      g.img(jacketCut(a, 3, [0, 0, 1], 504), x, y, S, S, { smooth: true });
      const k = S / a.size, p = rise(t, when + 0.2);
      g.alpha(p, () => {
        if (i) { g.rect(x, y, S, S, '#d62f2f33'); g.box(x, y, S, S, C.shrunk, 6); g.line([[x, y + S], [x + S, y]], C.shrunk, 4); } else rows.forEach(([rx, ry, w, h]) => { g.rect(x + rx * k, y + ry * k, w * k, h * k, '#1f7a3b33'); g.box(x + rx * k, y + ry * k, w * k, h * k, C.good, 2); });
        g.text(i ? '透明な箇所も描く' : '絵のある箇所だけ描く', x + S / 2, 664, { align: 'center', color: i ? C.accent : C.good });
      });
    });
  },
  k: 'ふだんは Tight のままにします。',
  good: 'Tight は、描く面積が減って GPU の負荷が下がり、インデックスも詰められます。', bad: 'Tight は、頂点が増えます。Full Rect は、詰める・縮小・拡大・共有が使えません。', when: 'uGUI の Sliced (9 スライス) などを使うときだけ、Full Rect。',
});

const generatePhysicsShape = topic('generatePhysicsShape', sprite, 'Physics Shape を作る', 'オフ', {
  f: ['当たり判定に使う「絵の輪郭の形」を、Sprite に付ける設定です。', 'オンにすると、元画像の形を引き継ぎます。なければ、絵の輪郭から作ります。', 'PolygonCollider2D などが、そのまま使えます。'],
  paint(g, t, at, a) {
    const on = t > at[1] + 0.4, S = 440, x = 420, y = 200;
    g.toggle('', on);
    g.img(jacketCut(a, 3, [0, 0, 1], 504), x, y, S, S, { smooth: true });
    const shape = [[0.36, 0.1], [0.5, 0.11], [0.64, 0.1], [0.74, 0.18], [0.83, 0.38], [0.99, 0.71], [0.88, 0.9], [0.73, 0.88], [0.72, 0.75], [0.5, 0.78], [0.28, 0.75], [0.28, 0.89], [0.13, 0.86], [0.02, 0.71], [0.2, 0.36], [0.27, 0.17], [0.36, 0.1]].map(([u, v]) => [x + u * S, y + v * S]);
    const p = rise(t, at[1] + 0.6, 1.4), n = Math.max(2, Math.ceil(p * shape.length));
    if (on) { g.line(shape.slice(0, n), C.good, 6); shape.slice(0, n).forEach(([u, v]) => g.dot(u, v, 7, C.good, '#fff')); }
    const d = t - at[2];
    if (d > 0) {
      const q = (d % 2.6) / 2.6, fall = clamp(q / 0.35), roll = clamp((q - 0.35) / 0.65);
      const bx = mix(750, 1000, roll), by = fall < 1 ? mix(140, 252, fall ** 2) : 252 + roll * roll * 390 - Math.sin(Math.min(1, roll * 2) * Math.PI) * 26;
      g.dot(bx, by, 24, C.accent, C.ink); g.text('形に沿って当たる', 1080, 300, { align: 'center', size: 26 });
    }
  },
  k: '当たり判定に使う絵だけ、オンにします。',
  good: 'PolygonCollider2D などを、そのまま使えます。', bad: '形の点の分だけ、データが少し増えます。', when: '絵の形に合わせた当たり判定が要るとき。',
});

const generateUiMaterial = topic('generateUiMaterial', material, 'uGUI 用マテリアルも作る', 'オフ', {
  f: ['uGUI の Image で描くための、専用のマテリアルを作る設定です。', 'オフのままだと、SpriteRenderer では描けますが、uGUI では描けません。', 'オンにすると uGUI でも描けて、Mask での切り抜きも使えます。'],
  paint(g, t, at, a) {
    const on = t > at[2] + 0.5, whole = jacketCut(a, 3, [0, 0, 1], 504);
    g.toggle('', on);
    [['SpriteRenderer (シーン)', 100], ['uGUI (Canvas)', 700]].forEach(([name, x], i) => {
      g.text(name, x + 240, 200, { align: 'center' });
      g.rect(x, 230, 480, 380, i ? '#e6e8f2' : '#cfe3ea'); g.box(x, 230, 480, 380, C.ink, 4);
      if (!i) { g.img(whole, x + 80, 270, 320, 320, { smooth: true }); return; }
      if (!on) { g.alpha(rise(t, at[1]), () => { g.mark(false, x + 240, 420, 60); g.text('描けない', x + 240, 530, { align: 'center', color: C.accent }); }); return; }
      const p = rise(t, at[2] + 0.5), ctx = g.ctx;
      g.alpha(p, () => { ctx.save(); ctx.beginPath(); ctx.arc(x + 140, 420, 110, 0, 7); ctx.clip(); g.rect(x + 30, 310, 220, 220, '#fff'); g.img(whole, x + 10, 290, 260, 260, { smooth: true }); ctx.restore(); g.dot(x + 140, 420, 110, null, C.ink); g.text('Mask で切り抜き', x + 140, 570, { align: 'center', size: 24 }); g.img(jacketCut(a, 1, [0, 0, 1], 504), x + 270, 310, 200, 200, { smooth: true }); });
    });
  },
  k: 'uGUI で使うなら必ずオン、SpriteRenderer だけならオフのままにします。',
  good: 'uGUI で描けて、同じセットなら、色違いが混ざっても１回の描画にまとまります。', bad: 'マテリアルが１つ増えます (約 690 B、実行時は約 2.3 KB)。', when: 'UI のアイコンや立ち絵に使うとき。',
});

const variantMaterials = topic('variantMaterials', material, '色違いごとのマテリアルを作っておく', 'オフ', {
  f: ['色違いを切り替えるためのマテリアルを、あらかじめ全部作って、保存しておく設定です。', 'オフのときは、表示した色の分だけを、ゲーム中に作ります。', 'オンにすると、初めて表示するときの処理はなくなりますが、全部の分のメモリを使います。'],
  paint(g, t, at, a) {
    const on = t > at[2] + 0.4, since = t - at[1], shown = on ? 2 : Math.floor(clamp(since / 1.4, 0, 2));
    g.toggle('', on);
    g.text('ゲームに表示した色', 60, 330, { size: 26 }); g.text('マテリアル', 60, 560, { size: 26 });
    for (let i = 0; i < 5; i++) {
      const x = 340 + i * 180, used = i < shown, have = on || used;
      g.box(x, 250, 150, 150, C.line, 3); if (used) g.img(jacketCut(a, i, [0, 0, 1], 240), x, 250, 150, 150, { smooth: true });
      if (used) g.arrow(x + 75, 410, x + 75, 486, { width: 4, p: on ? 1 : rise(since, (i + 1) * 1.4) });
      if (have) { g.dot(x + 75, 560, 54, ['#c98a3b', '#a5313c', '#3f7a4a', '#2f7f8c', '#6b4a94'][i], C.ink); g.dot(x + 58, 540, 13, '#ffffffaa'); } else g.dot(x + 75, 560, 54, null, C.line);
    }
    g.text(on ? '全部を、先に作ってある' : '表示した分だけ、その場で作る', 640, 660, { align: 'center' });
  },
  k: 'ふだんはオフのままで構いません。',
  good: '初めて表示するときの処理がありません。マテリアルを、アセットとして確認できます。', bad: '色違いの数だけ増えます。１つ約 560 B、実行時は１つ約 2.3 KB です。', when: '表示した瞬間のわずかな処理も避けたいとき。',
});

const baselineBlock = topic('baselineBlock', measure, '目安の画質', 'ASTC 8x8', {
  f: ['比べる相手にする、ふつうの圧縮の形式です。', '「元画像をそのまま圧縮したら、どれくらいか」を計算して、画質と容量を比べます。', '細かい形式を選ぶほど、目安の画質が上がるので、判定は厳しくなります。'],
  paint(g, t, at, a) {
    const i = step(t, [at[2] + 0.6], [0, 1]), f = a.facts;
    g.text(`目安: ${['ASTC 8x8', 'ASTC 4x4'][i]}`, 640, 140, { align: 'center', size: 34 });
    const src = jacketCut(a, 3, [0.44, 0.38, 0.14], 48);
    g.pic('目安 (そのまま圧縮)', keep(`base ${i}`, () => squeeze(src, i ? 4 : 8, 4)), 140, 240, 300); g.pic('このセット', keep('ours', () => squeeze(src, 6, 5)), 840, 240, 300);
    g.text('比べる', 640, 340, { align: 'center' }); g.arrow(600, 390, 460, 390); g.arrow(680, 390, 820, 390);
    g.alpha(rise(t, at[1] + 0.3), () => {
      const base = f.baseline * (i ? 4 : 1);
      g.bar('目安の容量', base / (f.baseline * 4), `約 ${Math.round(base / 1000)} KB`, { y: 580, color: '#8b90a5' }); g.bar('このセット', f.total / (f.baseline * 4), `約 ${Math.round(f.total / 1000)} KB`, { y: 632, color: C.good });
    });
  },
  k: '元々使う予定だった形式を選ぶと、置き換える前と後で比べられます。',
  good: '置き換えでどう変わるかを、実際の条件で比べられます。', bad: '注意点は、とくにありません。ゲームのデータには影響しません。', when: '今までの圧縮が 6x6 や 4x4 だったなら、それに合わせる。',
});

/** 元の絵と、輪郭が少しだけやわらかくなった絵の差。look = 目で見て気づく差に寄せる度合い。 */
const errorMap = (a, mode) => keep(`error ${mode}`, () => {
  const n = 72, src = jacketCut(a, 3, [0.4, 0.28, 0.3], n), p = reader(src), q = reader(resize(resize(src, 54), n));
  const mean = (r, x, y, d) => { const s = [0, 0, 0]; let c = 0; for (let j = -d; j <= d; j++) for (let i = -d; i <= d; i++) { r(x + i, y + j).slice(0, 3).forEach((v, k) => { s[k] += v; }); c++; } return s.map((v) => v / c); };
  const d3 = (u, v) => Math.hypot(u[0] - v[0], u[1] - v[1], u[2] - v[2]);
  return make(n, n, (x, y) => {
    let e;
    if (mode === 'psnr') e = d3(p(x, y), q(x, y)) / 46;
    else if (mode === 'flip') e = d3(mean(p, x, y, 1), mean(q, x, y, 1)) / 60;
    else { const mp = mean(p, x, y, 2)[1], mq = mean(q, x, y, 2)[1]; let vp = 0, vq = 0, c = 0; for (let j = -2; j <= 2; j++) for (let i = -2; i <= 2; i++) { const u = p(x + i, y + j)[1] - mp, w = q(x + i, y + j)[1] - mq; vp += u * u; vq += w * w; c += u * w; } e = (1 - (2 * c + 900) / (vp + vq + 900)) * 6; }
    return blend([255, 255, 255], [205, 25, 40], clamp(e));
  });
});
const qualityMetric = topic('qualityMetric', measure, '画質の測り方', 'FLIP', {
  f: ['元画像との近さを、何で測るかです。どれも、大きいほど近いことを表します。', 'FLIP は見て気づく差、SSIM は模様の似かた、PSNR は画素ごとの誤差です。', 'たとえば、輪郭がほんの少しやわらかくなっただけなら、FLIP は、あまり重く見ません。'],
  paint(g, t, at, a) {
    const src = jacketCut(a, 3, [0.4, 0.28, 0.3], 72);
    g.pic('元画像', src, 60, 170, 210); g.pic('少しやわらかい絵', keep('soft copy', () => resize(resize(src, 54), 72)), 60, 440, 210, 210, { smooth: true });
    [['flip', 'FLIP (既定)', '見て気づく差'], ['ssim', 'SSIM', '模様の似かた'], ['psnr', 'PSNR', '画素ごとの誤差']].forEach(([m, name, text], i) => {
      const x = 350 + i * 305;
      g.alpha(rise(t, 0.6 + i * 0.4), () => { g.pic(name, errorMap(a, m), x, 240, 280); g.box(x, 240, 280, 280, i || t < at[2] ? C.line : C.shared, i || t < at[2] ? 3 : 7); });
      g.alpha(rise(t, at[1] + 0.2 + i * 0.8), () => g.text(text, x + 140, 560, { align: 'center', size: 28 }));
    });
    g.text('赤いほど「違う」と数える', 795, 630, { align: 'center', size: 26, color: C.soft });
  },
  k: 'ふだんは FLIP のままにします。変えると、目標の画質の意味も変わります。',
  good: 'FLIP は、見た目ではほとんど分からない変化を、重く見すぎません。', bad: 'FLIP は、計算が少し重めです。測り方の違う数字どうしは、比べられません。', when: 'ほかの資料と、PSNR や SSIM で比べたいとき。',
});

/** 計測して、品質レポートに出す様子。rows = [名前, 値, 既に出ているか] */
function report(g, t, rows, on, start) {
  g.toggle('', on);
  const steps = ['ビルドする', '描いて比べる', 'レポートに出す'];
  steps.forEach((s, i) => { const dim = !on && i > 0; g.alpha(dim ? 0.3 : 1, () => { g.card(s, 60, 220 + i * 150, 340, 90, { on: on && Math.floor(Math.max(0, t - start) / 0.9) === i, color: C.magnified }); if (i < 2) g.arrow(230, 316 + i * 150, 230, 364 + i * 150); }); });
  g.rect(520, 200, 700, 440, '#ffffff'); g.box(520, 200, 700, 440, C.ink, 4); g.text('品質レポート', 550, 240, { size: 28 }); g.line([[520, 276], [1220, 276]], C.line, 3);
  rows.forEach(([name, value, always], i) => { g.text(name, 550, 326 + i * 74, { size: 28 }); const show = always ? 1 : on ? rise(t, start + 1.8 + i * 0.2) : 0; g.text('—', 1190, 326 + i * 74, { size: 28, align: 'right', color: `rgb(90 91 114 / ${1 - show})` }); g.alpha(show, () => g.text(value, 1190, 326 + i * 74, { size: 28, align: 'right', color: C.good })); });
}
const measureQuality = topic('measureQuality', measure, '画質を計測する', 'オン', {
  f: ['できあがった絵が、どれくらい元画像に近いかを計算して、表示する設定です。', '設定を変えて作り直したときに、良くなったか悪くなったかを、数字で比べられます。', 'ゲームのデータには入りません。自動調整がオンのときは、必ず計測します。'],
  paint(g, t, at, a) { const q = a.facts.quality; report(g, t, [['容量 (すべての色)', `${a.facts.total.toLocaleString('en-US')} B`, true], ...q.slice(0, 3).map((v, i) => [`色違い ${i + 1} の画質`, `${v.toFixed(1)} dB`])], true, 0.8); },
  k: 'ふだんはオンのままにします。',
  good: '設定を変えたときの、画質の変化を、数字で比べられます。', bad: 'ビルドが、少し遅くなります。', when: '設定が決まっていて、たくさんのセットを急いで作り直すときだけオフ。',
});
const measureBaseline = topic('measureBaseline', measure, '目安の画質も計測', 'オン', {
  f: ['「元画像をそのまま圧縮した場合」の、画質と容量も計算する設定です。', '並べて比べられるので、どれだけ小さく、きれいになったかが分かります。', '元画像を１枚ずつ圧縮するので時間がかかりますが、2 回目からは、前の結果を使います。'],
  paint(g, t, at, a) { const f = a.facts, mean = (v) => (v.reduce((s, x) => s + x, 0) / v.length).toFixed(1); report(g, t, [['このセットの容量', `${f.total.toLocaleString('en-US')} B`, true], ['このセットの画質 (平均)', `${mean(f.quality)} dB`, true], ['目安の容量', `${f.baseline.toLocaleString('en-US')} B`], ['目安の画質 (平均)', `${mean(f.baselineQuality)} dB`]], true, 0.8); },
  k: 'ふだんはオンのままにします。',
  good: 'ふつうの圧縮と比べて、どれくらい小さく、きれいになったかが分かります。', bad: '初めてのビルドでは、時間が余分にかかります。', when: '枚数の多いセットで、比べる必要がないときだけオフ。',
});

const compressionQuality = topic('compressionQuality', careful, 'ASTC 圧縮の丁寧さ', '100', {
  say: 'エーエスティーシー圧縮の丁寧さ',
  f: ['圧縮するときに、どれだけ多くの描き方を試して、良いものを選ぶかです。', '同じ 16 バイトでも、たくさん試すほど、元の絵に近い描き方が見つかります。'],
  paint(g, t, at, a) {
    const v = Math.round(slide(t, [at[1] + 0.4], [0, 100], 2.6) / 20) * 20, n = 1 + v / 10, src = jacketCut(a, 3, [0.45, 0.4, 0.055], 16);
    g.slider('丁寧さ', v / 100, String(v));
    g.pic('元のブロック', src, 60, 280, 260);
    for (let i = 0; i < 12; i++) { const x = 400 + (i % 4) * 110, y = 250 + Math.floor(i / 4) * 120, on = i < n; g.alpha(on ? 1 : 0.15, () => g.img(keep(`try ${i}`, () => { const p = reader(squeeze(src, [16, 8, 16, 8][i % 4], 2 + (i % 5))); return make(16, 16, (px, py) => shade(p(px, py), (noise(i, 2) - 0.5) * 30)); }), x, y, 100)); }
    g.text(`試す数 (イメージ): ${Math.round(n)}`, 615, 630, { align: 'center', size: 26 });
    g.arrow(850, 410, 930, 410);
    g.pic('選んだ描き方', keep(`best ${v}`, () => { const p = reader(squeeze(src, v < 40 ? 16 : 8, v < 40 ? 3 : v < 80 ? 4 : 7)); return make(16, 16, (x, y) => p(x, y)); }), 950, 280, 260);
    g.text('16 B のまま', 1080, 580, { align: 'center', size: 26, color: C.soft });
  },
  c: 'この例では、0 は 100 より画質が 0.5 dB 低く、容量も増えました。', compare: [['0', '61,408 B', '24.4 dB'], ['50', '55,852 B', '24.6 dB'], ['100 (既定)', '55,944 B', '24.9 dB']],
  k: '仕上げは 100、たくさん試している間は 50 くらいにします。',
  good: '大きいほど、同じ大きさのまま、きれいになります。', bad: '大きいほど、ビルドに時間がかかります。', when: '設定を何度も試すときに 50 へ下げ、最後に 100 へ戻す。',
});

const gridSearch = topic('gridSearch', careful, 'ブロックの境目探索品質', '10', {
  f: ['絵をブロックに分けるときの、区切りの位置を、どれだけ丁寧に探すかです。', '同じ模様でも、区切りがずれていると、ブロックの中身が違って、使い回せません。', 'ちょうどよい位置が見つかると、同じブロックが増えて、容量が減ります。'],
  paint(g, t, at) {
    const off = Math.round(t < at[2] ? 5 + 2 * Math.sin(t * 1.3) : mix(5, 0, glide(t, at[2] + 0.4, 1.6))), k = 7.5, x0 = 110, y0 = 200;
    // 柄 (0〜3) の並び。区切りがずれると 2 つの柄にまたがり、同じ組み合わせが 1 つもなくなる
    const rows = [[0, 0, 1, 2, 0], [1, 0, 3, 2, 1]], colors = ['#e2b04a', '#d9675a', '#8cc27a', '#c9a6e0'].map(rgb);
    const pic = keep('tiles', () => make(140, 48, (x, y) => { const k = rows[y < 24 ? 0 : 1][Math.floor(x / 28)], u = (x % 28) - 14, v = (y % 24) - 12, d = k % 2 ? Math.abs(u) + Math.abs(v) : Math.hypot(u, v); return d < 7 ? colors[k] : d < 9.5 ? rgb('#4a3326') : rgb('#4f8fa3'); }));
    g.img(pic, x0, y0, 140 * k, 48 * k);
    const good = off === 0, seen = new Set();
    rows.forEach((row, j) => row.forEach((kind, i) => {
      const x = i * 28 + off * 2; if (x + 28 > 140) return;
      const again = good && seen.has(kind); seen.add(kind);
      g.box(x0 + x * k + 4, y0 + j * 24 * k + 4, 28 * k - 8, 24 * k - 8, good ? (again ? C.shared : C.source) : '#fff', 7);
    }));
    g.text(good ? '緑 = 記録する　黄 = 使い回す (6 個)' : '使い回せるブロック: 0 個', 640, 610, { align: 'center', color: good ? C.good : C.accent });
  },
  c: 'この例では、100 にすると、容量が約３％減りました。', compare: [['0', '59,208 B', '25.1 dB'], ['10 (既定)', '55,944 B', '25.2 dB'], ['100', '54,448 B', '24.6 dB']],
  k: 'ふだんは 10 のまま、仕上げにもう少し減らしたいときに上げます。',
  good: '上げるほど、使い回しや縮小がよく効く位置が見つかりやすく、容量が減りやすくなります。', bad: '上げるほど、ビルドに時間がかかります。', when: '繰り返し模様の多い絵の仕上げに。',
});

const precision = topic('precision', careful, '判定精度', '100', {
  f: ['作る途中の「下書き」を、どれだけ正確に作るかです。', '拡大記録では、まず下書きを作って、どこが崩れるかを調べます。', '下げると早く終わりますが、崩れを多めに見積もって、拡大する箇所が増えがちです。'],
  paint(g, t, at, a) {
    const v = Math.round(slide(t, [at[2] + 0.6], [100, 0], 1.6) / 10) * 10, S = 300, src = jacketCut(a, 3, [0.4, 0.3, 0.2], 64), p = rise(t, at[1] + 0.2), rough = keep(`draft ${v}`, () => squeeze(src, v > 60 ? 6 : 8, v > 60 ? 5 : v > 30 ? 3 : 2));
    g.slider('判定精度', v / 100, String(v));
    g.pic('下書き', rough, 60, 250, S); g.arrow(380, 400, 450, 400);
    g.alpha(p, () => {
      g.pic('崩れる箇所を探す', src, 470, 250, S); g.arrow(790, 400, 860, 400); g.pic('仕上げ', src, 880, 250, S);
      const q = reader(src); let n = 0;
      for (let j = 0; j < 8; j++) for (let i = 0; i < 8; i++) { let lo = 255, hi = 0; for (let y = 0; y < 8; y++) for (let x = 0; x < 8; x++) { const l = q(i * 8 + x, j * 8 + y)[1]; lo = Math.min(lo, l); hi = Math.max(hi, l); } if (hi - lo > mix(150, 190, v / 100)) { n++; g.box(470 + i * S / 8 + 2, 250 + j * S / 8 + 2, S / 8 - 4, S / 8 - 4, C.magnified, 4); } }
      g.bar('拡大する箇所', n / 64, `${n} 個`, { y: 610 });
    });
  },
  c: 'この例では、0 にすると、容量が約 1.5 % 増えました。', compare: [['0', '56,772 B', '25.1 dB'], ['50', '55,852 B', '25.7 dB'], ['100 (既定)', '55,944 B', '25.2 dB']],
  k: '試している間は下げても構いませんが、仕上げは 100 に戻します。',
  good: '低いほど、早く作れます。50 で１秒ほど、50 未満で 2、3 秒ほど速くなります。', bad: '下げると拡大する箇所が増えて、容量が少し増えがちです。', when: '設定を何度も試すとき。自動調整がオンのときは、自動で決まる。',
});

const lz4AwareCost = topic('lz4AwareCost', careful, 'LZ4 で圧縮したあとの大きさで損得を判断', 'オン', {
  f: ['ブロックを使い回すかどうかの損得を、配布するときの大きさで判断する設定です。', '使い回すと、絵のデータは減りますが、四角形のデータが増えます。', '四角形のデータは LZ4 でよく縮むので、配布の大きさでは、使い回す方が得になります。'],
  paint(g, t, at) {
    const p = glide(t, at[2] + 0.8, 1.2), k = 4.4, y0 = 600;
    g.text(p > 0.5 ? 'LZ4 で圧縮したあと' : '圧縮する前', 640, 140, { align: 'center', size: 34 });
    [['別々に記録', 72, 8, 230], ['使い回す', 48, 34, 720]].forEach(([name, tex, quad, x], i) => {
      const a = tex * mix(1, 0.85, p) * k * (i ? 1 : 1), b = quad * mix(1, 0.55, p) * k, sum = tex * mix(1, 0.85, p) + quad * mix(1, 0.55, p);
      g.alpha(rise(t, i ? at[1] + 0.2 : 0.4), () => {
        g.rect(x, y0 - a, 220, a, C.magnified); g.rect(x, y0 - a - b, 220, b, C.shared);
        g.text('絵', x + 110, y0 - a / 2, { align: 'center', color: '#fff' }); if (b > 30) g.text('四角形', x + 110, y0 - a - b / 2, { align: 'center', size: 26 });
        g.text(name, x + 110, 640, { align: 'center' }); g.text(`計 ${sum.toFixed(0)}`, x + 240, y0 - a - b + 20, { size: 30, color: i === (p > 0.5 ? 1 : 0) ? C.good : C.ink });
      });
    });
    g.alpha(rise(t, at[1] + 1), () => g.text(p > 0.5 ? '使い回す方が小さい' : '別々の方が小さい', 640, 200, { align: 'center', color: C.good }));
  },
  c: 'この例では、オンの方が、配布サイズが約２％小さくなりました。', compare: [['オン (既定)', '配布 7,635 B', '26.3 dB'], ['オフ', '配布 7,796 B', '26.5 dB']],
  k: 'ふだんはオンのままで構いません。',
  good: '配布サイズ (LZ4 のアセットバンドル) が、少し小さくなります。', bad: '四角形が増えて、圧縮前の大きさや、描く頂点の数は、少し増えることがあります。', when: 'LZ4 を使わずに配布するときや、頂点の数を抑えたいときだけオフ。',
});

export default [filterMode, easuUse, easuMaxScale, leaveFsrToScreen, upscaleHint, snapPaletteCoords, noPadding, pixelsPerUnit, pivot, meshType, generatePhysicsShape, generateUiMaterial, variantMaterials, baselineBlock, qualityMetric, measureQuality, measureBaseline, compressionQuality, gridSearch, precision, lz4AwareCost];
