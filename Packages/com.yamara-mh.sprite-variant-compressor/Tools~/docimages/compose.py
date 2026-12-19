"""SVCDocRender の出力 (Temp/svcdoc) から、ドキュメントの比較画像を組み立てる。

使い方: python compose.py <Temp/svcdoc> <出力フォルダ (Documentation~/images)>
各図: 上の段 = 描画結果 (一部を拡大)、下の段 = 元画像との差 (見た目の色の差を 4 倍にして赤で表示) か区画のマップ。
"""
import csv
import os
import sys

from PIL import Image, ImageDraw, ImageFont

FONT = 'C:/Windows/Fonts/meiryo.ttc'
BG = (246, 246, 246, 255)
CHECK = [(205, 205, 205), (235, 235, 235)]


def font(size, bold=False):
    return ImageFont.truetype('C:/Windows/Fonts/meiryob.ttc' if bold else FONT, size)


def load_info(d):
    info = {}
    p = os.path.join(d, 'info.tsv')
    if not os.path.exists(p):
        return info
    for row in csv.reader(open(p, encoding='utf-8'), delimiter='\t'):
        if not row:
            continue
        kv = dict(c.split('=', 1) for c in row[1:])
        info[row[0]] = kv
    return info


def checker(w, h, s=8):
    im = Image.new('RGBA', (w, h))
    px = im.load()
    for y in range(h):
        for x in range(w):
            c = CHECK[((x // s) + (y // s)) % 2]
            px[x, y] = c + (255,)
    return im


def on_checker(im):
    bg = checker(im.width, im.height)
    bg.alpha_composite(im.convert('RGBA'))
    return bg


def lab(c):
    r, g, b = [v / 255.0 for v in c[:3]]
    def lin(v):
        return v / 12.92 if v <= 0.04045 else ((v + 0.055) / 1.055) ** 2.4
    r, g, b = lin(r), lin(g), lin(b)
    x = (0.4124 * r + 0.3576 * g + 0.1805 * b) / 0.95047
    y = 0.2126 * r + 0.7152 * g + 0.0722 * b
    z = (0.0193 * r + 0.1192 * g + 0.9505 * b) / 1.08883
    def f(t):
        return t ** (1 / 3) if t > 0.008856 else 7.787 * t + 16 / 116
    fx, fy, fz = f(x), f(y), f(z)
    return 116 * fy - 16, 500 * (fx - fy), 200 * (fy - fz)


def diff(a, b):
    """見た目の色の差 (ΔE、アルファは灰色の上に置いて比べる) を 4 倍にして赤で示す。"""
    a, b = a.convert('RGBA'), b.convert('RGBA')
    grey = Image.new('RGBA', a.size, (128, 128, 128, 255))
    fa, fb = grey.copy(), grey.copy()
    fa.alpha_composite(a)
    fb.alpha_composite(b)
    pa, pb = fa.load(), fb.load()
    out = Image.new('RGBA', a.size)
    po = out.load()
    cache = {}
    def L(c):
        v = cache.get(c)
        if v is None:
            v = cache[c] = lab(c)
        return v
    for y in range(a.height):
        for x in range(a.width):
            ca, cb = pa[x, y][:3], pb[x, y][:3]
            if ca == cb:
                e = 0
            else:
                la, lb = L(ca), L(cb)
                e = ((la[0] - lb[0]) ** 2 + (la[1] - lb[1]) ** 2 + (la[2] - lb[2]) ** 2) ** 0.5
            v = min(255, int(e * 4 * 255 / 100))
            po[x, y] = (255, 255 - v, 255 - v, 255)
    return out


def crop_zoom(im, box, zoom, nearest=True):
    if box:
        im = im.crop(box)
    if zoom != 1:
        im = im.resize((int(im.width * zoom), int(im.height * zoom)), Image.NEAREST if nearest else Image.BILINEAR)
    return im


def size_text(kv):
    if not kv:
        return ''
    return '%s B' % format(int(kv['total']), ',')


def q_text(kv, k):
    if not kv:
        return ''
    return '%.1f dB' % float(kv['q'].split(',')[k])


def figure(out, title, cols, rows, note=None):
    """cols: [(見出し, 小見出し)]、rows: [(行の名前, [画像])]。"""
    pad, head = 14, 80
    cw = max(im.width for _, ims in rows for im in ims)
    ch = [max(im.height for im in ims) for _, ims in rows]
    rowlab = 0 if len(rows) == 1 else 140
    tf, hf, sf = font(32, True), font(26, True), font(22)
    top = 60
    cw = max([cw] + [int(max(hf.getlength(h1), sf.getlength(h2))) + 8 for h1, h2 in cols])
    W = max(rowlab + pad + len(cols) * (cw + pad), int(tf.getlength(title)) + 2 * pad,
            int(sf.getlength(note)) + 2 * pad if note else 0)
    H = top + head + sum(h + pad for h in ch) + (44 if note else 6)
    fig = Image.new('RGBA', (W, H), BG)
    d = ImageDraw.Draw(fig)
    d.text((pad, 10), title, font=tf, fill=(30, 30, 30))
    for i, (h1, h2) in enumerate(cols):
        x = rowlab + pad + i * (cw + pad)
        d.text((x, top), h1, font=hf, fill=(20, 20, 20))
        d.text((x, top + 36), h2, font=sf, fill=(90, 90, 90))
    y = top + head
    for (rname, ims), h in zip(rows, ch):
        if rowlab:
            d.text((pad, y + h // 2 - 14), rname, font=sf, fill=(60, 60, 60))
        for i, im in enumerate(ims):
            x = rowlab + pad + i * (cw + pad)
            fig.alpha_composite(im.convert('RGBA'), (x, y))
        y += h + pad
    if note:
        d.text((pad, y), note, font=sf, fill=(90, 90, 90))
    fig.convert('RGB').save(out, optimize=True)


def compare(src_dir, out, name, title, configs, k=0, box=None, zoom=1, show='render+diff', note=None,
            src_scale=1, nearest=True, with_src=True):
    """configs: [(ラベル (SVCDocRender の名前), 見出し)]。show: render+diff / render / map / render+map。"""
    d = os.path.join(src_dir, name)
    info = load_info(d)
    src = Image.open(os.path.join(d, 'src_%d.png' % k)).convert('RGBA')
    if src_scale != 1:
        src = src.resize((src.width * src_scale, src.height * src_scale), Image.NEAREST)
    cols, top, bottom = [], [], []
    if with_src:
        cols.append(('元画像', ''))
        top.append(on_checker(crop_zoom(src, box, zoom, nearest)))
        if 'diff' in show:
            bottom.append(crop_zoom(Image.new('RGBA', src.size, (255, 255, 255, 255)), box, zoom))
        elif show == 'render+map':
            bottom.append(Image.new('RGBA', crop_zoom(src, box, zoom).size, BG))
    for label, head in configs:
        kv = info.get(label)
        r = Image.open(os.path.join(d, '%s_%d_render.png' % (label, k))).convert('RGBA')
        sub = '%s / %s' % (size_text(kv), q_text(kv, k)) if kv else ''
        cols.append((head, sub))
        if show == 'map':
            m = Image.open(os.path.join(d, '%s_%d_map.png' % (label, k))).convert('RGBA')
            top.append(crop_zoom(m, box, zoom, nearest))
            continue
        top.append(on_checker(crop_zoom(r, box, zoom, nearest)))
        if 'diff' in show:
            bottom.append(crop_zoom(diff(src, r), box, zoom))
        elif 'map' in show:
            m = Image.open(os.path.join(d, '%s_%d_map.png' % (label, k))).convert('RGBA')
            bottom.append(crop_zoom(m, box, zoom, nearest))
    if show == 'map' and with_src:
        top[0] = crop_zoom(src, box, zoom, nearest)
    rows = [('描画結果' if show != 'map' else '区画のマップ', top)]
    if bottom:
        rows.append(('元画像との差' if 'diff' in show else '区画のマップ', bottom))
    figure(out, title, cols, rows, note)


def main(src_dir, out_dir):
    os.makedirs(out_dir, exist_ok=True)
    O = lambda n: os.path.join(out_dir, n + '.png')
    J = (196, 120, 336, 260)  # ジャケットの襟とボタン
    size_q = '容量 (3 色合計) / 画質 FLIP'
    compare(src_dir, O('index'), 'index', 'インデックスの圧縮 (ブロックが小さいほど高画質・大容量)',
            [('4x4', 'ASTC 4x4'), ('6x6', 'ASTC 6x6'), ('8x8', 'ASTC 8x8 (既定)'), ('12x12', 'ASTC 12x12')],
            k=1, box=J, zoom=1.5, note='見出しの下: ' + size_q + '。差は見た目の色の差を 4 倍にして赤で表示')
    compare(src_dir, O('palette_size'), 'gridsize', 'パレットの大きさ (色の段階の細かさ)',
            [('16', '16'), ('32', '32 (既定)'), ('64', '64')], k=1, box=(20, 20, 236, 236), zoom=1.2, nearest=False,
            note='見出しの下: ' + size_q)
    compare(src_dir, O('palette_format'), 'palfmt', 'パレットの圧縮',
            [('raw', '無圧縮'), ('4x4', 'ASTC 4x4 (既定)'), ('8x8', 'ASTC 8x8'), ('12x12', 'ASTC 12x12')], k=1,
            box=(20, 20, 236, 236), zoom=1.1, nearest=False, note='見出しの下: ' + size_q)
    compare(src_dir, O('snap'), 'snap', 'パレットの位置を丸める',
            [('on', 'オン (既定)'), ('off', 'オフ')], k=1, box=(20, 20, 236, 236), zoom=1.5, nearest=False,
            note='見出しの下: ' + size_q)
    compare(src_dir, O('filter'), 'filter', 'フィルターモード (16 × 16 のドット絵を 8 倍で描画)',
            [('bilinear', 'バイリニア (既定)'), ('point', 'ポイント')], k=0, src_scale=8, show='render',
            note='見出しの下: ' + size_q)
    compare(src_dir, O('downscale'), 'downscale', '縮小率 0.5 と縮小のしかた',
            [('full', '縮小しない'), ('fit', '強調 (既定)'), ('area', 'エリア平均'), ('lanczos', 'Lanczos'),
             ('nearest', '最近傍')], k=0, box=J, zoom=1.2, note='強調 = 復元に合わせて強調。見出しの下: ' + size_q)
    compare(src_dir, O('optimize'), 'optimize', '画像の最適加工度 (細かなノイズを足した画像)',
            [('o0', '0'), ('o25', '25 (既定)'), ('o100', '100')], k=0, box=J, zoom=2,
            note='見出しの下: ' + size_q + '。加工度を上げるほど、ノイズが均されて元画像との差が増え、容量が減る')
    compare(src_dir, O('align'), 'align', '位置ズレの確認・補正 (2 枚目だけ右下へ 6, 4 px ずれた画像)',
            [('on', 'オン (既定)'), ('off', 'オフ')], k=1, show='map', zoom=0.6, nearest=False,
            note='見出しの下: ' + size_q + '。オフだと、ずれた分が「色違い特有のブロック」(白枠) になり容量が倍になる')
    compare(src_dir, O('share'), 'share', '類似ブロックを共有する・共有の許容誤差',
            [('off', '共有しない'), ('d1', 'ΔE 1'), ('d3', 'ΔE 3 (既定)'), ('d10', 'ΔE 10')], k=0, show='map', zoom=0.5,
            nearest=False, note='緑 = 共有元、黄 = 共有先。見出しの下: ' + size_q)
    compare(src_dir, O('fidelity'), 'fidelity', 'オリジナル維持度',
            [('f100', '100 (既定)'), ('f50', '50'), ('f0', '0')], k=0, box=J, zoom=2,
            note='見出しの下: ' + size_q + '。下げるほど共有が増えて小さくなり、元画像との差が増える')
    compare(src_dir, O('mirror'), 'mirror', '線対称の自動利用 (3 つ目の色違いだけ左に星)',
            [('noshare', '共有しない'), ('m10', '共有する (既定)')], k=2, show='map', zoom=0.8, nearest=False,
            note='黄 = 反対側の反転として共有したブロック。星のまわりは共有しない。見出しの下: 容量 (4 色合計) / 画質')
    compare(src_dir, O('shrink'), 'shrink', '単純な箇所を縮小記録・許容色変化量',
            [('off', 'オフ'), ('s1', 'ΔE 1'), ('s3', 'ΔE 3 (既定)'), ('s10', 'ΔE 10')], k=0, show='map', zoom=0.5,
            nearest=False, note='赤 = 縮小記録した所。見出しの下: ' + size_q)
    compare(src_dir, O('magnify'), 'magnify', '複雑な箇所を拡大記録・拡大記録の基準',
            [('off', 'オフ'), ('l2', '0.2'), ('l02', '0.02 (既定)'), ('l005', '0.005')], k=0, show='map', zoom=0.5,
            nearest=False, note='青 = 拡大記録した所。基準が小さいほど多く拡大する。見出しの下: ' + size_q)
    compare(src_dir, O('magnify_detail'), 'magnify', '拡大記録の効果 (襟の拡大)',
            [('off', 'オフ'), ('l02', 'オン (既定)'), ('l005', '基準 0.005')], k=0, box=J, zoom=2,
            note='見出しの下: ' + size_q)
    compare(src_dir, O('seam'), 'seamg', '解像度の境目をなじませる (グラデーションの球)',
            [('b0', '0 %'), ('b100', '100 % (既定)')], k=1, box=(20, 20, 236, 236), zoom=1.5, nearest=False,
            note='見出しの下: ' + size_q)
    compare(src_dir, O('variant_blocks'), 'variantown', '色違いごとのブロック (2 つ目の色違いだけ胸に星)',
            [('own', '既定'), ('none', '作らない (許容誤差 ΔE 30)')], k=1, box=(250, 120, 410, 280), zoom=2,
            show='render+map', note='白枠 = 色違い特有のブロック。作らないと容量は減るが、星の色も共通のパレットで表すため全体の画質が下がる')
    compare(src_dir, O('rdo'), 'rdo', 'RDO (LZ4 向け)',
            [('r0', '0 (既定)'), ('r50', '50'), ('r100', '100')], k=0, box=J, zoom=2,
            note='見出しの下: 容量 (圧縮前) / 画質。LZ4 で圧縮した大きさは 34,350 → 30,524 → 27,285 B')
    compare(src_dir, O('dice'), 'dice', 'インデックスを詰める (帯の高さ)',
            [('none', '詰めない'), ('d16', '16 px (既定)'), ('d64', '64 px')], k=0, show='map', zoom=0.6, nearest=False,
            note='紫の線 = 帯と区間。見出しの下: ' + size_q)


if __name__ == '__main__':
    main(sys.argv[1], sys.argv[2])
