namespace SpriteVariantCompressor.Editor
{
    /// <summary>ビルダーウィンドウとインスペクタで使う文言 (日英)。ツールチップは中学生でも分かる説明を目指す。</summary>
    public static class SVCTexts
    {
        const string NoTouchJa = "\n\n※ 通常は変更不要です。";
        const string NoTouchEn = "\n\nNote: you normally don't need to change this.";

        // ------------------------------------------------------------------ ウィンドウ全般
        public static readonly LocText WindowIntro = new LocText(
            "形が同じで、色や一部の飾りだけが違う画像 (色違い) をまとめて、小さなデータに変換します。",
            "Combines images that share the same shape but differ in colors or a few decorations (color variants) into a much smaller set of data.");

        public static readonly LocText Sources = new LocText("色違い画像 (同じサイズ)", "Color variant images (same size)",
            "変換したい色違いの画像を並べます。すべて同じ大きさ (縦横のピクセル数) である必要があります。\n並び順がそのまま色違いの番号 (0, 1, 2…) になります。",
            "List the color variant images to convert. They must all be the same size (same width and height in pixels).\nThe order here becomes the variant number (0, 1, 2…).");

        public static readonly LocText AddSelected = new LocText("選択中のテクスチャを追加", "Add selected textures",
            "Project ウィンドウで選んでいる画像をリストに追加します。", "Adds the images selected in the Project window to the list.");

        public static readonly LocText Clear = new LocText("クリア", "Clear", "リストを空にします。", "Empties the list.");

        public static readonly LocText Name = new LocText("名前", "Name",
            "作られるファイルの名前です (<名前>.svcset)。\n空のままにすると、色違い画像の名前の先頭から共通している部分が自動で入ります。\n例: jacket_red と jacket_blue → jacket",
            "Name of the generated file (<name>.svcset).\nIf left empty, the part shared by the beginning of all image names is filled in.\nExample: jacket_red and jacket_blue → jacket");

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

        // ------------------------------------------------------------------ 設定: 装飾
        public static readonly LocText SectionDecoration = new LocText("飾りタイル (色違いごとに違う部分)", "Decoration tiles (parts unique to a variant)");

        public static readonly LocText DetectDecorations = new LocText("飾りを見つけて別に保存", "Detect and store decorations",
            "「赤だけに付いている紋章」のように、ある色違いにしか無い飾りを自動で見つけ、16x16 ピクセルの小さなタイルに切り出して別に保存します。\nオフにすると、その飾りが他の色違いにうっすら写ってしまうことがあります。",
            "Finds decorations that exist in only one variant (like an emblem only on the red one), cuts them into small 16x16 pixel tiles and stores them separately.\nIf off, such decorations may faintly show up on other variants.");

        public static readonly LocText OverlayBlock = new LocText("飾りタイルの圧縮", "Decoration compression",
            "飾りタイルを ASTC でどれくらい強く圧縮するかです。\n飾りは細かい模様が多いので 4x4 がおすすめです。\nタイルは 16 ピクセル四方なので、16 を割り切れる 4x4 / 8x8 だとタイルの境目が崩れにくくなります (5x5 / 6x6 / 10x10 / 12x12 は隣のタイルの色が少し混ざることがあります)。",
            "How strongly the decoration tiles are compressed with ASTC.\nDecorations usually have fine detail, so 4x4 is recommended.\nTiles are 16 pixels square, so 4x4 / 8x8 (which divide 16) keep tile edges clean; 5x5 / 6x6 / 10x10 / 12x12 may slightly mix colors from the neighboring tile.");

        public static readonly LocText DecorationThreshold = new LocText("飾りと判断する色の差", "Decoration color threshold",
            "「他の色違いから予想した色」と「本当の色」がこれ以上違うと飾りだと判断します (0〜1)。\n小さくすると敏感になり、タイルが増えて容量も増えます。大きくすると見逃しが増えます。" + NoTouchJa,
            "A pixel is treated as a decoration when its real color differs from the color predicted from the other variants by more than this (0–1).\nSmaller = more sensitive (more tiles, more data). Larger = more misses." + NoTouchEn);

        public static readonly LocText DecorationMinPixels = new LocText("小さすぎる飾りは無視 (ピクセル)", "Ignore decorations smaller than (pixels)",
            "これより少ないピクセル数の飾りは、ノイズとみなして無視します。" + NoTouchJa,
            "Decorations with fewer pixels than this are treated as noise and ignored." + NoTouchEn);

