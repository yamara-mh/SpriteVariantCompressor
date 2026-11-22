# 方式検証用プロトタイプ (Python)

- `astcsim.py` … ASTC LDR の近似エンコーダ/デコーダ (実際の partition hash・BISE ビット予算・デュアルプレーン・重みグリッド間引きをモデル化。bit-exact ではない)
- `som.py` … SOM の学習・射影
- `regproj.py` … 座標マップの平滑化
- `refit.py` … 展開後の座標に対するパレットの最小二乗再推定
- `base.py 8` … 元画像を ASTC 8x8 で圧縮した場合のベースライン
- `exp3.py 32` → `exp8.py 6 1e-4 32` … 本方式 (G=32, ASTC 6x6, 平滑化 1e-4)

必要: numpy, scipy, scikit-learn, pillow
- `deco.py` → `exp10.py 6` … 装飾検出 + 装飾タイル + 重み付き SOM (最終方式)
