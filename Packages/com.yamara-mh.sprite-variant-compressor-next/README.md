# Sprite Variant Compressor Next (実験的)

Sprite Variant Compressor の「区間の並べ方」(どこを縮小・共有するか) を、作り直して比べるためのパッケージです。
描画・インポート・パレット・インデックスのテクセルの計算・ASTC の圧縮・品質レポートは **Sprite Variant Compressor をそのまま使う** ので、
同じ画像・同じ設定で、並べ方の違いだけを比べられます。

## 何が違うか

| | Sprite Variant Compressor | Next |
|---|---|---|
| 判定の設定 | 共有・同一箇所・線対称・縮小の許容誤差、オリジナル維持度、ノイズ許容度、中心の緩さ など 10 個以上 | **画質の目安 (ΔE)** 1 つ + 線対称の緩さ・1 画素の最大 |
| 決め方 | 共有 → 縮小 → 拡大 → 縦にまとめる、の順に段ごとに決める | ブロックごとに候補 (そのまま・縮小・共有) を作り、帯ごとに **LZ4 後の大きさ + メモリ** が一番小さい組み合わせを動的計画法で選ぶ |
| 損得 | 圧縮前の大きさ (LZ4 は四角形の重みだけ) | 圧縮前 (VRAM) と LZ4 後 (配布サイズ) を重みで混ぜる。単色のブロックは LZ4 でほぼ消えるとみなす |

## 使い方

- **比べる**: Project で .svcset を選び、右クリック > Sprite Variant Compressor Next > Compare With Current
  (または Window > Sprite Variant Compressor Next のボタン)。`Assets/_SpriteVariantCompressorNextCompare/` に両方の .svcset と `compare.md` (表) を作ります。
- **Next で作る**: 右クリック > Sprite Variant Compressor Next > Build Next Version (元の .svcset の隣に `名前_next.svcset`)。
- **エージェント向け**: `NextBuild.Compare(paths, options, currentOverrides)`・`NextBuild.BuildNext(path, outPath, options)`。

設定は Window > Sprite Variant Compressor Next (エディターの設定として保存)。

## 仕組み (v0.1)

Sprite Variant Compressor の `SpriteVariantBuilder.ExternalLayoutPlanner` (並べ方を差し替える入口) に `NextPlanner.Plan` を入れてビルドします。

1. 帯の高さ = ダイシングの大きさ (のりしろ込みで圧縮のブロックの倍数)。線対称なら、対称な位置どうしがちょうどブロックになるよう境目をそろえる
2. ブロックごとの候補
   - そのまま
   - 縮小: 横・縦それぞれ 1/2・1/4・1/8 (箱で平均 → バイリニア / ポイントで戻した色の差が、平均 ≤ 目安・最大 ≤ 目安 × 倍率)
   - 共有: 決まった「そのまま」のブロックを、そのまま・左右反転・上下反転・180° で指す (見た目の要約が同じもの + 線対称の相手 + 左のブロックの元の続き)。線対称の相手だけ目安 × 緩さ
   - 色違いごとに絵が違うブロック (バッジなど) は、そのまま + 色違いごとのブロック
3. 帯ごとに動的計画法: 同じ種類が続けば 1 つの四角形 (縮小は同じ解像度、共有は元が続くとき)
4. 棚詰めでアトラスに詰める

## 今の結果 (2026-12-13、検証用の衣装を含む 4 つ。画質の目安 ΔE 3・線対称 ×1.5・VRAM の重み 0.5)

| | LZ4 後の合計 | 圧縮前の合計 | PSNR の平均 |
|---|---:|---:|---:|
| Sprite Variant Compressor (拡大記録なし) | −29.9 % | −31.3 % | −0.76 dB |
| Next v0.1 | −23.3 % | −15.8 % | −2.04 dB |

(どちらも、Sprite Variant Compressor の今の設定 = 拡大記録あり、との差)

**まだ Sprite Variant Compressor (拡大記録なし) に負けています。** 分かっていること:

- 拡大記録がない (Sprite Variant Compressor の拡大記録は容量 2 倍で +1.3 dB)。比べるときは拡大記録なしの Sprite Variant Compressor と比べる
- 20 では輪郭に沿った誤差と、右の袖の共有の色ずれで PSNR が 2 dB 低い。縮小・共有の誤差の見積もり (箱で平均 → バイリニア) が、実際のテクセル (最小二乗・のりしろ) と合っていない可能性
- circle (単色が多い) では、単色のブロックを LZ4 でほぼ 0 とみなすので縮小しなくなり、圧縮前が大きくなる

## これから (案)

1. 誤差の見積もりを実際のパイプライン (最小二乗のテクセル・ASTC の誤差) に合わせる。ブロックの誤差を実際に作った結果で確かめて、見積もりを直す
2. 拡大記録をレート歪みの候補に入れる (ASTC の誤差の見積もりが要る)
3. 共有のつなぎ目の目立ち度を判定に入れる (Sprite Variant Compressor の SeamVisibility に相当)
4. 画質の目安から「全体の誤差の予算」に (各処理の誤差の合計を画素ごとに抑える)
5. 区間を帯でなく自由な四角形に (縦長のものが切れない)
6. シェーダーで UV を区間の中に収め、バイリニアでものりしろなしにする
7. 衣装をまたいだ共有 (同じ系統の衣装でブロックの辞書を共有)
