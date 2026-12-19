"""README の冒頭の図: 色違い 5 枚 → インデックス 1 枚 + パレット 5 つ。

使い方: python hero.py <出力.png> [インデックスの画像] [パレットの画像]
インデックス・パレットの画像は、.svcset から書き出したもの (無ければ文字だけの箱を描く)。
"""
import os
import sys

from PIL import Image, ImageDraw, ImageFont

HERE = os.path.dirname(os.path.abspath(__file__))
ART = os.path.join(HERE, '..', '..', 'Packages', 'com.yamara-mh.sprite-variant-compressor', 'Samples~', 'JacketDemo', 'Art')
NAMES = ['amber', 'crimson', 'forest', 'teal', 'violet']
F = lambda s, b=False: ImageFont.truetype('C:/Windows/Fonts/meiryob.ttc' if b else 'C:/Windows/Fonts/meiryo.ttc', s)


def main(out, index_png=None, palette_png=None):
    W, H = 1400, 470
    im = Image.new('RGBA', (W, H), (255, 255, 255, 255))
    d = ImageDraw.Draw(im)
    s = 150
    # 左: 元画像 5 枚 (重ねて並べる)
    for i, n in enumerate(NAMES):
        j = Image.open(os.path.join(ART, 'jacket_%s.png' % n)).convert('RGBA').resize((s, s), Image.LANCZOS)
        im.alpha_composite(j, (30 + i * 105, 120 + (i % 2) * 40))
    d.text((40, 30), '色違い 5 枚', font=F(40, True), fill=(30, 30, 30))
    d.text((40, 75), 'ASTC 8x8 の Sprite: 335,820 B', font=F(30), fill=(90, 90, 90))
    # 矢印
    ax = 640
    d.polygon([(ax, 215), (ax + 70, 215), (ax + 70, 195), (ax + 110, 240), (ax + 70, 285), (ax + 70, 265), (ax, 265)],
              fill=(80, 150, 220))
    # 右: インデックス + パレット
    x0 = 790
    d.text((x0, 30), 'Sprite Variant Compressor', font=F(40, True), fill=(30, 30, 30))
    d.text((x0, 75), 'インデックス 1 枚 + パレット 5 つ: 60,697 B (18 %)', font=F(30), fill=(90, 90, 90))
    if index_png and os.path.exists(index_png):
        idx = Image.open(index_png).convert('RGB').convert('RGBA')  # A は色ではなくパレットの縦の位置なので、RGB だけを見せる
        idx.thumbnail((300, 300))
        im.alpha_composite(idx, (x0, 130))
    else:
        d.rectangle((x0, 130, x0 + 300, 430), outline=(150, 150, 150), width=2)
        d.text((x0 + 70, 265), 'インデックス', font=F(24), fill=(120, 120, 120))
    px = x0 + 330
    for i, n in enumerate(NAMES):
        j = Image.open(os.path.join(ART, 'jacket_%s.png' % n)).convert('RGB')
        sw = j.resize((8, 8), Image.BOX).resize((48, 48), Image.NEAREST)  # 色違いの代表色のマス目 (パレットのイメージ)
        if palette_png and os.path.exists(palette_png):
            pal = Image.open(palette_png).convert('RGBA')
            g = pal.width
            r = len(NAMES) - 1 - i  # PNG は上から、テクスチャは下から並ぶ
            sw = pal.crop((0, r * g, g, (r + 1) * g)).resize((48, 48), Image.NEAREST) if pal.height >= g * 5 else sw
        im.paste(sw, (px, 130 + i * 60))
        d.text((px + 60, 140 + i * 60), '1 KB', font=F(28), fill=(90, 90, 90))
    im.convert('RGB').save(out, optimize=True)


if __name__ == '__main__':
    main(*sys.argv[1:])
