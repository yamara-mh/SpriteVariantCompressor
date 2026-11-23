# Changelog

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
