"""トランプ 54 枚 (52 + ジョーカー 2) の検証用画像を Assets/TestImages/Cards に書き出す。

記号・数字は同じ絵を画素単位で同じ位置合わせで貼るので、カードの間・カードの中で完全に同じ絵が何度も出てくる
(色違い特有のブロックを、ほかの色違い・ほかの位置と使い回せるかの検証用)。下半分は 180° 回した絵。
"""
import math
import os
from PIL import Image, ImageChops, ImageDraw, ImageFont

W, H, S = 320, 448, 4
OUT = os.path.join(os.path.dirname(__file__), "..", "..", "Assets", "TestImages", "Cards")
RED, BLACK = (200, 30, 45), (28, 30, 38)
SUITS = {"spade": BLACK, "heart": RED, "diamond": RED, "club": BLACK}
RANKS = ["A", "2", "3", "4", "5", "6", "7", "8", "9", "10", "J", "Q", "K"]
FONT = "C:/Windows/Fonts/georgiab.ttf"


def suit_shape(d, suit, x, y, s, c):
    """左上 (x, y)、一辺 s の正方形に記号を描く。"""
    p = lambda u, v: (x + u * s, y + v * s)
    e = lambda cx, cy, r: d.ellipse([*p(cx - r, cy - r), *p(cx + r, cy + r)], fill=c)
    if suit == "diamond":
        d.polygon([p(.5, .02), p(.86, .5), p(.5, .98), p(.14, .5)], fill=c)
    elif suit == "heart":
        pts = [(16 * math.sin(t) ** 3, 13 * math.cos(t) - 5 * math.cos(2 * t) - 2 * math.cos(3 * t) - math.cos(4 * t))
               for t in (i * math.pi / 90 for i in range(180))]
        d.polygon([p(.5 + u / 34, .46 - v / 34) for u, v in pts], fill=c)
    elif suit == "spade":
        pts = [(16 * math.sin(t) ** 3, 13 * math.cos(t) - 5 * math.cos(2 * t) - 2 * math.cos(3 * t) - math.cos(4 * t))
               for t in (i * math.pi / 90 for i in range(180))]
        d.polygon([p(.5 + u / 36, .42 + v / 36) for u, v in pts], fill=c)
        d.polygon([p(.5, .5), p(.68, .97), p(.32, .97)], fill=c)
    else:
        e(.5, .25, .21), e(.27, .56, .21), e(.73, .56, .21), e(.5, .48, .12)
        d.polygon([p(.5, .45), p(.68, .97), p(.32, .97)], fill=c)


def stamp(w, h, draw):
    """透明な w × h に S 倍で描いて縮める。"""
    im = Image.new("RGBA", (w * S, h * S), (0, 0, 0, 0))
    draw(ImageDraw.Draw(im))
    return im.convert("RGBa").resize((w, h), Image.LANCZOS).convert("RGBA")


def pip(suit, size):
    return stamp(size, size, lambda d: suit_shape(d, suit, 0, 0, size * S, SUITS[suit]))


def text(t, size, c, w, h):
    f = ImageFont.truetype(FONT, size * S)
    return stamp(w, h, lambda d: d.text((w * S / 2, h * S / 2), t, font=f, fill=c, anchor="mm"))


def blank():
    def go(d):
        d.rounded_rectangle([2 * S, 2 * S, (W - 2) * S, (H - 2) * S], 20 * S, fill=(250, 248, 242), outline=(120, 116, 110), width=2 * S)
    return stamp(W, H, go)


def both(card, im, x, y):
    """左上に貼り、180° 回して右下にも貼る。"""
    card.alpha_composite(im, (x, y))
    card.alpha_composite(im.transpose(Image.ROTATE_180), (W - x - im.width, H - y - im.height))


def pips(card, suit, n):
    im, s = pip(suit, 52), 52
    L, C, R = 84, 134, 184
    rows = {4: (62, 334), 5: (62, 334), 6: (62, 198, 334), 7: (62, 198, 334), 8: (62, 198, 334), 9: (62, 152, 244, 334), 10: (62, 152, 244, 334)}
    at = []
    if n <= 3:
        at = [(C, 62), (C, 334)] + ([(C, 198)] if n == 3 else [])
    else:
        at = [(x, y) for y in rows[n] for x in (L, R)]
        if n in (5, 9):
            at.append((C, 198))
        if n in (7, 8):
            at.append((C, 130))
        if n == 8:
            at.append((C, 266))
        if n == 10:
            at += [(C, 107), (C, 289)]
    for x, y in at:
        flip = y + s / 2 > H / 2 + 1
        card.alpha_composite(im.transpose(Image.ROTATE_180) if flip else im, (x, y))


