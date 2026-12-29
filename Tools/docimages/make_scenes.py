"""「カラーシフト」の説明・計測に使う、同じ場所の昼・夕・夜の背景を描く (素材を使わずに計算だけで描くので、自由に使える)。

使い方: python make_scenes.py <出力フォルダ>   → scene_1.png (昼)・scene_2.png (夕)・scene_3.png (夜)
形 (空・山・木・家) は 3 枚で同じ。色の付き方と、星・窓明かり・街灯だけが違う。
"""
import os
import sys

import numpy as np
from PIL import Image, ImageDraw, ImageFilter

W, H, S = 640, 960, 2  # S = 描くときの倍率 (縮めて輪郭をなめらかにする)
HORIZON = 0.56


def noise(rng, w, h, cells, octaves=4):
    """なめらかな乱数の重ね合わせ (0〜1)。"""
    o, amp, tot = np.zeros((h, w), np.float32), 1.0, 0.0
    for i in range(octaves):
        c = cells * 2 ** i
        g = Image.fromarray((rng.random((max(2, c * h // w), c)) * 255).astype(np.uint8))
        o += amp * np.asarray(g.resize((w, h), Image.BICUBIC), np.float32) / 255
        tot += amp
        amp *= 0.5
    return o / tot


def mask(draw_fn, blur=0):
    im = Image.new('L', (W * S, H * S), 0)
    draw_fn(ImageDraw.Draw(im))
    im = im.resize((W, H), Image.LANCZOS)
    return np.asarray(im.filter(ImageFilter.GaussianBlur(blur)) if blur else im, np.float32)[..., None] / 255


def mix(a, b, m):
    return a * (1 - m) + np.asarray(b, np.float32) * m


def albedo(parts=None):
    """昼の色 (0〜1) と、部分ごとのマスク。parts (辞書) を渡すと、雲を描かず、空の色 (sky) と、地面に立つ物のマスク (stand) を入れて返す。"""
    rng = np.random.default_rng(7)
    y = np.linspace(0, 1, H, dtype=np.float32)[:, None, None]
    t = np.clip(y / HORIZON, 0, 1)
    sky = mix(np.array([0.27, 0.55, 0.87], np.float32), [0.80, 0.92, 0.98], np.broadcast_to(t, (H, W, 1)))
    cl = noise(rng, W, H, 4, 5)[..., None]
    cl = np.clip((cl - 0.50) * 5, 0, 1) * np.clip(1.15 - np.abs(t - 0.55) * 2.0, 0, 1)
    img = mix(sky, [1.0, 1.0, 1.0], cl * 0.85) if parts is None else sky
    stand = np.zeros((H, W, 1), np.float32)
    is_sky = np.ones((H, W, 1), np.float32)
    xs = np.arange(0, W * S + 1, 8)

    def ridge(base, amp, seed, col, col2, tex):
        nonlocal img, is_sky
        r = np.random.default_rng(seed)
        ph = r.random(5) * 6.28
        ys = [(base + amp * sum(np.sin(x / (W * S) * 6.28 * (k + 1) * 0.8 + ph[k]) / (k + 1.5) for k in range(5))) * H * S for x in xs]
        m = mask(lambda d: d.polygon([(0, H * S)] + list(zip(xs.tolist(), ys)) + [(W * S, H * S)], fill=255))
        n = noise(r, W, H, tex, 4)[..., None]
        img = mix(img, mix(np.array(col, np.float32), col2, np.clip((n - 0.3) * 2, 0, 1)), m)
        is_sky = is_sky * (1 - m)

    ridge(0.50, 0.045, 3, [0.50, 0.66, 0.80], [0.60, 0.75, 0.86], 6)
    ridge(0.56, 0.030, 4, [0.33, 0.55, 0.47], [0.45, 0.66, 0.50], 14)
    ridge(0.66, 0.018, 5, [0.38, 0.66, 0.27], [0.55, 0.78, 0.33], 20)
    r = np.random.default_rng(11)

    def path(d):
        d.polygon([(int(W * S * a), int(H * S * b)) for a, b in
                   [(0.30, 1.0), (0.42, 0.88), (0.55, 0.80), (0.60, 0.735), (0.64, 0.735), (0.66, 0.80), (0.62, 0.89), (0.62, 1.0)]], fill=255)
    n = noise(r, W, H, 30, 3)[..., None]
    img = mix(img, mix(np.array([0.80, 0.68, 0.48], np.float32), [0.92, 0.82, 0.62], n), mask(path, 1.5))

    def box(x0, y0, x1, y1, col, m=None):
        nonlocal img, is_sky, stand
        k = mask(lambda d: d.rectangle([x0 * S, y0 * S, x1 * S, y1 * S], fill=255))
        img = mix(img, col, k)
        is_sky = is_sky * (1 - k)
        stand = np.maximum(stand, k)
        return k

    def poly(pts, col):
        nonlocal img, is_sky, stand
        k = mask(lambda d: d.polygon([(x * S, yy * S) for x, yy in pts], fill=255))
        img = mix(img, col, k)
        is_sky = is_sky * (1 - k)
        stand = np.maximum(stand, k)
        return k

    # 家
    box(330, 590, 500, 712, [0.95, 0.90, 0.80])
    for yy in range(600, 712, 12):
        box(330, yy, 500, yy + 1, [0.86, 0.80, 0.69])
    box(470, 500, 492, 560, [0.62, 0.42, 0.36])
    poly([(312, 596), (352, 528), (478, 528), (518, 596)], [0.80, 0.34, 0.27])
    for k in range(1, 5):
        yy = 528 + k * 14
        box(352 - k * 8, yy, 478 + k * 8, yy + 2, [0.66, 0.26, 0.22])
    box(400, 642, 434, 712, [0.50, 0.33, 0.22])
    win = np.zeros((H, W, 1), np.float32)
    for x0 in (346, 452):
        box(x0 - 3, 625, x0 + 33, 671, [0.99, 0.98, 0.94])
        win = np.maximum(win, box(x0, 628, x0 + 30, 668, [0.52, 0.72, 0.84]))
        for g in (box(x0 + 14, 628, x0 + 16, 668, [0.99, 0.98, 0.94]), box(x0, 647, x0 + 30, 649, [0.99, 0.98, 0.94])):
            win = win * (1 - g)

    # 木 (葉のかたまりを重ねる)
    def tree(cx, base, size, seed):
        nonlocal img, is_sky, stand
        q = np.random.default_rng(seed)
        box(cx - size * 0.07, base - size * 0.7, cx + size * 0.07, base, [0.45, 0.31, 0.21])
        for col, n_, dy in (([0.17, 0.42, 0.22], 26, 0.0), ([0.27, 0.56, 0.27], 34, -0.06), ([0.45, 0.72, 0.33], 26, -0.15)):
            n = lambda sd: float(np.clip(q.normal(0, sd), -1.5 * sd, 1.5 * sd))
            pts = [(cx + n(0.24) * size, base - size * (0.98 - dy) + n(0.19) * size, size * q.uniform(0.07, 0.15)) for _ in range(n_)]
            k = mask(lambda d: [d.ellipse([(a - c) * S, (b - c) * S, (a + c) * S, (b + c) * S], fill=255) for a, b, c in pts])
            img = mix(img, col, k)
            is_sky = is_sky * (1 - k)
            stand = np.maximum(stand, k)

    tree(120, 760, 230, 21)
    tree(590, 735, 170, 22)
    tree(235, 700, 110, 23)
    # 街灯
    box(556, 770, 561, 905, [0.25, 0.28, 0.33])
    box(545, 752, 572, 772, [0.93, 0.93, 0.88])
    poly([(541, 752), (576, 752), (558, 738)], [0.25, 0.28, 0.33])
    # 草と花
    q = np.random.default_rng(31)
    for col, n_ in (([0.27, 0.53, 0.20], 420), ([0.62, 0.83, 0.38], 420)):
        g = []
        for _ in range(n_):
            x, yy = q.uniform(0, W), q.uniform(0.80, 1.0) * H
            if 0.30 * W < x < 0.68 * W:
                continue
            g.append((x, yy, q.uniform(-4, 4), q.uniform(6, 16)))
        k = mask(lambda d: [d.line([(a * S, b * S), ((a + c) * S, (b - e) * S)], fill=255, width=3) for a, b, c, e in g])
        img = mix(img, col, k)
    for col in ([0.98, 0.92, 0.45], [0.97, 0.62, 0.70], [1.0, 1.0, 1.0]):
        g = [(q.uniform(0, W), q.uniform(0.82, 0.99) * H) for _ in range(26)]
        k = mask(lambda d: [d.ellipse([(a - 2.6) * S, (b - 2.6) * S, (a + 2.6) * S, (b + 2.6) * S], fill=255) for a, b in g if not 0.30 * W < a < 0.68 * W])
        img = mix(img, col, k)
    if parts is not None:
        parts.update(sky=sky, stand=stand)
    return np.clip(img, 0, 1), is_sky, win


def glow(cx, cy, r):
    y, x = np.mgrid[0:H, 0:W].astype(np.float32)
    return np.exp(-((x - cx) ** 2 + (y - cy) ** 2) / (2 * r * r))[..., None]


def main(out):
    os.makedirs(out, exist_ok=True)
    day, sky, win = albedo()
    y = np.linspace(0, 1, H, dtype=np.float32)[:, None, None]
    t = np.clip(y / HORIZON, 0, 1)
    lum = day.mean(2, keepdims=True)
    # 夕: 空は橙へ、地面は暖かく暗く、左から夕日
    e = day * np.array([0.92, 0.66, 0.52], np.float32) + np.array([0.05, 0.01, 0.03], np.float32)
    esky = mix(np.array([0.45, 0.33, 0.56], np.float32), [1.0, 0.66, 0.34], np.broadcast_to(t, (H, W, 1))) * (0.72 + 0.35 * lum)
    e = mix(e, esky, sky) + glow(170, 470, 150) * np.array([0.38, 0.22, 0.05], np.float32) * (0.35 + 0.65 * sky)
    e = mix(e, [1.0, 0.86, 0.50], win * 0.75)
    # 夜: 青く暗く、星・月・窓と街灯の明かり
    n = (lum * 0.55 + day * 0.45) * np.array([0.20, 0.29, 0.46], np.float32) + np.array([0.01, 0.02, 0.06], np.float32)
    nsky = mix(np.array([0.04, 0.07, 0.20], np.float32), [0.17, 0.27, 0.47], np.broadcast_to(t, (H, W, 1))) * (0.75 + 0.4 * lum)
    n = mix(n, nsky, sky)
    q = np.random.default_rng(5)
    st = [(q.uniform(0, W), q.uniform(0, 0.42) * H, q.uniform(0.6, 1.5)) for _ in range(90)]
    n = mix(n, [0.92, 0.95, 1.0], mask(lambda d: [d.ellipse([(a - c) * S, (b - c) * S, (a + c) * S, (b + c) * S], fill=255) for a, b, c in st]) * sky)
    n = mix(n, [0.98, 0.96, 0.84], mask(lambda d: d.ellipse([468 * S, 92 * S, 528 * S, 152 * S], fill=255)))
    n = n + glow(498, 122, 60) * np.array([0.16, 0.17, 0.18], np.float32) * sky
    warm = np.array([0.62, 0.42, 0.16], np.float32)
    n = mix(n, [1.0, 0.84, 0.46], win) + warm * (glow(361, 650, 34) + glow(467, 650, 34)) * 0.35 + warm * glow(558, 764, 46) * 0.8
    for i, im in enumerate((day, e, n)):
        Image.fromarray((np.clip(im, 0, 1) * 255 + 0.5).astype(np.uint8)).save(os.path.join(out, 'scene_%d.png' % (i + 1)))


if __name__ == '__main__':
    main(sys.argv[1])
