"""項目ごとの比較画像: 設定を変えた描画結果を比べ、違いが一番大きい所を切り出して並べる。

使い方: python item_figs.py <SVCDocRender.RunAll の出力 (SVCDocOut)> <出力フォルダ> [項目名 ...]
items.tsv (このスクリプトと同じフォルダ) の表示名・設定の順に並べる。
"""
import csv
import os
import sys

import numpy as np
from PIL import Image, ImageDraw, ImageFont

HERE = os.path.dirname(os.path.abspath(__file__))
BG = (246, 246, 246)
CELL = 168          # 1 枚の表示の大きさ (px)
WIN = 64            # 切り出す範囲 (元画像の px)
F = lambda s, b=False: ImageFont.truetype('C:/Windows/Fonts/meiryob.ttc' if b else 'C:/Windows/Fonts/meiryo.ttc', s)


def items():
    out = []
    for line in open(os.path.join(HERE, 'items.tsv'), encoding='utf-8'):
        line = line.rstrip('\n')
        if not line or line[0] == '#':
            continue
        name, folder, scale, cfg = line.split('\t')
        labels = [c[:c.index('=')] for c in cfg.split(';')]
        out.append((name, folder, int(scale), labels))
    return out


def info(d):
    res = {}
    p = os.path.join(d, 'info.tsv')
    for row in csv.reader(open(p, encoding='utf-8'), delimiter='\t'):
        if row:
            res[row[0]] = dict(c.split('=', 1) for c in row[1:])
    return res


def flat(im):
    """灰色の上に置いた RGB (アルファの違いも色の違いとして数える)。"""
    a = np.asarray(im.convert('RGBA'), dtype=np.float32) / 255
    return a[..., :3] * a[..., 3:] + 0.5 * (1 - a[..., 3:])


