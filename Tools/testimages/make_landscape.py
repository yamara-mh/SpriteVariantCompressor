"""同じ場所の朝・昼・夜の風景 3 枚を Assets/TestImages/Landscape に書き出す (カラーシフトの検証用)。

地形・木・家は Tools/docimages/make_scenes.py と同じ絵。時刻ごとに、光の色だけでなく、
太陽・月の位置、雲の形と濃さ、星、木や家の影の向きと長さ、窓と街灯の明かりを変える。
色の変化だけでは表せない箇所 (色違い特有のブロック) が、薄い影や雲から、はっきりした太陽・月まで段階的に出る。

使い方: python Tools/testimages/make_landscape.py [出力フォルダ]
"""
import os
import sys

import numpy as np
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, '..', 'docimages'))
from make_scenes import H, HORIZON, S, W, albedo, glow, mask, mix, noise  # noqa: E402

OUT = os.path.join(HERE, '..', '..', 'Assets', 'TestImages', 'Landscape')
f32 = lambda *v: np.array(v, np.float32)

# 影を落とす物: (根元の x, 根元の y, 高さ, 半分の幅, 丸い葉か)
CASTERS = [(120, 758, 200, 62, True), (590, 734, 150, 46, True), (235, 699, 98, 30, True), (415, 711, 110, 85, False), (558, 904, 150, 6, False)]


def clouds(seed, cells, cover, high):
    """雲の濃さ (0〜1)。cover = 量、high = 空のどの高さに多いか (0 = 上端、1 = 地平線)。"""
    t = np.linspace(0, 1, H, dtype=np.float32)[:, None, None] / HORIZON
    n = noise(np.random.default_rng(seed), W, H, cells, 5)[..., None]
    return np.clip((n - 1 + cover) * 5, 0, 1) * np.clip(1.2 - np.abs(t - high) * 1.8, 0, 1)


def shadows(slant, length, blur):
    """地面に落ちる影。slant = 高さ 1 あたりの横へのずれ、length = 手前へ伸びる割合。"""
    def draw(d):
        for x, y, h, w, leafy in CASTERS:
            tx, ty = x + h * slant, y + h * length
            if leafy:
                d.line([(x * S, y * S), (tx * S, ty * S)], fill=255, width=int(w * 0.3 * S))
                rx, ry = w * (1 + abs(slant) * 0.35), max(5, w * (0.22 + length * 0.4))
                d.ellipse([(tx - rx) * S, (ty - ry) * S, (tx + rx) * S, (ty + ry) * S], fill=255)
            else:
                d.polygon([(a * S, b * S) for a, b in ((x - w, y), (x + w, y), (tx + w * 0.8, ty), (tx - w * 0.8, ty))], fill=255)
    return mask(draw, blur)


def disc(cx, cy, r, blur=0.6):
    return mask(lambda d: d.ellipse([(cx - r) * S, (cy - r) * S, (cx + r) * S, (cy + r) * S], fill=255), blur)


def main(out):
    os.makedirs(out, exist_ok=True)
    parts = {}
    day, sky, win = albedo(parts)
    land = day - parts['sky'] * sky  # 空を除いた地上の色 (縁は空の分だけ薄い)
    y = np.linspace(0, 1, H, dtype=np.float32)[:, None, None]
    t = np.broadcast_to(np.clip(y / HORIZON, 0, 1), (H, W, 1))
    ground = (1 - sky) * (1 - parts['stand']) * np.clip((y - 0.64) * 40, 0, 1)
    lum = land.mean(2, keepdims=True)

    # 朝: 左の低い太陽、薄い霞、右へ長く伸びる影
    s = mix(f32(0.50, 0.62, 0.84), [1.0, 0.82, 0.66], t)
    s = s + glow(120, 430, 130) * f32(0.30, 0.20, 0.06)
    s = mix(s, [1.0, 0.90, 0.84], clouds(41, 3, 0.52, 0.75) * 0.75)
    s = mix(s, [1.0, 0.97, 0.84], disc(120, 430, 27))
    g = land * f32(0.98, 0.84, 0.74) + (1 - sky) * f32(0.05, 0.03, 0.04)
    g = g * (1 - 0.34 * shadows(1.05, 0.28, 3.0) * ground)
    morning = g + s * sky

    # 昼: 右上の高い太陽、白い入道雲、左下への短い影
    s = mix(f32(0.24, 0.52, 0.88), [0.78, 0.91, 0.98], t)
    s = mix(s, [1.0, 1.0, 1.0], clouds(7, 4, 0.52, 0.55) * 0.9)
    s = s + glow(470, 90, 70) * f32(0.25, 0.22, 0.12)
    s = mix(s, [1.0, 1.0, 0.94], disc(470, 90, 25))
    g = land * (1 - 0.42 * shadows(-0.22, 0.12, 1.5) * ground)
    noon = g + s * sky

    # 夜: 月と星、暗い雲、月明かりの薄い影、窓と街灯の明かり
    s = mix(f32(0.04, 0.07, 0.20), [0.17, 0.27, 0.47], t)
    q = np.random.default_rng(5)
    st = [(q.uniform(0, W), q.uniform(0, 0.45) * H, q.uniform(0.6, 1.6)) for _ in range(110)]
    s = mix(s, [0.92, 0.95, 1.0], mask(lambda d: [d.ellipse([(a - c) * S, (b - c) * S, (a + c) * S, (b + c) * S], fill=255) for a, b, c in st]))
    s = mix(s, [0.20, 0.26, 0.40], clouds(93, 3, 0.50, 0.65) * 0.8)
    s = s + glow(210, 130, 60) * f32(0.16, 0.17, 0.18)
    s = mix(s, [0.98, 0.96, 0.84], disc(210, 130, 30))
    g = (lum * 0.55 + land * 0.45) * f32(0.20, 0.29, 0.46) + (1 - sky) * f32(0.01, 0.02, 0.06)
    g = g * (1 - 0.35 * shadows(0.55, 0.20, 3.0) * ground)
    warm = f32(0.62, 0.42, 0.16)
    night = mix(g + s * sky, [1.0, 0.84, 0.46], win)
    night = night + warm * (glow(361, 650, 34) + glow(467, 650, 34)) * 0.35 + warm * glow(558, 764, 46) * 0.8

    for name, im in (('landscape_1_morning', morning), ('landscape_2_noon', noon), ('landscape_3_night', night)):
        Image.fromarray((np.clip(im, 0, 1) * 255 + 0.5).astype(np.uint8)).save(os.path.join(out, name + '.png'), optimize=True)


if __name__ == '__main__':
    main(sys.argv[1] if len(sys.argv) > 1 else OUT)
