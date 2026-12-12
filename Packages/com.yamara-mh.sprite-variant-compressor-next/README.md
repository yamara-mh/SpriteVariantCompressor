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

## 仕組み (v0.2)

Sprite Variant Compressor の `SpriteVariantBuilder.ExternalLayoutPlanner` (並べ方を差し替える入口) に `NextPlanner.Plan` を入れてビルドします。

1. ブロックの境目の位置の候補 (線対称に合わせたもの・Sprite Variant Compressor の `RankOffsets` の上位 3 つ・(0, 0)) を **実際に作って**、損得が一番小さいものを選ぶ
2. 帯の高さ = ダイシングの大きさ。線対称 (左右・上下) なら、対称な位置どうしがちょうどブロックになるよう境目を中心にそろえる
3. ブロックごとの候補
   - そのまま
   - 縮小: 横・縦それぞれ 1/2・1/4・1/8。誤差は **実際のテクセルと同じ最小二乗** で縮めてバイリニアで戻した色の差 (2 乗平均 ≤ 目安・最大 ≤ 目安 × 倍率)
   - 共有: 決まった「そのまま」のブロックを、そのまま・左右反転・上下反転・180° で指す (見た目の要約が同じもの + 線対称の相手 + 左のブロックの元の続き)。
     誤差はブロックの中と、まわり 1px (つなぎ目) で見る。**端の欠けたブロックも、同じ大きさの相手なら共有する**
   - 色違いごとに絵が違うブロック (バッジなど) は、そのまま + 色違いごとのブロック
4. 帯ごとに動的計画法: 同じ種類が続けば 1 つの四角形 (縮小は同じ解像度、共有は元が続くとき)
5. **縦にまとめる**: 上下に続く「そのまま」の区間と、元が縦に続く共有を 1 つの四角形に
6. Sprite Variant Compressor と同じ MaxRects でアトラスに詰める

## 今の結果 (2026-12-13、検証用の衣装を含む 4 つ。Next は既定値 = 画質の目安 ΔE 0.3)

Sprite Variant Compressor の今の設定 (拡大記録あり) との差。

| | LZ4 後の合計 | 圧縮前の合計 | PSNR の平均 |
|---|---:|---:|---:|
| Sprite Variant Compressor (拡大記録なし) | −37.2 % | −40.3 % | −1.72 dB |
| **Next v0.2 (ΔE 0.3)** | **−38.8 %** | **−43.7 %** | **−1.65 dB** |
| Next v0.2 (ΔE 1) | −39.5 % | −43.7 % | −1.76 dB |
| Next v0.1 (ΔE 3) | −23.3 % | −15.8 % | −2.04 dB |

**拡大記録なしの Sprite Variant Compressor より、小さく・きれいになりました** (設定は画質の目安 1 つ)。

| 画像 | Sprite Variant Compressor (拡大記録なし) | Next v0.2 (ΔE 0.3) |
|---|---|---|
| top (左右対称の衣装) | −33.6 %・31.59 dB | −36.4 %・31.61 dB |
| hat | ±0 %・28.91 dB | −0.2 %・29.18 dB |
| pants (左右対称) | −12.6 %・33.95 dB | −19.3 %・33.94 dB |
| qsticker (上下左右対称) | −70.8 %・27.64 dB | −70.6 %・27.68 dB |

(LZ4 後の合計・PSNR。差は Sprite Variant Compressor の今の設定との差)

v0.1 → v0.2 で効いたもの (LZ4 後): 上下の線対称 (qsticker −50 % → −62 %)、境目の位置を実際に作って選ぶ + MaxRects (−27 % → −33 %)、
縦にまとめる (→ −35 %)、端の欠けたブロックの共有 (→ −39 %)。画質の目安を変えても結果はあまり変わらない (差は判定より並べ方の作りから来ていた)。

## これから (案)

1. 拡大記録をレート歪みの候補に入れる (Sprite Variant Compressor の拡大記録は容量 2 倍で +1.3 dB。ASTC の誤差の見積もりが要る)
2. 共有のつなぎ目の目立ち度を判定に入れる (Sprite Variant Compressor の SeamVisibility に相当)
3. 縦にまとめることを動的計画法の損得に入れる (今は帯ごとに四角形を数えるので、まとまる分を多く見積もっている)
4. 縮小したブロックも縦にまとめる・縮小の共有
5. 区間を帯でなく自由な四角形に (縦長のものが切れない)
6. 衣装をまたいだ共有 (同じ系統の衣装でブロックの辞書を共有)
