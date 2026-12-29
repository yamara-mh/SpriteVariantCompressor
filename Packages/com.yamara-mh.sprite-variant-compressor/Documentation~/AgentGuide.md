# Sprite Variant Compressor — AI エージェント向けガイド

AI エージェント (Claude Code・Codex など) が、画像を見ながら設定を調整し、ブロックの扱い (拡大・縮小・色違い特有・線対称で反転共有・共有元・共有先) を細かく指定するための手順です。入口は `SpriteVariantCompressor.Editor.SpriteVariantAgent` (Editor 専用の static クラス) だけで、引数も戻り値も文字列 (JSON・パス) です。

設定の各項目 (フィールド名・既定値・働き・良い点と注意点) は [SettingsReference.md](SettingsReference.md) にあります。全体の仕組みと使い方はパッケージの README.md を読んでください (どちらも画像なし)。

## 呼び出し方

- **Unity MCP の `execute_code`** (エディタが起動中):
  ```csharp
  return SpriteVariantCompressor.Editor.SpriteVariantAgent.Describe("Assets/Variants/Jacket.svcset", false);
  ```
- **バッチモード**: 自分で static メソッドを書き、`Unity -batchmode -projectPath . -executeMethod MyAgent.Run -quit` で呼ぶ (中で下の API を使い、結果をファイルへ書く)。
- メインスレッドから呼ぶこと (ASTC 圧縮に Unity の API を使うため)。ビルドは 1 回数秒〜数十秒かかる。

## API

| メソッド | 内容 | 戻り値 |
|---|---|---|
| `Describe(path, includeBlocks = true)` | 設定 (`settingsJson`)・容量 (`indexBytes`・`paletteBytes`)・色違いごとの画質 (dB。測り方は設定の `qualityMetric`、既定 FLIP) と目安 (`psnr`・`baselinePsnr`・`cellsBelowBaseline`)・ブロックの一覧 | JSON |
| `ExportImages(path, outDir, scale = 1, variant = -1)` | 色違いごとに `名前_original.png`・`_rendered.png` (描画結果。scale 倍)・`_diff.png` (差 × 4)・`_map.png` (ブロックの枠) を書く | 書いたファイルの JSON |
| `ImageToWork(path, x, y, variant = 0)` | 画像座標 → 作業座標 | `Vector2Int` |
| `Build(path, overridesJson)` | 設定の一部を上書きして作り直す (例 `{"magnifyLambda":0.03}`) | Describe (ブロックなし) |
| `AddEditsAndBuild(path, editsJson, clear = false)` | ブロックの指定を足して作り直す。`clear` なら、すでにある指定を消してから | Describe (ブロックなし) |
| `GetEdits(path)` | 今のブロックの指定 | `{"items":[...]}` |
| `RetouchSheets(path, outDir, x = 0, y = 0, w = 0, h = 0, tile = 128, zoom = 6, variant = 0, rendered = true, grid = false)` | 元画像 (今の手直しを当てたもの) を区画に分けた、目盛り付きの拡大図。`rendered` なら右に描画結果を並べる | 書いたファイルの JSON |
| `PreviewRetouch(path, retouchJson, outDir, zoom = 8, clear = false, variant = 0)` | 手直しの前 (左) と後 (右) の拡大図。ビルドしない | ファイルと、おかしな指定 (`errors`) の JSON |
| `SetRetouchAndBuild(path, retouchJson, clear = false, outputPath = null)` | 手直しを足して作り直す。`outputPath` なら別の .svcset に作る | Describe (ブロックなし) |
| `GetRetouch(path)` | 今の手直し | `{"items":[...]}` |
| `BuildByRegex(folder, pattern, output = "{dir}/{set}", overridesJson = null, skipIfUpToDate = true, dryRun = false, recursive = true)` | 正規表現でまとめて作る (下) | 組ごとの結果 `{"items":[...]}` |
| `BuildBySimilarity(folder, threshold = 0.8, output = "{dir}/{set}", overridesJson = null, skipIfUpToDate = true, dryRun = false, recursive = true, acrossFolders = false, subAssets = true)` | 画像を見比べて色違いの組を作り、まとめて作る (下) | 組ごとの結果 `{"items":[...]}` |