def checker(w, h, s=8):
    y, x = np.mgrid[0:h, 0:w]
    v = np.where(((x // s) + (y // s)) % 2 == 0, 205, 235).astype(np.uint8)
    return Image.fromarray(np.stack([v, v, v, np.full_like(v, 255)], -1), 'RGBA')


def on_checker(im):
    bg = checker(im.width, im.height)
    bg.alpha_composite(im.convert('RGBA'))
    return bg.convert('RGB')


def diff_img(a, b):
    """元画像との差を赤で示す (灰色の上に置いた RGB の差を 8 倍。白いほど近い)。"""
    d = np.clip(np.sqrt(((flat(a) - flat(b)) ** 2).sum(-1)) * 8 / np.sqrt(3), 0, 1)
    v = (255 * (1 - d)).astype(np.uint8)
    return Image.fromarray(np.stack([np.full_like(v, 255), v, v], -1), 'RGB')


def blur(a, r):
    """r × r の箱で平均する (大きさはそのまま)。"""
    c = np.pad(a, ((1, 0), (1, 0), (0, 0))).cumsum(0).cumsum(1)
    h, w = a.shape[:2]
    y0 = np.clip(np.arange(h) - r // 2, 0, h); y1 = np.clip(y0 + r, 0, h)
    x0 = np.clip(np.arange(w) - r // 2, 0, w); x1 = np.clip(x0 + r, 0, w)
    s = c[y1][:, x1] - c[y0][:, x1] - c[y1][:, x0] + c[y0][:, x0]
    return s / ((y1 - y0)[:, None, None] * (x1 - x0)[None, :, None])


# 配布サイズ (LZ4) を減らすための項目: 容量の代わりに配布サイズを書く
LZ4_ITEMS = {'rdoDeltaE', 'uniformBlockDeltaE', 'lz4AwareCost'}
USED = {}  # 元画像のフォルダ → ほかの項目で使った場所 (x, y, win)。同じ所ばかりにならないようにする


def best_window(renders, win, used=()):
    """全部の色違いで、設定どうしの差の合計が一番大きい win × win の場所 (色違い, x, y, 差の平均)。
    ほかの項目で使った場所と半分以上重なる所は、差が一番大きい所の 6 割以上あるときだけ避ける。"""
    maps = []
    for k, rs in enumerate(renders):
        # 画素ごとのディザの違いより、まとまった違い (色・形の差) を拾うため、4 × 4 の平均どうしで比べる
        fs = [blur(flat(r), 4) for r in rs]
        diff = np.zeros(fs[0].shape[:2], np.float32)
        for i in range(len(fs)):
            for j in range(i + 1, len(fs)):
                diff += np.abs(fs[i] - fs[j]).sum(-1)
        h, w = diff.shape
        ww, wh = min(win, w), min(win, h)
        ii = np.pad(diff.cumsum(0).cumsum(1), ((1, 0), (1, 0)))
        s = ii[wh:, ww:] - ii[:-wh, ww:] - ii[wh:, :-ww] + ii[:-wh, :-ww]
        maps.append(s / (ww * wh))
    top = max(float(m.max()) for m in maps)
    best = None
    for k, m in enumerate(maps):
        m = m.copy()
        for ux, uy, uw in used:
            h = uw // 2
            m[max(0, uy - h):uy + h + 1, max(0, ux - h):ux + h + 1] = -1
        y, x = np.unravel_index(np.argmax(m), m.shape)
        if best is None or m[y, x] > best[3]:
            best = (k, int(x), int(y), float(m[y, x]))
    if best[3] < 0.6 * top:
        k = int(np.argmax([m.max() for m in maps]))
        y, x = np.unravel_index(np.argmax(maps[k]), maps[k].shape)
        best = (k, int(x), int(y), top)
    return best


def figure(src_dir, out_dir, name, labels, scale, title, folder=''):
    d = os.path.join(src_dir, name)
    inf = info(d)
    n = len(labels)
    K = len([f for f in os.listdir(d) if f.startswith('src_')])
    renders = [[Image.open(os.path.join(d, 'c%d_%d_render.png' % (i, k))) for i in range(n)] for k in range(K)]
    srcs = [Image.open(os.path.join(d, 'src_%d.png' % k)).convert('RGBA') for k in range(K)]
    if scale != 1:
        srcs = [s.resize((s.width * scale, s.height * scale), Image.NEAREST) for s in srcs]
    win = min(WIN * scale, renders[0][0].width, renders[0][0].height)
    used = USED.setdefault(folder, [])
    k, x, y, v = best_window(renders, win, used)
    used.append((x, y, win))
    box = (x, y, x + win, y + win)
    zoom = lambda im: im.crop(box).resize((CELL, CELL), Image.NEAREST)
    # 1 列目: 全体と切り出した場所
    thumb = on_checker(srcs[k])
    t = thumb.copy()
    t.thumbnail((CELL, CELL))
    f = t.width / thumb.width
    dr = ImageDraw.Draw(t)
    dr.rectangle((box[0] * f, box[1] * f, box[2] * f, box[3] * f), outline=(230, 40, 40), width=3)
    blank = Image.new('RGB', (CELL, CELL), BG)
    cols = [('全体', '色違い %d' % (k + 1), t, blank), ('元画像', '', on_checker(zoom(srcs[k])), blank)]
    for i, lab in enumerate(labels):
        kv = inf.get('c%d' % i, {})
        sub = ''
        if kv:
            sub = '%s B / %.1f dB' % (format(int(kv['total']), ','), float(kv['q'].split(',')[k]))
            if name in LZ4_ITEMS:
                sub = '配布 %s B / %.1f dB' % (format(int(kv['dist']), ','), float(kv['q'].split(',')[k]))
        cols.append((lab, sub, on_checker(zoom(renders[k][i])), diff_img(zoom(srcs[k]), zoom(renders[k][i]))))
    pad, top = 10, 40
    hf, sf, tf = F(16, True), F(13), F(19, True)
    cw = max([CELL] + [int(max(hf.getlength(a), sf.getlength(b))) + 6 for a, b, _, _ in cols])
    W = pad + len(cols) * (cw + pad)
    H = top + 44 + 2 * CELL + 2 * pad + (22 if v < 0.002 else 0)
    W = max(W, int(tf.getlength(title)) + 2 * pad)
    fig = Image.new('RGB', (W, H), BG)
    dr = ImageDraw.Draw(fig)
    dr.text((pad, 8), title, font=tf, fill=(30, 30, 30))
    for i, (a, b, im, df) in enumerate(cols):
        cx = pad + i * (cw + pad)
        dr.text((cx, top), a, font=hf, fill=(20, 20, 20))
        dr.text((cx, top + 21), b, font=sf, fill=(100, 100, 100))
        fig.paste(im, (cx, top + 44))
        fig.paste(df, (cx, top + 44 + CELL + pad))
    dr.text((pad, top + 44 + CELL + pad + CELL // 2 - 30), '下の段:\n元画像との差\n(8 倍、赤)', font=sf, fill=(100, 100, 100))
    if v < 0.002:
        dr.text((pad, top + 44 + 2 * CELL + pad + 4), 'この画像では描画結果にほとんど違いが出ません', font=sf, fill=(150, 60, 60))
    path = os.path.join(out_dir, 'item_%s.png' % name)
    fig.save(path, optimize=True)
    return path, v


def main(src_dir, out_dir, only=None):
    os.makedirs(out_dir, exist_ok=True)
    for name, folder, scale, labels in items():
        if only and name not in only:
            continue
        if not os.path.exists(os.path.join(src_dir, name, 'info.tsv')):
            print('skip', name)
            continue
        title = TITLES.get(name, name)
        path, v = figure(src_dir, out_dir, name, labels, scale, title, folder)
        if v < 0.002:
            # 描画結果に違いが出ない項目は画像を置かない (README は説明文だけになる)
            os.remove(path)
            print('%-22s %.4f (違いなし、画像なし)' % (name, v))
        else:
            print('%-22s %.4f %s' % (name, v, os.path.basename(path)))


TITLES = {}
for line in open(os.path.join(HERE, 'titles.tsv'), encoding='utf-8') if os.path.exists(os.path.join(HERE, 'titles.tsv')) else []:
    a, b = line.rstrip('\n').split('\t')
    TITLES[a] = b

if __name__ == '__main__':
    main(sys.argv[1], sys.argv[2], sys.argv[3:] or None)
