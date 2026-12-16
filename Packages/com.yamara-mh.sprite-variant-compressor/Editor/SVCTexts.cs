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

        public static readonly LocText SuggestSettings = new LocText("画像の特徴から値を設定", "Set values from image features",
            "ビルドせずに、画像の特徴・品質とサイズのバランス・オリジナル維持度から各種の値を決めてウィンドウに入れます (自動調整の最初の設定と同じ)。決めた値でそのまま作れるよう、自動調整はオフにします。",
            "Without building, sets the values from the image's features, the quality/size balance and original fidelity (the same as auto-tune's starting point). Auto-tune is turned off so you can build with these values as they are.");

        public static readonly LocText RecommendQuality = new LocText("おすすめの品質向上項目", "Suggest quality improvements",
            "画像の特徴・今の設定・前のビルドの結果から、画質を上げられそうな項目を挙げます (値は変えません)。容量が増えない項目 (◎) を先に並べます。",
            "Lists items that could improve quality, from the image's features, the current settings and the last build (values are not changed). Items that don't increase size (◎) come first.");

        public static readonly LocText RecommendSize = new LocText("おすすめの容量削減項目", "Suggest size reductions",
            "画像の特徴・今の設定・前のビルドの結果から、容量を下げられそうな項目を挙げます (値は変えません)。画質に影響しない項目 (◎) を先に並べます。",
            "Lists items that could reduce size, from the image's features, the current settings and the last build (values are not changed). Items that don't affect quality (◎) come first.");

        public static readonly LocText Downscale = S("縮小率", "Downscale",
            "元画像をこの大きさに縮小してから作ります (0.1〜1。1 = 縮小しない)。表示の大きさが変わらないよう、Pixels Per Unit も同じ割合で小さくします。拡大記録のブロックは元の解像度の画像から作るので、細かい所は拡大記録で取り戻せます。追加の色違いではベースと同じです。",
            "全体の画素数が縮小率の 2 乗に減り、インデックスが大きく小さくなります。",
            "全体がぼやけます (拡大記録した所を除く)。品質レポートは縮小した画像と比べます。",
            "Downscales the sources to this size before building (0.1-1; 1 = no downscaling). Pixels Per Unit is scaled by the same ratio so the display size doesn't change. Magnified blocks are made from the original-resolution image, so magnify recording restores fine detail. Additional variants use the base's setting.",
            "The pixel count drops by the square of the ratio, so the index gets much smaller.",
            "Everything gets softer (except magnified areas). The quality report compares against the downscaled image.");

        public static readonly LocText DownscaleMethod = S("縮小のしかた", "Downscale method",
            "縮小率が 1 未満のときの縮小のしかたです。復元に合わせて強調 (既定) = 描くときにバイリニアで引き伸ばすとぼける輪郭・細い線を、その分だけ先に強調して縮小する (引き伸ばしたときに元に一番近い)。エリア平均法 = 覆う範囲の平均 (やわらかい)、Lanczos = くっきり (線・文字)、最近傍 = 色を混ぜない (ドット絵)。自動調整では画像の特徴から決めます。",
            "絵に合ったものを選ぶと、縮小してもぼやけ・にじみが目立ちにくくなります。",
            "合わないものを選ぶと、ギザギザ (最近傍) などが出ます。復元に合わせて強調・Lanczos は、大きく拡大して表示すると輪郭に薄い縁取りが見えることがあります。",
            "How sources are downscaled when Downscale is below 1. Emphasize for restoring (default) = pre-sharpens outlines and thin lines by the amount bilinear stretching will blur them, so the stretched result is closest to the original. Area average = average of the covered area (soft); Lanczos = sharp (lines, text); Nearest = no color blending (pixel art). Auto-tune picks it from the image's features.",
            "Picking one that suits the image keeps the softening and bleeding less visible.",
            "A poor match can add jaggies (Nearest). Emphasize and Lanczos can show faint halos along outlines when displayed much larger than the original.");

        // ------------------------------------------------------------------ 設定の説明 (説明 / メリット / デメリット)
        static LocText S(string ja, string en, string descJa, string proJa, string conJa, string descEn, string proEn, string conEn,
            bool noTouch = false) =>
            new LocText(ja, en,
                $"{descJa}\n\n◎ メリット: {proJa}\n△ デメリット: {conJa}" + (noTouch ? NoTouchJa : ""),
                $"{descEn}\n\nPros: {proEn}\nCons: {conEn}" + (noTouch ? NoTouchEn : ""));

        public static readonly LocText ClearCache = new LocText("キャッシュを消す", "Clear cache",
            "ビルドの途中結果 (元画像の読み込み・色の並べ方の学習・圧縮の結果など) をメモリに残しておき、設定を少し変えて作り直すときに、変わっていない工程を飛ばして速くします。結果はキャッシュが無いときと同じです。\nこのボタンで消すとメモリが空きます (エディタを閉じたり、スクリプトが再コンパイルされても消えます)。",
            "Intermediate results (reading the sources, the color-layout training, compression results and so on) are kept in memory so that rebuilding with slightly different settings skips the steps that did not change. Results are identical to building without the cache.\nThis button clears it to free memory (it is also cleared when the editor closes or scripts recompile).");

        public static readonly LocText CacheLimit = new LocText("上限", "Limit",
            "途中結果のキャッシュに使うメモリの上限 (MB)。超えると古いものから捨てます。0 でキャッシュしません。初期値はこの PC のメモリの 2% (16 GB なら 320 MB)。",
            "Maximum memory (MB) for cached intermediate results; the oldest are dropped beyond it. 0 disables caching. The default is 2% of this PC's memory (320 MB for 16 GB).");

        public static readonly LocText BaseSet = S("ベースのセット (追加の色違い)", "Base set (add-on variants)",
            "ここにセットを指定すると「追加の色違い」になります。インデックス画像はベースのセットのものを共通で使い、このセットはパレットだけを持ちます。あとから AssetBundle などで色違いを追加で配るときに使います。指定すると、インデックスに関わる項目 (灰色) はベースと同じになり変えられません。",
            "追加の色違い 1 つあたりの容量がパレット (4 KB) だけになり、とても小さくなります。ベースを作り直さずに色違いを増やせます。",
            "インデックスは追加の色違いに合わせて作られていないので、ベースに無い色や形の部分はうまく再現できず、画質が下がります。ベースを作り直すとインデックスが変わるので、追加のセットもすべて作り直しが必要です (配布済みのものは作り直して配り直す必要があります)。画像サイズはベースと同じにしてください。",
            "Setting a set here makes this an add-on. The index image of the base set is shared, and this set only holds palettes. Use it to ship extra color variants later (e.g. via AssetBundles). Index-related items (grayed out) follow the base and cannot be changed.",
            "Each add-on variant costs only a palette (4 KB). You can add variants without rebuilding the base.",
            "The index was not made for the add-on variants, so colors or shapes the base lacks are reproduced poorly, which costs quality. Rebuilding the base changes its index, so every add-on must be rebuilt (and redistributed). Use the same image size as the base.");

        // ------------------------------------------------------------------ 設定: 自動調整
        public static readonly LocText SectionAutoTune = new LocText("自動調整", "Auto-tune");

        public static readonly LocText AutoTune = S("設定を自動で決める", "Choose settings automatically",
            "「目安の画質 (元画像をそのまま ASTC にした場合) を、すべての色違いで少し上回る」ことを目標に、設定を自動で決めます。画像の特徴 (色の種類、明るさ・彩度・色相のばらつき、グラデーションの多さ) から詳細の値まで決めてビルドし、色違いごとの画質を目安と比べながら見直します。途中の試行はインデックスを目安と同じブロックの大きさで作り、最後の 1 回で、少し足りなければパレットを大きくし、大きく足りなければインデックスを 1 段きれいにします (十分上回っていれば 1 段小さくして容量を減らせるか試します)。オンの間は、自動で決まる項目 (灰色) は手で変えられません。",
            "画像に合った設定を手間なく選べ、どの色違いも目安より劣りにくくなります。試した設定と結果はレポートに残ります。",
            "試す回数の分だけビルドに時間がかかります (2 回目以降はキャッシュで速くなります)。目安の計測が必ず行われます。",
            "Chooses settings automatically with the goal of beating the reference quality (each original simply compressed with ASTC) for every variant. It decides even the advanced values from the image's features (number of colors, spread of lightness / saturation / hue, amount of gradients), builds, and revises while comparing each variant's quality with the reference. The intermediate trials use the same index block size as the baseline; in the last trial it uses a larger palette if slightly short, or uses a one-step finer index if far short (or tries a one-step coarser index to save size if well above). While on, the automatically chosen items (grayed out) cannot be edited.",
            "Finds settings that suit the image without effort, so no variant falls below the reference easily. The settings tried and their results are kept in the report.",
            "Building takes longer by the number of trials (later builds are faster thanks to the cache). The reference is always measured.");

        public static readonly LocText Precision = S("判定精度", "Judging precision",
            "作る途中で「判定のためだけに作るもの」の速さと正確さです (0〜100、既定 100)。書き出す内容の圧縮品質は変えません。今は、拡大記録で崩れる所を見るために拡大なしで作る 1 回目を速く作ります: 100 未満で ASTC の圧縮品質を下げ、50 未満でパレットとインデックスの見直しも省きます。自動調整がオンのときは使わず、試行ごとに自動調整が決めます。",
            "低いほど速く作れます (50 で 1 秒ほど、50 未満で 2〜3 秒ほど速い)。",
            "1 回目の崩れが大きめに出て、拡大する所が増えがちです (50 で容量 +0〜2 %、50 未満で +3〜6 %)。試すときに下げ、仕上げは 100 がおすすめです。",
            "How fast and accurate the builds made only for judging are (0–100, default 100). The compression quality of the output is unchanged. For now it speeds up the first pass built without magnifying to see what breaks: below 100 it lowers the ASTC compression quality, below 50 it also skips the palette/index refinement. Unused with auto-tune on: auto-tune decides it for each trial.",
            "Lower builds faster (about 1 s at 50, 2–3 s below 50).",
            "The first pass breaks more, so more blocks tend to get magnified (+0–2 % size at 50, +3–6 % below 50). Lower it while trying things; 100 is recommended for the final build.");
        public static readonly LocText AutoTuneMinutes = S("試行時間 (分)", "Trial time (min)",
            "自動調整で試す時間です (分。小数も可、既定 1.0)。この時間に収まるだけビルドを試します (1 回目は必ず行い、次の 1 回が時間内に終わりそうなら続けます)。1 回目は画像の特徴から決めた設定で、最後の 1 回は結果を見てインデックスやパレットを変えます。拡大記録がオンなら、選んだ設定で最後にもう一度作り直します (拡大する所を描き戻した誤差で選ぶため)。",
            "長いほど多くの設定を試せ、より良い設定が見つかりやすくなります。",
            "長いほどビルドに時間がかかります。",
            "How long auto-tune tries settings (minutes, decimals allowed, default 1.0). It keeps building trials while the next one is likely to finish in time (the first trial always runs). The first trial uses settings guessed from the image's features; the last one changes the index or palette based on the results. With magnifying on, the chosen settings are built once more at the end (magnified blocks are chosen by measured error).",
            "Longer tries more settings and is more likely to find better ones.",
            "Longer makes the build take longer.");

        public static readonly LocText AutoTuneDownscale = S("縮小も試す", "Try downscaling",
            "自動調整で、基本設定の縮小率も見直します (既定オフ)。目標を満たしていれば縮小率を下げ (×0.85 ずつ、0.5 まで)、満たさなければ上げます (1 まで)。画質は元画像の大きさで描いて元画像と比べるので、縮小しすぎれば目標を満たさず選ばれません。",
            "目標を満たしたまま縮小できれば、大きく小さくなります。",
            "試す回数が 1〜2 回増えます。画質は元の大きさの ASTC (目安) と比べるので、縮小はほとんど通りません (2 倍に引き伸ばした画像でも、0.5 倍で −7.8 dB)。目標を満たさないときは、決めた縮小率を上げることがあります。",
            "Auto-tune also revisits the downscale ratio in the basic settings (default off). When the target is met it lowers the ratio (×0.85 at a time, down to 0.5); when not, it raises it (up to 1). Quality is measured by drawing at the original size against the original, so downscaling too far misses the target and is not chosen.",
            "When the target still holds after downscaling, the size drops a lot.",
            "Adds one or two trials. Quality is compared against ASTC at the original size, so downscaling rarely passes (even a 2× upscaled image loses 7.8 dB at 0.5). When the target is missed it may raise the ratio you set.");
        public static readonly LocText AutoTuneBalance = S("品質とサイズのバランス", "Quality / size balance",
            "どれくらい目安を上回れば良しとするかです。0 → 目安より 1 dB 劣ってもよい (容量優先)、0.5 → 目安より 0.25 dB 以上 (少し上回る)、1 → 目安より 1.5 dB 以上 (画質優先)。目標を満たした設定の中で一番小さいものが選ばれます。画像の最適加工度・RDO (LZ4 向け)・拡大記録の基準もこの値で決まります (サイズ重視ほど加工・RDO は強く、基準は大きく。RDO は 0.5 未満のときだけ)。",
            "用途 (容量を削りたい / きれいさを保ちたい) に合わせて、スライダー 1 本で方針を決められます。",
            "画質優先にするほどインデックスが細かくなりやすく、容量が増えます。",
            "How far above the reference counts as good enough. 0 → may be 1 dB worse than the reference (size first), 0.5 → at least 0.25 dB better (slightly better), 1 → at least 1.5 dB better (quality first). The smallest settings that meet the target are chosen. Image optimization, RDO (for LZ4) and the magnify criterion also follow it (toward size: stronger optimization and RDO, a higher criterion; RDO only below 0.5).",
            "One slider sets the direction to match your needs (save space / keep quality).",
            "Favoring quality tends to pick a finer index and more data.");

        // ------------------------------------------------------------------ 設定: 基本
        public static readonly LocText SectionBasic = new LocText("基本設定", "Basic settings");

        public static readonly LocText IndexBlock = S("インデックスの圧縮", "Index compression",
            "全部の色違いで共通に使う「どこに何色を塗るかのマップ」(インデックス画像) を、スマホ向けの ASTC 形式でどれくらい強く圧縮するかです。数字は「何ピクセル四方を 16 バイトにまとめるか」です。\n4x4 … 一番きれい / 6x6 … バランス型 / 8x8 … かなり小さい / 10x10・12x12 … とても小さい\n右の HDR をオンにすると ASTC HDR で圧縮します。",
            "数字を大きくするほどデータが小さくなります (4x4 に比べて 6x6 は約 45%、8x8 は約 4 分の 1)。",
            "数字を大きくするほど、色の境目のノイズやグラデーションの縞、ぼやけが出やすくなります。HDR は普通の画像では少し粗くなります (Unity のエンコーダ)。",
            "How strongly the index image (the shared 'map' of which color goes where) is compressed with ASTC for mobile. The number is the size of the pixel square packed into 16 bytes.\n4x4 … best quality / 6x6 … balanced / 8x8 … much smaller / 10x10, 12x12 … very small\nTurn on HDR on the right to use ASTC HDR.",
            "Larger numbers make the data smaller (compared with 4x4, 6x6 is about 45% and 8x8 about a quarter).",
            "Larger numbers make noise at color edges, banding in gradients and blur more likely. HDR is slightly coarser for normal images (Unity's encoder).");

        public static readonly LocText GridSize = S("パレットの大きさ", "Palette size",
            "色違いごとに作る「色見本 (パレット)」の 1 辺のマス数です。1 色違いあたり 16 x 16 で 1 KB、32 x 32 で 4 KB、64 x 64 で 16 KB です。",
            "マスが多いほど、細かい色の違いやたくさんの色を正確に表せます。",
            "マスが多いほどデータが増え、マップの座標が細かくなるぶん圧縮のずれの影響も受けやすくなります。色の少ない画像では無駄になります。",
            "Number of cells along one side of each variant's color sample sheet (palette): 1 KB per variant at 16 x 16, 4 KB at 32 x 32, 16 KB at 64 x 64.",
            "More cells represent fine color differences and many colors more accurately.",
            "More cells use more data and make the map more sensitive to compression errors. Wasted on images with few colors.");

        public static readonly LocText PaletteFormat = S("パレットの圧縮", "Palette compression",
            "色違いごとの「色見本 (パレット)」を、スマホ向けの ASTC 形式で圧縮するかです。パレットはなめらかな色の地図なので、圧縮しても崩れにくく、容量の大きな部分 (セット全体の 2〜6 割) を減らせます。\n無圧縮 … 1 マス 4 バイト (32 x 32 で 1 色違いあたり 4 KB) / 4x4 … 4 分の 1 / 6x6 … 約 9 分の 1 / 8x8 … 16 分の 1 / 12x12 … 約 36 分の 1\n自動調整がオンなら、画像の複雑さから出発点を決め (単純 8x8・ふつう 6x6・色が豊か 4x4)、ビルドの中で目標の画質を満たす一番粗い形式を測って選びます (作り直しは不要なので速い)。\n品質レポートの画質は、圧縮して展開したパレットで測ります。PC 向け (ASTC が使えない GPU) には、圧縮して展開した色を無圧縮で持ちます。",
            "数字を大きくするほどパレットが小さくなります (試した 3 セットでは、4x4 でセット全体が 17〜47 % 小さくなりました)。",
            "数字を大きくするほど、パレットの色が少しずつずれます (試した 3 セットでは、4x4 で画質が 0.4〜1.0 dB 下がる見込み)。色の差が大きいパレットほどずれやすいです。",
            "Whether each variant's color sample sheet (palette) is compressed with ASTC for mobile. Palettes are smooth color maps, so they survive compression well, and they are a large part of the set (20-60%).\nUncompressed … 4 bytes per cell (4 KB per variant at 32 x 32) / 4x4 … a quarter / 6x6 … about 1/9 / 8x8 … 1/16 / 12x12 … about 1/36\nWith auto-tune on, the starting point comes from the image complexity (simple 8x8, normal 6x6, rich colors 4x4), and the coarsest format that meets the target is measured and chosen during the build (fast, no rebuild).\nThe quality report measures the compressed-and-decoded palette. For PC (GPUs without ASTC), the decoded colors are stored uncompressed.",
            "Larger numbers make the palette smaller (in our tests, 4x4 made the whole set 17-47% smaller).",
            "Larger numbers shift the palette colors slightly (in our tests, 4x4 was expected to cost 0.4-1.0 dB). Palettes with large color differences shift more.");

        public static readonly LocText Crop = S("透明な外側を切り取る", "Crop transparent border",
            "すべての色違いで完全に透明な外側の部分を切り取ってからインデックスを作ります。表示される位置はずれません。",
            "透明な余白が多い画像では、インデックスが小さくなります。",
            "インデックス画像の大きさが元画像と変わるので、Sprite の矩形やピクセル位置を元画像と同じにしたい場合に不便です。余白の少ない画像ではほとんど効果がありません。",
            "Cuts off the outer area that is fully transparent in every variant before building the index. The displayed position does not change.",
            "Makes the index smaller for images with a lot of transparent margin.",
            "The index image no longer has the same size as the sources, which is inconvenient if you need the same sprite rect or pixel positions. Little effect on images with small margins.");

        public static readonly LocText AlignVariants = S("位置ズレを確認・補正", "Check and fix misalignment",
            "色違いの絵が上下左右にずれていないか、形 (アルファ) と輪郭で調べます。ずれていれば 1 枚目に合わせて動かし、全部が入るように周りに透明な余白を足してから作ります。結果は品質レポートの「位置ズレ」に出ます。",
            "ずれたままだと、インデックスを共通にできずに色違いごとのブロックが増えたり、色が崩れたりします。合わせると小さく・きれいになります。",
            "動かした色違いは、元画像と比べて表示される位置が変わります (1 枚目に合う位置になります)。わざと位置を変えている色違いには使わないでください。追加の色違いでは調べません (ベースの 1 枚目と同じ位置に置きます)。",
            "Checks with the shape (alpha) and outlines whether a variant is shifted up, down, left or right. If so, it is moved to match the first one, and a transparent margin is added so everything fits. The result is shown as \"Alignment\" in the quality report.",
            "Shifted variants prevent sharing the index, which adds per-variant blocks or breaks colors. Aligning makes the set smaller and cleaner.",
            "A moved variant is displayed at a different position than its source (the position matching the first one). Don't use this for variants that are intentionally positioned differently. Add-on variants are not checked (they are placed like the base's first image).");

        public static readonly LocText DiceBlockSize = S("インデックスを詰める (ダイシング)", "Pack the index (dicing)",
            "インデックスを高さがこの大きさの帯に分け、どの色違いでも透明な部分を除いて 1 枚の画像に詰めます (各区間の周りに 1px ののりしろ付き)。描くときは区間ごとの四角形で元の位置に並べるので、大きさ・ピボットは元の画像と同じです。\n自動 … 「詰めない」と各大きさを試し、インデックス + Sprite の容量と描く画素数が一番小さいものを選びます (速いので普段はこれで十分です)。\n描く画素数 (GPU の負荷) は、詰めなくても同じように減ります (透明な所を描かないメッシュを作るため)。",
            "透明な部分が多い画像 (細長い・穴の多い形など) ほど、インデックス (容量・メモリ) が小さくなります。",
            "大きさを指定すると、透明な部分が少ない画像ではのりしろの分だけかえって大きくなることがあります。頂点が増えます (区間 1 つに 4 つ)。uGUI では Use Sprite Mesh が自動でオンになります。",
            "Splits the index into bands of this height and packs only the parts that are not transparent in any variant into one image (with a 1px border around each span). At draw time each span is placed back as a quad, so the size and pivot are the same as the original.\nAuto … tries 'don't pack' and each size and picks the one with the smallest index + sprite size and drawn pixels (fast; usually enough).\nThe number of pixels drawn (GPU cost) goes down the same way without packing (a mesh that skips transparent areas is made anyway).",
            "The more transparent area (long thin shapes, shapes with holes), the smaller the index (size and memory).",
            "With a fixed size, images with little transparency can get larger because of the borders. Adds vertices (4 per span). In uGUI, Use Sprite Mesh is turned on automatically.");

        public static readonly LocText GridSearch = S("ブロックの境目探索品質", "Block grid search quality",
            "詰めるときのブロックの境目 (帯の境目・共有するブロックの列) の位置を、どれだけ丁寧に探すかです (0 = 探さない〜100)。全部の位置は調べず、ブロックごとの縮小した絵 (累積和で 1 ブロックあたり定数時間) から、共有できそうなブロックの組と縮小記録できそうなブロックを見積もり、見込みの高い位置から縦・横を交互に詰めていきます。品質を上げるほど、出発点と調べる候補が増えます。線対称の向きは対称線に合わせるので探しません。",
            "上げるほど、共有・縮小がよく効く位置が見つかりやすく、インデックスが小さくなりやすくなります。",
            "上げるほどビルドに時間がかかります (100 で、ブロックの一辺 B に対しておよそ 2B 通り)。",
            "How carefully to search for the position of the block grid (band boundaries and shared-block columns) when packing (0 = no search to 100). Not every position is tried: from a shrunk picture of every block (constant time per block using summed-area tables), the likely shareable block pairs and shrinkable blocks are estimated, and the search alternates between the vertical and horizontal positions starting from the most promising ones. Higher quality means more starting points and candidates. Directions with a mirror line follow the line and are not searched.",
            "Higher values tend to find positions where sharing and shrinking work better, making the index smaller.",
            "Higher values make building slower (about 2B positions at 100, for block size B).");

        public static readonly LocText ReuseBlocks = S("類似ブロックを共有する", "Share similar blocks",
            "詰めるときに、帯の高さと同じ大きさの正方形のブロックごとに、全部の色違いで同じ絵 (下の許容誤差以内) のブロック (左右・上下の反転、90° 回転したものを含む。周り 1px も同じもの) が前にあれば、インデックスに入れずに前のブロックを向きを変えて共有します。候補が複数あれば、周り 1px の色がこちらの周りと一番つながる (地続きになる) ものを選びます。横に続けて共有するブロックの元も横に続いていれば、1 つの四角形にまとめます。ブロックの境目の位置は、共有が効くように探して決めます。縦・横の対称線を自動で探し、見つかれば対称線の向こう側のブロックを、こちら側のブロックの反転として共有します (左右・上下とも対称なら 4 か所で同じブロックを使います)。ベタ塗り・繰り返し模様・対称な部分の多い画像ほど小さくなります。",
            "インデックス (容量・メモリ) が小さくなります。描く負荷は変わりません。",
            "許容誤差の分だけ色が変わることがあります。共有する四角形 1 つにつき約 172 B 増えます。得にならないときは共有しません。",
            "When packing, for each square block (as tall as a band), if an earlier block is the same picture in every variant (within the tolerance below; including left-right / up-down flips and 90° rotations, and the 1px around it), it is shared in that orientation instead of storing it again. If several candidates match, the one whose surrounding 1px best continues this block's surroundings is chosen. Consecutive shared blocks whose sources are also consecutive become a single quad. The grid position is searched so sharing works well. Vertical and horizontal mirror lines are detected automatically; blocks on the far side are shared as flips of blocks on the near side (with both directions symmetric, one block is used in four places). Images with flat fills, repeated patterns or symmetric parts get smaller.",
            "The index (size and memory) gets smaller. Drawing cost is unchanged.",
            "Colors can shift by up to the tolerance. Each shared quad adds about 172 B; blocks are only shared when it pays off.");

        public static readonly LocText ShrinkSimpleAreas = S("単純な箇所を縮小記録", "Shrink simple areas",
            "詰めるときに、単色やなめらかなグラデーションの所 (その向きのとなりの画素との色の差が「許容色変化量」以下) を、横・縦それぞれ、描くときに引き伸ばしても (シェーダーのバイリニア) どの画素も「許容色変化量」以上変わらない一番低い解像度 (1/16〜7/8。大きさは 1 テクセル単位で、圧縮のブロックの区切りまでの空きも使う) にしてインデックスに入れます。テクセルの値は、引き伸ばしたときに画素の中心が元に近くなるよう最小二乗で求めます。帯の区間を幅 4 の倍数ごとに調べ、となりと解像度をそろえてまとめると得な所は 1 つにまとめ、縦に並んだ帯で同じ範囲になった所も 1 つのブロックにまとめます (線対称の対称線もまたぐ)。横縞なら縦だけ、縦のグラデーションなら横だけ、のように向きごとに縮小します。",
            "インデックス (容量・メモリ) が小さくなります。描く負荷は変わりません (読み込むテクセルの数は同じ)。",
            "縮小した所は少しぼやけます (許容誤差の範囲で)。区間が分かれると四角形が増えます (得なときだけ分けます)。補間しない (Point) では、縮小した所は粗い画素のまま描かれます。詰めない・Full Rect では使えません。",
            "When packing, flat colors and smooth gradients (color difference to the neighboring pixel in that direction within the allowed color step) are stored, horizontally and vertically separately, at the lowest resolution (1/16–7/8; sizes in 1-texel steps, also using the room up to the compression block boundary) at which no pixel of any variant changes by more than the allowed color step after stretching back when drawing (the shader's bilinear). Texel values are solved by least squares so pixel centers come out close to the original. Spans are checked in chunks (width a multiple of 4); neighbors are merged at a common resolution when that pays off, and areas in stacked bands with the same range become one block (also across a mirror line). Horizontal stripes shrink only vertically, horizontal gradients only horizontally, and so on.",
            "The index (size and memory) gets smaller. Drawing cost is unchanged (same number of texel reads).",
            "Shrunk areas blur a little (within the tolerance). Splitting spans adds quads (only when it pays off). With Point filtering, shrunk areas are drawn as coarse pixels. Not available without packing or with Full Rect.");

        public static readonly LocText ShrinkMaxStep = S("許容色変化量 (ΔE)", "Allowed color step (ΔE)",
            "縮小記録の唯一の基準です。横・縦それぞれ、その向きのとなりの画素との色の差 (全部の色違いのうち最大の ΔE。不透明度の差は × 100 で合わせる。0〜25、既定 3) がこれ以下の所だけを縮小し、引き伸ばしたときにどの画素もこれ以上変わらない一番低い解像度にします (解像度の候補を二分探索。誤差がこれを超えた時点で打ち切る)。線対称に合わせた並びでは、対称な位置にある同じ範囲の縮小した区間どうしで、片方のテクセルを反転して描いてももう片方がこれ以上変わらなければ、共有します。",
            "大きくすると、より多くの所をより低い解像度にでき、インデックスが小さくなります。",
            "大きくすると、なだらかな所の色の段差やぼやけが見えやすくなります。小さくすると縮小される所が減ります。",
            "The only criterion for shrinking. Horizontally and vertically separately, only areas where the color difference to the neighboring pixel in that direction (the largest ΔE over all variants; opacity difference counts × 100; 0–25, default 3) is at most this are shrunk, to the lowest resolution at which no pixel changes by more than this after stretching back (binary search over resolutions; stops as soon as the error exceeds it). In symmetry-aligned layouts, a shrunk area is shared with the same-sized shrunk area at the mirrored position when drawing one's texels flipped changes no pixel of the other by more than this.",
            "Larger lets more areas use lower resolutions, so the index gets smaller.",
            "Larger makes steps and blur in smooth areas easier to see. Smaller shrinks fewer areas.");

        public static readonly LocText MagnifyComplexAreas = S("複雑な箇所を拡大記録", "Magnify complex areas",
            "詰めるときに、帯の区間を幅 4 の倍数ごとに、横・縦それぞれの情報量 (その向きのとなりの画素との色の差の平均。全部の色違いで一番大きいもの) を調べ、下の値以上の所を、多いほど高い解像度 (しきい値で約 1.1 倍〜しきい値の 2 倍で 2 倍。大きさは 1 テクセル単位) にしてインデックスに入れます。描くときは複数のテクセルの平均になるので、インデックスの圧縮のノイズが目立たなくなります。",
            "細かい模様・文字・輪郭の多い所の画質が上がります。",
            "拡大した所のインデックスの容量が増えます (縦横 2 倍で 4 倍)。区間が分かれると四角形が増えます。補間しない (Point) では、拡大した所を EPX (Scale2x) 式で作ります (等倍ではほぼ元の色、拡大して描くと斜めの輪郭がなめらか)。詰めない・Full Rect では使えません。",
            "When packing, each span of a band is checked in chunks (width a multiple of 4) for its amount of detail horizontally and vertically (average color difference to the neighboring pixel in that direction, the largest over all variants); chunks at or above the value below are stored at a higher resolution the more detail they have (about 1.1× at the threshold up to 2× at twice the threshold; sizes in 1-texel steps). Drawing then averages several texels, so index compression noise is less visible.",
            "Improves quality where there are fine patterns, text or many outlines.",
            "The index takes more space in magnified areas (4× at 2× in each direction). Splitting spans adds quads. With Point filtering, magnified areas are built EPX (Scale2x) style (almost the original colors at 1:1, smoother diagonal edges when enlarged). Not available without packing or with Full Rect.");

        public static readonly LocText MagnifyMode = S("倍率の決め方", "Factor mode",
            "拡大記録するブロックのテクセルの倍率の決め方です。\nブロック基準 (既定) = テクセルの数がのりしろ込みで圧縮のブロックの倍数にちょうど収まる倍率のうち、1.2 倍以上で一番小さいもの (縮小率が 1 未満なら、元の解像度も入るもの)。\n容量優先 = 縮小率が 1 未満なら元の解像度がちょうど入る倍率 (0.9 なら約 1.11 倍)。縮小率が 1 ならブロック基準と同じ。\n手動入力 = スライダーで指定。",
            "ブロック基準は圧縮のブロックに無駄が出ません。容量優先は、縮小で失われた細かさだけを取り戻し、増える容量を抑えます。",
            "ブロック基準は容量優先より大きくなります。容量優先は圧縮の誤差があまり減りません。",
            "How the texel scale of magnified blocks is decided.\nFit the block (default) = among factors whose texel count plus margin is exactly a multiple of the compression block, the smallest one of at least 1.2x (when Downscale is below 1, one that also holds the original resolution).\nSize first = when Downscale is below 1, the factor that just holds the original resolution (about 1.11x at 0.9); at 1, same as Fit the block.\nManual = set with the slider.",
            "Fit the block wastes no compression-block space. Size first restores only what downscaling lost and adds less data.",
            "Fit the block is larger than Size first. Size first reduces compression error only a little.");

        public static readonly LocText MagnifyFactor = S("拡大記録の倍率", "Magnify factor",
            "「倍率の決め方」が手動入力のときの、拡大記録するブロックのテクセルの倍率です (1.1〜2)。テクセルの数がのりしろ込みで圧縮のブロックの倍数になる倍率は無駄がありません (一辺 22 px・ASTC 8x8 なら 1.36・1.73)。無駄の多い倍率なら、近い推奨の倍率にするボタンが出ます。",
            "小さいほど 1 ブロックあたりの増え方が小さく、多くの所を拡大できます。",
            "小さいほど、拡大したブロックの誤差の減り方が小さくなります (2 倍で約 70 %、1.5 倍で約 50 %)。",
            "Texel scale of magnified blocks when \"Factor mode\" is Manual (1.1–2). Factors whose texel count plus margin is a multiple of the compression block waste nothing (1.36 or 1.73 for 22 px blocks with ASTC 8x8). For a wasteful factor, a button to switch to the nearest recommended one appears.",
            "Smaller factors add less per block, so more areas can be magnified.",
            "Smaller factors reduce each magnified block's error less (about 70 % at 2×, 50 % at 1.5×).");


        public static readonly LocText MagnifyLambda = S("拡大記録の基準", "Magnify criterion",
            "拡大なしで作って描き戻したとき、元画像からの崩れが大きいブロックを拡大記録にするかの線引きです (0.005〜0.2。既定 0.02)。\nブロックごとに「拡大すると直りそうな崩れの量」と「拡大で増える容量 (バイト)」を比べ、崩れの量 ÷ 増えるバイト数 がこの値以上なら拡大します。つまり、小さいほど少しの崩れでも拡大し、大きいほどひどく崩れた所だけを拡大します。\n目安: 0.01 … 細かい所を広く拡大 / 0.02 … 目で分かる崩れ (線のにじみ・細かい模様のつぶれ) を拡大 / 0.05 以上 … ひどく崩れた所だけ。",
            "小さくするほど多くの所を拡大し、画質が上がります。",
            "小さくするほどインデックスが大きくなります。",
            "The line that decides which blocks get magnified, based on how much they break when built without magnifying and drawn back (0.005–0.2, default 0.02).\nFor each block, the amount of breakage that magnifying should fix is compared with the bytes magnifying adds; the block is magnified when breakage ÷ added bytes is at least this value. Smaller values magnify even slight breakage; larger values magnify only badly broken areas.\nGuide: 0.01 … magnify fine detail widely / 0.02 … magnify visible breakage (blurred lines, crushed fine patterns) / 0.05+ … only badly broken areas.",
            "Lower values magnify more areas and improve quality.",
            "Lower values make the index larger.");


        public static readonly LocText DiceBlockCustom = S("ブロックの一辺 (px)", "Block size (px)",
            "ダイシングのブロックの一辺を自由に指定します (8〜256)。実際の大きさは、インデックスの圧縮のブロック (ASTC 6x6 なら 6 px) の倍数からのりしろ 2 px を引いたものに切り上げます (圧縮のブロックをまたがないようにするため)。自動では、決まった候補を試したあと、一番良かった大きさのとなり (圧縮のブロック 1 つ分大きい・小さい) も試します。",
            "絵の模様の繰り返しや対称な部分の大きさに合わせると、共有されやすくなることがあります。",
            "合わない大きさだと、自動より大きくなることがあります。",
            "Sets the dicing block size freely (8–256). The actual size is rounded up to a multiple of the index compression block (6 px for ASTC 6x6) minus the 2 px margin, so blocks don't straddle compression blocks. Auto tries the fixed candidates, then the neighbors (one compression block larger and smaller) of the best one.",
            "Matching the size of repeating patterns or symmetric parts can share more blocks.",
            "A poorly matching size can be larger than auto.");

        public static readonly LocText PredictMap = S("区画のマップを予測", "Predict area map",
            "ビルドする前に、並べ方 (縮小・拡大・共有・色違いごとのブロック) だけを決めて、区画のマップに出します。パレットの学習や圧縮はしないので、ビルドより速く終わります (ファイルは作りません)。設定を変えたら押し直してください。",
            "どこが縮小・拡大・共有されるかを、ビルドの前に確かめられます。",
            "画質はまだ分かりません (目安を下回る区画は出ません)。線対称の判定など、並べ方の計算には数秒かかることがあります。",
            "Before building, decides only the layout (shrunk, magnified, shared and per-variant blocks) and shows it in the area map. It skips palette training and compression, so it's faster than a build (no file is written). Press again after changing settings.",
            "See where blocks are shrunk, magnified or shared before building.",
            "Quality isn't known yet (no below-reference cells). Layout calculation, such as the symmetry check, can take a few seconds.");


        public static readonly LocText SeamBlend = S("解像度の境目をなじませる度合い (%)", "Blend resolution seams (%)",
            "解像度が違うブロックの境目 (ふつうのブロックと縮小したブロックの間も) で、解像度が高い側の色を、となりのテクセル 1 つ分の幅でぼかした色に近づけます (境目で一番強く、度合い × ブロックの大きさ離れた所で 0)。混ぜるのは色の近い画素 (縮小記録の許容色変化量の 2 倍まで) だけなので、線・輪郭は滲みません。不透明度は変えません。共有するブロックとその元・色違いごとのブロックは変えません。",
            "くっきりした所とぼやけた所がいきなり切り替わる段差が目立たなくなります。",
            "境目の近くの単純な面が元の絵より少しなだらかになり、品質レポートの画質は少し下がります。",
            "At the boundary between blocks of different resolution (including between a normal block and a shrunk one), the higher-resolution side's color is moved toward its blur over one neighbor texel (strongest at the boundary, zero at this value × the block size). Only pixels of similar color (within twice the shrink tolerance) are mixed, so lines and outlines don't bleed. Opacity is unchanged. Shared blocks, their sources and per-variant blocks are left unchanged.",
            "Sudden switches between sharp and blurry areas become less visible.",
            "Plain areas near boundaries become slightly smoother than the original, so the reported quality drops a little.");

        public static readonly LocText NoiseTolerance = S("ノイズ許容度 (%)", "Noise tolerance (%)",
            "共有の判定で、見た目に影響しにくい細かな違いをどれだけ無視するかです (0〜100 %)。手描きの左右や拡縮した絵では、線や色の変わり目が所々 1 画素ずれていて、見た目は同じでも画素ごとの差が大きくなります。画素ごとの差を、この割合だけ「3x3 でぼかした絵どうしの差」に寄せ、さらに孤立した 1 画素の誤差 (まわり 8 画素の最大を超える分) をこの割合だけ差し引いてから、許容誤差と比べます。ずれの平均 (陰影の違い) はぼかさずに比べます。",
            "1 画素のずれや点のノイズで共有できなくなるのを防ぎ、共有が増えます。",
            "大きくすると、細い線や点のような小さな違いまで同じとみなし、画質 (PSNR) が下がります (ジャケットで 0 % → 50 % で −1.3 dB 前後)。",
            "How much fine differences that barely affect the look are ignored when judging sharing (0–100 %). Hand-drawn left/right halves and scaled pictures have lines and color changes off by a pixel here and there, so per-pixel differences are large even when they look the same. Each pixel's difference is moved by this ratio toward the difference of the 3×3-blurred pictures, and isolated single-pixel errors (above the largest of the 8 neighbors) are reduced by this ratio, before comparing with the tolerance. The mean offset (shading differences) is compared without blurring.",
            "Stops 1-pixel offsets and dot noise from preventing sharing, so more blocks are shared.",
            "Larger treats small differences such as thin lines and dots as the same and lowers quality (PSNR).");

        public static readonly LocText MirrorDiffTolerance = S("線対称の許容度 (ΔE)", "Symmetry tolerance (ΔE)",
            "線対称の絵で、対になる所を「差のマップ」で共有します (左右・上下。目立ち度の ΔE、0〜50。既定 10。0 で使わない)。絵を反転して元と重ね、反転した側が描かれたときの目立ち度 (色違いは全部で見て最大) がこれを超える画素を種に、半分以上の画素へつながる限り広げた塊を「対称でない所」とします。目立ち度は、描かれる色と本当の色の見た目の差 (CIE76 の ΔE × 不透明度の平均。不透明度の差は × 100) を画素ごと・色違いごとに本当の色で測ったものです。1 画素の位置ずれで説明できる分 (元のまわり 3 × 3 で一番近い色との差を超える分) は 3 割だけ数え、輪郭・模様の所 (上下左右のとなりとの差が大きい所) では割り引きます (となりとの差 ΔE 25 で半分)。平均ではなく最大で見るので、1 画素でも目立つ差があれば通りません。対称でない所にかからないブロック (周り 1px も) は、ブロックごとの判定をせずに反対側を反転して共有します。左右は共有元を横に 1 画素ずらした重ね方も試します。こうして共有したブロックの画質は、共有元の画質を流用して測ります。",
            "陰影や描き込みが少し違うだけの所 (袖・フリルなど) も共有され、インデックスが小さくなります。",
            "共有した所は反対側の絵がそのまま写るので、元の絵と少し違う見た目 (対称) になります。描き分けている所が大きいなら、値を下げてください。",
            "Shares paired areas of symmetric pictures (left/right and up/down) using a difference map (visibility ΔE, 0–50, default 10; 0 = off). The picture is flipped and overlaid on itself; pixels where the visibility of drawing the mirrored side (maximum over all variants) exceeds this seed blobs, grown over connected pixels at half of it or more, and those count as asymmetric. Visibility is the perceptual difference between the drawn and the true color (CIE76 ΔE × mean opacity; opacity difference × 100), measured per pixel and per variant with that variant's true colors. The part explained by a 1-pixel offset (beyond the closest color in the 3×3 around the source) counts only 30 %, and it is discounted on edges and patterns (where the difference to the up/down/left/right neighbors is large; halved at ΔE 25). It uses the maximum, not an average, so even one conspicuous pixel fails. Blocks not touching an asymmetric place (including the 1px around them) are shared from the other side without the per-block check. For left/right, the overlay shifted horizontally by one pixel is also tried. The quality of blocks shared this way is measured using their source's quality.",
            "Areas whose shading or detail differ only slightly (sleeves, frills, etc.) get shared, making the index smaller.",
            "Shared areas show the other side's picture as is, so they look slightly different (symmetric). Lower this if large areas are drawn differently.");

        public static readonly LocText MirrorFlipExceptDiff = S("線対称は共有を前提とする", "Assume mirror sharing",
            "線対称の絵で、反対側と違う塊 (模様・バッジ・非対称な飾りなど。差の目立ち度が線対称の許容度を超える所を種に、半分以上でつながる全体) とそのまわり以外は、後の側の絵を、最初の側を反転したものそのものにします (全部の色違い・不透明度も)。塊から「塊のまわりのなじませ幅」の画素数かけて、元の絵から反転した絵へなめらかに移ります。オリジナル維持度を 50 以下にするとオンになります。",
            "陰影・描き込みの小さな違いが消えるので、ほとんどのブロックを反対側と共有でき、インデックスが小さくなります。",
            "後の側の小さな描き分け (塊にならない程度の違い) は失われ、反対側と同じ見た目になります。",
            "For symmetric pictures, everything except blobs that differ from the other side (patterns, badges, asymmetric ornaments: seeded where the visibility of the difference exceeds the symmetry tolerance, grown over connected pixels at half of it or more) and their surroundings is replaced on the later side by the mirrored first side (all variants, including opacity). The picture blends from the original to the mirrored one over the \"blend width\". Turned on when Original fidelity is set to 50 or less.",
            "Small differences in shading and detail disappear, so most blocks can be shared with the other side and the index gets smaller.",
            "Small hand-drawn differences on the later side (not big enough to form a blob) are lost; it looks the same as the other side.");

        public static readonly LocText MirrorBlendWidth = new LocText("塊のまわりのなじませ幅 (px)", "Blend width (px)",
            "なじませる幅 (0〜16 px。常に使う)。共有したブロックとのつなぎ目では、描かれる色と元の色のずれを、となりの共有しないブロックへこの幅でなじませます (「つなぎ目を面に沿ってなじませる」なら、色の近い画素どうしの間だけを伝わせて面に沿って)。「線対称は共有を前提とする」では、反対側と違う塊から、この幅をかけて元の絵から反転した絵へ移ります。0 ならなじませません (前の「つなぎ目をなじませる」はこの値にまとめました)。",
            "Blend width (0–16 px, always used). At seams with shared blocks, the offset between drawn and original colors is blended into the neighboring unshared blocks over this width (along surfaces with \"Blend seams along surfaces\"). With \"Assume mirror sharing\", the picture moves from the original to the mirrored one over this width around differing blobs. 0 disables blending (this replaces the former \"Feather seams\").");

        public static readonly LocText SameSpotTolerance = S("同一箇所の許容誤差 (ΔE)", "Same-spot tolerance (ΔE)",
            "色違いの同じ箇所のブロックを、共通のインデックスで描くかの基準です (目立ち度の ΔE、0〜30。既定 5)。違う画素が多いブロックでも、その色違いの絵と、ほかの色違いから予測した色の差の目立ち度が、どの画素でもこれ以下なら、色違いごとのブロックにせず共通のブロックを使います (1 画素でも超えれば色違いごと)。目立ち度は、予測した色と本当の色の見た目の差 (CIE76 の ΔE × 不透明度の平均。不透明度の差は × 100) を画素ごと・色違いごとに本当の色で測ったものです。輪郭・模様の所 (上下左右のとなりとの差が大きい所) では割り引きます (となりとの差 ΔE 25 で半分)。平均ではなく最大で見るので、1 画素でも目立つ差があれば通りません。大きくするほど判定が緩くなります。",
            "同じ箇所なのに見分けにくい違い (アンチエイリアスのにじみなど) で色違いごとのブロックになるのを防ぎ、インデックスと四角形が減ります。",
            "大きくすると、うすい違いが色違いごとのブロックにならず、ほかの色違いの色に寄って見えることがあります。",
            "Whether a block at the same spot in every variant is drawn with the common index (visibility ΔE, 0–30, default 5). Even if a block has many differing pixels, it uses the common block when the visibility of the difference between that variant's picture and the color predicted from the other variants is at most this at every pixel (one pixel over makes it per-variant). Visibility is the perceptual difference between the predicted and the true color (CIE76 ΔE × mean opacity; opacity difference × 100), measured per pixel and per variant with that variant's true colors. It is discounted on edges and patterns (where the difference to the up/down/left/right neighbors is large; halved at ΔE 25). It uses the maximum, not an average, so even one conspicuous pixel fails. Larger is more lenient.",
            "Keeps blocks at the same spot from becoming per-variant blocks over hard-to-see differences (such as anti-aliasing), saving index and quads.",
            "Larger can let faint differences fall back to the common block, drifting toward the other variants' colors.");
        public static readonly LocText VariantSpread = S("まわりも固有とみなす度合い (%)", "Spread of per-variant blocks (%)",
            "同一箇所の許容誤差を超えて色違いごとのブロックになったブロックのとなり (左右・上下) では、許容誤差をこの割合だけ厳しくします (30 % なら 0.7 倍)。",
            "本当に違う所 (表情差分など) のふちまで色違いごとのブロックになり、境目が自然になります。",
            "大きくすると色違いごとのブロックが増え、インデックスが大きくなります。",
            "Next to (left, right, above, below) a block that exceeded the same-spot tolerance and became a per-variant block, the tolerance is tightened by this fraction (30 % → 0.7×).",
            "The edges of truly different parts (such as expressions) also get per-variant blocks, so the boundary looks natural.",
            "Larger adds per-variant blocks, making the index larger.");


        public static readonly LocText ShareNatural = S("オリジナル維持度", "Original fidelity",
            "元の見た目を保つか、多少違ってもきれいなら許すかを決めます (0〜100。既定 100)。動かすと、すぐ下の「共有の判定の詳細」 (線の途切れ・まとまった差で判定、まとまった差の許容度、ずれ・陰影の緩さ、つなぎ目を面に沿ってなじませる、線対称は共有を前提とする) をまとめて設定します。\n100 … つなぎ目も中身も元画像に近いブロックだけを共有します。\n下げるほど … 陰影や色味のわずかな違い・細かなノイズは無視し、まとまった差のあるブロックと、つなぎ目で線や輪郭が途切れるブロックだけは共有しません。つなぎ目は面に沿ってなじませます。50 以下なら「線対称は共有を前提とする」もオンにします。99 未満なら RDO (LZ4 向け) も少しずつ使います ((100 − 維持度) / 2。50 で 25)。",
            "下げるほど共有されるブロックが増え、容量が減ります。つなぎ目は面に沿ってなじむので、境目が目立ちにくいです。",
            "下げるほど、陰影・色味の細かな違いなど、元画像の細部の一部が失われます (元画像との差は大きくなります)。",
            "Whether to keep the original's look, or accept a slightly different result if it looks clean (0–100, default 100). Moving it sets the advanced sharing checks together (judge by broken lines and clumps, clump tolerance, shift/shading looseness, blend seams along surfaces, assume mirror sharing).\n100 … only blocks whose seams and contents are close to the original are shared.\nLower … slight shading/tint differences and fine noise are ignored; only blocks with a clump of differences or where lines/outlines would break at the seam are not shared. Seams blend along surfaces. At 50 or less, \"Assume mirror sharing\" is turned on too. Below 99, RDO (for LZ4) is used a little too ((100 − fidelity) / 2; 25 at 50).",
            "Lower shares more blocks, so the data shrinks. Seams blend along surfaces and are hard to see.",
            "Lower loses more details of the original (slight shading/tint differences; the difference from the original grows).");

        public static readonly LocText ShareByLines = S("線の途切れ・まとまった差で判定", "Judge by broken lines and clumps",
            "共有の判定で、画素ごとの見た目の差ではなく、つなぎ目で線・輪郭が途切れるか (辺の画素で、輪郭や模様の所なのに色が大きく違う) と、まとまった差 (目立ち度が許容誤差を超える画素の塊) があるかだけを見ます。1 画素のずれの判定もしません (オリジナル維持度 100 未満でオン)。",
            "陰影や色味のわずかな違い・細かなノイズのあるブロックも共有され、容量が減ります。",
            "元画像の細かな違いが失われます。",
            "The sharing check looks only at whether lines/outlines break at the seam (edge pixels that are on an outline or pattern but differ a lot) and whether there is a clump of differences (pixels above the tolerance), not at each pixel's difference. The 1-pixel misalignment check is skipped too (on when Original fidelity is below 100).",
            "Blocks with slight shading/tint differences or fine noise are shared too, so the data shrinks.",
            "Fine differences from the original are lost.");

        public static readonly LocText ShareClumpTolerance = S("まとまった差の許容度", "Clump tolerance",
            "「線の途切れ・まとまった差で判定」のとき、まとまった差とみなす目立ち度 (許容誤差の 1〜2 倍) と、許す画素の数 (16 x 16 の面積の 0〜2 %) です (0〜1。オリジナル維持度から 1 − 維持度 / 100)。",
            "大きくするほど共有が増え、容量が減ります。",
            "大きくするほど、飾りや模様の小さな違いが失われやすくなります。",
            "With \"Judge by broken lines and clumps\", how strong a difference counts as a clump (1–2× the tolerance) and how many such pixels are allowed (0–2 % of a 16 x 16 area) (0–1; set from Original fidelity as 1 − fidelity / 100).",
            "Larger values share more blocks, so the data shrinks.",
            "Larger values lose small differences in ornaments and patterns more easily.");

        public static readonly LocText ShareLooseness = S("ずれ・陰影の緩さ", "Shift / shading looseness",
            "共有の判定で、ブロック全体の誤差と面のずれ (陰影の違い) の上限を、最大 2 倍まで緩めます (0〜1。オリジナル維持度から 1 − 維持度 / 100)。面のずれは、つなぎ目のなじませで目立たなくなります。",
            "大きくするほど共有が増え、容量が減ります。",
            "大きくするほど、陰影の違いが失われやすくなります。",
            "Loosens the limits on a block's overall error and surface shift (shading difference) in the sharing check, up to 2× (0–1; set from Original fidelity as 1 − fidelity / 100). Surface shifts are hidden by seam blending.",
            "Larger values share more blocks, so the data shrinks.",
            "Larger values lose shading differences more easily.");


        public static readonly LocText FeatherAlongSurfaces = S("つなぎ目を面に沿ってなじませる", "Blend seams along surfaces",
            "共有したブロックとのつなぎ目をなじませるとき、色の近い画素どうしの間だけを伝わせます (線・色の境目を越えません。オリジナル維持度 100 未満でオン)。オフなら、なじませ幅の範囲をそのまま混ぜます。",
            "線や輪郭がぼけず、境目が目立ちにくくなります。",
            "少し時間がかかります。",
            "When blending seams with shared blocks, blending only travels between similar-colored pixels (it doesn't cross lines or color edges; on when Original fidelity is below 100). Off blends the whole blend width.",
            "Lines and outlines stay sharp, and seams are hard to see.",
            "Takes a little longer.");

        public static readonly LocText ShareCenterLooseness = S("共有の中心の緩さ", "Share center looseness",
            "類似ブロックを共有するかの判定で、ブロックの中心に近いほど差を許す度合いです。許す差は、ブロックの辺 (となりのブロックとのつなぎ目になる一番外の 1 列) で 0.8 倍 (少し厳しく)、中心へ行くほど増えて中心で「1 + この値」倍になります。全く違う色の画素は、中心ほど広い範囲で似た色を探します (1 ごとに中心で 1 画素広く)。\n0 … ブロックのどこでも同じ厳しさ (辺は 0.8 倍) / 1 … 中心で 2 倍 (既定) / 3 … 中心で 4 倍",
            "線画・輪郭 (透明との境) が 1〜2 画素ぶれているだけのブロックも共有されやすくなり、容量が減ります。つなぎ目の段差は厳しく見るので、境目は目立ちにくいままです。",
            "大きくするほど、ブロックの中心の差 (細かな模様・陰影の違いなど) が見逃されやすくなります。",
            "How much more difference the block-sharing check allows near the center of a block. The allowed difference is 0.8x at the block's edge (the outermost row, which becomes the seam with the neighbor; slightly stricter) and grows toward the center, reaching (1 + this value)x there. For completely different pixels, a similar color is searched in a wider area near the center (1 more pixel at the center per 1).\n0 … same strictness everywhere (edges 0.8x) / 1 … 2x at the center (default) / 3 … 4x at the center",
            "Blocks whose line art or outline (the border with transparency) is off by just 1-2 pixels are shared more often, so the data shrinks. Seams are still checked strictly, so they stay hard to see.",
            "Larger values make differences near block centers (fine patterns, shading) easier to miss.");

        public static readonly LocText ShiftShare = S("1 画素ずらした共有", "Shifted sharing",
            "線対称な絵で、対称な位置のブロックと比べるとき、共有元を横に 1 画素ずらしたものも試します。手描きの左右では、対称線が所々 1 画素ずれていることが多く、ずらすと許容誤差に収まることがあります。ずらした分の 1 列は、となりのアトラスに入るブロックから読みます (そのブロックも同じ区間・同じ倍率に保ちます)。90° 回転する共有ではずらしません。共有元を上下左右に 1 画素ずらした方がずっと合うブロックは、線が 1 画素ずれて見えるので共有しません。オンなら、横にずらして合うものはずらして共有します。",
            "対称線が少しずれた絵でも、左右の共有が増えます。",
            "共有元のとなりのブロックが縮小・拡大・色違いごとのブロックにしにくくなります。",
            "When comparing a block with its mirrored counterpart in a symmetric picture, also tries the source shifted horizontally by one pixel. Hand-drawn left/right halves often have the symmetry line off by a pixel in places, and shifting can bring them within the tolerance. The extra column is read from the neighboring atlas block (which is kept in the same piece and scale). Not used for 90° rotations.",
            "More left/right sharing even when the symmetry line is slightly off.",
            "The neighbor block of the source becomes less likely to be shrunk, magnified or turned into a per-variant block.");

        public static readonly LocText ReuseTolerance = S("共有の許容誤差 (ΔE)", "Sharing tolerance (ΔE)",
            "別の場所の同じ絵とみなす差の上限です (目立ち度の ΔE、0〜30。既定 3)。共有するとどの色違いも元のブロックの絵で描かれるので、色違いを 1 枚ずつ比べ、どの色違いのどの画素でも目立ち度がこれ以下なら共有します。目立ち度は、描かれる色と本当の色の見た目の差 (CIE76 の ΔE × 不透明度の平均。不透明度の差は × 100) を画素ごと・色違いごとに本当の色で測ったものです。1 画素の位置ずれで説明できる分 (元のまわり 3 × 3 で一番近い色との差を超える分) は 3 割だけ数え、輪郭・模様の所 (上下左右のとなりとの差が大きい所) では割り引きます (となりとの差 ΔE 25 で半分)。平均ではなく最大で見るので、1 画素でも目立つ差があれば通りません。全体の誤差 (乗算済み RGBA の RMS) もこれから決めた上限 (ΔE 10 で 5 %) 以内であること、ずれの平均 (ブロック全体が少し明るい・暗い) が小さいことも見ます。インデックスを作る前の元画像で比べるので、パレットの誤差に左右されません。",
            "大きくすると共有されるブロックが増え、インデックスが小さくなります。",
            "大きくすると、少し違う絵どうしが同じになり、細部が変わって見えることがあります。",
            "The largest difference treated as the same picture elsewhere (visibility ΔE, 0–30, default 3). A shared block draws every variant with the source block's picture, so variants are compared one by one: a block is shared if visibility is at most this at every pixel of every variant. Visibility is the perceptual difference between the drawn and the true color (CIE76 ΔE × mean opacity; opacity difference × 100), measured per pixel and per variant with that variant's true colors. The part explained by a 1-pixel offset (beyond the closest color in the 3×3 around the source) counts only 30 %, and it is discounted on edges and patterns (where the difference to the up/down/left/right neighbors is large; halved at ΔE 25). It uses the maximum, not an average, so even one conspicuous pixel fails. The overall error (RMS of premultiplied RGBA) must also be within a limit set from this (5 % at ΔE 10), and the mean offset (the whole block slightly brighter or darker) must be small. It compares the source images before the index is made, so palette error doesn't affect it.",
            "Larger shares more blocks, making the index smaller.",
            "Larger can merge slightly different pictures, changing small details.");
        public static readonly LocText NoVariants = S("単純描画 (パレット不使用)", "Simple drawing (no palette)",
            "色違い画像が 1 枚だけで、今後も色違いを作る予定がないときに使います。パレットを使わず、元画像の色をそのまま (インデックスの形式で) 圧縮して素直に描きます。ダイシング・共有・縮小記録と一緒に使えます。",
            "パレットの分だけ小さくなり、色の再現も元画像を直接圧縮したのと同じになります。ダイシング・共有・透明な外側の切り取りで、普通の Sprite より小さくできます。",
            "あとから色違いを足せません (追加の色違いのベースにもできません)。作り直しが必要です。",
            "Use when there is only one image and no color variants are planned. No palette is used: the original's colors are compressed as is (in the index format) and drawn directly. Works with dicing, sharing and shrinking.",
            "Saves the palette, and colors match compressing the original directly. With dicing, sharing and cropping it can be smaller than a normal sprite.",
            "Color variants cannot be added later (it cannot be a base for add-ons either); it has to be rebuilt.");

        public static readonly LocText Quality = S("ASTC 圧縮の丁寧さ", "ASTC encoding effort",
            "圧縮するときにどれだけ時間をかけて丁寧に作るかです (0〜100)。データの大きさは変わりません。",
            "大きいほど、同じ大きさのままきれいになります。",
            "大きいほどビルドに時間がかかります。大量に試すときだけ 50 くらいに下げると速くなります。",
            "How much time the encoder spends to get a good result (0–100). The data size does not change.",
            "Higher gives better quality at the same size.",
            "Higher builds take longer. Lower it to around 50 only when building many sets for testing.");

        public static readonly LocText OptimizeImage = S("画像の最適加工度", "Image optimization",
            "最初に、全部の色違いをまとめて加工し、ASTC やブロックの共有で扱いやすい画像にします (0〜100)。輪郭を残すぼかし (となりとの色の差が小さい画素だけを混ぜる) でノイズ・ディザの細かい揺れを均し、まわりがほぼ同じ色の所はその平均にそろえます (色の数が減る)。共有するときは、線対称なら対称な位置の画素の差が小さいものを平均の色にそろえます (反転した共有に通りやすくなる)。最後に、一度並べ方を決めて、数画素だけ外れて縮小記録・共有できないブロックを描き直し (外側 2 画素へなじませる)、共有したブロックで共有元にだけある点 (影のはみ出しなど) は共有元・共有先とも中間の色にして、並べ方を決め直します。並べ方が決まったら、共有先の境目のずれを、となりの同じ面の画素へなじませます (「つなぎ目をなじませる」の代わり。線・ほかの共有は変えない)。点・境目は、加工度 100 で ΔE 1 以上、1 で ΔE 10 以上の違いを直します。また最初に、見分けにくい色の揺れ (加工度 100 で ΔE 2 未満、25 で 0.5 未満) を均し、平らな所はぴったり同じ色にそろえます (描くときに 4 画素のインデックスが同じになり、パレットを 1 回だけ読む所が増える。3 × 3 に傾いた平面をあてはめて判定するので、グラデーションと、ずれの大きい意図した点は残す)。不透明度は変えません。品質レポートの画質は加工前の元画像と比べます。区画のマップで画像をクリックすると、元画像・加工後・描画結果・差を見比べられます。",
            "ノイズやディザが消えて圧縮のノイズが減り、ブロックの共有・縮小記録もされやすくなります。",
            "元の画像と少し違う見た目になります (細かい質感・意図したディザも均されます)。上げすぎるとのっぺりします。",
            "First, all variants are processed together into an image that is easier for ASTC and block sharing (0–100). An edge-preserving blur (mixing only neighbors with a small color difference) smooths noise and dithering, and areas whose surroundings are nearly the same color are set to their average (fewer colors). When sharing, mirrored pixel pairs with a small difference are set to their average if a mirror line is found (mirrored sharing passes more easily). Finally, after a first layout, blocks that miss shrinking or sharing by only a few pixels are redrawn (blended into the 2 pixels around them) and the layout is chosen again. Opacity is unchanged. The quality report still compares with the original. Click an image in the area map to compare before and after.",
            "Removes noise and dithering, reducing compression noise and making block sharing and shrinking more likely.",
            "The look differs slightly from the original (fine texture and intended dithering are smoothed too). Too high looks flat.");

        public static readonly LocText Lz4AwareCost = S("LZ4 で圧縮したあとの大きさで損得を判断", "Judge costs after LZ4",
            "縮小・共有・区間の分け方などの損得を、AssetBundle の LZ4 で圧縮したあとの大きさで判断します。Sprite の頂点・三角形のデータは LZ4 でよく縮み (約 55 %)、インデックスの ASTC はあまり縮まない (約 85 %) ので、四角形 1 つの重みを約 0.65 倍にします。",
            "配布サイズ (LZ4 の AssetBundle) が小さくなります (検証用の衣装 4 つの合計で約 1.6 %)。処理時間はほぼ変わりません。",
            "四角形 (区間) が増え、圧縮前の大きさ・描く頂点の数は少し増えることがあります。縮小が増える分、画質が少し下がることがあります。",
            "Judges the trade-offs of shrinking, sharing and splitting areas by their size after the AssetBundle's LZ4 compression. Sprite vertex/triangle data shrinks well with LZ4 (about 55 %) while the index's ASTC barely does (about 85 %), so one quad is weighted about 0.65×.",
            "Smaller download size (LZ4 AssetBundles; about 1.6 % over four test costumes). Build time is about the same.",
            "More quads (areas): the uncompressed size and vertex count may grow a little. More shrinking may lower quality slightly.");

        public static readonly LocText NoPadding = S("のりしろを用いない (ポイント推奨)", "No padding (Point recommended)",
            "インデックスの区間のまわりに、となりの画素の色を入れた 1px ののりしろ (バイリニアでとなりの区間の色を拾わないためのもの) を作らず、区間を詰めて並べます。帯の高さも、のりしろの分だけ高くなります (圧縮のブロックの倍数)。補間しない (Point) では見た目は変わりません。",
            "インデックスが小さくなります (区間・帯ごとの 2px の分。目安 5〜10 %)。",
            "バイリニアでは、区間の境目でとなりの区間の色を半テクセル分拾い、境目に細い筋が出ることがあります (補間しない (Point) 向け)。追加の色違いではベースと同じです。",
            "Packs index areas without the 1 px padding of neighbor colors around each area (which keeps bilinear filtering from picking up a neighboring area). Bands also grow by the padding (a multiple of the compression block). No visual change with Point filtering.",
            "Smaller index (2 px per area and band; roughly 5–10 %).",
            "With bilinear/triangle filtering, area borders pick up half a texel of the neighboring area and may show thin lines (meant for Point). Additional variants use the base's setting.");

        public static readonly LocText QualityMetric = S("画質の測り方", "Quality metric",
            "品質レポート・自動調整の判定・パレットの圧縮の選び方で、元画像との近さを何で測るかです (既定 FLIP)。どれも dB で表し、大きいほど近いです。\n・FLIP: 2 枚を同じ場所で切り替えて見たときに気づく差。目の解像度で見えない細かさを落としてから比べます。\n・SSIM: 明るさ・コントラスト・模様の似かた (7 × 7 の窓)。\n・PSNR: 画素ごとの誤差の大きさ。",
            "FLIP は、わずかに縮小したときのような、見た目ではほとんど分からない輪郭の変化を PSNR・SSIM ほど重く見ません。",
            "測り方を変えると、目標 (目安より何 dB 上) の意味も変わります。FLIP は計算が少し重めです。",
            "What measures closeness to the originals in the quality report, auto-tune judging and palette compression choice (default FLIP). All are in dB; higher is closer.\n- FLIP: the difference you notice when flipping between the two images; detail the eye cannot resolve is filtered out first.\n- SSIM: similarity of brightness, contrast and structure (7 × 7 window).\n- PSNR: per-pixel error.",
            "FLIP does not punish barely visible edge changes, such as a slight downscale, as hard as PSNR and SSIM.",
            "Changing the metric also changes what the target (dB above the reference) means. FLIP takes a little longer to compute.");
        public static readonly LocText SubAssetPattern = new LocText("サブアセットの正規表現", "Sub-asset regex",
            "1 枚の画像 (1 つの .svcset) に複数の Sprite を入れるときに使います。画像の名前 (拡張子なし) に当てて、(?<group>…) を組 (色違い)、(?<sub>…) をサブアセット (Sprite) の名前にします。\n例: abc_1, abc_2, def_1, def_2 → ^(?<sub>.+)_(?<group>\\d+)$ で、色違い 2 つ・Sprite 2 つ (abc, def)。\n同じサブアセットの画像は、どの組でも同じ大きさにしてください。(?<group>…) を書かなければ、全部が別々の Sprite (色違いなし) です。空欄なら、今までどおり単体の画像の色違いとして作ります。",
            "Puts several sprites into one image (one .svcset). The regex is matched against each image name (no extension): (?<group>…) is the group (color variant) and (?<sub>…) the sub-asset (sprite) name.\nExample: abc_1, abc_2, def_1, def_2 with ^(?<sub>.+)_(?<group>\\d+)$ gives 2 variants and 2 sprites (abc, def).\nImages of the same sub-asset must have the same size in every group. Without (?<group>…) every image is a separate sprite. Leave empty for color variants of a single image, as before.");
        public static readonly LocText SubAssetGuess = new LocText("サブアセット正規表現を自動入力", "Guess the sub-asset regex",
            "画像の名前から、組 (色違い) とサブアセット (Sprite) に分ける正規表現を推測して入れます。どちらが色違いかは、画像の大きさ・形が似ている方で決めます。単体の画像の色違いなら空欄にします。",
            "Guesses the regex that splits the names into groups (color variants) and sub-assets (sprites). Images alike in size and shape are taken as color variants. Left empty if they are variants of one image.");
        public static readonly LocText SubAssetSwap = new LocText("組と入れ替え", "Swap with group",
            "正規表現の (?<group>…) と (?<sub>…) を入れ替えます。", "Swaps (?<group>…) and (?<sub>…) in the regex.");
        public static readonly LocText SetSprites = new LocText("Sprite (全部)", "Sprites (all)",
            "このセットに入っている Sprite (サブアセット)。どれも同じインデックス・パレット・マテリアルを使います。", "Sprites (sub-assets) in this set. They share the index, palette and material.");
        public static readonly LocText EdgeInset = S("ブロックの境目の内寄せ (テクセル)", "Block edge inset (texels)",
            "補間しない (ポイント) とき・のりしろを使わないとき、描く四角形の UV を区間の内側へこれだけ寄せます (既定 0.05)。区間の端の画素では、UV の計算のわずかな誤差でとなりの区間のテクセルを読むことがあり、ブロックの境目に 1 画素の線 (ノイズ) が出ます。寄せておくと誤差があっても区間の中を読みます。",
            "大きいほど誤差に強くなります (位置を画素に合わせるカメラ・大きなアトラス・色違いごとのブロック)。容量・描く負荷は変わりません。",
            "区間の端のテクセルがこの分だけ細く描かれます (0.05 なら 5 %。ほぼ見えない。0.5 では端のテクセルが半分)。バイリニアでのりしろを使うときは使いません。",
            "With Point filtering or without padding, moves the quads' UVs this far inside each area (default 0.05). At the edge pixels of an area a tiny UV error can read the neighboring area's texel and draw a 1-pixel noise line on block borders; the inset keeps reads inside the area.",
            "Larger is more robust (pixel-snapping cameras, large atlases, per-variant blocks). No cost in size or draw load.",
            "Edge texels are drawn this much thinner (5 % at 0.05, hardly visible; half at 0.5). Not used for bilinear with padding.");
        public static readonly LocText UniformBlockDeltaE = S("単色とみなす色の差 (ΔE)", "Uniform block tolerance (ΔE)",
            "インデックスの ASTC のブロック (例: 8 × 8 画素) のうち、全部の色違いで描いた色が、ブロックの中のある画素の色からどれもこの差 (ΔE) 以内なら、そのブロックを単色にします (既定 1、0 でしない)。同じ色の単色ブロックはバイト列も同じになるので、LZ4 で縮みます。",
            "上げるほど単色にするブロックが増え、LZ4 で圧縮したあとが小さくなります。",
            "上げすぎると、なめらかなグラデーションが段になって見えることがあります。",
            "Index ASTC blocks (e.g. 8 × 8 pixels) whose colors, drawn in every variant, are all within this ΔE of one pixel in the block become single-color blocks (default 1; 0 = off). Single-color blocks of the same color have identical bytes, so LZ4 shrinks them.",
            "Higher makes more blocks single-color and the LZ4-compressed size smaller.",
            "Too high can make smooth gradients look banded.");
        public static readonly LocText RdoLz4 = S("RDO (LZ4 向け)", "RDO (for LZ4)",
            "レート歪み最適化の度合いです (0〜100)。インデックスの ASTC のブロックを、少し前の同じようなブロックと同じバイト列に置き換えて、LZ4 (AssetBundle の圧縮) で縮みやすくします。パレットで色にしたあとの誤差で比べ、増え方が度合いに応じた幅以内のときだけ置き換えます。0 でも、誤差がほとんど増えない置き換えはします (「パレットの位置を丸める」がオンのとき)。モバイル向け (ASTC) のデータだけに効きます。",
            "配布サイズ (LZ4 で圧縮したアセットバンドル) が小さくなります。",
            "わずかに画質が下がります。実行時のメモリは変わりません。PC 向け (BC7) には効きません。",
            "Rate-distortion optimization strength (0–100). ASTC blocks of the index are replaced by the exact bytes of a similar recent block so LZ4 (AssetBundle compression) shrinks them better. Blocks are compared by the final color error after the palette, and replaced only if it grows by at most a margin set by this. Even at 0, replacements that barely change the error are made (when palette positions are snapped). Only affects the mobile (ASTC) data.",
            "Smaller download size (LZ4-compressed AssetBundles).",
            "Slightly lower quality. Runtime memory is unchanged. No effect on PC (BC7).");

        public static readonly LocText FollowSelection = new LocText("選択中の svcset に切替", "Follow selected svcset",
            "オンなら、Project で .svcset を選ぶたびに、そのビルド設定 (色違い画像・名前・出力フォルダ・設定) をこのウィンドウに読み込みます。",
            "When on, selecting a .svcset in the Project window loads its build setup (images, name, output folder, settings) into this window.");

        public static readonly LocText BatchSection = new LocText("正規表現でまとめて作る", "Batch build with regex",
            "フォルダの中の画像を、正規表現で「一緒に作る組」に分け、組ごとに .svcset を作ります (設定はこのウィンドウの設定)。大量の衣装をまとめて作るとき用。このタブを選んでいると、ビルドボタンが「正規表現で一括ビルド」になります。",
            "Splits the images in a folder into groups with a regular expression and builds one .svcset per group (using this window's settings). For building many outfits at once.");

        public static readonly LocText BatchFolder = new LocText("探すフォルダ", "Folder",
            "画像を探すフォルダ (Assets の中)。空なら Assets 全体。", "Folder to search for images (inside Assets). Empty = all of Assets.");

        public static readonly LocText BatchRecursive = new LocText("下のフォルダも探す", "Include subfolders", "オンなら、下のフォルダの画像も探します。", "When on, images in subfolders are included.");

        public static readonly LocText BatchPattern = new LocText("組の正規表現", "Group regex",
            "画像のパス (Assets/… の形) に当てる正規表現。当たらない画像は使いません。名前付きグループ set (?<set>…) の値が同じ画像を 1 組にします (無ければ 1 番目のグループ、それも無ければ当たった文字列全体)。組の中は、パスの順に色違い 0, 1, 2… になります。\n例: /(?<set>[^/]+?)_\\d+\\.png$ → coat_1.png・coat_2.png を「coat」の組に。",
            "A regular expression matched against each image path (Assets/…). Unmatched images are skipped. Images with the same value of the named group set (?<set>…) form one group (else the first group, else the whole match). Within a group, variants are numbered 0, 1, 2… in path order.\nExample: /(?<set>[^/]+?)_\\d+\\.png$ groups coat_1.png and coat_2.png into \"coat\".");

        public static readonly LocText BatchOutput = new LocText("保存先", "Output",
            "組ごとの .svcset のパス (拡張子は省けます)。{dir} = 組の先頭の画像のフォルダ、{set} = 組の名前。正規表現の置換 ($1・${名前}) も使えます (組の先頭の画像に当てた結果)。\n例: {dir}/{set} → 画像と同じフォルダ / Assets/Out/${set}",
            "Path of each group's .svcset (extension optional). {dir} = folder of the group's first image, {set} = group name. Regex substitutions ($1, ${name}) also work (from the first image's match).\nExample: {dir}/{set} → next to the images / Assets/Out/${set}");

        public static readonly LocText BatchSkip = new LocText("変更が無ければ飛ばす", "Skip if up to date",
            "元画像・設定が前に作ったときと同じなら作り直しません。", "Doesn't rebuild when the sources and settings are the same as last time.");

        public static readonly LocText BatchPreview = new LocText("組を確認", "Preview groups", "作らずに、どう組に分けるかを一覧にします。", "Lists the groups without building.");

        public static readonly LocText BatchBuild = new LocText("正規表現で一括ビルド", "Batch build with regex", "組ごとに .svcset を作ります (作る前に組の数を確認します)。", "Builds a .svcset for each group (asks first, showing the number of groups).");

        public static readonly LocText SectionBlocks = new LocText("ダイシング設定", "Dicing",
            "インデックスをブロックに分けて詰める・似たブロックを共有する・ブロックごとの解像度 (縮小記録・拡大記録)・色違いごとのブロックの設定です。",
            "Settings for packing the index into blocks, sharing similar blocks, per-block resolution (shrink/magnify) and per-variant blocks.");

        public static readonly LocText UiScale = new LocText("UI の拡大率", "UI scale",
            "このウィンドウの文字や項目の大きさです (100〜200 %)。このコンピューターに保存されます。",
            "Size of text and controls in this window (100–200 %). Saved on this computer.");

        public static readonly LocText SectionSprite = new LocText("描画用の Sprite (インポート設定)", "Drawing sprite (import settings)");

        public static readonly LocText FilterMode = S("フィルターモード", "Filter mode",
            "このパッケージはインデックスを色にしてから混ぜるので、混ぜる画素の数だけインデックスとパレットを読みます (普通の画像のバイリニアは GPU が 4 画素をまとめて読むので 1 回)。バイリニア … 近くの 4 画素を混ぜる (読み込み 4 + 4) / ポイント … 一番近い 1 画素をそのまま描く (1 + 1。ドット絵向け)。等倍で描くときはどれも同じ見た目です。",
            "ポイントはドット絵がくっきりし、読み込みも 4 分の 1 です。",
            "ポイントは画素の形が目立ちます。ポイントで縮小記録した所は粗い画素で描かれます。",
            "Indices are turned into colors before blending, so the index and palette are read once per blended pixel (a normal bilinear image is one read, since the GPU reads the 4 pixels at once). Bilinear … blends the 4 nearest pixels (4 + 4 reads) / Point … draws the nearest pixel as is (1 + 1, for pixel art). All look the same at 1:1.",
            "Point keeps pixel art crisp with a quarter of the reads.",
            "Point shows pixels. Areas shrunk with Point are drawn as coarse pixels.");

        public static readonly LocText SnapPaletteCoords = S("パレットの位置を丸める", "Snap palette lookups",
            "インデックスが指すパレットの位置を、一番近いマスの中心に丸めて読みます。オフなら値どおりの位置で読み、マスの間の色も混ぜて使います (ASTC の誤差でわずかにずれた分も、となりのマスの色が少し混ざります)。",
            "圧縮の誤差が半マス未満なら色が正確に戻ります。インデックスの誤差に強くなり、4 画素が同じ値になる所が増えて描画も少し軽くなります。",
            "マスの間の色を使えないので、なめらかなグラデーションが段になることがあります。区画のマップの「描画結果」「差」で見比べてください。",
            "Rounds the palette position the index points to to the nearest cell center. If off, the exact position is read and colors between cells are blended (small ASTC errors blend in a bit of the neighboring cell).",
            "Colors come back exactly when the compression error is under half a cell. More robust to index errors, and more places where all 4 pixels match, so drawing gets a bit lighter.",
            "Colors between cells can't be used, so smooth gradients may band. Compare with the \"Rendered\" and \"Difference\" views of the area map.");

        public static readonly LocText PixelsPerUnit = S("Pixels Per Unit を指定", "Set Pixels Per Unit",
            "オフなら先頭の元画像の Sprite と同じ値を使います。編集用の画像で取り込んだ値があればそちらが優先です。",
            "元画像と違う大きさでシーンに置けます。",
            "元画像の Sprite と大きさがそろわなくなります。",
            "If off, the first source sprite's value is used. A value imported from the edit image takes precedence.",
            "Lets the set appear at a different size than the source.",
            "Sizes no longer match the source sprite.");

        public static readonly LocText Pivot = S("ピボット", "Pivot",
            "元画像の範囲での位置です。編集用の画像で取り込んだ値があればそちらが優先です。",
            "置く位置・回転の中心を元画像と変えられます。",
            "元画像の Sprite と位置がずれます。",
            "Position within the source image. A value imported from the edit image takes precedence.",
            "Changes where the set is placed and rotates around.",
            "Positions no longer match the source sprite.");

        public static readonly LocText GeneratePhysicsShape = S("Physics Shape を作る", "Generate Physics Shape",
            "先頭の元画像の Sprite の Physics Shape (無ければ全色違いのアルファから作った輪郭) を付けます。編集用の画像で取り込んだ形はオフでも残ります。",
            "PolygonCollider2D などがそのまま使えます。",
            "形の点の分だけデータが増えます。",
            "Adds the first source sprite's physics shape (or an outline made from every variant's alpha). A shape imported from the edit image is kept even when off.",
            "PolygonCollider2D and the like work out of the box.",
            "Adds data for the shape's points.");

        public static readonly LocText MeshType = S("メッシュの形", "Mesh type",
            "Tight … 帯ごとの区間の四角形で、透明な所をなるべく描かない / Full Rect … 四角形 1 枚 (インデックスは詰めない。uGUI の Sliced などに)。",
            "Tight は透明な所を描かないので GPU の負荷が下がり、インデックスも詰められます。Full Rect は 9 スライスなどが使えます。",
            "Tight は四角形 (頂点) が増えます。Full Rect は詰め・縮小・拡大・共有が使えず、透明な所も描きます。",
            "Tight … one quad per span of each band, skipping transparent areas / Full Rect … a single quad (the index is not packed; for uGUI Sliced and the like).",
            "Tight skips transparent areas (lower GPU cost) and allows packing. Full Rect supports 9-slicing and the like.",
            "Tight adds quads (vertices). Full Rect can't pack, shrink, magnify or share, and draws transparent areas too.");

        public static readonly LocText Hdr = S("HDR", "HDR",
            "ASTC HDR で圧縮します。",
            "1 より明るい色 (HDR) を扱えます。",
            "容量・対応端末に注意 (HDR 対応の GPU が必要)。",
            "Compress with ASTC HDR.",
            "Handles colors brighter than 1 (HDR).",
            "Needs an HDR-capable GPU.");

        public static readonly LocText GenerateUiMaterial = S("uGUI 用マテリアルも作る", "Also create uGUI material",
            "uGUI (Image / SpriteVariantImage) で描くためのマテリアルを作ります。uGUI で使うなら必要です (オフだと uGUI では描けません)。",
            "Mask / RectMask2D で切り抜けるようになり、同じセットなら色違いが混ざっても 1 回の描画にまとまります。",
            "マテリアルが 1 つ増えます (約 690 B、実行時約 2.3 KB)。SpriteRenderer だけで使うなら不要です。",
            "Creates a material for drawing with uGUI (Image / SpriteVariantImage). Required for uGUI (uGUI cannot draw the set without it).",
            "Mask / RectMask2D clipping works, and variants of the same set are drawn in one batch.",
            "Adds one material (about 690 B, about 2.3 KB at runtime). Not needed if you only use SpriteRenderer.");

        public static readonly LocText VariantMaterials = S("色違いごとのマテリアルを作っておく", "Create a material per variant",
            "SpriteRenderer で色違いを切り替えるマテリアルを、色違いの数だけ .svcset に作っておきます。オフなら、表示した色違いの分だけ実行時に作ります (保存しません)。",
            "実行時にマテリアルを作らないので、初めて表示するときの処理 (マテリアルの複製) がありません。マテリアルをアセットとして参照・確認できます。",
            "マテリアルが色違いの数 − 1 だけ増え、1 つ約 560 B、実行時は全部読み込むので 1 つ約 2.3 KB です。",
            "Stores a SpriteRenderer material for each variant in the .svcset. If off, materials are created at runtime only for the variants shown (not saved).",
            "No materials are created at runtime, so there is no copying when a variant is first shown. The materials can be referenced and inspected as assets.",
            "Adds one material per variant minus one, about 560 B each; all are loaded at runtime, about 2.3 KB each.");

        // ------------------------------------------------------------------ 設定: 色違いごとのブロック
        public static readonly LocText SectionDifference = new LocText("色違いごとのブロック (色違いごとに異なる部分)", "Per-variant blocks (parts that differ per variant)");

        public static readonly LocText DifferenceTuningHelp = new LocText(
            "表情差分のように、ある色違いだけ絵が大きく違うブロックは、共通のブロックとは別に、その色違い専用のインデックスのブロックを持ちます (常に有効。詰めるとき、色違いが 2〜20 のとき)。ほかの色違いはそのブロックを使わず、その色違いは共通のブロックを使いません (描くときに Sprite の四角形を色違いで出し分けます)。\n下は「その色違いだけ違う所」の見つけ方です。色違いどうしを比べて、ほかの色違いから予想した色と大きく違う画素を探します。ブロックの不透明な画素のうち 15 % 以上 (16 画素以上) が違えば、その色違い専用のブロックにします。",
            "Where one variant's picture differs a lot (like facial expressions), that variant gets its own index block, separate from the shared one (always on when packing with 2–20 variants). Other variants skip it and that variant skips the shared block (the sprite's quads are shown per variant).\nBelow is how \"parts only this variant has\" are found: the variants are compared, looking for pixels that differ a lot from the color predicted from the other variants. If at least 15 % (and 16 or more) of a block's opaque pixels differ, that variant gets its own block.");

        public static readonly LocText DifferenceThreshold = S("違いとみなす色の差", "Difference threshold",
            "ほかの色違いから「この画素はこの色のはず」と予想し、本当の色との差がこの値より大きい画素を「この色違いにだけある部分」とみなします (0.3 = 色の差 30%)。",
            "小さくすると、うすい違いもその色違い専用のブロックで正確に残せます。大きくすると、専用のブロックが減ってデータが小さくなります。",
            "小さくすると専用のブロックが増えてデータが増えます。大きくすると、うすい違いが他の色違いに混ざって見えることがあります。",
            "For each pixel, the color is predicted from the other variants. If the real color differs from the prediction by more than this, the pixel counts as 'only in this variant' (0.3 = a 30% color difference).",
            "Smaller keeps faint differences accurate in per-variant blocks. Larger means fewer such blocks and smaller data.",
            "Smaller adds blocks and data. Larger may let faint differences bleed into other variants.", true);

        public static readonly LocText DifferenceMinPixels = S("小さな差を無視 (px)", "Ignore small clusters (px)",
            "「違う」とされた画素がつながったかたまりのうち、この数より小さいものはノイズとみなして無視します。",
            "大きくすると、圧縮のノイズのような小さな点で専用のブロックが作られず、データが減ります。",
            "大きくしすぎると、本当に必要な小さな模様 (ボタンやマークなど) も無視されます。",
            "Connected groups of differing pixels smaller than this are treated as noise and ignored.",
            "Larger keeps tiny dots (like compression noise) from creating blocks, saving data.",
            "Too large also ignores small details you need (buttons, marks, …).", true);

        public static readonly LocText DifferenceDilate = S("差の周りの余白 (px)", "Margin around clusters (px)",
            "見つけたかたまりを、この幅だけ外へ広げてから数えます。",
            "ふちのにじみ (アンチエイリアス) まで違う所に入り、境目がきれいになります。",
            "大きくすると専用のブロックが増えてデータが増えます。",
            "Each found cluster is grown outward by this many pixels before counting.",
            "Soft (anti-aliased) edges are included, so the boundary looks clean.",
            "Larger adds blocks and data.", true);

        public static readonly LocText UseGpu = S("GPU で高速化", "Use GPU",
            "時間のかかる計算 (色の並べ方の学習など) をグラフィックボードで行います。使えない環境 (コマンドラインのバッチモードなど) では自動で CPU に切り替わります。",
            "ビルドが 2 倍くらい速くなります。",
            "CPU のときと結果がごくわずかに違うことがあります。",
            "Runs the slow calculations (such as learning the color layout) on the graphics card. Falls back to the CPU automatically where a GPU isn't available (e.g. command-line batch mode).",
            "Builds about twice as fast.",
            "Results can differ very slightly from the CPU.");

        // ------------------------------------------------------------------ 設定: レポート
        public static readonly LocText SectionReport = new LocText("品質レポート", "Quality report");

        public static readonly LocText MeasureQuality = S("画質を計測する", "Measure quality",
            "できあがりがどれくらい元画像に近いか (PSNR) を計算して、インスペクタに表示します。ゲームのデータには入りません。自動調整がオンのときは必ず計測します。",
            "設定を変えたときに、画質がどう変わったかを数字で比べられます。",
            "ビルドが少し遅くなります。",
            "Calculates how close the result is to the originals (PSNR) and shows it in the Inspector. Not included in the game data. Always measured while auto-tune is on.",
            "Lets you compare in numbers how quality changes when you change settings.",
            "Builds become slightly slower.");

        public static readonly LocText MeasureBaseline = S("目安の画質も計測", "Also measure the reference",
            "比べるために「元画像をそのまま ASTC で圧縮した場合」の画質と容量も計算します。",
            "この方式で、どれくらい小さく・きれいになったかが分かります。",
            "元画像を 1 枚ずつ圧縮するので時間がかかります (2 回目以降はキャッシュされます)。",
            "Also measures quality and size when each original is simply compressed with ASTC, for comparison.",
            "Shows how much smaller and better this method is.",
            "Compresses every original, which takes time (cached after the first time).");

        public static readonly LocText BaselineBlock = S("目安の画質", "Reference quality",
            "比べる相手にする ASTC の形式です。元々使う予定だった形式 (例: 8x8) を選びます。HDR で使う予定なら右の HDR をオンにします。",
            "実際の置き換え前後で比べられます。",
            "特にありません (ゲームのデータには影響しません)。",
            "The ASTC format to compare against. Choose the format you originally planned to use (e.g. 8x8); turn on HDR on the right if you planned to use HDR.",
            "Compares against what you would actually replace.",
            "None (does not affect game data).");


        public static readonly LocText Smoothness = S("マップのなめらかさ", "Map smoothness",
            "インデックス (マップ) の隣どうしの座標を、どれくらいそろえるかです。",
            "大きくすると、ASTC 圧縮でマップが崩れにくくなります。",
            "大きくしすぎると、細かい色の違いがぼやけます。", "How strongly neighboring coordinates in the index (map) are pulled together.",
            "Larger makes the map more resistant to ASTC damage.", "Too large blurs fine color differences.", true);

        public static readonly LocText SmoothIterations = S("なめらかにする回数", "Smoothing iterations",
            "なめらかにする計算を何回くり返すかです。",
            "多いほど、なめらかさがしっかり行き渡ります。",
            "多いほど時間がかかります。", "How many times the smoothing step is repeated.",
            "More spreads the smoothing more thoroughly.", "More takes longer.", true);

        public static readonly LocText PaletteRefinePasses = S("パレットとインデックスの見直し回数", "Palette / index refinement passes",
            "パレットを作ったあと、そのパレットで画素を置き直し、圧縮後の色で誤差を測り直してインデックスとパレットを作り直す回数です。",
            "1 回で色の境目のノイズがはっきり減ります。回数を増やすと少しずつ良くなります。",
            "1 回ごとにビルドが約 2 秒延びます。2 回目以降の効果は小さめです。",
            "How many times to re-place pixels with the built palette, re-measure the error after compression, and rebuild the index and palettes.",
            "One pass clearly reduces noise at color edges. More passes help a little more.",
            "Each pass adds about 2 s. Passes after the first help less.", true);

        public static readonly LocText SomBlendSamples = S("境目の中間色も学習", "Learn in-between edge colors",
            "色の境目をはさむ 2 画素の「中間の色」も、色の並べ方の学習に加えます (値は通常の学習画素に対する量の割合)。",
            "圧縮で座標が 2 色の間にずれても、無関係な色ではなく混ざった色が出るので、境目のノイズが減ります。",
            "多すぎる (1.0 付近) と、本来の色の学習が薄まって全体の画質が下がります。",
            "Adds the in-between color of pixel pairs across color edges to the color-layout training (value = amount relative to the normal training pixels).",
            "When compression shifts a coordinate between two colors, a blend appears instead of an unrelated color, reducing edge noise.",
            "Too much (around 1.0) dilutes the training of the real colors and lowers overall quality.", true);

        public static readonly LocText SomContrastWeight = S("明暗差の大きい境目を重視", "Favor high-contrast edges",
            "色違いどうしで明暗が大きく違う境目の画素を、色の並べ方の学習で重く扱います。0 で無効。",
            "その色にパレット上で広い場所が割り当てられ、圧縮で座標が少しずれても色が変わりにくくなります。",
            "大きくしすぎると、ほかの部分 (グラデーションなど) に使えるパレットの場所が減ります。",
            "Gives more weight in the color-layout training to edge pixels whose brightness differs a lot between variants. 0 disables.",
            "Those colors get more room on the palette, so a small coordinate error after compression changes them less.",
            "Too large leaves less palette room for other parts (such as gradients).", true);

        public static readonly LocText SomIterations = S("色の並べ方の学習回数", "Color layout training rounds",
            "似た色どうしがパレットの近くに並ぶように学習 (SOM) する回数です。",
            "多いほど色の並びが安定し、画質が上がりやすくなります。",
            "多いほど時間がかかります。", "How many rounds the self-organizing map (SOM) trains so that similar colors sit next to each other in the palette.",
            "More gives a steadier layout and tends to improve quality.", "More takes longer.", true);

        public static readonly LocText SomSamples = S("学習に使うピクセル数", "Training pixels",
            "学習に使うピクセルの最大数です。大きな画像でも、この数だけ選んで学習します。",
            "多いほど、まれな色まで正確に学習できます。",
            "多いほど時間がかかります。", "Maximum number of pixels used for training. Even for large images, only this many are picked.",
            "More learns even rare colors accurately.", "More takes longer.", true);

        public static readonly LocText SomSigma = S("学習の仕上げの細かさ", "Training final radius",
            "学習の最後に、どれくらい狭い範囲だけを調整するかです。",
            "小さいほど色が細かく分かれ、たくさんの色を表せます。",
            "小さすぎると色の並びが乱れ、圧縮のずれでノイズが出やすくなります。",
            "How narrow the adjustment area is at the end of training.",
            "Smaller separates colors more finely, representing more colors.",
            "Too small makes the layout messy, so compression errors cause more noise.", true);

        public static readonly LocText PaletteSmoothness = S("パレットのなめらかさ", "Palette smoothness",
            "パレットの隣どうしのマスの色を、どれくらいそろえるかです。",
            "大きくすると、使われていないマスの色が自然になり、ずれたときのノイズが目立ちにくくなります。",
            "大きくしすぎると、色が正確に再現されにくくなります。",
            "How much neighboring palette cells are pulled toward similar colors.",
            "Larger makes unused cells look natural, so errors are less visible.",
            "Too large reproduces colors less accurately.", true);

        public static readonly LocText Seed = S("乱数の種", "Random seed",
            "学習で使う乱数のスタート値です。同じ値なら毎回同じ結果になります。",
            "結果がいまいちなときに変えてみると、少し良くなることがあります。",
            "値によって結果が少し変わるので、作り直すと見た目がわずかに変わることがあります。",
            "Starting value of the random numbers used for training. The same value always gives the same result.",
            "Changing it may slightly improve a disappointing result.",
            "Results vary a little with the value, so rebuilding with a different value may slightly change the look.", true);

        // ------------------------------------------------------------------ SpriteVariantSet (ゲームで使うデータ)
        public static readonly LocText SetGameData = new LocText("ゲームで使うデータ", "Data used in game",
            "ここにある情報だけがゲームに入ります。", "Only the data here goes into the game.");

        public static readonly LocText SetSprite = new LocText("インデックス (Sprite)", "Index (Sprite)",
            "全部の色違いで共通に使う「どこにパレットのどの色を塗るか」のマップを、元の大きさで描く Sprite です (.svcset のサブアセット)。\n" +
            "Physics Shape は先頭の元画像の Sprite のものを使います。直したいときは、.svcset のインスペクタで編集用の画像を書き出して Sprite Editor で直し、取り込んでください。",
            "A sprite that draws the shared 'map' (which palette color goes where) at the original size (a sub-asset of the .svcset).\n" +
            "Its Physics Shape comes from the first source sprite. To change it, export the edit image from the .svcset inspector, fix it in the Sprite Editor, and import it.");

        public static readonly LocText EditImage = new LocText("Physics Shape", "Physics Shape",
            "Sprite の Physics Shape・ピボットの出どころ。ビルドでは先頭の元画像の Sprite の Physics Shape を使います (無ければ元画像の形から自動)。編集用の画像から取り込んだものは、作り直しても残ります。",
            "Where the sprite's Physics Shape / pivot come from. Builds use the first source sprite's Physics Shape (or one made from the sources' alpha). Values imported from the edit image are kept when rebuilding.");

        public static readonly LocText EditImageExport = new LocText("編集用の画像を書き出す", "Export edit image",
            "1 色目を描いた普通の Sprite 画像 (<名前>_Edit.png) を書き出します。元画像が無くても書き出せます。今の Physics Shape とピボットが設定されているので、Sprite Editor で直してから「取り込む」を押してください。線対称のセットは反転側も含めた全体を書き出します (対称線の方向のピボットは対称線から動かせません)。",
            "Exports a normal sprite image of the first variant (<name>_Edit.png), even if the sources are gone. It has the current Physics Shape and pivot; fix them in the Sprite Editor and press Import.");

        public static readonly LocText EditImageSelect = new LocText("編集用の画像を選択", "Select edit image",
            "編集用の画像を選択します。Inspector の Sprite Editor ボタンから Physics Shape・ピボットを直せます。", "Selects the edit image. Fix the Physics Shape / pivot via the Sprite Editor button in the Inspector.");

        public static readonly LocText EditImageImport = new LocText("取り込む", "Import",
            "編集用の画像の Physics Shape・ピボットをこのセットに取り込みます (作り直しても残ります)。", "Imports the edit image's Physics Shape / pivot into this set (kept when rebuilding).");

        public static readonly LocText EditImageDelete = new LocText("編集用の画像を削除", "Delete edit image",
            "編集用の画像を削除します (取り込んだ内容はセットに残ります)。", "Deletes the edit image (imported values stay in the set).");

        public static readonly LocText SetPalette = new LocText("パレット", "Palette",
            "色違いごとの色見本を縦に並べた小さな画像です。色違いを切り替えると、見る色見本が変わります。",
            "A small image with each variant's color sample sheet stacked vertically. Switching variants switches which sheet is used.");

        public static readonly LocText SetGridSize = new LocText("パレットの大きさ", "Palette size",
            "色見本 1 枚の 1 辺のマス数です。", "Number of cells along one side of one color sample sheet.");

        public static readonly LocText SetVariantNames = new LocText("色違いの名前", "Variant names",
            "色違いの名前の一覧です。番号の代わりに名前で切り替えられます (SetVariant(\"名前\"))。",
            "Names of the variants. You can switch variants by name instead of number (SetVariant(\"name\")).");


        public static readonly LocText SetSpriteMaterial = new LocText("Sprite 用マテリアル", "Sprite material",
            "SpriteRenderer 用のマテリアルです (全部の色違いで共通。色違いは Renderer Shader User Value か、実行時に作るマテリアルで選びます)。", "SpriteRenderer material (shared by every variant; the variant is selected with the Renderer Shader User Value or a material created at runtime).");

        public static readonly LocText SetVariantMaterials = new LocText("色違いごとのマテリアル", "Per-variant materials",
            "「色違いごとのマテリアルを作っておく」で作った、色違いごとのマテリアルです。0 番は Sprite 用マテリアルと同じです。",
            "Materials per variant created by \"Create a material per variant\". Entry 0 is the sprite material.");

        public static readonly LocText SetUiMaterial = new LocText("UI 用マテリアル", "UI material",
            "uGUI の Image 用のマテリアルです (「uGUI 用マテリアルも作る」をオンにしたときだけ)。色違いの番号は SpriteVariantImage が頂点に書き込みます。無ければ uGUI では描けません。",
            "Material for uGUI Image (only when 'Also create uGUI material' is on). The variant number is written into the vertices by SpriteVariantImage. Without it, uGUI cannot draw the set.");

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

        public static readonly LocText PreviewUi = new LocText("シーンにプレビューを並べる (uGUI)", "Place uGUI preview in scene",
            "Canvas を作り、全部の色違いを Image (SpriteVariantImage) で横に並べます。UI 用マテリアルがあるセットだけ。",
            "Creates a Canvas with every variant side by side as Images (SpriteVariantImage). Only for sets with a UI material.");

        public static readonly LocText Rebuild = new LocText("ビルダーで開く (作り直す)", "Open in Builder (rebuild)",
            "このセットの元画像と設定をビルダーに読み込みます。設定を変えて作り直せます。",
            "Loads this set's source images and settings into the Builder so you can change settings and rebuild.");
    }
}