.svcset のインスペクタを開いていれば、作り直したあと自動で設定を読み直します。プリセットで固定した項目は、上書きしてもプリセットの値になります。

## 正規表現でまとめて作る

大量の衣装をまとめて作るときは `BuildByRegex` を使う。`folder` の中の画像のパス (`Assets/…`) に `pattern` を当て、名前付きグループ `set` (無ければ 1 番目のグループ) の値が同じ画像を 1 組にし (組の中はパスの順に色違い 0, 1, 2…)、組ごとに .svcset を作る。`output` は保存先で、`{dir}` (組の先頭の画像のフォルダ)・`{set}` (組の名前)・`$1`・`${名前}` が使える。設定は既定値に `overridesJson` を上書きしたもの。まず `dryRun: true` で組を確かめてから作るとよい。

```csharp
// 衣装ごとのフォルダ (Assets/Costumes/<衣装>/<衣装>_<番号>.png) を、衣装ごとに 1 つの .svcset に
return SpriteVariantCompressor.Editor.SpriteVariantAgent.BuildByRegex(
    "Assets/Costumes", @"/(?<set>[^/]+)/\k<set>_\d+\.png$", "Assets/Generated/{set}",
    "{\"shareDeltaE\":8,\"originalFidelity\":80}", skipIfUpToDate: true, dryRun: true);
```

戻り値の各組: `set`・`output`・`images`・`status` (`built` / `skipped` (変更なし) / `planned` (dryRun) / `error`)・`error`・`indexBytes`・`paletteBytes`・`minPsnr`。

名前に規則が無いときは `BuildBySimilarity` を使う。大きさが同じで、形・輪郭の位置・色の分かれ方が似ている画像を色違いの組にする。`threshold` (0〜1) は似ている度の下限で、色だけが違う画像はたいてい 0.9 以上、明るさが大きく違うものは 0.8 前後、別の絵は 0.6 以下。組の名前は辞書順で先頭の画像。`subAssets` なら同じ色違いの別の部品を 1 つにまとめ、その組の `subAssetPattern` に使う正規表現が入る。まず `dryRun: true` で組を確かめる。

## 座標

- **画像座標**: 元画像の左上が原点、y は下向き。`_map.png` などの PNG はこの向き。
- **作業座標**: インデックスの範囲 (`indexRect`) の左下が原点、y は上向き。ブロックの指定と `blocks` の `x`・`y` はこちら。
- 変換は `ImageToWork` (位置ズレの補正も含む)。`blocks` には画像座標の左上 (`imgX`・`imgY`) も入っている。
- ブロックの大きさは `blockSize`、升目の位置は `gridOffsetX/Y`。指定は画素の矩形で、**かかったブロックすべて**に効く (1 画素でもかかれば対象)。

## ブロックの一覧 (`blocks`)

| 項目 | 意味 |
|---|---|
| `kind` | `atlas` (等倍)・`shrunk` (縮小)・`magnified` (拡大)・`shared` (共有先) |
| `x, y, w, h` | 作業座標の矩形 (横に続く同じ扱いのブロックはまとまっている) |
| `texScaleX/Y` | テクセル / 画素 (縮小 < 1 < 拡大) |
| `srcX, srcY`・`orientation` | 共有先なら元の位置と向き (bit 2 = 左右反転してから、bit 0-1 = 90° 回転の回数) |
| `variants` | 描く色違い (`all` か番号の並び。色違い特有のブロック) |
| `regionShare` | 線対称の許容度 (差のマップ) で共有したブロック |

## ブロックの指定 (`SVCBlockEdit`)