        public static readonly LocText DecorationDilate = new LocText("飾りの周りの余白 (ピクセル)", "Margin around decorations (pixels)",
            "見つけた飾りの周りを何ピクセル広げて切り出すかです。飾りのふちのにじみまで含めるための余白です。" + NoTouchJa,
            "How many pixels to grow each found decoration before cutting it out, so that its soft edges are included." + NoTouchEn);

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
            "全部の色違いで共通に使う「どこにパレットのどの色を塗るか」の地図です。\n赤・緑・青に横の位置、透明度に縦の位置が入っているので、そのまま見ると灰色の半透明に見えます。\nSpriteRenderer にはこれを設定します。",
            "The shared 'map' telling which palette color goes where, used by all variants.\nRed/green/blue hold the horizontal position and alpha holds the vertical position, so it looks like a translucent gray image when viewed directly.\nThis is the sprite set on the SpriteRenderer.");

        public static readonly LocText SetPalette = new LocText("パレット", "Palette",
            "色違いごとの色見本を縦に並べた小さな画像です。色違いを切り替えると、見る色見本が変わります。",
            "A small image with each variant's color sample sheet stacked vertically. Switching variants switches which sheet is used.");

        public static readonly LocText SetGridSize = new LocText("パレットの大きさ", "Palette size",
            "色見本 1 枚の 1 辺のマス数です。", "Number of cells along one side of one color sample sheet.");

        public static readonly LocText SetVariantNames = new LocText("色違いの名前", "Variant names",
            "色違いの名前の一覧です。番号の代わりに名前で切り替えられます (SetVariant(\"名前\"))。",
            "Names of the variants. You can switch variants by name instead of number (SetVariant(\"name\")).");

        public static readonly LocText SetOverlayAtlas = new LocText("飾りタイル", "Decoration tiles",
            "ある色違いにしか無い飾りを切り出した 16x16 のタイルを並べた画像です (無ければ空)。",
            "An image of 16x16 tiles cut out from decorations that exist in only one variant (empty if none).");

        public static readonly LocText SetOverlayMap = new LocText("飾りタイルの地図", "Decoration tile map",
            "「どの色違いの、どの場所に、何番のタイルを貼るか」の表です。",
            "Table of which tile is placed where, for each variant.");

        public static readonly LocText SetOverlayTileSize = new LocText("タイルの大きさ", "Tile size", "飾りタイル 1 枚の 1 辺のピクセル数です。", "Pixels along one side of a decoration tile.");
        public static readonly LocText SetOverlayTilesX = new LocText("横のタイル数", "Tiles across", "画像を横に何枚のタイルに分けたかです。", "Number of tiles across the image.");
        public static readonly LocText SetOverlayTilesY = new LocText("縦のタイル数", "Tiles down", "画像を縦に何枚のタイルに分けたかです。", "Number of tiles down the image.");
        public static readonly LocText SetOverlayColumns = new LocText("飾りタイル画像の列数", "Tile image columns", "飾りタイル画像に横に何枚並んでいるかです。", "Number of tiles per row in the decoration tile image.");

        public static readonly LocText SetSpriteMaterial = new LocText("Sprite 用マテリアル", "Sprite material",
            "SpriteRenderer で 0 番の色違いを表示するマテリアルです。", "Material that shows variant 0 on a SpriteRenderer.");

        public static readonly LocText SetVariantMaterials = new LocText("色違いごとのマテリアル", "Per-variant materials",
            "SpriteRenderer 用の、色違いごとのマテリアルです。中身のシェーダーは全部同じなので、どれを混ぜて使っても SRP Batcher がまとめて描いてくれます (SetPass Call が増えません)。",
            "SpriteRenderer materials, one per variant. They all use the same shader, so mixing them keeps the SRP Batcher working (no extra SetPass calls).");

        public static readonly LocText SetUiMaterial = new LocText("UI 用マテリアル", "UI material",
            "uGUI の Image 用のマテリアルです。色違いの番号は SpriteVariantImage が頂点に書き込みます。",
            "Material for uGUI Image. The variant number is written into the vertices by SpriteVariantImage.");

        // ------------------------------------------------------------------ エディタ専用情報
        public static readonly LocText EditorOnly = new LocText("エディタ専用の情報 (ゲームには入りません)", "Editor-only info (not included in the game)",
            "この情報は .svcset ファイルの中に圧縮して保存され、ゲームのデータには入りません。",
            "This info is stored compressed inside the .svcset file and is not included in the game data.");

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

        public static readonly LocText UpdateMaterials = new LocText("マテリアルを更新", "Update materials");

        public static readonly LocText ConvertLegacy = new LocText("新しい形式 (.svcset) で作り直す", "Rebuild in the new format (.svcset)",
            "古い形式 (.asset と PNG がバラバラ) のセットです。元画像と設定をビルダーに読み込み、1 ファイルの .svcset で作り直します。",
            "This set uses the old format (.asset plus separate PNGs). Loads its sources and settings into the Builder to rebuild as a single .svcset file.");
    }
}
