"""ドキュメントの比較画像に使う元画像を作る。

同梱のジャケット (Samples~/JacketDemo/Art) と、ここで描く図形だけを使う。
使い方: python make_sources.py <出力フォルダ (Unity プロジェクトの Assets の中)>
"""
import math
import os
import random
import sys

from PIL import Image, ImageDraw, ImageFilter

HERE = os.path.dirname(os.path.abspath(__file__))
JACKET = os.path.join(HERE, '..', '..', 'Samples~', 'JacketDemo', 'Art')
NAMES = ['amber', 'crimson', 'forest', 'teal', 'violet']


def jacket(name):
    return Image.open(os.path.join(JACKET, 'jacket_%s.png' % name)).convert('RGBA')


def save(im, folder, name):
    os.makedirs(folder, exist_ok=True)
    im.save(os.path.join(folder, name + '.png'))


def hsv(h, s, v):
    i = int(h * 6) % 6
    f = h * 6 - int(h * 6)
    p, q, t = v * (1 - s), v * (1 - f * s), v * (1 - (1 - f) * s)
    r, g, b = [(v, t, p), (q, v, p), (p, v, t), (p, q, v), (t, p, v), (v, p, q)][i]
    return int(r * 255), int(g * 255), int(b * 255)


def emblem(hue, badge):
    """左右対称の盾の紋章 (陰影つき)。badge なら左側にだけ星のバッジ。"""
    W = H = 384
    im = Image.new('RGBA', (W, H), (0, 0, 0, 0))
    px = im.load()
    base = hsv(hue, 0.65, 0.85)
    dark = hsv(hue, 0.75, 0.45)
    for y in range(H):
        for x in range(W):
            u = (x - W / 2) / (W * 0.42)
            v = (y - 30) / (H - 60)
            if v < 0 or v > 1:
                continue
            half = 1.0 if v < 0.55 else math.sqrt(max(0.0, 1 - ((v - 0.55) / 0.45) ** 2))
            if abs(u) > half:
                continue
            edge = half - abs(u)
            if edge < 0.06 or v < 0.02 or v > 0.985:
                px[x, y] = (40, 32, 28, 255)  # 縁取り
                continue
            shade = 0.75 + 0.25 * math.cos(u * 1.4) - 0.25 * v
            c = tuple(int(min(255, ch * shade)) for ch in base)
            if abs(u) < 0.08 or abs(v - 0.42) < 0.035:
                c = dark  # 十字の帯
            px[x, y] = c + (255,)
    d = ImageDraw.Draw(im)
    for sx in (-1, 1):  # 左右対称の丸い飾り
        cx = W / 2 + sx * 80
        d.ellipse((cx - 26, 120 - 26, cx + 26, 120 + 26), fill=(245, 225, 150, 255), outline=(40, 32, 28, 255), width=4)
    if badge:
        cx, cy, r = W / 2 - 80, 250, 34
        pts = []
        for i in range(10):
            a = -math.pi / 2 + i * math.pi / 5
            rr = r if i % 2 == 0 else r * 0.45
            pts.append((cx + rr * math.cos(a), cy + rr * math.sin(a)))
        d.polygon(pts, fill=(250, 250, 250, 255), outline=(40, 32, 28, 255))
    return im


def gradient_ball(hue):
    """なめらかなグラデーションの球と、ふちの細い線。"""
    W = H = 256
    im = Image.new('RGBA', (W, H), (0, 0, 0, 0))
    px = im.load()
    for y in range(H):
        for x in range(W):
            dx, dy = (x - 128) / 110, (y - 128) / 110
            r2 = dx * dx + dy * dy
            if r2 > 1:
                continue
            nz = math.sqrt(1 - r2)
            l = max(0.0, (-dx * 0.5 - dy * 0.6 + nz * 0.62))
            c = hsv(hue, 0.7 - 0.5 * l ** 4, 0.25 + 0.75 * l)
            px[x, y] = c + (255,)
    d = ImageDraw.Draw(im)
    d.ellipse((18, 18, 238, 238), outline=(30, 24, 20, 255), width=3)
    return im


