// 「おまかせ」の項目 (設定を自動で決める、オリジナル維持度は basic.js)。
import { rise, glide, mix } from '../player/motion.js';
import { topic } from '../parts/item.js';
import { autoTune, originalFidelity } from './basic.js';
import { C, step, slide } from '../parts/figure.js';

const auto = 'おまかせ';

/** 試したビルドを時間の順に並べる。時間か回数の上限を超えた分は、点線の枠だけにする。 */
function builds(g, t, minutes, count, byTime) {
  const x0 = 140, unit = 168, y = 330, lengths = [1.6, 1.1, 1.0, 1.0, 0.9, 0.9];
  g.text('時間 (分)', x0, 560, { size: 26, color: C.soft });
  g.line([[x0, 500], [x0 + unit * 6, 500]], C.line, 4);
  for (let i = 0; i <= 6; i++) { g.line([[x0 + i * unit, 490], [x0 + i * unit, 510]], C.line, 4); g.text(i, x0 + i * unit, 530, { size: 24, align: 'center', color: C.soft }); }
  let at = 0, done = 0;
  lengths.forEach((n, i) => {
    const fits = i === 0 || (at + n <= minutes + 0.01 && i < count), x = x0 + at * unit;
    at += n;
    g.alpha(rise(t, 0.4 + i * 0.25), () => {
      if (fits) { done++; g.rect(x + 3, y, n * unit - 6, 110, i === 0 ? C.ink : C.magnified); } else g.box(x + 6, y + 3, n * unit - 12, 104, C.line, 4);
      g.text(`${i + 1} 回目`, x + (n * unit) / 2, y + 56, { size: 26, align: 'center', color: fits ? '#fff' : '#a5a7b8' });
    });
  });
  if (byTime) { const x = x0 + minutes * unit; g.line([[x, 290], [x, 500]], C.accent, 6); g.text('ここまで', x, 268, { size: 26, align: 'center', color: C.accent }); }
  g.text(`${done} 回試して、一番良いものを使う`, 640, 630, { align: 'center', size: 34 });
}

const autoTuneMinutes = topic('autoTuneMinutes', auto, '試行時間 (分)', '5.0 分', {
  f: ['自動調整で、設定を変えながらビルドを試す時間です。', '時間を延ばすと、試せる回数が増えます。１回目は、必ず行います。'],
  paint(g, t, at) {
    const v = slide(t, [at[1] + 0.8, at[1] + 2.8], [3, 1.5, 5], 1);
    g.slider('試行時間', v / 6, `${v.toFixed(1)} 分`);
    builds(g, t, v, 9, true);
  },
  k: '仕上げのときは長く、試している間は短くするのがおすすめです。',
  good: '長いほど多くの設定を試せて、より良い設定が見つかりやすくなります。', bad: '長いほどビルドに時間がかかります。', when: 'じっくり選びたいときは長く、早く結果を見たいときは短く。',
});

const autoTuneTrials = topic('autoTuneTrials', auto, '試行回数', '3 回', {
  f: ['自動調整で試す、ビルドの回数の上限です。', '「試行時間」と、どちらかに先に達したところで終わります。'],
  paint(g, t, at) {
    const v = step(t, [at[1] + 0.6, at[1] + 2.4], [3, 1, 5]);
    g.slider('試行回数', (v - 1) / 9, `${v} 回まで`);
    builds(g, t, 5.2, v, false);
  },
  k: '画質や容量が目標に届かないときは、回数を増やしてみましょう。',
  good: '少なくすると、早く終わります。', bad: '少ないと見直しが進まず、良い設定を見逃しやすくなります。', when: '目標に届かないときに増やす。時間が足りないときは「試行時間」も延ばす。',
});

const DB = 62, ZERO = 400;
/** 色違いごとの画質 (目安との差) の棒。line = 線を引く値、ok(v, i) = 緑にするか。 */
function quality(g, t, values, { line, name, ok }) {
  g.line([[200, ZERO], [1100, ZERO]], C.ink, 4);
  g.text('目安の\n画質', 100, ZERO - 20, { size: 24, align: 'center' });
  values.forEach((v, i) => {
    const x = 250 + i * 170, h = v * DB * rise(t, 0.3 + i * 0.12);
    g.rect(x, h > 0 ? ZERO - h : ZERO, 100, Math.abs(h), ok(v, i) ? C.good : C.accent);
    g.text(`${v > 0 ? '+' : v < 0 ? '−' : ''}${Math.abs(v).toFixed(1)}`, x + 50, v > 0 ? ZERO - h - 24 : ZERO - h + 24, { size: 26, align: 'center' });
    g.text(`色 ${i + 1}`, x + 50, 650, { size: 26, align: 'center', color: C.soft });
  });
  const y = ZERO - line * DB;
  g.line([[200, y], [1100, y]], C.shared, 6);
  g.text(name, 1240, y - 26, { size: 26, align: 'right', color: '#8a6200' });
}