`{"kind":種類, "on":true/false, "x":..., "y":..., "w":1, "h":1, "variant":-1, "sx":-1, "sy":-1}` (作業座標)。後に足した指定が優先。`on:false` はその扱いを**させない**指定。

| kind | 種類 | on: true | on: false |
|---|---|---|---|
| 0 | 拡大 | 拡大記録の倍率で記録 (拡大記録の基準を無視) | 拡大しない |
| 1 | 縮小 | 縮小で記録 (許容色変化量を超えても。収まらなければ 1/2)。そのブロックは共有に使わない | 縮小しない |
| 2 | 色違い特有 | `variant` の色違い専用のブロックにする (-1 で全部の色違いごと)。共有の元にしない | 専用にしない |
| 3 | 線対称で反転共有 | 指定したブロックを元に、反対側 (左右・上下・両方なら 3 か所) を共有先にする | 対応する共有先も含めて共有しない |
| 4 | 共有元 | 必ずアトラスに入れる (共有先にしない) | 共有の元にしない |
| 5 | 共有先 | (`sx`,`sy`) のブロックを置く。向き (8 通り) は誤差が最小のものを自動で選ぶ | 共有しない (アトラスに入れる) |

例:

```json
{"items":[
  {"kind":0,"on":true,"x":240,"y":371},
  {"kind":1,"on":true,"x":120,"y":60,"w":30,"h":40},
  {"kind":2,"on":true,"x":150,"y":300,"variant":2},
  {"kind":5,"on":true,"x":150,"y":250,"sx":100,"sy":200},
  {"kind":3,"on":false,"x":400,"y":250}
]}
```

## 元画像の手直し (`SVCRetouch`)

元画像にある汚れ・ジャギーは、縮小・FSR 1・圧縮で広がって目立つことがある。機械的な検出ではディザや模様と区別できないので、絵を見て、何が描かれているかを考えてから決める。元画像のファイルは変えず、縮小・waifu2x より前に、書いた順に当てる。

座標は**画像座標** (元画像の左上が原点、y は下向き。画素単位)。ブロックの指定の作業座標とは違う。

| tool | 使う箇所 | 項目 |
|---|---|---|
| `erase` | 数画素の汚れ・輪郭からはみ出した画素・線の途中の変な色。まわりの線・面をつないで埋める | `x,y,w,h` (短い辺は 24 以下)、`tolerance` (埋めた色との差がこれより小さい画素は残す。0 = 全部) |
| `flatten` | 影・肌・空などの、目立つディザ・ざらつき | `x,y,w,h`、`tolerance` (均す色の差。既定 0.06、ざらつきが強ければ 0.12) |
| `smooth` | 階段状の輪郭 (向きは自動) | `x,y,w,h`、`strength` |
| `line` | 点線・階段になったまっすぐな線 | `x,y` → `x2,y2`、`width` (既定 3) |
| `paint` | 1 色で塗れば済む箇所 | `x,y,w,h`、`color` (`#RRGGBB`) か、色を取る画素 `sx,sy` |
| `clone` | 模様の上など、近くの同じ模様を写したい箇所 | `x,y,w,h`、写す元の左上 `sx,sy` |
| `emphasize` | 縮小で消えそうな、小さな文字・サイン・点。背景との差を強める (最大 2 倍) | `x,y,w,h` (対象をひと回り大きく囲む。枠や別の物の輪郭は入れない)、`strength` (文字・線は 0.2、縮むと消えそうな 1〜3 画素の点は、点だけを囲んで 0.4)。強すぎると元の絵より目立つので、先に `magnify` を試す |
| `magnify` | 圧縮で線が途切れた・四角いしみが出た・小物の縁や文字がにじんだ箇所。絵は変えず、囲んだ箇所のブロックを細かく拡大記録する (「複雑な箇所を拡大記録」がオンのとき。容量が増える) | `x,y,w,h` (崩れた箇所をひと回り大きく) |
| `own` | ほかの色違いと見た目が異なり、色や形が引きずられている箇所。絵は変えず、囲んだ箇所をその色違い専用のブロックで記録する (容量が増える。同じ絵は使い回す)。カラーパレットは 20 枚まで。追加の色違い・サブアセットのセットでは効かない | `x,y,w,h`、`variant` (専用にする色違いの番号) |
| `keep` | 文字・模様など、自動の線ならし (縮小率 1 未満 + FSR 1) をかけたくない箇所 | `x,y,w,h` |

