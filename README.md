# 解説サイト

Sprite Variant Compressor の解説アニメーションです。動画ファイルではなく、再生時刻から毎回その瞬間の画面を描きます。

## 見る・直す

```
node Tools/explainer/serve.mjs
```

http://localhost:8123/ を開きます (Node だけで動き、追加のインストールは不要)。`Site/` のファイルを保存すると、見ていた位置のまま更新されます。`index.html` を直接開いても動きません。

| 直したいもの | 場所 |
| --- | --- |
| 字幕・場面の長さ・動き | `videos/` (書き方は `videos/intro.js` の先頭) |
| Unity の画面の部品 | `parts/unity.js` |
| 読み上げ (ブラウザの機能。字幕と違う読み方にするときは、字幕の 3 番目に書く) | `player/voice.js` |
| 動画の追加・並び順 | `videos/index.js` |
| 色・文字・余白 | `theme.css` |
| 対応バージョン | `data/facts.js` |
| 容量・画質・区画・インデックス・パレット | `assets/` (`Tools/explainer/export_assets.cs` で作り直す。`diff.png` と元画像は、上の 504 × 504 を切り出して webp に変えて入れる。`rendered_0.png` は確認用なので入れない) |

場面を足す・消す・長さを変えると、後ろの時刻、目次、総時間も自動で変わります。
