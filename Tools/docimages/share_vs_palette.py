"""「似た画像を共有する」と減色パレットの比較の図 (README の Docs/images/share_vs_palette.png) を組み立てる。

使い方: python share_vs_palette.py <元画像のフォルダ> <描画結果のフォルダ> <出力 png>
元画像 = make_scenes.py が描く scene_1..3.png。描画結果 = それを 1 倍で描いた shared_1..3.png と palette_1..3.png。
"""
import sys

from PIL import Image, ImageDraw

from compose import BG, font

ROWS = [('元画像', ''), ('似た画像を共有する', '容量 51 % / 画質 30.1 dB'), ('減色パレット', '容量 46 % / 画質 27.2 dB')]
BOX = (0, 90, 640, 730)  # 描く範囲
CROP = 160  # 右下に重ねる拡大図の大きさの元 (この半分の範囲を拡大する)
SPOTS = [(240, 120), (120, 320), (520, 0)]  # 拡大する所。2 つの方法の誤差の合計が一番大きい 80 × 80


def main(src, ren, out):
    cell, gap, left, top = 300, 10, 190, 34
    im = Image.new('RGBA', (left + 3 * (cell + gap), top + 3 * (cell + gap)), BG)
    dr = ImageDraw.Draw(im)
    for k, t in enumerate(('朝', '夕', '夜')):
        dr.text((left + k * (cell + gap) + cell // 2, top // 2), t, font=font(17, True), fill=(30, 30, 30), anchor='mm')
    for r, (name, note) in enumerate(ROWS):
        y = top + r * (cell + gap)
        dr.text((12, y + cell // 2 - 14), name, font=font(17, True), fill=(30, 30, 30), anchor='lm')
        for i, line in enumerate(note.split(' / ')):
            dr.text((12, y + cell // 2 + 14 + i * 22), line, font=font(14), fill=(80, 80, 80), anchor='lm')
        for k in range(3):
            p = f'{src}/scene_{k + 1}.png' if r == 0 else f'{ren}/{"shared" if r == 1 else "palette"}_{k + 1}.png'
            pic = Image.open(p).convert('RGB').crop(BOX)
            x = left + k * (cell + gap)
            im.paste(pic.resize((cell, cell), Image.LANCZOS), (x, y))
            sx, sy = SPOTS[k]
            zoom = pic.crop((sx, sy, sx + CROP // 2, sy + CROP // 2)).resize((CROP - 30, CROP - 30), Image.NEAREST)
            im.paste(zoom, (x + cell - zoom.width, y + cell - zoom.height))
            dr.rectangle((x + cell - zoom.width - 1, y + cell - zoom.height - 1, x + cell - 1, y + cell - 1), outline=(255, 255, 255), width=2)
            f = cell / (BOX[2] - BOX[0])
            dr.rectangle((x + sx * f, y + sy * f, x + (sx + CROP // 2) * f, y + (sy + CROP // 2) * f), outline=(255, 255, 255), width=2)
    im.convert('RGB').save(out, optimize=True)


if __name__ == '__main__':
    main(*sys.argv[1:4])