def pixel_hero(pal):
    """16 x 16 のドット絵。"""
    art = [
        '......1111......',
        '.....122221.....',
        '....12222221....',
        '....13333331....',
        '....13433431....',
        '....13333331....',
        '.....133331.....',
        '...1122222211...',
        '..122222222221..',
        '..123222222321..',
        '..133222222331..',
        '...1122552211...',
        '....12211221....',
        '....12211221....',
        '...1111..1111...',
        '................',
    ]
    im = Image.new('RGBA', (16, 16), (0, 0, 0, 0))
    for y, row in enumerate(art):
        for x, ch in enumerate(row):
            if ch != '.':
                im.putpixel((x, y), pal[int(ch)] + (255,))
    return im


def main(out):
    random.seed(1)
    # 線対称: 色違い 4 つ、3 つ目だけ左にバッジ
    for i, h in enumerate([0.0, 0.33, 0.58, 0.8]):
        save(emblem(h, i == 2), os.path.join(out, 'sym'), 'sym_%d' % i)
    # グラデーション: 色違い 3 つ
    for i, h in enumerate([0.02, 0.36, 0.62]):
        save(gradient_ball(h), os.path.join(out, 'grad'), 'grad_%d' % i)
    # ドット絵: 色違い 3 つ
    pals = [
        {1: (30, 20, 20), 2: (200, 40, 40), 3: (250, 210, 170), 4: (20, 20, 60), 5: (240, 200, 40)},
        {1: (30, 20, 20), 2: (40, 120, 220), 3: (250, 210, 170), 4: (20, 20, 60), 5: (200, 200, 210)},
        {1: (30, 20, 20), 2: (60, 170, 60), 3: (230, 190, 150), 4: (20, 20, 60), 5: (120, 70, 30)},
    ]
    for i, pal in enumerate(pals):
        save(pixel_hero(pal), os.path.join(out, 'pixel'), 'pixel_%d' % i)
    # 表情差分のつもり: ジャケットの 3 色、2 つ目だけ胸に星のワッペン
    for i, n in enumerate(['amber', 'teal', 'violet']):
        im = jacket(n)
        if i == 1:
            d = ImageDraw.Draw(im)
            cx, cy, r = 330, 200, 40
            pts = [(cx + (r if k % 2 == 0 else r * 0.45) * math.cos(-math.pi / 2 + k * math.pi / 5),
                    cy + (r if k % 2 == 0 else r * 0.45) * math.sin(-math.pi / 2 + k * math.pi / 5)) for k in range(10)]
            d.polygon(pts, fill=(255, 230, 60, 255), outline=(60, 40, 0, 255))
        save(im, os.path.join(out, 'expr'), 'expr_%d' % i)
    # ノイズ・ディザ入り: ジャケットの 3 色に細かなノイズを足したもの
    for n in ['amber', 'teal', 'violet']:
        im = jacket(n)
        px = im.load()
        for y in range(im.height):
            for x in range(im.width):
                r, g, b, a = px[x, y]
                if a == 255:
                    e = random.randint(-6, 6)
                    px[x, y] = (max(0, min(255, r + e)), max(0, min(255, g + e)), max(0, min(255, b + e)), a)
        save(im, os.path.join(out, 'noisy'), 'noisy_' + n)
    # 単純描画: 1 枚だけ
    save(jacket('teal'), os.path.join(out, 'single'), 'single_0')
    # 位置ズレ: ジャケットの 3 色、2 つ目を (+6, +4) ずらしたもの
    for i, n in enumerate(['amber', 'teal', 'violet']):
        im = jacket(n)
        if i == 1:
            moved = Image.new('RGBA', im.size, (0, 0, 0, 0))
            moved.paste(im, (6, 4))
            im = moved
        save(im, os.path.join(out, 'shifted'), 'shifted_%d' % i)


if __name__ == '__main__':
    main(sys.argv[1])
