"""SymTopBadges から派生の検証用画像を作る (Assets/TestImages/SymTopBadges の画像を読み、別のフォルダに書く。何度実行しても同じ結果)。

  SymTopBadges_odd   : 横に 1 px 引き伸ばす (564 → 565 px。乗算済みの Lanczos)。線対称の対称線が画素の中央に来る (奇数幅) ときの検証用
  SymTopBadges_noise : 5 % の画素を、まわり 1 px (8 近傍) から選んだ画素の色 (RGBA) に置き換える。多少のノイズがあっても共有できるかの検証用
                       (置き換える画素・選ぶ近傍は画像ごとに違う。乱数の種は画像の番号で固定)
"""
import os, sys
import numpy as np
from PIL import Image
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from make_test_images import resize, save

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', 'Assets', 'TestImages')
SRC = os.path.join(ROOT, 'SymTopBadges')
NOISE_RATIO = 0.05


def read(path):
    return np.asarray(Image.open(path).convert('RGBA')).astype(np.float32)


def odd(a):
    h, w = a.shape[:2]
    return resize(a, w + 1, h)


def noise(a, seed):
    rng = np.random.default_rng(seed)
    h, w = a.shape[:2]
    o = a.copy()
    n = int(round(h * w * NOISE_RATIO))
    q = rng.choice(h * w, n, replace=False)
    ys, xs = q // w, q % w
    offs = np.array([(dx, dy) for dy in (-1, 0, 1) for dx in (-1, 0, 1) if dx or dy])
    d = offs[rng.integers(0, 8, n)]
    nx = np.clip(xs + d[:, 0], 0, w - 1)
    ny = np.clip(ys + d[:, 1], 0, h - 1)
    o[ys, xs] = a[ny, nx]  # 元の画像から読む (置き換えた画素の色が連鎖しない)
    return o


if __name__ == '__main__':
    names = sorted(f for f in os.listdir(SRC) if f.endswith('.png'))
    for i, f in enumerate(names):
        a = read(os.path.join(SRC, f))
        for folder, img in (('SymTopBadges_odd', odd(a)), ('SymTopBadges_noise', noise(a, 1000 + i))):
            os.makedirs(os.path.join(ROOT, folder), exist_ok=True)
            save(img, os.path.join(ROOT, folder, f))
            print(folder, f, img.shape[1], 'x', img.shape[0])
