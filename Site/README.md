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
| 設定の項目の解説 (型は `parts/item.js`) | `settings/` (図の部品は `parts/figure.js`、見本の絵は `parts/samples.js`) |
| 動画の追加・並び順 | `videos/index.js` |
| 色・文字・余白 | `theme.css` |
| 対応バージョン | `data/facts.js` |
| 容量・画質・区画・インデックス・パレット | `assets/` (`Tools/explainer/export_assets.cs` で作り直す。`diff.png` と元画像は、上の 504 × 504 を切り出して webp に変えて入れる。`rendered_0.png` は確認用なので入れない) |

場面を足す・消す・長さを変えると、後ろの時刻、目次、総時間も自動で変わります。

## 公開する

GitHub Pages は、`main` ブランチの `/ (root)` をそのまま出しています (Settings → Pages)。`main` へ push すると、数分で次に反映されます。

| | |
| --- | --- |
| 解説サイト | https://yamara-mh.github.io/SpriteVariantCompressor/Site/ |
| 説明 (`README.md`) | https://yamara-mh.github.io/SpriteVariantCompressor/ |
| 英語版の説明 (`README.en.md`) | https://yamara-mh.github.io/SpriteVariantCompressor/README.en.html |

説明のページは Jekyll が `.md` から作ります。HTML の `<a href="○○.md">` はページへのリンクに変わらないので、`.md` へのリンクは Markdown の `[ ]( )` で書きます。`<div>` や `<details>` の中に Markdown を書くときは、`markdown="1"` を付けます。

## 設定の項目の解説

`?v=settings&item=indexBlock` のように、設定のフィールド名で項目へ直接飛べます。文書 (`Docs/settings-*.md`) か比較画像を直したら、次の 2 つを実行します。

```
python Tools/explainer/cut_items.py
node Tools/explainer/check_items.mjs --list
```

1 つ目は比較画像から絵の部分を切り出します。2 つ目は、見出し・既定値・比較画像が文書と合っているかを調べ、まだ作っていない項目を並べます。比較画像の下の容量・画質は `settings/` に手で書くので、画像を作り直したら書き直します。