const autoTuneMinDb = topic('autoTuneMinDb', auto, '最低限の画質 (dB)', '−1 dB', {
  f: ['すべての色違いが、必ず超えるべき画質の線です。', '元画像をそのまま ASTC にした「目安」との差で決めます。', '線に届かない色があれば、設定を見直して作り直します。'],
  paint(g, t, at) {
    const p = glide(t, at[2] + 0.8, 1.2), line = -1, values = [0.6, -0.4, 1.2, -1.8, 0.2].map((v, i) => mix(v, v + [0.2, 0.5, 0.1, 1.2, 0.3][i], p));
    quality(g, t, values, { line, name: '最低限', ok: (v) => v >= line });
    g.text(values.every((v) => v >= line) ? 'すべての色が線より上 → 合格' : '色 4 が線より下 → 見直す', 640, 160, { align: 'center', size: 34 });
  },
  c: 'この例では、0 から +2 dB に上げると、容量が約 14 % 増えて、画質も上がりました。', compare: [['−2 dB', '52,220 B', '23.5 dB'], ['0 dB', '53,436 B', '24.2 dB'], ['+2 dB', '60,744 B', '25.6 dB']],
  k: '少し粗くてもよいなら下げ、どの色も崩したくないなら上げます。',
  good: 'どの色違いも、決めた画質を下回りにくくなります。下げると容量を削れます。', bad: '上げるほどインデックスが細かくなりやすく、容量が増えます。', when: '一部の色だけ荒れるときに上げる。容量を優先するなら下げる。',
});

const autoTuneGoalDb = topic('autoTuneGoalDb', auto, '目標の画質 (dB)', '0 dB', {
  f: ['色違いのうち、１つでも超えればよい画質の線です。', '「最低限の画質」は全部の色、「目標の画質」は一番良い色で判定します。'],
  paint(g, t, at) {
    const line = slide(t, [at[1] + 2.6], [0, 1]), values = [-0.5, 0.3, 1.4, -0.8, -0.2];
    quality(g, t, values, { line, name: '目標', ok: (v, i) => i === 2 });
    g.box(250 + 2 * 170 - 14, ZERO - 1.4 * DB - 50, 128, 1.4 * DB + 60, C.shared, 6);
    g.text('一番良い色が超えていれば合格', 640, 160, { align: 'center', size: 34 });
  },
  c: 'この例では、目標を 2 dB 上げると、容量が約 14 % 増えました。', compare: [['0 dB (既定)', '53,436 B', '24.2 dB'], ['+2 dB', '60,744 B', '25.6 dB']],
  k: '主役の色をきれいに見せたいときに、上げてみましょう。',
  good: '主に見せる色の画質を保ちながら、ほかの色は最低限まで容量を削れます。', bad: '上げるほど、容量が増えます。', when: 'もっときれいにしたいときに上げる。最低限より低くすると、最低限だけで決まる。',
});

const autoTuneTradeoff = topic('autoTuneTradeoff', auto, '画質と容量の交換比', '1', {
  f: ['合格した設定の中から、どれを選ぶかの好みです。', '画質が 1 % 上がるなら、容量が何 % 増えてもよいか、という数です。', '大きいほど、容量が増えても、画質の良い設定を選びます。'],
  paint(g, t, at) {
    const n = step(t, [at[1] + 1.2, at[2] + 0.6, at[2] + 2.4], [1, 0.5, 2, 4]), tries = [[0, 0], [6, 9], [14, 14], [30, 20]];
    g.slider('交換比', n / 4, String(n));
    const X = (s) => 260 + s * 26, Y = (q) => 590 - q * 17;
    g.line([[230, 200], [230, 620], [1120, 620]], C.ink, 4);
    g.text('画質', 150, 230, { size: 28, align: 'center' });
    g.text('容量', 1160, 655, { size: 28, align: 'center' });
    const best = tries.reduce((b, p, i) => (p[1] * n - p[0] > tries[b][1] * n - tries[b][0] ? i : b), 0);
    const [bs, bq] = tries[best];
    g.line([[X(bs - 6), Y(bq - 6 / n)], [X(bs + 8), Y(bq + 8 / n)]], C.shared, 5);
    tries.forEach(([s, q], i) => g.alpha(rise(t, 0.3 + i * 0.2), () => {
      g.dot(X(s), Y(q), i === best ? 24 : 15, i === best ? C.good : '#a5a7b8');
      g.text(i ? `容量 +${s} %、画質 +${q} %` : '一番小さい', X(s) + 36, Y(q) + 28, { size: 24, color: i === best ? C.good : C.soft });
    }));
  },
  k: '0 にすると、合格した中で一番小さいものを選びます。',
  good: '「少し大きいが、ずっときれい」な設定を選ぶかどうかを、１つの値で決められます。', bad: '大きくするほど、容量の増えた設定が選ばれやすくなります。', when: '画質を優先するなら 2 くらい、容量を優先するなら 0.5 や 0 に。',
});

export default [autoTune, autoTuneMinutes, autoTuneTrials, autoTuneMinDb, autoTuneGoalDb, autoTuneTradeoff, originalFidelity];
