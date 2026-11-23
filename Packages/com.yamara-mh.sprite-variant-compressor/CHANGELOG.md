# Changelog

## [0.6.0] - 2026-11-24
- 差分タイルの判定に「描画結果の確認」を追加。パレット作成後に実際の描画と同じ方法 (ASTC 展開後のインデックス + パレット) で各色違いを再現し、元画像との差が大きいタイル (色の境目のノイズなど) も差分タイルにする。設定 `renderCheck` (既定 ON) / `renderErrorThreshold` (0.25) / `renderErrorMinPixels` (3)
  - サンプル (6x6): 135 KB / 34.4 dB → 150 KB / 35.0 dB。8x8 以上ではタイルが増えやすいので注意を表示
- uGUI 用マテリアル (`_UI`) を既定で作らないように変更 (`generateUiMaterial`)。無い場合 `SpriteVariantImage` は色違いごとの Sprite 用マテリアルで描く。Mask / RectMask2D や色違いの一括バッチが必要なときだけ作る

## [0.5.0] - 2026-11-23
- インデックスを `.svcset` のサブアセットから、普通の画像 `<名前>_Index.png` (Sprite) に戻した。Physics Shape・Skinning・Pivot などをインポート設定で自由に設定でき、作り直しても保たれる
  - 最初のビルドで、元画像のアルファから作った輪郭を Custom Outline / Custom Physics Shape に設定
  - インデックスの大きさを 4 の倍数にそろえる (BC7 用)
- ビルダーのメニューを `Window/2D/Sprite Variant Compressor Builder` に移動
- 「GPU で高速化」を言語の切り替えと同じ行に移動
- 開発中のため旧版との互換処理を削除 (旧形式の移行ボタン、旧マテリアルの自動補正、旧設定名の読み込みなど)。`.svcset` の形式も更新したので作り直しが必要

## [0.4.0] - 2026-11-23
- 差分タイル (旧: 飾りタイル) の大きさを 4〜64 ピクセルで指定可能に。ASTC ブロックで割り切れないときは注意と「ブロックの倍数に合わせる」ボタンを表示
- 差分と判断する色の差の既定値を 0.3 に (範囲 0.02〜0.9)。サンプルでは 54 → 38 タイル、画質はほぼ同じ
- 用途を限定しない名前に変更: 「飾り / 装飾」→「差分」。設定 `detectDecorations` / `decorationThreshold` / `decorationMinPixels` / `decorationDilate` → `detectDifferences` / `differenceThreshold` / `differenceMinPixels` / `differenceDilate`、`DecorationDetector` → `DifferenceDetector` (旧名の設定 JSON・.svcset も読める)
- GPU (コンピュートシェーダー) でビルドを高速化 (サンプル 1 セット 5.4 → 1.0 秒)。設定 `useGpu` (既定 ON)、使えない環境では自動で CPU

## [0.3.0] - 2026-11-23
- 生成物を `.svcset` 1 ファイルにまとめ、ScriptedImporter でテクスチャ・Sprite・マテリアルをサブアセットとして生成
  - ビルド先に合わせて ASTC / BC7 を自動で選択。ASTC はビルダーの圧縮結果をそのまま使う
  - テクスチャは読み書き不可で保存 (実行時に CPU 側のコピーが残らない)
- 品質レポート・元画像情報・ビルド設定をランタイムの `SpriteVariantSet` から外し、`.svcset` のエディタ専用領域 (gzip) に移動
- ASTC 4x4 / 5x5 / 6x6 / 8x8 / 10x10 / 12x12 をインデックス・飾りタイルの両方で選択可能に (`AstcBlockSize`)
- ビルダーの外部 API: `BuildRequest` / `BuildOptions` / `BuildMany` / `BuildData` / `ComputeInputHash`
- 大量ビルド向け: 変更が無ければスキップ、インポートの一括化、比較用圧縮のキャッシュ、進捗表示の間引き、画質計測の並列化、計測のオン/オフ
- ウィンドウ・インスペクタ: 全設定の表示、詳しいツールチップ、日本語 / English、名前の自動補完、元画像一覧 (クリックで場所を表示)
- 旧形式 (.asset + PNG) から作り直すボタン
- 旧形式のマテリアル移行が設定済みのマテリアルを書き換えないように修正

## [0.2.0] - 2026-11-23
- URP 専用に変更し、SpriteRenderer 用シェーダーを SRP Batcher 対応にした (Built-in RP は非対応に)
  - 全セットを 1 つのシェーダーバリアントで描画 (`SVC_OVERLAY` キーワードを廃止し、マテリアル定数で分岐)
  - 色違いは MaterialPropertyBlock ではなくバリアント別の共有マテリアルで切り替え
  - 衣装・色違いを混在させて 200 枚重ねても SetPass Call 2 (旧方式は 202)
- インデックス・装飾タイルの読み出しを整数座標の Load に変更 (TexelSize 不要に)
- `SpriteVariantSet.ApplyTo(SpriteRenderer, int)` / `GetSpriteMaterial(int)` を追加
- 旧版アセット用にインスペクタの「マテリアルを更新」ボタンと実行時の代替マテリアルを追加

## [0.1.0] - 2026-11-23
- 初版: SOM による共通インデックス + バリアント別 2D パレットのビルダー、Sprite / UI シェーダー、品質レポート
- バリアント固有の装飾を検出して 16x16 タイルに切り出す (ゴースト対策)
