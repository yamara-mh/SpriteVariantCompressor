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
            "自動調整の考え方で、目安の画質を少し上回れそうな値をウィンドウに入れます (ビルドはしません。自動調整はオフになります)。同じ元画像で作った結果がすでにあれば、その結果 (一番悪い色違いと目安との差) から値を 1 段階調整します。",
            "Fills in values that should slightly beat the reference quality, the same way auto-tune does (does not build; auto-tune is turned off). If a result built from the same sources already exists, adjusts the values one step based on it (the worst variant vs the reference).");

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
            "ここにセットを指定すると「追加の色違い」になります。インデックス画像はベースのセットのものを共通で使い、このセットはパレットと差分タイルだけを持ちます。あとから AssetBundle などで色違いを追加で配るときに使います。指定すると、インデックスに関わる項目 (灰色) はベースと同じになり変えられません。",
            "追加の色違い 1 つあたりの容量がパレット (4 KB) + 差分タイルだけになり、とても小さくなります。ベースを作り直さずに色違いを増やせます。",
            "インデックスは追加の色違いに合わせて作られていないので、ベースに無い色や形の部分は差分タイルで補うことになり、容量が増えたり画質が下がったりします。ベースを作り直すとインデックスが変わるので、追加のセットもすべて作り直しが必要です (配布済みのものは作り直して配り直す必要があります)。画像サイズはベースと同じにしてください。",
            "Setting a set here makes this an add-on. The index image of the base set is shared, and this set only holds palettes and difference tiles. Use it to ship extra color variants later (e.g. via AssetBundles). Index-related items (grayed out) follow the base and cannot be changed.",
            "Each add-on variant costs only a palette (4 KB) plus difference tiles. You can add variants without rebuilding the base.",
            "The index was not made for the add-on variants, so colors or shapes the base lacks are covered by difference tiles, which costs size or quality. Rebuilding the base changes its index, so every add-on must be rebuilt (and redistributed). Use the same image size as the base.");

        // ------------------------------------------------------------------ 設定: 自動調整
        public static readonly LocText SectionAutoTune = new LocText("自動調整", "Auto-tune");

        public static readonly LocText AutoTune = S("設定を自動で決める", "Choose settings automatically",
            "「目安の画質 (元画像をそのまま ASTC にした場合) を、すべての色違いで少し上回る」ことを目標に、設定を自動で決めます。画像の特徴 (色の種類、明るさ・彩度・色相のばらつき、グラデーションの多さ) から上級者向けの値まで決めてビルドし、色違いごとの画質を目安と比べながら見直します。途中の試行はインデックスを目安と同じブロックの大きさで作り、最後の 1 回で、少し足りなければ差分タイルを増やし、大きく足りなければインデックスを 1 段きれいにします (十分上回っていれば 1 段小さくして容量を減らせるか試します)。オンの間は、自動で決まる項目 (灰色) は手で変えられません。",
            "画像に合った設定を手間なく選べ、どの色違いも目安より劣りにくくなります。試した設定と結果はレポートに残ります。",
            "試す回数の分だけビルドに時間がかかります (2 回目以降はキャッシュで速くなります)。目安の計測が必ず行われます。",
            "Chooses settings automatically with the goal of beating the reference quality (each original simply compressed with ASTC) for every variant. It decides even the advanced values from the image's features (number of colors, spread of lightness / saturation / hue, amount of gradients), builds, and revises while comparing each variant's quality with the reference. The intermediate trials use the same index block size as the baseline; in the last trial it adds difference tiles if slightly short, or uses a one-step finer index if far short (or tries a one-step coarser index to save size if well above). While on, the automatically chosen items (grayed out) cannot be edited.",
            "Finds settings that suit the image without effort, so no variant falls below the reference easily. The settings tried and their results are kept in the report.",
            "Building takes longer by the number of trials (later builds are faster thanks to the cache). The reference is always measured.");

        public static readonly LocText AutoTuneTrials = S("試す回数", "Trials",
            "自動調整で何回ビルドしてみるかです (1〜10、既定 3)。1 なら画像の特徴から決めた設定で 1 回だけビルドします。2 回以上なら、最後の 1 回で結果を見てインデックスや差分タイルを変えます。",
            "多いほど、より良い設定が見つかりやすくなります。",
            "多いほどビルドに時間がかかります (1 回あたり数秒)。",
            "How many builds auto-tune tries (1–10, default 3). With 1, it builds once with the settings guessed from the image's features. With 2 or more, the last trial changes the index or difference tiles based on the results.",
            "More trials are more likely to find better settings.",
            "More trials take longer (a few seconds each).");

        public static readonly LocText AutoTuneBalance = S("品質とサイズのバランス", "Quality / size balance",
            "どれくらい目安を上回れば良しとするかです。0 → 目安より 1 dB 劣ってもよい (容量優先)、0.5 → 目安より 0.25 dB 以上 (少し上回る)、1 → 目安より 1.5 dB 以上 (画質優先)。目標を満たした設定の中で一番小さいものが選ばれます。",
            "用途 (容量を削りたい / きれいさを保ちたい) に合わせて、スライダー 1 本で方針を決められます。",
            "画質優先にするほどインデックスが細かくなりやすく、容量が増えます。",
            "How far above the reference counts as good enough. 0 → may be 1 dB worse than the reference (size first), 0.5 → at least 0.25 dB better (slightly better), 1 → at least 1.5 dB better (quality first). The smallest settings that meet the target are chosen.",
            "One slider sets the direction to match your needs (save space / keep quality).",
            "Favoring quality tends to pick a finer index and more data.");

        // ------------------------------------------------------------------ 設定: 基本
        public static readonly LocText SectionBasic = new LocText("基本設定", "Basic settings");

        public static readonly LocText IndexBlock = S("インデックスの圧縮", "Index compression",
            "全部の色違いで共通に使う「どこに何色を塗るかの地図」(インデックス画像) を、スマホ向けの ASTC 形式でどれくらい強く圧縮するかです。数字は「何ピクセル四方を 16 バイトにまとめるか」です。\n4x4 … 一番きれい / 6x6 … バランス型 / 8x8 … かなり小さい / 10x10・12x12 … とても小さい\n右の HDR をオンにすると ASTC HDR で圧縮します。",
            "数字を大きくするほどデータが小さくなります (4x4 に比べて 6x6 は約 45%、8x8 は約 4 分の 1)。",
            "数字を大きくするほど、色の境目のノイズやグラデーションの縞、ぼやけが出やすくなります。HDR は普通の画像では少し粗くなります (Unity のエンコーダ)。",
            "How strongly the index image (the shared 'map' of which color goes where) is compressed with ASTC for mobile. The number is the size of the pixel square packed into 16 bytes.\n4x4 … best quality / 6x6 … balanced / 8x8 … much smaller / 10x10, 12x12 … very small\nTurn on HDR on the right to use ASTC HDR.",
            "Larger numbers make the data smaller (compared with 4x4, 6x6 is about 45% and 8x8 about a quarter).",
            "Larger numbers make noise at color edges, banding in gradients and blur more likely. HDR is slightly coarser for normal images (Unity's encoder).");

        public static readonly LocText GridSize = S("パレットの大きさ", "Palette size",
            "色違いごとに作る「色見本 (パレット)」の 1 辺のマス数です。1 色違いあたり 16 x 16 で 1 KB、32 x 32 で 4 KB、64 x 64 で 16 KB です。",
            "マスが多いほど、細かい色の違いやたくさんの色を正確に表せます。",
            "マスが多いほどデータが増え、地図の座標が細かくなるぶん圧縮のずれの影響も受けやすくなります。色の少ない画像では無駄になります。",
            "Number of cells along one side of each variant's color sample sheet (palette): 1 KB per variant at 16 x 16, 4 KB at 32 x 32, 16 KB at 64 x 64.",
            "More cells represent fine color differences and many colors more accurately.",
            "More cells use more data and make the map more sensitive to compression errors. Wasted on images with few colors.");

        public static readonly LocText Crop = S("透明な外側を切り取る", "Crop transparent border",
            "すべての色違いで完全に透明な外側の部分を切り取ってからインデックスを作ります。表示される位置はずれません。",
            "透明な余白が多い画像では、インデックスが小さくなります。",
            "インデックス画像の大きさが元画像と変わるので、Sprite の矩形やピクセル位置を元画像と同じにしたい場合に不便です。余白の少ない画像ではほとんど効果がありません。",
            "Cuts off the outer area that is fully transparent in every variant before building the index. The displayed position does not change.",
            "Makes the index smaller for images with a lot of transparent margin.",
            "The index image no longer has the same size as the sources, which is inconvenient if you need the same sprite rect or pixel positions. Little effect on images with small margins.");

        public static readonly LocText AlignVariants = S("位置ズレを確認・補正", "Check and fix misalignment",
            "色違いの絵が上下左右にずれていないか、形 (アルファ) と輪郭で調べます。ずれていれば 1 枚目に合わせて動かし、全部が入るように周りに透明な余白を足してから作ります。結果は品質レポートの「位置ズレ」に出ます。",
            "ずれたままだと、インデックスを共通にできずに差分タイルが増えたり、色が崩れたりします。合わせると小さく・きれいになります。",
            "動かした色違いは、元画像と比べて表示される位置が変わります (1 枚目に合う位置になります)。わざと位置を変えている色違いには使わないでください。追加の色違いでは調べません (ベースの 1 枚目と同じ位置に置きます)。",
            "Checks with the shape (alpha) and outlines whether a variant is shifted up, down, left or right. If so, it is moved to match the first one, and a transparent margin is added so everything fits. The result is shown as \"Alignment\" in the quality report.",
            "Shifted variants prevent sharing the index, which adds difference tiles or breaks colors. Aligning makes the set smaller and cleaner.",
            "A moved variant is displayed at a different position than its source (the position matching the first one). Don't use this for variants that are intentionally positioned differently. Add-on variants are not checked (they are placed like the base's first image).");

        public static readonly LocText Mirror = S("線対称で扱う", "Treat as mirror-symmetric",
            "左右対称・上下対称に近い画像で、インデックスを片側 (広い側) だけで作ります。表示するときは反転した 2 枚目を重ねて、もう片側を描きます。対称線 (縦か横、画素の境目) の位置は自動で探し、真ん中でなくてもかまいません。インデックスは対称線ちょうどで切り (余白なし)、ピボットを対称線に置くので、反転側はピボットを中心に反転するだけで重なりなくつながります。左右の違いが小さければパレットを左右で共通にして違う所だけ差分タイルで直し、違いが大きければ反転側にも色違いごとのパレットを持たせます (自動で選びます)。",
            "インデックスがほぼ半分になります。ほぼ対称な画像では、画質をほとんど落とさずに全体が 3〜4 割小さくなります。",
            "描画が増えます (SpriteRenderer がもう 1 つ / uGUI は三角形が倍)。陰影などで左右が少しずつ違う画像では画質が下がり、対称でない部分が多いとかえって悪くなります (自動調整では、比べて良い方を選びます)。uGUI では Image Type の Sliced / Tiled に対応しません。",
            "For images that are nearly left-right or top-bottom symmetric, builds the index for one side (the wider one) only. At display time a flipped second copy is drawn on top to show the other side. The mirror line (vertical or horizontal, on a pixel boundary) is found automatically and does not have to be centered. The index is cut exactly at the line (no margin) and the pivot is placed on the line, so the flipped side joins without overlap by just flipping around the pivot. If the sides differ only a little, both sides share the palettes and the differences are fixed with difference tiles; otherwise the flipped side gets its own palette per variant (chosen automatically).",
            "The index becomes roughly half the size. For nearly symmetric images the whole set gets 30-40% smaller with almost no quality loss.",
            "Adds drawing (one more SpriteRenderer / twice the triangles in uGUI). Images whose sides differ slightly everywhere (shading etc.) lose quality, and images with many asymmetric parts can get worse (auto-tune compares and keeps the better one). uGUI does not support the Sliced / Tiled image types.");

        public static readonly LocText DiceBlockSize = S("インデックスを詰める (ダイシング)", "Pack the index (dicing)",
            "インデックスを高さがこの大きさの帯に分け、どの色違いでも透明な部分を除いて 1 枚の画像に詰めます (各区間の周りに 1px ののりしろ付き)。描くときは区間ごとの四角形で元の位置に並べるので、大きさ・ピボットは元の画像と同じです。\n自動 … 「詰めない」と各大きさを試し、インデックス + Sprite の容量と描く画素数が一番小さいものを選びます (速いので普段はこれで十分です)。\n描く画素数 (GPU の負荷) は、詰めなくても同じように減ります (透明な所を描かないメッシュを作るため)。",
            "透明な部分が多い画像 (細長い・穴の多い形など) ほど、インデックス (容量・メモリ) が小さくなります。",
            "大きさを指定すると、透明な部分が少ない画像ではのりしろの分だけかえって大きくなることがあります。頂点が増えます (区間 1 つに 4 つ)。uGUI では Use Sprite Mesh が自動でオンになります。",
            "Splits the index into bands of this height and packs only the parts that are not transparent in any variant into one image (with a 1px border around each span). At draw time each span is placed back as a quad, so the size and pivot are the same as the original.\nAuto … tries 'don't pack' and each size and picks the one with the smallest index + sprite size and drawn pixels (fast; usually enough).\nThe number of pixels drawn (GPU cost) goes down the same way without packing (a mesh that skips transparent areas is made anyway).",
            "The more transparent area (long thin shapes, shapes with holes), the smaller the index (size and memory).",
            "With a fixed size, images with little transparency can get larger because of the borders. Adds vertices (4 per span). In uGUI, Use Sprite Mesh is turned on automatically.");

        public static readonly LocText ReuseBlocks = S("同じブロックを使い回す", "Reuse identical blocks",
            "詰めるときに、帯の高さと同じ大きさの正方形のブロックごとに、全部の色違いで同じ絵 (下の許容誤差以内) のブロック (左右・上下の反転、90° 回転したものを含む。周り 1px も同じもの) が前にあれば、インデックスに入れずに前のブロックを向きを変えて使います。ベタ塗り・繰り返し模様・対称な部分の多い画像ほど小さくなります。線対称では、対称線からブロックを並べます。",
            "インデックス (容量・メモリ) が小さくなります。描く負荷は変わりません。",
            "許容誤差の分だけ色が変わることがあります。使い回すブロック 1 つにつき四角形が 1 つ増えます (約 172 B)。得にならないときは使い回しません。",
            "When packing, for each square block (as tall as a band), if an earlier block is the same picture in every variant (within the tolerance below; including left-right / up-down flips and 90° rotations, and the 1px around it), the earlier block is reused in that orientation instead of storing it again. Images with flat fills, repeated patterns or symmetric parts get smaller. With mirroring, blocks are laid out from the mirror line.",
            "The index (size and memory) gets smaller. Drawing cost is unchanged.",
            "Colors can shift by up to the tolerance. Each reused block adds a quad (about 172 B); blocks are only reused when it pays off.");

        public static readonly LocText ShrinkSimpleAreas = S("単純な箇所を縮小記録", "Shrink simple areas",
            "詰めるときに、帯の区間を幅 4 の倍数ごとに、横・縦・縦横を 1/2 や 1/4 に縮小してから描くときに引き伸ばしても (シェーダーのバイリニア) 「縮小の許容誤差」以内に収まるかを全色違いで調べ、収まる所を縮小してインデックスに入れます。ベタ塗りやなだらかなグラデーションの多い画像ほど小さくなります。",
            "インデックス (容量・メモリ) が小さくなります。描く負荷は変わりません (読み込むテクセルの数は同じ)。",
            "縮小した所は少しぼやけます (許容誤差の範囲で)。区間が分かれると四角形が増えます (得なときだけ分けます)。補間しない (Point)・詰めない・Full Rect では使えません。",
            "When packing, each span of a band is checked in chunks (width a multiple of 4): if shrinking it to 1/2 or 1/4 horizontally, vertically or both and stretching it back when drawing (the shader's bilinear) stays within the shrink tolerance for every variant, it is stored shrunk in the index. Images with many flat fills or smooth gradients get smaller.",
            "The index (size and memory) gets smaller. Drawing cost is unchanged (same number of texel reads).",
            "Shrunk areas blur a little (within the tolerance). Splitting spans adds quads (only when it pays off). Not available with Point filtering, without packing, or with Full Rect.");

        public static readonly LocText SevereRatio = new LocText("色の差が激しい画素の許容割合 (%)", "Allowed share of strongly differing pixels (%)",
            "許容誤差 (平均) とは別に、色の差が激しい画素 (どれかの色違いのどれかのチャンネルで 255 の 10 % を超えて違う画素) の割合がこれ以下のときだけ使います。平均では目立たない、細い線や小さな模様の違いを見逃さないためです。",
            "Besides the (average) tolerance, this is only used when the share of strongly differing pixels (any channel of any variant off by more than 10 % of 255) is at most this. It catches thin lines and small marks that an average would hide.");

        public static readonly LocText ShrinkTolerance = new LocText("縮小の許容誤差 (%)", "Shrink tolerance (%)",
            "縮小して引き伸ばしたときの誤差の上限です (全色違いの乗算済み RGBA の 2 乗平均の平方根、255 に対する %)。大きくすると小さくなり、ぼやけやすくなります。",
            "Upper limit of the error after shrinking and stretching back (root mean square of premultiplied RGBA over all variants, % of 255). Larger values make the set smaller and blurrier.");

        public static readonly LocText ReuseTolerance = new LocText("使い回しの許容誤差 (%)", "Reuse tolerance (%)",
            "同じ絵とみなす差の上限です。全部の色違い・全部の画素 (周り 1px も) の色の差 (乗算済み RGBA。透明な所の色は数えない) の 2 乗平均の平方根が、255 に対してこれ以内なら使い回します。平均・縮小した絵で候補を絞ってから全画素で比べます。0 なら完全に同じものだけ。",
            "The largest difference treated as the same picture: a block is reused if the root mean square of the color difference (premultiplied RGBA, so colors of transparent pixels don't count) over every pixel (including the 1px around it) of every variant is at most this, relative to 255. Candidates are narrowed with the average and a shrunk picture before comparing every pixel. 0 means identical only.");

        public static readonly LocText NoVariants = S("色違いを作る予定がない", "No color variants planned",
            "色違い画像が 1 枚だけで、今後も色違いを作る予定がないときに使います。パレットを使わず、元画像の色をそのまま (インデックスの形式で) 圧縮して素直に描きます。線対称・ダイシングと一緒に使えます。",
            "パレットの分だけ小さくなり、色の再現も元画像を直接圧縮したのと同じになります。線対称・ダイシング・透明な外側の切り取りで、普通の Sprite より小さくできます。",
            "あとから色違いを足せません (追加の色違いのベースにもできません)。作り直しが必要です。",
            "Use when there is only one image and no color variants are planned. No palette is used: the original's colors are compressed as is (in the index format) and drawn directly. Works with mirroring and dicing.",
            "Saves the palette, and colors match compressing the original directly. With mirroring, dicing and cropping it can be smaller than a normal sprite.",
            "Color variants cannot be added later (it cannot be a base for add-ons either); it has to be rebuilt.");

        public static readonly LocText Quality = S("ASTC 圧縮の丁寧さ", "ASTC encoding effort",
            "圧縮するときにどれだけ時間をかけて丁寧に作るかです (0〜100)。データの大きさは変わりません。",
            "大きいほど、同じ大きさのままきれいになります。",
            "大きいほどビルドに時間がかかります。大量に試すときだけ 50 くらいに下げると速くなります。",
            "How much time the encoder spends to get a good result (0–100). The data size does not change.",
            "Higher gives better quality at the same size.",
            "Higher builds take longer. Lower it to around 50 only when building many sets for testing.");

        public static readonly LocText SectionSprite = new LocText("描画用の Sprite (インポート設定)", "Drawing sprite (import settings)");

        public static readonly LocText FilterMode = new LocText("フィルターモード", "Filter mode",
            "バイリニア … 近くの 4 画素を混ぜてなめらかに描く (普通の画像と同じ) / ポイント … 一番近い 1 画素をそのまま描く (ドット絵向け。読み込みも 4 分の 1)。作り直すとすぐに反映されます。",
            "Bilinear … blends the 4 nearest pixels (like a normal image) / Point … draws the nearest pixel as is (for pixel art; a quarter of the reads). Applied on rebuild.");

        public static readonly LocText PixelsPerUnit = new LocText("Pixels Per Unit を指定", "Set Pixels Per Unit",
            "オフなら先頭の元画像の Sprite と同じ値を使います。編集用の画像で取り込んだ値があればそちらが優先です。",
            "If off, the first source sprite's value is used. A value imported from the edit image takes precedence.");

        public static readonly LocText Pivot = new LocText("ピボット", "Pivot",
            "元画像の範囲での位置です。線対称では、対称線の方向はいつも対称線に置きます。編集用の画像で取り込んだ値があればそちらが優先です。",
            "Position within the source image. With mirroring, the mirror direction is always on the mirror line. A value imported from the edit image takes precedence.");

        public static readonly LocText GeneratePhysicsShape = new LocText("Physics Shape を作る", "Generate Physics Shape",
            "先頭の元画像の Sprite の Physics Shape (無ければ全色違いのアルファから作った輪郭) を付けます。編集用の画像で取り込んだ形はオフでも残ります。",
            "Adds the first source sprite's physics shape (or an outline made from every variant's alpha). A shape imported from the edit image is kept even when off.");

        public static readonly LocText MeshType = new LocText("メッシュの形", "Mesh type",
            "Tight … 帯ごとの区間の四角形で、透明な所をなるべく描かない (GPU の負荷が下がる) / Full Rect … 四角形 1 枚 (インデックスは詰めない。uGUI の Sliced などに)。",
            "Tight … one quad per span of each band, skipping transparent areas (lower GPU cost) / Full Rect … a single quad (the index is not packed; for uGUI Sliced and the like).");

        public static readonly LocText Hdr = new LocText("HDR", "HDR", "ASTC HDR で圧縮します。", "Compress with ASTC HDR.");

        public static readonly LocText GenerateUiMaterial = S("uGUI 用マテリアルも作る", "Also create uGUI material",
            "uGUI (Image / SpriteVariantImage) で描くためのマテリアルを作ります。uGUI で使うなら必要です (オフだと uGUI では描けません)。",
            "Mask / RectMask2D で切り抜けるようになり、同じセットなら色違いが混ざっても 1 回の描画にまとまります。",
            "マテリアルが 1 つ増えます (約 690 B、実行時約 2.3 KB)。SpriteRenderer だけで使うなら不要です。",
            "Creates a material for drawing with uGUI (Image / SpriteVariantImage). Required for uGUI (uGUI cannot draw the set without it).",
            "Mask / RectMask2D clipping works, and variants of the same set are drawn in one batch.",
            "Adds one material (about 690 B, about 2.3 KB at runtime). Not needed if you only use SpriteRenderer.");

        public static readonly LocText VariantMaterials = S("色違いごとのマテリアルを作っておく", "Create a material per variant",
            "SpriteRenderer で色違い (線対称では反転側も) を切り替えるマテリアルを、色違いの数だけ .svcset に作っておきます。オフなら、表示した色違いの分だけ実行時に作ります (保存しません)。",
            "実行時にマテリアルを作らないので、初めて表示するときの処理 (マテリアルの複製) がありません。マテリアルをアセットとして参照・確認できます。",
            "マテリアルが色違いの数 (線対称なら 2 倍) − 1 だけ増え、1 つ約 560 B、実行時は全部読み込むので 1 つ約 2.3 KB です。",
            "Stores a SpriteRenderer material for each variant (and each mirrored side) in the .svcset. If off, materials are created at runtime only for the variants shown (not saved).",
            "No materials are created at runtime, so there is no copying when a variant is first shown. The materials can be referenced and inspected as assets.",
            "Adds one material per variant (twice as many when mirrored) minus one, about 560 B each; all are loaded at runtime, about 2.3 KB each.");

        // ------------------------------------------------------------------ 設定: 差分タイル
        public static readonly LocText SectionDifference = new LocText("差分タイル (色違いごとに異なる部分)", "Difference tiles (parts that differ per variant)");

        public static readonly LocText VariantBlocks = S("色違いごとのブロックを持つ", "Per-variant blocks",
            "表情差分のように、ある色違いだけ絵が大きく違うブロックは、共通のブロックとは別に、その色違い専用のインデックスのブロックを持ちます。ほかの色違いはそのブロックを使わず、その色違いは共通のブロックを使いません (描くときに Sprite の四角形を色違いで出し分けます。割り当て表は要りません)。",
            "差分タイルを使わずにすむ所が増えます (差分タイルが無ければ、描くときの差分タイルの読み込みも無くなります)。違う所の画質が上がることがあります。",
            "その色違いの分だけインデックスと四角形が増えます。パレットに無い色は出せないので、ほかで使わない色の所には差分タイルが残ります。詰めないとき・線対称・色違いが 20 を超えるときは使えません。",
            "Like facial-expression variants, a block where one variant's picture differs a lot gets an index block just for that variant, separate from the shared block. Other variants skip it and that variant skips the shared block (the sprite's quads are shown per variant; no lookup table).",
            "Fewer difference tiles are needed (with none, drawing no longer reads difference tiles). The differing areas may look better.",
            "The index and quads grow by that variant's blocks. Colors missing from the palette can't be shown, so difference tiles remain for colors used nowhere else. Not available without packing, when mirrored, or with more than 20 variants.");

        public static readonly LocText DetectDifferences = S("差分を見つけて別に保存", "Detect and store differences",
            "「赤にだけあるマーク」のように、ある色違いにしか無い部分を自動で見つけ、小さなタイルに切り出して元の画像のまま別に保存します。",
            "色違いごとに形や模様が違う部分も、正確に表示されます。",
            "タイルの分だけデータが少し増えます。オフにすると、その部分が他の色違いにうっすら写ったり、色が崩れたりすることがあります。",
            "Finds parts that exist in only one variant (like a mark only on the red one), cuts them into small tiles and stores them separately as they are.",
            "Parts whose shape or pattern differs per variant are shown accurately.",
            "The tiles add a little data. If off, such parts may faintly show up on other variants or lose their colors.");

        public static readonly LocText OverlayBlock = S("差分タイルの圧縮", "Difference tile compression",
            "差分タイルを ASTC でどれくらい強く圧縮するかです。右の HDR をオンにすると ASTC HDR で圧縮します。",
            "数字を大きくするほど、差分タイルのデータが小さくなります。",
            "数字を大きくするほど、差分タイルの細かい模様が崩れやすくなります。タイルの大きさがブロックの大きさで割り切れないと、タイルの境目が少し崩れます。",
            "How strongly the difference tiles are compressed with ASTC. Turn on HDR on the right to use ASTC HDR.",
            "Larger numbers make the difference tiles smaller.",
            "Larger numbers break fine detail in the tiles more easily. If the tile size is not a multiple of the block size, tile edges degrade slightly.");

        public static readonly LocText OverlayTileSize = S("差分タイルの大きさ (ピクセル)", "Difference tile size (pixels)",
            "差分を切り出すタイル 1 枚の 1 辺のピクセル数です (4〜64)。1 セットで使えるタイルは最大 255 枚です。",
            "小さくすると、差分の周りの無駄な部分が減り、データが小さくなります。大きくすると、広い差分も 255 枚に収まりやすくなります。",
            "小さすぎると 255 枚を超えやすくなり、超えた分は差分タイルになりません。大きすぎると無駄な部分が増えます。",
            "Pixels along one side of each tile used to cut out differences (4–64). Up to 255 tiles can be used per set.",
            "Smaller wastes less space around the differences. Larger fits wide differences into 255 tiles more easily.",
            "Too small easily exceeds 255 tiles, and the excess is not stored as tiles. Too large wastes space.");

        public static readonly LocText AlignTileSize = new LocText("ブロックの倍数に合わせる", "Match block size",
            "タイルの大きさを、選んでいる ASTC のブロックの大きさのいちばん近い倍数にします。",
            "Rounds the tile size to the nearest multiple of the selected ASTC block size.");

        public static readonly LocText DifferenceTuning = new LocText("差分の見つけ方の細かい調整 (通常は変更不要)", "How differences are found: fine-tuning (normally leave as is)");

        public static readonly LocText DifferenceTuningHelp = new LocText(
            "色違いどうしを比べて、ほかの色違いから予想した色と大きく違う部分 (ある色違いにだけある模様など) を探し、差分タイルにします。\nタイルが上限 (255 枚) を超えるときは、違う画素の割合が高いタイルを最優先し、次に明るさの差が大きいタイルを優先します。半透明の画素は軽く数えます。\n色の境目のノイズは、差分タイルではなく「パレットとインデックスの見直し」(上級者向け) で減らしています。",
            "Compares the variants and turns parts that differ a lot from the color predicted from the other variants (such as a pattern only one variant has) into difference tiles.\nIf there are more than 255 tiles, tiles with a higher share of differing pixels win first, then tiles with a larger brightness difference. Semi-transparent pixels count less.\nNoise at color edges is reduced by 'palette / index refinement' (Advanced) rather than by difference tiles.");

        public static readonly LocText DifferenceThreshold = S("違いとみなす色の差", "Difference threshold",
            "ほかの色違いから「この画素はこの色のはず」と予想し、本当の色との差がこの値より大きい画素を「この色違いにだけある部分」とみなします (0.3 = 色の差 30%)。",
            "小さくすると、うすい違いも差分タイルで正確に残せます。大きくすると、タイルが減ってデータが小さくなります。",
            "小さくするとタイルが増えてデータが増えます。大きくすると、うすい違いが他の色違いに混ざって見えることがあります。",
            "For each pixel, the color is predicted from the other variants. If the real color differs from the prediction by more than this, the pixel counts as 'only in this variant' (0.3 = a 30% color difference).",
            "Smaller keeps faint differences accurate in tiles. Larger means fewer tiles and smaller data.",
            "Smaller adds tiles and data. Larger may let faint differences bleed into other variants.", true);

        public static readonly LocText DifferenceMinPixels = S("小さな差を無視 (px)", "Ignore small clusters (px)",
            "「違う」とされた画素がつながったかたまりのうち、この数より小さいものはノイズとみなして無視します。",
            "大きくすると、圧縮のノイズのような小さな点がタイルにならず、データが減ります。",
            "大きくしすぎると、本当に必要な小さな模様 (ボタンやマークなど) も無視されます。",
            "Connected groups of differing pixels smaller than this are treated as noise and ignored.",
            "Larger keeps tiny dots (like compression noise) from becoming tiles, saving data.",
            "Too large also ignores small details you need (buttons, marks, …).", true);

        public static readonly LocText DifferenceDilate = S("差の周りの余白 (px)", "Margin around clusters (px)",
            "見つけたかたまりを、この幅だけ外へ広げてからタイルにします。",
            "ふちのにじみ (アンチエイリアス) までタイルに入り、境目がきれいになります。",
            "大きくするとタイルが増えてデータが増えます。",
            "Each found cluster is grown outward by this many pixels before cutting tiles.",
            "Soft (anti-aliased) edges are included, so the boundary looks clean.",
            "Larger adds tiles and data.", true);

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

        // ------------------------------------------------------------------ 設定: 上級者向け
        public static readonly LocText SectionAdvanced = new LocText("上級者向け (通常は変更不要)", "Advanced (normally leave as is)");

        public static readonly LocText Smoothness = S("地図のなめらかさ", "Map smoothness",
            "インデックス (地図) の隣どうしの座標を、どれくらいそろえるかです。",
            "大きくすると、ASTC 圧縮で地図が崩れにくくなります。",
            "大きくしすぎると、細かい色の違いがぼやけます。", "How strongly neighboring coordinates in the index (map) are pulled together.",
            "Larger makes the map more resistant to ASTC damage.", "Too large blurs fine color differences.", true);

        public static readonly LocText SmoothIterations = S("なめらかにする回数", "Smoothing iterations",
            "なめらかにする計算を何回くり返すかです。",
            "多いほど、なめらかさがしっかり行き渡ります。",
            "多いほど時間がかかります。", "How many times the smoothing step is repeated.",
            "More spreads the smoothing more thoroughly.", "More takes longer.", true);

        public static readonly LocText IndexBlockSearch = S("インデックスを丁寧に圧縮", "Careful index compression",
            "インデックスを少しずつ変えて何通りか圧縮し、ASTC のブロックごとに元の色に一番近くなるものを選んで組み合わせます。",
            "グラデーションの縞や色の境目のノイズが減ります。データの大きさは変わりません。",
            "ビルドが約 2 秒延びます。",
            "Compresses the index several times with slight variations and, for each ASTC block, keeps the one whose colors are closest to the original.",
            "Reduces banding in gradients and noise at color edges. Data size is unchanged.",
            "Adds about 2 s to the build.", true);

        public static readonly LocText IndexSnap = S("境目の座標をそろえる", "Snap coordinates at edges",
            "「インデックスを丁寧に圧縮」の候補に、各画素の座標を「同じブロック内で ASTC が実際に出せる座標」のうち色が一番近いものへ寄せた入力を加えます。",
            "色違いで明暗が大きく違う境目で、中途半端な座標が別の色を拾うノイズが減ります。",
            "ビルドが少し延びます。",
            "Adds a candidate to careful index compression where each pixel is moved to the coordinate, among those ASTC actually produces in the same block, whose colors are closest.",
            "Reduces noise where a half-way coordinate picks up an unrelated color at edges whose brightness differs a lot between variants.",
            "Builds take slightly longer.", true);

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
            "全部の色違いで共通に使う「どこにパレットのどの色を塗るか」の地図を、元の大きさで描く Sprite です (.svcset のサブアセット)。\n" +
            "Physics Shape は先頭の元画像の Sprite のものを使います。直したいときは、.svcset のインスペクタで編集用の画像を書き出して Sprite Editor で直し、取り込んでください。",
            "A sprite that draws the shared 'map' (which palette color goes where) at the original size (a sub-asset of the .svcset).\n" +
            "Its Physics Shape comes from the first source sprite. To change it, export the edit image from the .svcset inspector, fix it in the Sprite Editor, and import it.");

        public static readonly LocText EditImage = new LocText("Physics Shape", "Physics Shape",
            "Sprite の Physics Shape・ピボットの出どころ。ビルドでは先頭の元画像の Sprite の Physics Shape を使います (無ければ元画像の形から自動)。編集用の画像から取り込んだものは、作り直しても残ります。",
            "Where the sprite's Physics Shape / pivot come from. Builds use the first source sprite's Physics Shape (or one made from the sources' alpha). Values imported from the edit image are kept when rebuilding.");

        public static readonly LocText EditImageExport = new LocText("編集用の画像を書き出す", "Export edit image",
            "1 色目を描いた普通の Sprite 画像 (<名前>_Edit.png) を書き出します。元画像が無くても書き出せます。今の Physics Shape とピボットが設定されているので、Sprite Editor で直してから「取り込む」を押してください。線対称のセットは反転側も含めた全体を書き出します (対称線の方向のピボットは対称線から動かせません)。",
            "Exports a normal sprite image of the first variant (<name>_Edit.png), even if the sources are gone. It has the current Physics Shape and pivot; fix them in the Sprite Editor and press Import. Mirrored sets export the whole image including the flipped side (the pivot cannot move off the mirror line along that axis).");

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
            "SpriteRenderer 用のマテリアルです (全部の色違いで共通。色違いは Renderer Shader User Value か、実行時に作るマテリアルで選びます)。", "SpriteRenderer material (shared by every variant; the variant is selected with the Renderer Shader User Value or a material created at runtime).");

        public static readonly LocText SetVariantMaterials = new LocText("色違いごとのマテリアル", "Per-variant materials",
            "「色違いごとのマテリアルを作っておく」で作った、段 (色違い。線対称では 2k = そのまま側、2k+1 = 反転側) ごとのマテリアルです。0 番は Sprite 用マテリアルと同じです。",
            "Materials per row (variant; when mirrored 2k = as-is side, 2k+1 = flipped side) created by \"Create a material per variant\". Entry 0 is the sprite material.");

        public static readonly LocText SetUiMaterial = new LocText("UI 用マテリアル", "UI material",
            "uGUI の Image 用のマテリアルです (「uGUI 用マテリアルも作る」をオンにしたときだけ)。色違いの番号は SpriteVariantImage が頂点に書き込みます。無ければ uGUI では描けません。",
            "Material for uGUI Image (only when 'Also create uGUI material' is on). The variant number is written into the vertices by SpriteVariantImage. Without it, uGUI cannot draw the set.");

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

        public static readonly LocText PreviewUi = new LocText("シーンにプレビューを並べる (uGUI)", "Place uGUI preview in scene",
            "Canvas を作り、全部の色違いを Image (SpriteVariantImage) で横に並べます。UI 用マテリアルがあるセットだけ。",
            "Creates a Canvas with every variant side by side as Images (SpriteVariantImage). Only for sets with a UI material.");

        public static readonly LocText Rebuild = new LocText("ビルダーで開く (作り直す)", "Open in Builder (rebuild)",
            "このセットの元画像と設定をビルダーに読み込みます。設定を変えて作り直せます。",
            "Loads this set's source images and settings into the Builder so you can change settings and rebuild.");
    }
}