どれにも `strength` (0〜1、既定 1)・`variant` (色違いの番号。-1 = 全部)・`note` (何を直すかのメモ) を付けられる。`by` は `ai` なら「ビルドの前に AI に手直しさせる」が入れたもので、AI に頼み直すと入れ替わる (エージェントは空のままにする)。

```json
{"items":[
  {"tool":"erase","x":120,"y":64,"w":2,"h":2,"note":"枠の途中の点"},
  {"tool":"flatten","x":300,"y":410,"w":20,"h":12,"tolerance":0.12,"note":"脚の影のざらつき"},
  {"tool":"line","x":40,"y":500,"x2":180,"y2":430,"width":3,"note":"床の継ぎ目の点線"}
]}
```

1. `RetouchSheets` で全体を見る (`tile` 160・`zoom` 5 くらいが見やすい。`rendered` で右側の描画結果に出ている崩れから探すと早い)。利用者が印を付けた画像があれば、元画像との差から印の座標を求め、その近くを `tile` 48・`zoom` 12・`grid` で見る。
2. 何の絵かをつかんでから、残す・消す・はっきりさせるを決める。判断は [AiRetouch.md](AiRetouch.md) の「判断」に従う。要点: 似たものが周りにいくつもあれば意図した絵として残す。サインの点のように、名前の付くものの一部は `emphasize` ではっきりさせる。都合の悪い箇所にある、つながりのないものだけを消す。迷ったら残し、利用者に聞く。
3. `erase` の範囲は汚れの画素ちょうどにする。汚れの色が残ったり、線が横から埋まったりしたら、縦か横に 1 画素ずつ広げる・狭める。
   描画結果だけが崩れている箇所 (元画像はきれい) は `magnify` で囲む。判断は [AiMagnify.md](AiMagnify.md)。
4. `PreviewRetouch` で前後を見て直し、よければ `SetRetouchAndBuild`。元の .svcset を残したいなら `outputPath` を渡す。
5. もう一度 `RetouchSheets` を `rendered` で見て、描画結果でも直っているか確かめる。

色違いの間で同じ箇所に同じ汚れがあれば `variant` は -1 のまま。1 色だけの汚れなら番号を指定する。

## 進め方

1. `Describe(path, false)` で設定・容量・画質を知る。
2. `ExportImages(path, "Temp/svc")` で `_map.png` と `_diff.png` を見る。枠の色: 縮小 赤・拡大 青・共有元 緑・共有先 黄・色違い特有 白・目安を下回る区画 紫。
3. 全体の傾向は `Build` で設定を変える (例: 拡大が多すぎる → `magnifyLambda` (0.01〜0.2) を上げる、共有で崩れる → `shareDeltaE` を下げる)。
4. 個別の箇所は `Describe` の `blocks` で位置を確かめ、`AddEditsAndBuild` で指定する。
5. もう一度 2 で見比べ、`indexBytes` と `psnr` が前より良いか確かめる。悪くなった指定は `GetEdits` で一覧を取り、`clear:true` で除いて足し直す。

## 注意

- 指定は画素の矩形なので、ブロックの大きさ・升目の位置・線対称の設定を変えると、かかるブロックが変わる。
- 強制した共有・縮小・拡大は、許容誤差や拡大記録の基準を無視する (画質が大きく落ちることがある。`psnr` で確かめる)。
- 共有の元のブロックは縮小・色違い特有にできない。縮小・色違い特有を指定すると、そのブロックを元にした共有は外れる。
- ブロックの指定は設定 (`blockEdits`) に保存され、`.svcset` にも入る。
