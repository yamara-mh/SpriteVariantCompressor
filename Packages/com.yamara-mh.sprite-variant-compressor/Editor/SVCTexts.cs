namespace SpriteVariantCompressor.Editor
{
    /// <summary>ビルダーウィンドウとインスペクタで使う文言 (日英)。ツールチップは中学生でも分かる説明を目指す。</summary>
    public static class SVCTexts
    {
        const string NoTouchJa = "\n\n※ 通常は変更不要です。";
        const string NoTouchEn = "\n\nNote: you normally don't need to change this.";

        // ------------------------------------------------------------------ ウィンドウ全般
        public static readonly LocText WindowIntro = new LocText(
            "形が同じで、色や一部分だけが違う画像 (色違い) をまとめて、小さなデータに変換します。",
            "Combines images that share the same shape but differ in colors or in small parts (color variants) into a much smaller set of data.");

        public static readonly LocText Sources = new LocText("色違い画像 (同じサイズ)", "Color variant images (same size)",
            "変換したい色違いの画像を並べます。すべて同じ大きさ (縦横のピクセル数) である必要があります。\n並び順がそのまま色違いの番号 (0, 1, 2…) になります。",
            "List the color variant images to convert. They must all be the same size (same width and height in pixels).\nThe order here becomes the variant number (0, 1, 2…).");

        public static readonly LocText AddSelected = new LocText("選択中のテクスチャを追加", "Add selected textures",
            "Project ウィンドウで選んでいる画像をリストに追加します。", "Adds the images selected in the Project window to the list.");

        public static readonly LocText Clear = new LocText("クリア", "Clear", "リストを空にします。", "Empties the list.");

        public static readonly LocText Name = new LocText("名前", "Name",
            "作られるファイルの名前です (<名前>.svcset)。\n空のままにすると、色違い画像の名前の先頭から共通している部分が自動で入ります。\n例: icon_red と icon_blue → icon",
            "Name of the generated file (<name>.svcset).\nIf left empty, the part shared by the beginning of all image names is filled in.\nExample: icon_red and icon_blue → icon");

        public static readonly LocText OutputFolder = new LocText("出力フォルダ", "Output folder",
            "作ったファイルを置くフォルダです (Assets の中)。", "Folder (inside Assets) where the generated file is saved.");

        public static readonly LocText Build = new LocText("ビルド", "Build",
            "変換を実行します。数秒〜数十秒かかります。", "Runs the conversion. Takes a few seconds to a few tens of seconds.");

        public static readonly LocText Result = new LocText("結果", "Result");
        public static readonly LocText ResetDefaults = new LocText("既定値に戻す", "Reset to defaults",
            "設定をすべて最初の値に戻します。", "Resets every setting to its default value.");

        // ------------------------------------------------------------------ 設定: 基本
        public static readonly LocText SectionBasic = new LocText("基本設定", "Basic settings");

        public static readonly LocText IndexBlock = new LocText("インデックスの圧縮", "Index compression",
            "全部の色違いで共通に使う「どこに何色を塗るかの地図」(インデックス画像) を、スマホ向けの ASTC 形式でどれくらい強く圧縮するかです。\n" +
            "4x4 … 一番きれい・一番大きい\n6x6 … おすすめ (きれいさと小ささのバランス)\n8x8 … 元画像を ASTC 8x8 にしたのと同じくらいの画質で、かなり小さい\n10x10 / 12x12 … とても小さいが、ぼやけやにじみが目立ちやすい\n\n数字は「何ピクセル四方を 16 バイトにまとめるか」です。",
            "How strongly the index image (the shared 'map' of which color goes where) is compressed with ASTC for mobile.\n" +
            "4x4 … best quality, largest\n6x6 … recommended balance\n8x8 … about the quality of the original at ASTC 8x8, much smaller\n10x10 / 12x12 … very small, but blur and smearing become noticeable\n\nThe number is the size of the pixel square packed into 16 bytes.");

        public static readonly LocText GridSize = new LocText("パレットの大きさ", "Palette size",
            "色違いごとに作る「色見本 (パレット)」の 1 辺のマス数です。マスが多いほど細かい色の違いを表せますが、少し大きくなります。\n32 x 32 (1 色あたり 4 KB) で十分なことがほとんどです。",
            "Number of cells along one side of each variant's color sample sheet (palette). More cells can express finer color differences but take a little more space.\n32 x 32 (4 KB per variant) is enough in most cases.");

        public static readonly LocText Crop = new LocText("透明な外側を切り取る", "Crop transparent border",
            "すべての色違いで完全に透明な外側の部分を切り取って、データを小さくします。表示される位置はずれません。",
            "Cuts off the outer area that is fully transparent in every variant to save space. The displayed position does not change.");

        public static readonly LocText Quality = new LocText("ASTC 圧縮の丁寧さ", "ASTC encoding effort",
            "圧縮するときにどれだけ時間をかけて丁寧に作るかです (0〜100)。大きいほどきれいになりますが、ビルドに時間がかかります。\nデータの大きさは変わりません。大量に試すときだけ 50 くらいに下げると速くなります。",
            "How much time the encoder spends to get a good result (0–100). Higher is prettier but builds take longer.\nThe data size does not change. Lower it to around 50 only when you build lots of sets for testing.");

        public static readonly LocText Bc7 = new LocText("PC では BC7 を使う", "Use BC7 on PC",
            "PC の多くは ASTC を読めないので、PC 向けに書き出すときは BC7 という PC 用の形式に作り直します。\nオフにすると PC でも ASTC のまま (読み込み時に展開されメモリが増えます)。",
            "Most PCs can't read ASTC, so for PC builds the data is re-encoded as BC7 (a PC format).\nIf off, ASTC is kept on PC too (it gets decompressed when loaded, using more memory).");

        // ------------------------------------------------------------------ 設定: 差分タイル
        public static readonly LocText SectionDifference = new LocText("差分タイル (色違いごとに異なる部分)", "Difference tiles (parts that differ per variant)");

        public static readonly LocText DetectDifferences = new LocText("差分を見つけて別に保存", "Detect and store differences",
            "「赤にだけあるマーク」のように、ある色違いにしか無い部分を自動で見つけ、小さなタイルに切り出して別に保存します。\nオフにすると、その部分が他の色違いにうっすら写ってしまうことがあります。",
            "Finds parts that exist in only one variant (like a mark only on the red one), cuts them into small tiles and stores them separately.\nIf off, such parts may faintly show up on other variants.");

        public static readonly LocText OverlayBlock = new LocText("差分タイルの圧縮", "Difference tile compression",
            "差分タイルを ASTC でどれくらい強く圧縮するかです。既定は容量の小さい 8x8 です。\n差分タイルの細かい模様が崩れて見えるときは 6x6 や 4x4 にしてください (容量は増えます)。\nタイルの大きさが ASTC のブロックの大きさで割り切れると、タイルの境目が崩れにくくなります (例: 8x8 ならタイルは 16 / 24 / 32…)。",
            "How strongly the difference tiles are compressed with ASTC. The default 8x8 keeps them small.\nIf fine detail in the tiles looks broken, use 6x6 or 4x4 (more data).\nIf the tile size is a multiple of the ASTC block size, tile edges stay clean (e.g. for 8x8 use 16 / 24 / 32…).");

        public static readonly LocText OverlayTileSize = new LocText("差分タイルの大きさ (ピクセル)", "Difference tile size (pixels)",
            "差分を切り出すタイル 1 枚の 1 辺のピクセル数です (4〜64)。\n小さいと差分の周りの無駄が減りますが、タイルの数が増えます (1 セット最大 255 枚)。大きいとその逆です。\nASTC のブロックの大きさで割り切れる値にすると、境目がきれいになります。",
            "Pixels along one side of each tile used to cut out differences (4–64).\nSmaller wastes less space around the differences but needs more tiles (up to 255 per set). Larger is the opposite.\nA multiple of the ASTC block size keeps tile edges clean.");

        public static readonly LocText AlignTileSize = new LocText("ブロックの倍数に合わせる", "Match block size",
            "タイルの大きさを、選んでいる ASTC のブロックの大きさのいちばん近い倍数にします。",
            "Rounds the tile size to the nearest multiple of the selected ASTC block size.");

        public static readonly LocText DifferenceThreshold = new LocText("① 違いとみなす色の差", "(1) Difference threshold",
            "【① 色違いどうしの比較】で使います。\nほかの色違いから「この画素はこの色のはず」と予想し、本当の色との差がこの値より大きい画素を「この色違いにだけある部分」とみなします。\n0.3 = 色の差 30%。小さくすると、うすい違いも拾うのでタイルが増えて容量も増えます。大きくすると、はっきり違う部分だけを拾います。" + NoTouchJa,
            "Used by (1) comparing the variants.\nFor each pixel, the color is predicted from the other variants. If the real color differs from the prediction by more than this, the pixel is treated as 'only in this variant'.\n0.3 = a 30% color difference. Smaller picks up faint differences too (more tiles, more data). Larger picks up only clear differences." + NoTouchEn);

        public static readonly LocText DifferenceMinPixels = new LocText("① 小さな差を無視 (px)", "(1) Ignore small clusters (px)",
            "【① 色違いどうしの比較】で使います。\n「違う」とされた画素がつながったかたまりのうち、この数より小さいものはノイズとみなして無視します。\n大きくすると、小さな点のような違いはタイルになりません。" + NoTouchJa,
            "Used by (1) comparing the variants.\nConnected groups of differing pixels smaller than this are treated as noise and ignored.\nLarger means small dot-like differences do not become tiles." + NoTouchEn);

        public static readonly LocText DifferenceDilate = new LocText("① 差の周りの余白 (px)", "(1) Margin around clusters (px)",
            "【① 色違いどうしの比較】で使います。\n見つけたかたまりを、この幅だけ外へ広げてからタイルにします。ふちのにじみ (アンチエイリアス) まで差分タイルに入れるための余白です。" + NoTouchJa,
            "Used by (1) comparing the variants.\nEach found cluster is grown outward by this many pixels before cutting tiles, so its soft (anti-aliased) edges are included." + NoTouchEn);

        public static readonly LocText RenderCheck = new LocText("描画結果も確認する", "Check rendered result",
            "【② 描画の確認】をするかどうかです。\nパレットを作ったあとで、実際の描画と同じ方法で各色違いを描いてみて、元画像とずれている場所 (色の境目のノイズなど) も差分タイルにします。\n容量は少し増えますが、見た目のノイズが減ります。",
            "Whether to run (2) checking the rendered result.\nAfter the palettes are built, each variant is drawn the same way it is rendered, and places that differ from the original (such as noise along color boundaries) also become difference tiles.\nUses a little more data but removes visible noise.");

        public static readonly LocText RenderErrorThreshold = new LocText("② ずれとみなす色の差", "(2) Error threshold",
            "【② 描画の確認】で使います。\n描いてみた色と元画像の色の差がこの値より大きい画素を「ずれた画素」とみなします。\n0.25 = 色の差 25%。小さくすると、わずかなずれも直すのでタイルが増え、きれいになりますが容量が増えます。" + NoTouchJa,
            "Used by (2) checking the rendered result.\nPixels whose drawn color differs from the original by more than this count as 'wrong'.\n0.25 = a 25% color difference. Smaller fixes even slight errors: more tiles, cleaner, more data." + NoTouchEn);

        public static readonly LocText RenderErrorMinRatio = new LocText("② ずれた画素の割合", "(2) Share of wrong pixels",
            "【② 描画の確認】で使います。\n1 枚のタイルの中で、ずれた画素の割合がこの値以上なら、そのタイルを差分タイルにします (0.010〜0.200)。\n0.02 = 2%。16x16 のタイル (256 画素) なら約 5 画素です。半透明の画素は見えにくいので、不透明度に応じて少なく数えます。\n小さくするとタイルが増え、大きくすると目立つ場所だけがタイルになります。" + NoTouchJa,
            "Used by (2) checking the rendered result.\nA tile becomes a difference tile when at least this share of its pixels are wrong (0.010–0.200).\n0.02 = 2%, about 5 pixels in a 16x16 tile (256 pixels). Semi-transparent pixels are hard to see, so they count less according to their opacity.\nSmaller = more tiles; larger = only noticeable places become tiles." + NoTouchEn);

        public static readonly LocText GenerateUiMaterial = new LocText("uGUI 用マテリアルも作る", "Also create uGUI material",
            "uGUI (Image) は、オフでも色違いごとのマテリアルで表示できます。\nオンにすると uGUI 専用のマテリアルを作ります。Mask / RectMask2D で切り抜けるようになり、同じセットなら色違いが混ざっても 1 回の描画にまとまります。\nSpriteRenderer だけで使うならオフで構いません。",
            "uGUI (Image) can show sets with the per-variant materials even when this is off.\nWhen on, a dedicated uGUI material is created: Mask / RectMask2D clipping works, and variants of the same set are drawn in one batch.\nLeave it off if you only use SpriteRenderer.");

        public static readonly LocText DifferenceTuning = new LocText("差分タイルの選び方の細かい調整 (通常は変更不要)", "How difference tiles are chosen: fine-tuning (normally leave as is)");

        public static readonly LocText DifferenceTuningHelp = new LocText(
            "差分タイルは次の 2 段階で選ばれます。\n① 色違いどうしの比較: ほかの色違いから予想した色と大きく違う部分 (ある色違いにだけある模様など) を探します。\n② 描画の確認: パレットで実際に描いてみて、元画像とずれる場所を探します (「描画結果も確認する」がオンのとき)。\nタイルが上限 (255 枚) を超えるときは、違う画素の割合が高いタイルを最優先し、次に明るさの差が大きいタイルを優先します。半透明の画素は軽く数えます。",
            "Difference tiles are chosen in two steps.\n(1) Comparing the variants: finds parts that differ a lot from the color predicted from the other variants (such as a pattern only one variant has).\n(2) Checking the rendered result: draws each variant with its palette and finds places that differ from the original (when 'Check rendered result' is on).\nIf there are more than 255 tiles, tiles with a higher share of differing pixels win first, then tiles with a larger brightness difference. Semi-transparent pixels count less.");

        public static readonly LocText UseGpu = new LocText("GPU で高速化", "Use GPU",
            "時間のかかる計算 (色の並べ方の学習など) をグラフィックボードで行い、ビルドを速くします。\n使えない環境 (コマンドラインのバッチモードなど) では自動で CPU に切り替わります。\n結果はほぼ同じですが、ごくわずかに違うことがあります。",
            "Runs the slow calculations (such as learning the color layout) on the graphics card to build faster.\nFalls back to the CPU automatically where a GPU isn't available (e.g. command-line batch mode).\nResults are practically the same but can differ very slightly.");

        // ------------------------------------------------------------------ 設定: レポート
        public static readonly LocText SectionReport = new LocText("品質レポート", "Quality report");

        public static readonly LocText MeasureQuality = new LocText("画質を計測する", "Measure quality",
            "できあがりがどれくらい元画像に近いか (PSNR) を計算して、インスペクタに表示します。ゲームのデータには入りません。",
            "Calculates how close the result is to the originals (PSNR) and shows it in the Inspector. It is not included in the game data.");

        public static readonly LocText MeasureBaseline = new LocText("比較用の圧縮も計測", "Also measure baseline",
            "比べるために「元画像をそのまま ASTC で圧縮した場合」の画質と容量も計算します。\n元画像を 1 枚ずつ圧縮するので時間がかかります。大量にビルドするときはオフにすると速くなります。",
            "Also measures quality and size when each original is simply compressed with ASTC, for comparison.\nThis compresses every original, so it takes time. Turn it off to speed up large batch builds.");

        public static readonly LocText BaselineBlock = new LocText("比較用の形式", "Baseline format",
            "比べる相手にする ASTC の形式です。元々使う予定だった形式 (例: 8x8) を選びます。",
            "The ASTC format to compare against. Choose the format you originally planned to use (e.g. 8x8).");

        // ------------------------------------------------------------------ 設定: 上級者向け
        public static readonly LocText SectionAdvanced = new LocText("上級者向け (通常は変更不要)", "Advanced (normally leave as is)");

        public static readonly LocText Smoothness = new LocText("地図のなめらかさ", "Map smoothness",
            "インデックス (地図) をどれくらいなめらかにするかです。大きいと ASTC 圧縮で崩れにくくなりますが、細かいところがぼやけます。" + NoTouchJa,
            "How smooth the index (map) is made. Larger resists ASTC damage better but blurs fine details." + NoTouchEn);

        public static readonly LocText SmoothIterations = new LocText("なめらかにする回数", "Smoothing iterations",
            "なめらかにする計算を何回くり返すかです。多いほど時間がかかります。" + NoTouchJa,
            "How many times the smoothing step is repeated. More takes longer." + NoTouchEn);

        public static readonly LocText IndexBlockSearch = new LocText("インデックスを丁寧に圧縮", "Careful index compression",
            "インデックスを少しずつ変えて何通りか圧縮し、ASTC のブロックごとに元の色に一番近くなるものを選んで組み合わせます。\nグラデーションの縞模様が減ります (ビルド時間は少し延びますが、データの大きさは変わりません)。" + NoTouchJa,
            "Compresses the index several times with slight variations and, for each ASTC block, keeps the one whose colors are closest to the original.\nReduces banding in gradients (builds take a bit longer; data size is unchanged)." + NoTouchEn);

        public static readonly LocText IndexSnap = new LocText("境目の座標をそろえる", "Snap coordinates at edges",
            "「インデックスを丁寧に圧縮」の候補に、各画素の座標を「同じブロック内で ASTC が実際に出せる座標」のうち色が一番近いものへ寄せた入力を加えます。\n色違いで明暗が大きく違う境目で、中途半端な座標が別の色を拾うノイズを減らします。" + NoTouchJa,
            "Adds a candidate to careful index compression where each pixel is moved to the coordinate, among those ASTC actually produces in the same block, whose colors are closest.\nReduces noise where a half-way coordinate picks up an unrelated color at edges whose brightness differs a lot between variants." + NoTouchEn);

        public static readonly LocText PaletteRefinePasses = new LocText("パレットとインデックスの見直し回数", "Palette / index refinement passes",
            "パレットを作ったあと、そのパレットで画素を置き直し、圧縮後の色で誤差を測り直してインデックスとパレットを作り直す回数です。\n1 回で境目のノイズがはっきり減ります。回数を増やすと少しずつ良くなりますが、1 回ごとにビルドが約 2 秒延びます。" + NoTouchJa,
            "How many times to re-place pixels with the built palette, re-measure the error after compression, and rebuild the index and palettes.\nOne pass clearly reduces edge noise. More passes help a little more but each adds about 2 s to the build." + NoTouchEn);

        public static readonly LocText SomBlendSamples = new LocText("境目の中間色も学習", "Learn in-between edge colors",
            "色の境目をはさむ 2 画素の「中間の色」も、色の並べ方の学習に加えます (値は通常の学習画素に対する量の割合)。\nASTC で座標がずれて 2 色の間になっても、無関係な色ではなく混ざった色が出るようになり、境目のノイズが減ります。" + NoTouchJa,
            "Adds the in-between color of pixel pairs across color edges to the color-layout training (value = amount relative to the normal training pixels).\nWhen ASTC shifts a coordinate between two colors, a blend appears instead of an unrelated color, reducing edge noise." + NoTouchEn);

        public static readonly LocText SomContrastWeight = new LocText("明暗差の大きい境目を重視", "Favor high-contrast edges",
            "色違いどうしで明暗が大きく違う境目の画素を、色の並べ方の学習で重く扱います。\nパレット上でその色に広い場所が割り当てられ、圧縮で座標が少しずれても色が変わりにくくなります。0 で無効。" + NoTouchJa,
            "Gives more weight in the color-layout training to edge pixels whose brightness differs a lot between variants.\nThose colors get more room on the palette, so a small coordinate error after compression changes them less. 0 disables." + NoTouchEn);

        public static readonly LocText SomIterations = new LocText("色の並べ方の学習回数", "Color layout training rounds",
            "似た色どうしがパレットの近くに並ぶように学習 (SOM) する回数です。多いほど安定しますが時間がかかります。" + NoTouchJa,
            "How many rounds the self-organizing map (SOM) trains so that similar colors sit next to each other in the palette. More is steadier but slower." + NoTouchEn);

        public static readonly LocText SomSamples = new LocText("学習に使うピクセル数", "Training pixels",
            "学習に使うピクセルの最大数です。大きな画像でも、この数だけ選んで学習します。多いほど正確ですが遅くなります。" + NoTouchJa,
            "Maximum number of pixels used for training. Even for large images, only this many are picked. More is more accurate but slower." + NoTouchEn);

        public static readonly LocText SomSigma = new LocText("学習の仕上げの細かさ", "Training final radius",
            "学習の最後に、どれくらい狭い範囲だけを調整するかです。小さいほど細かく分かれますが、色の並びが乱れやすくなります。" + NoTouchJa,
            "How narrow the adjustment area is at the end of training. Smaller separates colors more finely but can make the layout messy." + NoTouchEn);

        public static readonly LocText PaletteSmoothness = new LocText("パレットのなめらかさ", "Palette smoothness",
            "パレットの隣どうしのマスの色を、どれくらいそろえるかです。" + NoTouchJa,
            "How much neighboring palette cells are pulled toward similar colors." + NoTouchEn);

        public static readonly LocText Seed = new LocText("乱数の種", "Random seed",
            "学習で使う乱数のスタート値です。同じ値なら毎回同じ結果になります。結果がいまいちなときに変えてみると、少し良くなることがあります。" + NoTouchJa,
            "Starting value of the random numbers used for training. The same value always gives the same result. Changing it may slightly improve a disappointing result." + NoTouchEn);

        // ------------------------------------------------------------------ SpriteVariantSet (ゲームで使うデータ)
        public static readonly LocText SetGameData = new LocText("ゲームで使うデータ", "Data used in game",
            "ここにある情報だけがゲームに入ります。", "Only the data here goes into the game.");

        public static readonly LocText SetSprite = new LocText("インデックス (Sprite)", "Index (Sprite)",
            "全部の色違いで共通に使う「どこにパレットのどの色を塗るか」の地図です。.svcset と同じフォルダの <名前>_Index.png です。\n" +
            "普通の画像なので、Sprite Editor で Physics Shape・Skinning (ボーン)・Pivot などを自由に設定できます (作り直しても残ります)。\n" +
            "赤・緑・青に横の位置、透明度に縦の位置が入っているので、そのまま見ると灰色の半透明に見えます。そのため Unity が透明度から自動で作る形 (Tight メッシュ、Physics Shape の自動生成) は正しくなりません。最初のビルドで、元画像の本当の形から作った輪郭と Physics Shape を設定しています。",
            "The shared 'map' telling which palette color goes where, used by all variants. It is <name>_Index.png next to the .svcset.\n" +
            "It is a normal image, so you can set Physics Shape, Skinning (bones), Pivot and so on in the Sprite Editor (kept when rebuilding).\n" +
            "Red/green/blue hold the horizontal position and alpha holds the vertical position, so it looks like a translucent gray image, and shapes Unity generates from alpha (Tight mesh, auto Physics Shape) are wrong. The first build sets an outline and Physics Shape made from the real shape of the source images.");

        public static readonly LocText SetPalette = new LocText("パレット", "Palette",
            "色違いごとの色見本を縦に並べた小さな画像です。色違いを切り替えると、見る色見本が変わります。",
            "A small image with each variant's color sample sheet stacked vertically. Switching variants switches which sheet is used.");

        public static readonly LocText SetGridSize = new LocText("パレットの大きさ", "Palette size",
            "色見本 1 枚の 1 辺のマス数です。", "Number of cells along one side of one color sample sheet.");

        public static readonly LocText SetVariantNames = new LocText("色違いの名前", "Variant names",
            "色違いの名前の一覧です。番号の代わりに名前で切り替えられます (SetVariant(\"名前\"))。",
            "Names of the variants. You can switch variants by name instead of number (SetVariant(\"name\")).");

        public static readonly LocText SetOverlayAtlas = new LocText("差分タイル", "Difference tiles",
            "ある色違いにしか無い部分を切り出したタイルを並べた画像です (無ければ空)。",
            "An image of tiles cut out from parts that exist in only one variant (empty if none).");

        public static readonly LocText SetOverlayMap = new LocText("差分タイルの地図", "Difference tile map",
            "「どの色違いの、どの場所に、何番のタイルを貼るか」の表です。",
            "Table of which tile is placed where, for each variant.");

        public static readonly LocText SetOverlayTileSize = new LocText("タイルの大きさ", "Tile size", "差分タイル 1 枚の 1 辺のピクセル数です。", "Pixels along one side of a difference tile.");
        public static readonly LocText SetOverlayTilesX = new LocText("横のタイル数", "Tiles across", "画像を横に何枚のタイルに分けたかです。", "Number of tiles across the image.");
        public static readonly LocText SetOverlayTilesY = new LocText("縦のタイル数", "Tiles down", "画像を縦に何枚のタイルに分けたかです。", "Number of tiles down the image.");
        public static readonly LocText SetOverlayColumns = new LocText("差分タイル画像の列数", "Tile image columns", "差分タイル画像に横に何枚並んでいるかです。", "Number of tiles per row in the difference tile image.");

        public static readonly LocText SetSpriteMaterial = new LocText("Sprite 用マテリアル", "Sprite material",
            "SpriteRenderer で 0 番の色違いを表示するマテリアルです。", "Material that shows variant 0 on a SpriteRenderer.");

        public static readonly LocText SetVariantMaterials = new LocText("色違いごとのマテリアル", "Per-variant materials",
            "SpriteRenderer 用の、色違いごとのマテリアルです。中身のシェーダーは全部同じなので、どれを混ぜて使っても SRP Batcher がまとめて描いてくれます (SetPass Call が増えません)。",
            "SpriteRenderer materials, one per variant. They all use the same shader, so mixing them keeps the SRP Batcher working (no extra SetPass calls).");

        public static readonly LocText SetUiMaterial = new LocText("UI 用マテリアル", "UI material",
            "uGUI の Image 用のマテリアルです (「uGUI 用マテリアルも作る」をオンにしたときだけ)。色違いの番号は SpriteVariantImage が頂点に書き込みます。無ければ色違いごとのマテリアルで表示します。",
            "Material for uGUI Image (only when 'Also create uGUI material' is on). The variant number is written into the vertices by SpriteVariantImage. Without it, the per-variant materials are used.");

        // ------------------------------------------------------------------ エディタ専用情報
        public static readonly LocText EditorOnly = new LocText("エディタ専用の情報 (ゲームには入りません)", "Editor-only info (not included in the game)",
            "この情報は .svcset ファイルの中に圧縮して保存され、ゲームのデータには入りません。",
            "This info is stored compressed inside the .svcset file and is not included in the game data.");

        public static readonly LocText IndexImage = new LocText("インデックス画像", "Index image",
            "クリックで選ぶと、インポート設定 (Physics Shape・Skinning・Pivot など) を変更できます。",
            "Select it to change its import settings (Physics Shape, Skinning, Pivot, ...).");

        public static readonly LocText SourceImages = new LocText("元画像", "Source images",
            "このセットを作るのに使った元画像です。クリックすると Project ウィンドウで場所を示し、ダブルクリックで選択します。\n元画像への参照は持っていない (名前と ID だけ) ので、元画像がゲームに入ることはありません。",
            "Images this set was built from. Click to highlight in the Project window, double-click to select.\nOnly the names and IDs are stored, not references, so the originals never get into the game.");

        public static readonly LocText Missing = new LocText("(見つかりません)", "(missing)");

        public static readonly LocText Report = new LocText("品質レポート", "Quality report");
        public static readonly LocText NoReport = new LocText("レポートはありません (計測をオフにしてビルドしました)。", "No report (built with measurement turned off).");

        public static readonly LocText Preview = new LocText("シーンにプレビューを並べる", "Place preview in scene",
            "全部の色違いを横に並べたプレビューをシーンに作ります。", "Creates a preview in the scene with every variant side by side.");

        public static readonly LocText Rebuild = new LocText("ビルダーで開く (作り直す)", "Open in Builder (rebuild)",
            "このセットの元画像と設定をビルダーに読み込みます。設定を変えて作り直せます。",
            "Loads this set's source images and settings into the Builder so you can change settings and rebuild.");
    }
}