def face(card, suit, rank):
    """絵札: 枠の中に、上半身を描いて 180° 回して下にもつなげる。"""
    fx, fy, fw = 70, 56, W - 140
    fh = H // 2 - fy
    c = SUITS[suit]
    robe = {"spade": (44, 72, 132), "heart": (186, 44, 52), "diamond": (206, 120, 36), "club": (40, 112, 84)}[suit]
    gold, skin, line = (232, 184, 62), (246, 214, 184), (40, 34, 40)
    hair = {"J": (150, 92, 44), "Q": (92, 54, 36), "K": (206, 200, 190)}[rank]

    def go(d):
        q = lambda *v: [a * S for a in v]
        d.rectangle(q(0, 0, fw, fh), fill=(255, 250, 226))
        for i in range(-10, 12):  # 背景の菱形の模様
            d.line(q(i * 20, 0, i * 20 + fh, fh), fill=(240, 226, 184), width=S)
            d.line(q(i * 20 + fh, 0, i * 20, fh), fill=(240, 226, 184), width=S)
        m = fw / 2
        d.polygon(q(m - 78, fh, m - 60, 104, m - 22, 88, m + 22, 88, m + 60, 104, m + 78, fh), fill=robe, outline=line, width=2 * S)
        d.polygon(q(m - 20, 88, m + 20, 88, m + 12, fh, m - 12, fh), fill=gold, outline=line, width=S)
        for k in range(5):
            d.ellipse(q(m - 4, 100 + k * 14, m + 4, 108 + k * 14), fill=c)
        for sx in (-1, 1):
            for k in range(4):
                d.ellipse(q(m + sx * (34 + k * 7) - 5, 112 + k * 14, m + sx * (34 + k * 7) + 5, 122 + k * 14), fill=gold, outline=line, width=S)
        d.ellipse(q(m - 34, 36, m + 34, 96), fill=hair, outline=line, width=2 * S)
        if rank == "Q":
            d.ellipse(q(m - 38, 62, m - 16, 108), fill=hair, outline=line, width=2 * S)
            d.ellipse(q(m + 16, 62, m + 38, 108), fill=hair, outline=line, width=2 * S)
        d.ellipse(q(m - 23, 40, m + 23, 92), fill=skin, outline=line, width=2 * S)
        if rank == "K":
            d.pieslice(q(m - 23, 46, m + 23, 104), 20, 160, fill=hair, outline=line, width=S)
        for sx in (-1, 1):
            d.ellipse(q(m + sx * 9 - 3, 60, m + sx * 9 + 3, 66), fill=line)
            d.line(q(m + sx * 14, 55, m + sx * 5, 54), fill=line, width=2 * S)
        d.arc(q(m - 7, 70, m + 7, 82), 20, 160, fill=(176, 60, 60), width=2 * S)
        if rank == "J":
            d.polygon(q(m - 32, 46, m - 26, 22, m + 30, 18, m + 32, 46), fill=robe, outline=line, width=2 * S)
            d.ellipse(q(m + 18, 4, m + 34, 32), fill=gold, outline=line, width=S)
        else:
            top = 10 if rank == "K" else 18
            d.polygon(q(m - 30, 46, m - 34, top + 6, m - 16, 32, m, top, m + 16, 32, m + 34, top + 6, m + 30, 46), fill=gold, outline=line, width=2 * S)
            for sx in (-20, 0, 20):
                d.ellipse(q(m + sx - 4, 36, m + sx + 4, 44), fill=c)

    half = stamp(fw, fh, go)
    card.alpha_composite(half, (fx, fy))
    card.alpha_composite(half.transpose(Image.ROTATE_180), (fx, H // 2))
    ImageDraw.Draw(card).rectangle([fx - 2, fy - 2, fx + fw + 1, H - fy + 1], outline=(70, 80, 140), width=2)
    both(card, pip(suit, 34), fx + 4, fy + 6)


def joker(card, c):
    for i, ch in enumerate("JOKER"):
        both(card, text(ch, 24, c, 28, 28), 10, 14 + i * 26)

    def go(d):
        q = lambda *v: [a * S for a in v]
        line = (40, 34, 40)
        for a, col in ((-60, c), (0, (232, 184, 62)), (60, c)):
            r = math.radians(a - 90)
            x, y = 90 + 72 * math.cos(r), 100 + 72 * math.sin(r)
            n = (-math.sin(r) * 26, math.cos(r) * 26)
            d.polygon(q(90 + n[0], 100 + n[1], x, y, 90 - n[0], 100 - n[1]), fill=col, outline=line, width=2 * S)
            d.ellipse(q(x - 9, y - 9, x + 9, y + 9), fill=(250, 236, 160), outline=line, width=2 * S)
        d.ellipse(q(50, 80, 130, 170), fill=(250, 226, 204), outline=line, width=2 * S)
        for x in (74, 106):
            d.polygon(q(x, 100, x + 7, 114, x, 128, x - 7, 114), fill=line)
        d.ellipse(q(82, 122, 98, 138), fill=c, outline=line, width=S)
        d.chord(q(64, 116, 116, 160), 15, 165, fill=(150, 30, 40), outline=line, width=2 * S)
        for i in range(6):
            d.polygon(q(40 + i * 17, 164, 56 + i * 17, 164, 48 + i * 17, 200), fill=c if i % 2 else (232, 184, 62), outline=line, width=S)
    card.alpha_composite(stamp(180, 210, go), (70, 118))


def main():
    os.makedirs(OUT, exist_ok=True)
    n = 0

    def save(card, name):
        nonlocal n
        n += 1
        card.save(os.path.join(OUT, f"card_{n:02d}_{name}.png"))

    for suit, c in SUITS.items():
        for i, rank in enumerate(RANKS):
            card = blank()
            both(card, text(rank, 34, c, 50, 40), 8, 12)
            both(card, pip(suit, 30), 18, 54)
            if rank == "A":
                card.alpha_composite(pip(suit, 132), ((W - 132) // 2, (H - 132) // 2))
            elif rank in "JQK":
                face(card, suit, rank)
            else:
                pips(card, suit, i + 1)
            save(card, f"{suit}_{rank}")
    for name, c in (("red", RED), ("black", BLACK)):
        card = blank()
        joker(card, c)
        save(card, f"joker_{name}")


main()
