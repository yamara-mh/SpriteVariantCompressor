"""ドキュメントの比較画像に使う元画像を作る。

同梱のジャケット (パッケージの Samples~/JacketDemo/Art) と、ここで描く図形だけを使う。
使い方: python make_sources.py <出力フォルダ (Unity プロジェクトの Assets の中)>
"""
import math
import os
import random
import sys

from PIL import Image, ImageDraw, ImageFilter

HERE = os.path.dirname(os.path.abspath(__file__))
JACKET = os.path.join(HERE, '..', '..', 'Packages', 'com.yamara-mh.sprite-variant-compressor', 'Samples~', 'JacketDemo', 'Art')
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


def flat_char(hue):
    """大きな面を 2 段の陰で塗ったアニメ塗りの図形 (単純な面が広い)。"""
    W = H = 512
    im = Image.new('RGBA', (W, H), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    line = (35, 28, 30, 255)
    body, body_d = hsv(hue, 0.55, 0.9) + (255,), hsv(hue, 0.6, 0.7) + (255,)
    skin, skin_d = (250, 222, 200, 255), (232, 192, 170, 255)
    d.rounded_rectangle((120, 230, 392, 490), 60, fill=body, outline=line, width=5)
    d.rounded_rectangle((300, 236, 386, 484), 40, fill=body_d)
    d.ellipse((136, 40, 376, 270), fill=skin, outline=line, width=5)
    d.chord((136, 40, 376, 270), 300, 60, fill=skin_d)
    d.ellipse((196, 140, 226, 180), fill=line)
    d.ellipse((286, 140, 316, 180), fill=line)
    d.arc((226, 190, 286, 230), 20, 160, fill=line, width=5)
    d.rectangle((236, 300, 276, 470), fill=hsv(hue + 0.5, 0.5, 0.95) + (255,), outline=line, width=4)
    return im


def tiles(hue, noise, rnd, pitch=33, jitter=0):
    """小さな花を pitch px おきに並べた模様 (33 なら、ブロックに対して 1 px ずつずれる。44 ならブロック 2 つ分にそろう)。
    noise なら細かなノイズ入り。jitter なら花ごとに ±jitter px ずらす (手描きのぶれ)。"""
    W = H = 384
    im = Image.new('RGBA', (W, H), hsv(hue, 0.35, 0.92) + (255,))
    d = ImageDraw.Draw(im)
    petal, center, line = hsv(hue + 0.08, 0.7, 0.85) + (255,), (250, 220, 90, 255), (60, 40, 40, 255)
    for gy in range(6, H - 20, pitch):
        for gx in range(6, W - 20, pitch):
            cx, cy = gx + 10, gy + 10
            if jitter:
                cx, cy = cx + rnd.randint(-jitter, jitter), cy + rnd.randint(-jitter, jitter)
            for a in range(5):
                t = a * 2 * math.pi / 5
                px_, py_ = cx + 6 * math.cos(t), cy + 6 * math.sin(t)
                d.ellipse((px_ - 5, py_ - 5, px_ + 5, py_ + 5), fill=petal, outline=line)
            d.ellipse((cx - 4, cy - 4, cx + 4, cy + 4), fill=center, outline=line)
    if noise:
        px = im.load()
        for y in range(H):
            for x in range(W):
                r, g, b, a = px[x, y]
                e = rnd.randint(-5, 5)
                px[x, y] = (max(0, min(255, r + e)), max(0, min(255, g + e)), max(0, min(255, b + e)), a)
    return im


def noisy(im, rnd, amp):
    px = im.load()
    for y in range(im.height):
        for x in range(im.width):
            r, g, b, a = px[x, y]
            if a == 255:
                e = rnd.randint(-amp, amp)
                px[x, y] = (max(0, min(255, r + e)), max(0, min(255, g + e)), max(0, min(255, b + e)), a)
    return im


def shift_right_half(im, band=40):
    """右半分を、帯ごとに 1 px 外側へずらす (手描きで対称線が所々 1 画素ずれた絵)。"""
    src = im.copy()
    W, H = im.size
    px, sp = im.load(), src.load()
    for y in range(H):
        if (y // band) % 2 == 0:
            continue
        for x in range(W - 1, W // 2, -1):
            px[x, y] = sp[x - 1, y]
    return im


def shade_lr(im, amount):
    """左から右へ明るさを変える (左右でわずかに陰影が違う絵)。"""
    W = im.width
    px = im.load()
    for y in range(im.height):
        for x in range(W):
            r, g, b, a = px[x, y]
            f = 1 + amount * (x / W - 0.5)
            px[x, y] = (min(255, int(r * f)), min(255, int(g * f)), min(255, int(b * f)), a)
    return im


def tiles_mod(hue, kind, rnd, pitch=33):
    """繰り返し模様に、花ごとの違いを足す。dots = 孤立した 1 画素の点、clump = 3x3 の小さな塊、shade = 全体のなだらかな陰影。"""
    im = tiles(hue, False, rnd, pitch)
    W, H = im.size
    px = im.load()
    if kind == 'shade':
        for y in range(H):
            for x in range(W):
                r, g, b, a = px[x, y]
                f = 0.88 + 0.24 * (x + y) / (W + H)
                px[x, y] = (min(255, int(r * f)), min(255, int(g * f)), min(255, int(b * f)), a)
        return im
    for gy in range(6, H - 20, pitch):
        for gx in range(6, W - 20, pitch):
            cx, cy = gx + rnd.randint(0, 20), gy + rnd.randint(0, 20)
            c = (rnd.randint(0, 255), rnd.randint(0, 255), rnd.randint(0, 255), 255)
            if kind == 'dots':
                px[cx, cy] = c
            elif rnd.random() < 0.5:
                for yy in range(cy - 1, cy + 2):
                    for xx in range(cx - 1, cx + 2):
                        px[xx, yy] = c
    return im


def soft_glow(im, cx, cy, r, color):
    """やわらかいふちの光 (中心は濃く、外へなだらかに薄くなる)。"""
    px = im.load()
    for y in range(max(0, cy - r), min(im.height, cy + r)):
        for x in range(max(0, cx - r), min(im.width, cx + r)):
            d = math.hypot(x - cx, y - cy) / r
            r0, g0, b0, a0 = px[x, y]
            if a0 == 0 or d >= 1:
                continue
            t = (1 - d) ** 1.5
            px[x, y] = (int(r0 + (color[0] - r0) * t), int(g0 + (color[1] - g0) * t), int(b0 + (color[2] - b0) * t), a0)
    return im


def plaid():
    """斜線で塗った格子の布 (繊細な模様) と、無地の布・輪郭線。"""
    W = H = 320
    im = Image.new('RGBA', (W, H))
    px = im.load()
    for y in range(H):
        for x in range(W):
            u, v = x + 6 * math.sin(y / 60), y + 8 * math.sin(x / 70)
            sh = 1 - 0.25 * y / H
            a, b = (u % 80) < 34, (v % 80) < 34
            navy, cream = (62, 66, 82), (228, 214, 190)
            if a and b:
                c = cream
            elif a or b:
                c = cream if (x + y) % 4 < 2 else navy
            else:
                c = navy
            if 38 < (v % 80) < 42:
                c = (170, 92, 58) if (x - y) % 3 else c
            if y > 210 + 20 * math.sin(x / 50):
                c = (206, 150, 96)
            if abs(y - 210 - 20 * math.sin(x / 50)) < 1.2:
                c = (60, 40, 34)
            px[x, y] = tuple(int(t * sh) for t in c) + (255,)
    return im


def main(out):
    save(plaid(), os.path.join(out, 'plaid'), 'plaid')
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
    # 単純な面の広いアニメ塗り: 色違い 3 つ
    for i, h in enumerate([0.0, 0.33, 0.6]):
        save(flat_char(h), os.path.join(out, 'flat'), 'flat_%d' % i)
    # 繰り返し模様 (1 px ずつずれる): きれいなものと、ノイズ入り
    rnd = random.Random(3)
    for i, h in enumerate([0.95, 0.3, 0.55]):
        save(tiles(h, False, rnd), os.path.join(out, 'tiles'), 'tiles_%d' % i)
        save(tiles(h, True, rnd), os.path.join(out, 'tilesnoisy'), 'tilesnoisy_%d' % i)
    # 線対称でノイズ入り (左右がわずかに違う): 色違い 3 つ
    for i, h in enumerate([0.0, 0.33, 0.58]):
        save(noisy(emblem(h, False), rnd, 6), os.path.join(out, 'symnoisy'), 'symnoisy_%d' % i)
    # 線対称で、右半分が所々 1 px ずれたもの / 左右で陰影が違うもの
    for i, h in enumerate([0.0, 0.33, 0.58]):
        save(shift_right_half(emblem(h, False)), os.path.join(out, 'symshift'), 'symshift_%d' % i)
        save(shade_lr(emblem(h, False), 0.35), os.path.join(out, 'symshade'), 'symshade_%d' % i)
    # 繰り返し模様の花ごとに違いがあるもの
    for kind in ['dots', 'clump', 'shade']:
        rnd = random.Random(5)
        for i, h in enumerate([0.95, 0.3, 0.55]):
            save(tiles_mod(h, kind, rnd), os.path.join(out, 'tiles' + kind), 'tiles%s_%d' % (kind, i))
    # ブロック 2 つ分 (44 px) にそろえた繰り返し模様: 孤立した点入り / 花ごとに 1 px のぶれ / なだらかな陰影
    rnd = random.Random(7)
    for i, h in enumerate([0.95, 0.3, 0.55]):
        save(tiles_mod(h, 'dots', rnd, 44), os.path.join(out, 'tilesdots44'), 'tilesdots44_%d' % i)
        save(tiles(h, False, rnd, 44, 1), os.path.join(out, 'tilesjit44'), 'tilesjit44_%d' % i)
        save(tiles_mod(h, 'shade', rnd, 44), os.path.join(out, 'tilesshade44'), 'tilesshade44_%d' % i)
    # 表情差分のつもり (ふちのやわらかい違い): 2 つ目だけ胸にやわらかい光
    for i, n in enumerate(['amber', 'teal', 'violet']):
        im = jacket(n)
        if i == 1:
            soft_glow(im, 330, 210, 60, (255, 240, 120))
        save(im, os.path.join(out, 'exprsoft'), 'exprsoft_%d' % i)
    # ぼやけた絵 (半分に縮小してから元の大きさへ引き伸ばしたもの。縮小しても失うものが少ない)
    for n in ['amber', 'teal', 'violet']:
        im = jacket(n)
        im = im.resize((im.width // 2, im.height // 2), Image.LANCZOS).resize(im.size, Image.BILINEAR)
        save(im, os.path.join(out, 'blurry'), 'blurry_' + n)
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
