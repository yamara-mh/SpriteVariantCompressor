"""設定の比較画像 (Docs/images/item_*.png) から絵の部分だけを切り出し、解説サイトの素材にする。

使い方: python Tools/explainer/cut_items.py
上の段 = 全体・元画像・設定ごとの描画結果、下の段 = 設定ごとの元画像との差。文字は入れない (サイト側で書く)。
sources.json は、もとの画像が作り直されたことに check_items.mjs が気づくための控え。
"""
import hashlib
import json
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / 'Site' / 'assets' / 'items'
CELL, STEP, LEFT, TOP, BOTTOM = 168, 178, 10, 84, 262  # item_figs.py の並べ方と同じ

OUT.mkdir(parents=True, exist_ok=True)
sources = {}
for path in sorted((ROOT / 'Docs' / 'images').glob('item_*.png')):
    name = path.stem[5:]
    im = Image.open(path).convert('RGB')
    if im.size == (1010, 420):  # 2 枚を大きく並べた比較
        strip = Image.new('RGB', (980, 330))
        for i in range(2):
            strip.paste(im.crop((10 + i * 500, 82, 500 + i * 500, 412)), (i * 490, 0))
        strip.save(OUT / f'{name}.webp', lossless=True, method=6)
        sources[name] = hashlib.sha256(path.read_bytes()).hexdigest()[:16]
        continue
    if im.height != 440 or (im.width - LEFT) % STEP:
        print(f'{path.name}: 並べ方が違うので飛ばしました {im.size}')
        continue
    n = (im.width - LEFT) // STEP
    strip = Image.new('RGB', (CELL * n, CELL * 2), (255, 255, 255))
    for i in range(n):
        x = LEFT + i * STEP
        strip.paste(im.crop((x, TOP, x + CELL, TOP + CELL)), (i * CELL, 0))
        if i >= 2:
            strip.paste(im.crop((x, BOTTOM, x + CELL, BOTTOM + CELL)), (i * CELL, CELL))
    strip.save(OUT / f'{name}.webp', lossless=True, method=6)
    sources[name] = hashlib.sha256(path.read_bytes()).hexdigest()[:16]
(OUT / 'sources.json').write_text(json.dumps(sources, indent=1) + '\n', encoding='utf-8', newline='\n')
print(len(sources), '項目')
