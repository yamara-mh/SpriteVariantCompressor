namespace SpriteVariantCompressor.Editor
{
    /// <summary>設定の画面・インスペクタ・まとめて作るウィンドウで使う文言 (日英)。ツールチップは中学生でも分かる説明を目指す。</summary>
    public static class SVCTexts
    {
        const string NoTouchJa = "\n\n※ 通常は変更不要です。";
        const string NoTouchEn = "\n\nNote: you normally don't need to change this.";

        // ------------------------------------------------------------------ ウィンドウ全般
        public static readonly LocText WindowIntro = new LocText(
            "形が同じで、色や一部分だけが違う画像 (色違い) をまとめて、小さなデータに変換します。",
            "Combines images that share the same shape but differ in colors or in small parts (color variants) into a much smaller set of data.");

        public static readonly LocText Sources = new LocText("画像をドロップして追加", "Drop images to add",
            "変換したい画像を並べます。Project ウィンドウから、まとめてドロップできます。\n色違いにする画像は、同じ大きさ (縦横のピクセル数) にしてください。並び順がそのまま色違いの番号 (0, 1, 2…) になります。別々の絵を入れるときは「サブアセットの正規表現」で分けます (絵どうしは違う大きさで構いません)。",
            "The images to convert. Drop several at once from the Project window.\nColor variants must share the same size (width and height in pixels); their order becomes the variant number (0, 1, 2…). To hold separate pictures, split them with \"Sub-asset regex\" (those may differ in size).");

        public static readonly LocText Build = new LocText("ビルド", "Build",
            "変換を実行します。数秒〜数十秒かかります。", "Runs the conversion. Takes a few seconds to a few tens of seconds.");

        public static readonly LocText AiRetouch = new LocText("ビルドの前に AI に手直しさせる", "Let AI retouch before building",
            "「ビルド」を押すと、この PC の AI のコマンド (Claude Code・Codex・GitHub Copilot・Antigravity など。下で選ぶ) に元画像を見せ、汚れを消す・途切れた線をつなぐ・小さなサインをはっきりさせるなどの手直しと、圧縮で崩れるので拡大記録する箇所を決めさせてから、変換します。元画像のファイルは変えません。\n元画像は AI のサービスに送られます。社外に出せない画像では、使ってよいか確かめてください。\n定額プランのログインで動き、API キーは使いません。プランの使用量は減ります。同じ画像なら、頼むのは 1 回だけです。\n一括ビルド・自動調整・エージェント用 API では動きません (決まった手直しは効きます)。",
            "Build first shows the source images to an AI command on this PC (Claude Code, Codex, GitHub Copilot, Antigravity or another, chosen below), which decides retouches such as erasing specks, joining broken lines and strengthening small signatures, and picks spots broken by compression to magnify. Source files are untouched.\nThe images are sent to the AI service. Check that you may do so for confidential images.\nIt uses your plan's sign-in, not an API key, and counts toward your plan's usage. The same images are only sent once.\nBatch builds, auto-tune and the agent API don't ask the AI (retouches already decided still apply).");

        public static readonly LocText AiRetouchAgain = new LocText("次のビルドで頼み直す", "Ask again on next build",
            "AI が入れた手直しを、次のビルドで入れ替えます。ほかの手直しは残ります。", "Replaces the AI's retouches on the next build. Other retouches are kept.");

        public static readonly LocText AiService = new LocText("AI サービス", "AI service",
            "手直しを頼む AI です。この PC に入っているコマンドを自動で探して使います。どれも、絵を読むだけの設定で動かします。\nデスクトップアプリやエディタの拡張だけでは動かないことがあります (コマンド版が要ります)。\nこの PC の全セットで共通です。",
            "The AI asked to retouch. Its command is found automatically on this PC and only allowed to read the pictures.\nThe desktop app or editor extension alone may not be enough (the command-line version is needed).\nShared by all sets on this PC.");

        public static readonly LocText AiModel = new LocText("AI のモデル", "AI model",
            "選んだ AI サービスに渡すモデル名です (Claude Code なら opus・sonnet など)。空欄なら、そのサービスの既定です。サービスごとに覚え、この PC の全セットで共通です。", "Model name for the chosen service (opus or sonnet for Claude Code, for example). Empty = its default. Remembered per service and shared by all sets on this PC.");

        public static readonly LocText AiCommand = new LocText("AI のコマンド", "AI command",
            "一覧に無い AI を使うときのコマンドです。指示を標準入力で受け取り、答えの JSON を標準出力か {answer} のファイルに書くものを入れます。\n例: my-ai --read-only -o \"{answer}\" -\n絵のあるフォルダで実行します。この PC の全セットで共通です。",
            "Command for an AI not in the list. It reads the instructions from stdin and writes the JSON answer to stdout or the {answer} file.\nExample: my-ai --read-only -o \"{answer}\" -\nRuns in the folder holding the pictures. Shared by all sets on this PC.");

        public static readonly LocText ResetDefaults = new LocText("既定値に戻す", "Reset to defaults",
            "固定した項目を除く、すべての設定を最初の値に戻します。", "Resets every setting except the locked ones to its default value.");

        public static readonly LocText SuggestSettings = new LocText("画像の特徴から値を設定", "Set values from image features",
            "ビルドせずに、画像の特徴・最低限と目標の画質・オリジナル維持度から各種の値を決めて設定に入れます (自動調整の最初の設定と同じ)。決めた値でそのまま作れるよう、自動調整はオフにします。",
            "Without building, sets the values from the image's features, the minimum and goal quality and original fidelity (the same as auto-tune's starting point). Auto-tune is turned off so you can build with these values as they are.");

        public static readonly LocText Help = new LocText("ヘルプ", "Help",
            "困っていることを選ぶと、それに効く項目を 1 つずつ尋ねます。「はい」で設定、「スキップ」で次へ、「やめる」で終わります (それまでに「はい」にした分は残ります)。もっと変えたいときは、同じものをもう一度選んでください。",
            "Pick a problem to be asked one by one about the settings that help with it. Yes applies it, Skip moves on, Stop ends (what you accepted is kept). Pick the same entry again to go further.");

        public static readonly LocText RecommendQuality = new LocText("1 つずつ確認しながら設定", "Confirm one by one",
            "画像の特徴・今の設定・前のビルドの結果から、画質を上げられそうな項目を 1 つずつ尋ねます。「はい」で設定、「スキップ」で次へ、「やめる」で終わります (それまでに「はい」にした分は残ります)。容量が増えない項目を先に尋ねます。",
            "Asks one by one about settings that could improve quality, from the image's features, the current settings and the last build. Yes applies it, Skip moves on, Stop ends (what you accepted is kept). Settings that don't increase size come first.");

        public static readonly LocText RecommendSize = new LocText("1 つずつ確認しながら設定", "Confirm one by one",
            "画像の特徴・今の設定・前のビルドの結果から、容量を減らせそうな項目を 1 つずつ尋ねます。「はい」で設定、「スキップ」で次へ、「やめる」で終わります (それまでに「はい」にした分は残ります)。画質が下がらない項目を先に尋ねます。",
            "Asks one by one about settings that could reduce size, from the image's features, the current settings and the last build. Yes applies it, Skip moves on, Stop ends (what you accepted is kept). Settings that don't lower quality come first.");

        public static readonly LocText Downscale = S("縮小率", "Downscale",
            "元画像をこの大きさに縮小してから作ります (0.1〜1。1 = 縮小しない)。表示の大きさが変わらないよう、Pixels Per Unit も同じ割合で小さくします。拡大記録のブロックは元の解像度の画像から作るので、細かい箇所は拡大記録で取り戻せます。追加の色違いではベースと同じです。\n自動調整では、単純描画のセットは 1 にします (同じ配布サイズなら、縮小せず RDO で減らす方が細部が残るため)。実行時のメモリを減らしたいときは、この項目を固定してください。",
            "全体の画素数が縮小率の 2 乗に減り、インデックスが大きく小さくなります。",
            "全体がぼやけます (拡大記録した箇所を除く)。品質レポートは、元画像の大きさで描いて元画像と比べます。目安の画質も、元画像を同じやり方・同じ縮小率で縮小して ASTC にしたものを、元の大きさに引き伸ばして比べます (容量の目安は、縮小しない元画像のものです)。",
            "Downscales the sources to this size before building (0.1-1; 1 = no downscaling). Pixels Per Unit is scaled by the same ratio so the display size doesn't change. Magnified blocks are made from the original-resolution image, so magnify recording restores fine detail. Additional variants use the base's setting.",
            "The pixel count drops by the square of the ratio, so the index gets much smaller.",
            "Everything gets softer (except magnified areas). The quality report draws at the original size and compares with the original. The reference is likewise the source downscaled the same way and ratio, compressed to ASTC, and stretched back to the original size (the reference size, however, is that of the full-size source).");

        public static readonly LocText DownscaleMethod = S("縮小のしかた", "Downscale method",
            "縮小率が 1 未満のときの縮小のしかたです。復元に合わせて強調 (既定) = 描くときにバイリニアで引き伸ばすとぼける輪郭・細い線を、その分だけ先に強調して縮小する (引き伸ばしたときに元に一番近い)。織り目など細かい模様は、薄くにじまないように明暗差も補います。色違いなしのセットでは、まわりが単純な箇所の細い輪郭線も、消えないように濃さを補います。エリア平均法 = 覆う範囲の平均 (やわらかい)、Lanczos = くっきり (線・文字)、最近傍 = 色を混ぜない (ドット絵)。自動調整では画像の特徴から決めます。",
            "絵に合ったものを選ぶと、縮小してもぼやけ・にじみが目立ちにくくなります。",
            "合わないものを選ぶと、ギザギザ (最近傍) などが出ます。復元に合わせて強調・Lanczos は、大きく拡大して表示すると輪郭に薄い縁取りが見えることがあります。",
            "How sources are downscaled when Downscale is below 1. Emphasize for restoring (default) = pre-sharpens outlines and thin lines by the amount bilinear stretching will blur them, so the stretched result is closest to the original; the contrast of fine patterns such as weave is also restored so they do not fade. In sets without variants, thin outlines in plain surroundings are strengthened too so they do not vanish. Area average = average of the covered area (soft); Lanczos = sharp (lines, text); Nearest = no color blending (pixel art). Auto-tune picks it from the image's features.",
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
            "ここにセットを指定すると「追加の色違い」になります。インデックス画像はベースのセットのものを共通で使い、このセットはパレットだけ (ベースがカラーシフトなら、カラーシフト区画だけ) を持ちます。あとから AssetBundle などで色違いを追加で配るときに使います。指定すると、インデックスに関わる項目 (灰色) はベースと同じになり変えられません。",
            "追加の色違い 1 つあたりの容量がパレット (32 x 32・ASTC 4x4 で 1 KB) だけになり、とても小さくなります。ベースを作り直さずに色違いを増やせます。",
            "カラーシフトでは専用のブロックを持てないので、ベースと模様や形の違う箇所は崩れます (レポートに、カラーシフト区画で表しきれない箇所の割合が出ます)。インデックスは追加の色違いに合わせて作られていないので、ベースに無い色や形の部分はうまく再現できず、画質が下がります。ベースを作り直すとインデックスが変わるので、追加のセットもすべて作り直しが必要です (配布済みのものは作り直して配り直す必要があります)。画像サイズはベースと同じにしてください。",
            "Setting a set here makes this an add-on. The index image of the base set is shared, and this set only holds palettes (or, if the base uses Color Shift, only the color shift grid). Use it to ship extra color variants later (e.g. via AssetBundles). Index-related items (grayed out) follow the base and cannot be changed.",
            "Each add-on variant costs only a palette (1 KB at 32 x 32 with ASTC 4x4). You can add variants without rebuilding the base.",
            "With Color Shift an add-on can't have its own blocks, so places whose pattern or shape differs from the base break (the report shows how much the grid could not express). The index was not made for the add-on variants, so colors or shapes the base lacks are reproduced poorly, which costs quality. Rebuilding the base changes its index, so every add-on must be rebuilt (and redistributed). Use the same image size as the base.");

        // ------------------------------------------------------------------ 設定: 自動調整
        public static readonly LocText AutoTune = S("設定を自動で決める", "Choose settings automatically",
            "「最低限の画質」「目標の画質」(元画像をそのまま ASTC にした目安の画質との差) を満たす中で一番小さくなるように、設定を自動で決めます。画像の特徴 (色の種類、明るさ・彩度・色相のばらつき、グラデーションの多さ) から詳細の値まで決めてビルドし、色違いごとの画質を目安と比べながら見直します。途中の試行はインデックスを目安と同じブロックの大きさで作り、最後の 1 回で、少し足りなければパレットを大きくし、大きく足りなければインデックスを 1 段きれいにします (十分上回っていれば 1 段小さくして容量を減らせるか試します)。カラーシフトでは、パレットの代わりに「カラーシフトの許容誤差」と RDO を見直します。オンの間は、自動で決まる項目 (灰色) は手で変えられません。",
            "画像に合った設定を手間なく選べ、どの色違いも目安より劣りにくくなります。試した設定と結果はレポートに残ります。",
            "試す回数の分だけビルドに時間がかかります (2 回目以降はキャッシュで速くなります)。目安の計測が必ず行われます。",
            "Chooses the smallest settings that meet \"Minimum quality\" and \"Goal quality\" (relative to the reference: each original simply compressed with ASTC). It decides even the advanced values from the image's features (number of colors, spread of lightness / saturation / hue, amount of gradients), builds, and revises while comparing each variant's quality with the reference. The intermediate trials use the same index block size as the baseline; in the last trial it uses a larger palette if slightly short, or uses a one-step finer index if far short (or tries a one-step coarser index to save size if well above). With Color Shift it revises the color shift tolerance and RDO instead of the palette. While on, the automatically chosen items (grayed out) cannot be edited.",
            "Finds settings that suit the image without effort, so no variant falls below the reference easily. The settings tried and their results are kept in the report.",
            "Building takes longer by the number of trials (later builds are faster thanks to the cache). The reference is always measured.");

        public static readonly LocText Precision = S("判定精度", "Judging precision",
            "作る途中で「判定のためだけに作るもの」の速さと正確さです (0〜100、既定 100)。書き出す内容の圧縮品質は変えません。拡大記録で崩れる箇所を見るために、拡大なしで作る 1 回目を速く作ります: 100 未満で ASTC の圧縮品質を下げ、50 未満でパレットとインデックスの見直しも省きます。自動調整がオンのときは使わず、試行ごとに自動調整が決めます。",
            "低いほど速く作れます (50 で 1 秒ほど、50 未満で 2〜3 秒ほど速い)。",
            "1 回目の崩れが大きめに出て、拡大する箇所が増えがちです (50 で容量 +0〜2 %、50 未満で +3〜6 %)。試すときに下げ、仕上げは 100 がおすすめです。",
            "How fast and accurate the builds made only for judging are (0–100, default 100). The compression quality of the output is unchanged. It speeds up the first pass built without magnifying to see what breaks: below 100 it lowers the ASTC compression quality, below 50 it also skips the palette/index refinement. Unused with auto-tune on: auto-tune decides it for each trial.",
            "Lower builds faster (about 1 s at 50, 2–3 s below 50).",
            "The first pass breaks more, so more blocks tend to get magnified (+0–2 % size at 50, +3–6 % below 50). Lower it while trying things; 100 is recommended for the final build.");
        public static readonly LocText AutoTuneMinutes = S("試行時間 (分)", "Trial time (min)",
            "自動調整で試す時間です (分。小数も可、既定 5.0)。この時間に収まるだけビルドを試します (1 回目は必ず行い、次の 1 回が時間内に終わりそうなら続けます)。「試行回数」に先に達したら、そこで打ち切ります。1 回目は画像の特徴から決めた設定で、最後の 1 回は結果を見てインデックスやパレットを変えます。拡大記録がオンなら、選んだ設定で最後にもう一度作り直します (拡大する箇所を描き戻した誤差で選ぶため)。",
            "長いほど多くの設定を試せ、より良い設定が見つかりやすくなります。",
            "長いほどビルドに時間がかかります。",
            "How long auto-tune tries settings (minutes, decimals allowed, default 5.0). It keeps building trials while the next one is likely to finish in time (the first trial always runs). It stops earlier if \"Trial count\" is reached first. The first trial uses settings guessed from the image's features; the last one changes the index or palette based on the results. With magnifying on, the chosen settings are built once more at the end (magnified blocks are chosen by measured error).",
            "Longer tries more settings and is more likely to find better ones.",
            "Longer makes the build take longer.");

        public static readonly LocText AutoTuneTrials = S("試行回数", "Trial count",
            "自動調整で試すビルドの回数の上限です (1〜40、既定 3)。「試行時間」とどちらかに先に達したら打ち切ります。数えるのは、レポートの「自動調整で試した設定」に並ぶ回数です (精度を確かめるための 1 回・半分の大きさで傾向を見る試行も含みます)。",
            "少なくすると早く終わります。",
            "少ないと見直しが進まず、良い設定を見逃しやすくなります。",
            "Upper limit on the number of builds auto-tune tries (1–40, default 3). It stops at whichever of this and \"Trial time\" comes first. Counted are the lines listed under \"Settings tried by auto-tune\" in the report (including the precision check and half-size probes).",
            "Fewer finishes sooner.",
            "Fewer leaves less room to revise, so good settings are missed more easily.");

        public static readonly LocText AutoTuneTradeoff = S("画質と容量の交換比", "Quality-size exchange",
            "最低限の画質を満たした試行の中から 1 つ選ぶ基準です (0〜4、既定 1。0 = 使わない)。「画質が 1 % 上がるなら、容量が N % 増えてもよい」の N です。\n画質 1 % … 目安の方式 (元画像をそのまま ASTC) で容量を 1 % 増やしたときに上がる画質。目安の形式と 1 段細かい形式で目安を測って求めるので、画質の測り方 (FLIP・SSIM・PSNR)・画像・色違いの数が違っても同じ意味になります。画質は色違いの平均 (目安との差) で比べます。\n1 … 目安の形式を細かくするのと同じ割合までなら画質を取ります / 0.5 … その半分の容量で同じ画質が上がるときだけ / 2 … その 2 倍まで\n0 にすると、最低限と目標を満たす中で一番小さいものを選びます。目標の画質は、交換比を使うときは見直しの向き (容量を減らすか、画質を上げるか) にだけ使います。",
            "目標に少し届かないが小さい設定と、少し大きいが画質がずっと良い設定のどちらを選ぶかを、1 つの値で決められます。",
            "大きくするほど、容量が増えても画質の良い設定を選びます。",
            "How one trial is picked among those meeting the minimum quality (0–4, default 1; 0 = off). It is N in \"if quality rises 1 %, size may grow N %\".\n1 % of quality … what 1 % more size buys with the reference (each source simply compressed with ASTC). It is measured from the reference at its format and one step finer, so it means the same whatever the metric (FLIP, SSIM, PSNR), the image or the number of variants. Quality is the average over the variants (difference from the reference).\n1 … take quality at up to the rate of making the reference format finer / 0.5 … only when it costs half that / 2 … up to twice that\nAt 0, the smallest trial meeting both the minimum and the goal is chosen. While the exchange is used, the goal only steers the revisions (save size or raise quality).",
            "One value decides between a slightly-short-of-the-goal small result and a slightly larger, much better one.",
            "Higher picks better-looking results even when they are bigger.");

        public static readonly LocText AutoTuneMinDb = S("最低限の画質 (dB)", "Minimum quality (dB)",
            "すべての色違いが、目安の画質 (元画像をそのまま「目安の画質」の形式 (既定 ASTC 8x8) にした場合) をこの値以上上回ることを最低限とします (−10〜+10 dB。既定 −1 = 目安より 1 dB 低いまで)。満たした試行の中から「画質と容量の交換比」で選びます (0 なら「目標の画質」も満たした中で一番小さいもの)。最初の設定 (画像の最適加工・RDO (LZ4 向け)・拡大記録の基準) も、最低限と目標の高い方で決まります (低いほど加工・RDO は強く、基準は大きく)。",
            "どの色違いも、決めた画質より下回らないようにできます。下げると容量を削れます。",
            "上げるほどインデックスが細かくなりやすく、容量が増えます。",
            "Every variant must beat the reference quality (the source compressed as-is in the reference format, ASTC 8x8 by default) by at least this much (−10 to +10 dB; default −1 = up to 1 dB below the reference). Among the trials that meet it, one is picked by \"Quality-size exchange\" (at 0, the smallest that also meets the goal). The initial settings (image optimization, RDO for LZ4, magnify criterion) also follow the higher of the minimum and the goal (lower: stronger optimization and RDO, a higher criterion).",
            "Keeps every variant from falling below the quality you set. Lower it to save space.",
            "Higher tends to pick a finer index and more data.");
        public static readonly LocText AutoTuneGoalDb = S("目標の画質 (dB)", "Goal quality (dB)",
            "色違いのうち 1 つ以上が、目安の画質をこの値以上上回れば良しとします (−10〜+10 dB。既定 0)。色違いの中に、作りやすく画質の出やすいものがあれば、それで目標を満たせます。最低限より低くすると、最低限だけで決まります。「画質と容量の交換比」を使うときは、見直しの向き (足りていれば容量を減らす・足りなければ画質を上げる) を決めるのに使います。",
            "主に見せる色違いの画質を保ちつつ、ほかの色違いは最低限まで容量を削れます。",
            "上げるほどインデックスが細かくなりやすく、容量が増えます。",
            "Good enough when at least one variant beats the reference quality by this much (−10 to +10 dB; default 0). A variant that is easy to reproduce can meet the goal on its own. Below the minimum, only the minimum matters. With \"Quality-size exchange\" on, it decides which way revisions go (save size when met, raise quality when not).",
            "Keeps the quality of the main variant while the others save space down to the minimum.",
            "Higher tends to pick a finer index and more data.");

        // ------------------------------------------------------------------ 設定: 基本
        public static readonly LocText IndexBlock = S("インデックスの圧縮", "Index compression",
            "全部の色違いで共通に使う「どこに何色を塗るかのマップ」(インデックス画像) を、スマホ向けの ASTC 形式でどれくらい強く圧縮するかです。数字は「何ピクセル四方を 16 バイトにまとめるか」です。\n4x4 … 一番きれい / 6x6 … バランス型 / 8x8 … かなり小さい / 10x10・12x12 … とても小さい\n右の HDR をオンにすると ASTC HDR で圧縮します。",
            "数字を大きくするほどデータが小さくなります (4x4 に比べて 6x6 は約 45%、8x8 は約 4 分の 1)。",
            "数字を大きくするほど、色の境目のノイズやグラデーションの縞、ぼやけが出やすくなります。HDR は普通の画像では少し粗くなります (Unity のエンコーダ)。",
            "How strongly the index image (the shared 'map' of which color goes where) is compressed with ASTC for mobile. The number is the size of the pixel square packed into 16 bytes.\n4x4 … best quality / 6x6 … balanced / 8x8 … much smaller / 10x10, 12x12 … very small\nTurn on HDR on the right to use ASTC HDR.",
            "Larger numbers make the data smaller (compared with 4x4, 6x6 is about 45% and 8x8 about a quarter).",
            "Larger numbers make noise at color edges, banding in gradients and blur more likely. HDR is slightly coarser for normal images (Unity's encoder).");

        public static readonly LocText GridSize = S("パレットの大きさ", "Palette size",
            "色違いごとに作る「色見本 (パレット)」の 1 辺のマス数です。今の「パレットの圧縮」で無駄の出ない大きさから選びます。圧縮を変えると、選んでいた大きさ以上で、その圧縮に合う一番小さい大きさに変わります (例: 32 → 5x5 で 35)。無圧縮なら 1 色違いあたり 16 x 16 で 1 KB、32 x 32 で 4 KB、64 x 64 で 16 KB です。\nパレットを ASTC で圧縮するときは、圧縮のブロックの大きさの倍数にすると無駄がありません。倍数でないと、ブロックの倍数に切り上げた大きさの分の容量を使い、余ったマスは使われません (例: 6x6 で 32 → 36 x 36 分の容量)。",
            "マスが多いほど、細かい色の違いやたくさんの色を正確に表せます。",
            "マスが多いほどデータが増え、マップの座標が細かくなるぶん圧縮のずれの影響も受けやすくなります。32 より大きくするなら「インデックスの圧縮」を ASTC 6x6 以下、48 より大きくするなら 4x4 にするのがおすすめです。色の少ない画像では無駄になります。",
            "Number of cells along one side of each variant's color sample sheet (palette). Choose from the sizes that waste nothing with the current palette compression. Changing the compression moves this to the smallest fitting size that is not below the one you chose (e.g. 32 becomes 35 with 5x5). Uncompressed, it is 1 KB per variant at 16 x 16, 4 KB at 32 x 32, 16 KB at 64 x 64.\nWhen the palette is ASTC-compressed, a multiple of the compression block size wastes nothing. Otherwise the size is rounded up to a block multiple and the extra cells are unused (e.g. 32 with 6x6 costs 36 x 36).",
            "More cells represent fine color differences and many colors more accurately.",
            "More cells use more data and make the map more sensitive to compression errors. Above 32, ASTC 6x6 or finer is recommended for the index; above 48, 4x4. Wasted on images with few colors.");

        public static readonly LocText PaletteFormat = S("パレットの圧縮", "Palette compression",
            "色違いごとの「色見本 (パレット)」を、スマホ向けの ASTC 形式で圧縮するかです。パレットはなめらかな色の地図なので、圧縮しても崩れにくく、容量の大きな部分 (セット全体の 2〜6 割) を減らせます。\n無圧縮 … 1 マス 4 バイト (32 x 32 で 1 色違いあたり 4 KB) / 4x4 … 4 分の 1 / 6x6 … 約 9 分の 1 / 8x8 … 16 分の 1 / 12x12 … 約 36 分の 1\n自動調整がオンなら、画像の複雑さから出発点を決め (単純 8x8・色がとくに豊か 4x4・ほか無圧縮)、ビルドの中で目標の画質を満たす一番粗い形式を測って選びます (作り直しは不要なので速い)。\n品質レポートの画質は、圧縮して展開したパレットで測ります。PC 向け (ASTC が使えない GPU) には、圧縮して展開した色を無圧縮で持ちます。\n大きいパレットを圧縮するより、小さいパレット (16〜20) を無圧縮にして「パレットの位置を丸める」をオフにするほうが、ほぼ同じ容量で色のずれやグラデーションの段が減ることが多いです。",
            "数字を大きくするほどパレットが小さくなります。",
            "数字を大きくするほど、パレットの色が少しずつずれます (無圧縮と比べて、4x4 で 0.4〜1.0 dB ほど)。色の差が大きいパレットほどずれやすく、広いグラデーションに境目の線が出ることがあります。自動調整がオフでも、選んだ形式で境目の線がはっきり増える (なめらかな箇所の 1 % 以上で、無圧縮の 2 倍以上) ときは、増える容量がインデックスの 6 % 以内なら細かい形式で作り、品質レポートに書きます (項目を「固定する」と、選んだ形式のままにします)。",
            "Whether each variant's color sample sheet (palette) is compressed with ASTC for mobile. Palettes are smooth color maps, so they survive compression well, and they are a large part of the set (20-60%).\nUncompressed … 4 bytes per cell (4 KB per variant at 32 x 32) / 4x4 … a quarter / 6x6 … about 1/9 / 8x8 … 1/16 / 12x12 … about 1/36\nWith auto-tune on, the starting point comes from the image complexity (8x8 for simple images, 4x4 for very rich colors, otherwise uncompressed), and the coarsest format that meets the target is measured and chosen during the build (fast, no rebuild).\nThe quality report measures the compressed-and-decoded palette. For PC (GPUs without ASTC), the decoded colors are stored uncompressed.\nA small uncompressed palette (16-20) with \"Snap palette lookups\" off usually gives fewer color shifts and steps in gradients than a larger compressed one, at about the same size.",
            "Larger numbers make the palette smaller.",
            "Larger numbers shift the palette colors slightly (about 0.4-1.0 dB at 4x4 compared with uncompressed). Palettes with large color differences shift more and can put lines into wide gradients. Even with auto-tune off, when the chosen format clearly adds lines (over 1% of smooth areas and over twice uncompressed), a finer format is used if it adds at most 6% of the index size, and the quality report says so (lock the field to keep your choice).");

        public static readonly LocText SourceAntialias = S("輪郭のギザギザをならす", "Smooth jagged edges",
            "元画像の輪郭や線のギザギザ (アンチエイリアスのかかっていない階段状の箇所) を、線に沿ってならしてから作ります (0〜100。既定 0 = しない)。\n線と交わる向きにはぼかさないので、輪郭のくっきりさはほとんど変わりません。がたつきの目立つ箇所ほど強くかかります。手直しで「ならさない箇所」にした範囲はそのままです。\n補間なし (ポイント) では使いません。",
            "FSR 1 は、なめらかな輪郭を前提に境目をくっきりさせるので、ギザギザの絵を拡大すると階段のまま強調されます。先にならしておくと、大きく表示したときの輪郭や線がなめらかになります。",
            "もともと輪郭のなめらかな絵に使うと、角や細かい模様が丸くなり、元の絵から離れます。ギザギザの目立つ絵だけ、25〜50 くらいから試してください。品質レポートは、ならした絵を元画像とみなして測ります。",
            "Smooths the jaggies of outlines and lines (stair steps without anti-aliasing) in the source along the lines before building (0-100, default 0 = off).\nIt does not blur across the lines, so edges stay about as crisp. The more visible the steps, the stronger it works. Areas marked \"keep\" in the retouch list are left alone.\nNot used with Point (no filter).",
            "FSR 1 sharpens edges on the assumption that they are smooth, so enlarging a jagged picture emphasizes the steps. Smoothing first makes outlines and lines clean when shown large.",
            "On pictures whose edges are already smooth, corners and fine patterns get rounder and drift from the original. Try 25-50 only on visibly jagged pictures. The quality report treats the smoothed picture as the source.");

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
            "インデックスを高さがこの大きさの帯に分け、どの色違いでも透明な部分を除いて 1 枚の画像に詰めます (各区間の周りに 1px ののりしろ付き)。描くときは区間ごとの四角形で元の位置に並べるので、大きさ・ピボットは元の画像と同じです。\n自動 … 「詰めない」と各大きさを試し、インデックス + Sprite の容量と描く画素数が一番小さいものを選びます (速いので普段はこれで十分です)。\n描く画素数 (GPU の負荷) は、詰めなくても同じように減ります (透明な箇所を描かないメッシュを作るため)。",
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
            "帯の高さと同じ大きさの正方形のブロックごとに、全部の色違いで同じ絵 (下の許容誤差以内) のブロックが前にあれば、インデックスに入れずに前のブロックを使い回します。左右・上下の反転、90° 回転したものも使えます。\n候補が複数あれば、まわりの絵と一番つながるものを選び、横に続けて共有できるなら 1 つの四角形にまとめます。縦・横の対称線は自動で探し、見つかれば反対側のブロックを反転して共有します (左右・上下とも対称なら 4 か所で同じブロックを使います)。ベタ塗り・繰り返し模様・対称な部分の多い画像ほど小さくなります。",
            "インデックス (容量・メモリ) が小さくなります。描く負荷は変わりません。",
            "許容誤差の分だけ色が変わることがあります。共有する四角形 1 つにつき約 172 B 増えます。得にならないときは共有しません。",
            "For each square block (as tall as a band), if an earlier block is the same picture in every variant (within the tolerance below), that block is reused instead of storing it again. Left-right / up-down flips and 90° rotations count too.\nIf several candidates match, the one that best continues the surrounding picture is chosen, and consecutive shared blocks become a single quad when possible. Vertical and horizontal mirror lines are detected automatically; blocks on the far side are shared as flips of the near side (with both directions symmetric, one block is used in four places). Images with flat fills, repeated patterns or symmetric parts get smaller.",
            "The index (size and memory) gets smaller. Drawing cost is unchanged.",
            "Colors can shift by up to the tolerance. Each shared quad adds about 172 B; blocks are only shared when it pays off.");

        public static readonly LocText ShrinkSimpleAreas = S("単純な箇所を縮小記録", "Shrink simple areas",
            "単色やなめらかなグラデーションの箇所を、低い解像度 (1/16〜7/8) にしてインデックスに入れ、描くときに引き伸ばします。引き伸ばしてもどの画素も「許容色変化量」以上変わらない、一番低い解像度を選びます。\n横と縦は別々に決めるので、横縞なら縦だけ、横方向のグラデーションなら横だけ縮小します。となりや上下の帯と解像度をそろえて 1 つにまとめた方が得なら、まとめます。",
            "インデックス (容量・メモリ) が小さくなります。描く負荷は変わりません (読み込むテクセルの数は同じ)。",
            "縮小した箇所は少しぼやけます (許容誤差の範囲で)。区間が分かれると四角形が増えます (得なときだけ分けます)。補間しない (Point) では、縮小した箇所は粗い画素のまま描かれます。詰めない・Full Rect では使えません。",
            "Flat colors and smooth gradients are stored in the index at a lower resolution (1/16–7/8) and stretched back when drawing. The lowest resolution is chosen at which no pixel changes by more than the allowed color step after stretching.\nHorizontal and vertical are decided separately, so horizontal stripes shrink only vertically and horizontal gradients only horizontally. Neighboring spans and stacked bands are merged at a common resolution when that pays off.",
            "The index (size and memory) gets smaller. Drawing cost is unchanged (same number of texel reads).",
            "Shrunk areas blur a little (within the tolerance). Splitting spans adds quads (only when it pays off). With Point filtering, shrunk areas are drawn as coarse pixels. Not available without packing or with Full Rect.");

        public static readonly LocText ShrinkMaxStep = S("許容色変化量 (ΔE)", "Allowed color step (ΔE)",
            "縮小記録の基準です (ΔE、0〜25。既定 2、ポイントでは 1)。となりの画素との色の差がこれ以下の箇所だけを縮小し、引き伸ばしたときにどの画素もこれ以上変わらない一番低い解像度にします (全部の色違いのうち最大の差で見ます。不透明度の差は × 100 で合わせます)。まわりの色との差がこの 0.7 倍以下の、1 画素ごとの細かなノイズは、見分けにくいので差に数えません (ポイントを除く)。縮小した箇所どうしの共有は、違いがこの 0.4 倍以下のときだけ行います。",
            "大きくすると、より多くの箇所をより低い解像度にでき、インデックスが小さくなります。",
            "大きくすると、なだらかな箇所の色の段差やぼやけが見えやすくなります。小さくすると縮小される箇所が減ります。",
            "The criterion for shrinking (ΔE, 0–25, default 2; 1 for Point). Only areas where the color difference to the neighboring pixels is at most this are shrunk, to the lowest resolution at which no pixel changes by more than this after stretching back (the largest difference over all variants; opacity difference counts × 100). Fine per-pixel noise within 0.7× this of its surroundings is hard to see and isn't counted (except with Point). Shrunk areas are shared with each other only within 0.4× this.",
            "Larger lets more areas use lower resolutions, so the index gets smaller.",
            "Larger makes steps and blur in smooth areas easier to see. Smaller shrinks fewer areas.");

        public static readonly LocText ShrinkMaxInfo = S("縮小しない情報量", "Keep detail above",
            "縮小記録から外す基準です (0〜10。10 で見ない)。縮める向きの 16 画素あたりの色の変化 (ΔE) を情報量として測り、これを超える箇所は縮小しません。1 画素ごとの細かなノイズは数えません。\n「許容色変化量」は、引き伸ばした色が元とどれだけ違うかを見ます。なだらかなグラデーションはそこでは外れませんが、縮小するとテクセルが引き伸ばされ、圧縮でできた色の段も太くなって目立ちます。その箇所を、こちらで外します。",
            "小さくすると、グラデーションの段や、まわりとの境目が目立たなくなります。単色に近い箇所は、縮小したままです。",
            "小さくするほど縮小される箇所が減り、インデックスが大きくなります。0 では、完全な単色だけを縮小します。",
            "What to leave out of shrinking (0-10; 10 = no limit). The color change per 16 pixels in the shrinking direction (ΔE) is measured as the amount of information, and areas above this are not shrunk. Fine per-pixel noise isn't counted.\n\"Allowed color step\" looks at how far the stretched color is from the original. Gentle gradients pass that test, but shrinking stretches their texels, so the color steps left by compression get wider and easier to see. This setting leaves them out.",
            "Smaller hides steps in gradients and the borders with their surroundings. Nearly flat areas stay shrunk.",
            "Smaller shrinks fewer areas, so the index grows. At 0 only completely flat areas are shrunk.");

        public static readonly LocText MagnifyComplexAreas = S("複雑な箇所を拡大記録", "Magnify complex areas",
            "圧縮で崩れやすい箇所を、高い解像度でインデックスに入れます。まず拡大なしで作って描き戻し、元画像からの崩れをブロックごとに測ります。次に、崩れが大きく、拡大すれば容量のわりによく直るブロックだけを拡大して作り直します (縦横・横だけ・縦だけのうち得なもの)。描くときは複数のテクセルの平均になるので、インデックスの圧縮のノイズが目立たなくなります。物の縁や模様がブロックの境目をまたいでいても、かかっているブロックはどれも複雑な箇所として扱います。\n縮小率が 1 未満なら、拡大した箇所は元の解像度から作るので、縮小で失われた細かさも取り戻せます。元の解像度で描き戻した差のうち、画像全体の平均の 6 倍を超える箇所 (線・文字など、縮小で特に崩れる箇所) も崩れとして数えます (全体のぼけまで数えると、ほぼ全部を拡大して縮小しないより大きくなるため)。",
            "細かい模様・文字・輪郭の多い箇所の画質が上がります。",
            "拡大した箇所のインデックスの容量が増えます (縦横 1.5 倍で約 2 倍、2 倍で 4 倍)。2〜4 回作るので、ビルドに時間がかかります。補間しない (Point) では、拡大した箇所を EPX (Scale2x) 式で作ります (等倍ではほぼ元の色、拡大して描くと斜めの輪郭がなめらか)。詰めない・Full Rect では使えません。",
            "Stores areas that break easily under compression in the index at a higher resolution. The set is first built without magnifying and drawn back, measuring how much each block breaks. Then it is rebuilt, magnifying only blocks that break badly and improve well for the bytes added (both directions, horizontal only or vertical only, whichever pays off). Drawing averages several texels, so index compression noise is less visible. An outline or pattern that crosses block borders counts for every block it touches.\nWhen Downscale is below 1, magnified areas are built from the original resolution, so detail lost by downscaling comes back too. Of the difference drawn back at the original resolution, the part above 6× the image-wide average (lines, text and other spots downscaling breaks badly) also counts as breakage (counting the overall blur too would magnify nearly everything and end up larger than not downscaling).",
            "Improves quality where there are fine patterns, text or many outlines.",
            "The index takes more space in magnified areas (about 2× at 1.5× in each direction, 4× at 2×). Building takes longer because it builds two to four times. With Point filtering, magnified areas are built EPX (Scale2x) style (almost the original colors at 1:1, smoother diagonal edges when enlarged). Not available without packing or with Full Rect.");

        public static readonly LocText MagnifyMode = S("倍率の決め方", "Factor mode",
            "拡大記録するブロックのテクセルの倍率の決め方です。\nブロック基準 (既定) = テクセルの数がのりしろ込みで圧縮のブロックの倍数にちょうど収まる倍率のうち、1.2 倍以上で一番小さいもの (縮小率が 1 未満なら、元の解像度も入るもの)。\n容量優先 = 縮小率が 1 未満なら元の解像度がちょうど入る倍率 (0.9 なら約 1.11 倍)。縮小率が 1 ならブロック基準と同じ。",
            "ブロック基準は圧縮のブロックに無駄が出ません。容量優先は、縮小で失われた細かさだけを取り戻し、増える容量を抑えます。",
            "ブロック基準は容量優先より大きくなります。容量優先は圧縮の誤差があまり減りません。",
            "How the texel scale of magnified blocks is decided.\nFit the block (default) = among factors whose texel count plus margin is exactly a multiple of the compression block, the smallest one of at least 1.2x (when Downscale is below 1, one that also holds the original resolution).\nSize first = when Downscale is below 1, the factor that just holds the original resolution (about 1.11x at 0.9); at 1, same as Fit the block.",
            "Fit the block wastes no compression-block space. Size first restores only what downscaling lost and adds less data.",
            "Fit the block is larger than Size first. Size first reduces compression error only a little.");

        public static readonly LocText MagnifyLambda = S("拡大記録の基準", "Magnify criterion",
            "拡大なしで作って描き戻したとき、元画像からの崩れが大きいブロックを拡大記録にするかの線引きです (0.01〜0.2。既定 0.02)。\nブロックごとに「拡大すると直りそうな崩れの量」と「拡大で増える容量 (バイト)」を比べ、崩れの量 ÷ 増えるバイト数 がこの値以上なら拡大します。つまり、小さいほど少しの崩れでも拡大し、大きいほどひどく崩れた箇所だけを拡大します。\n色違いなしで「パレットとインデックスの見直し回数」が 1 以上なら、圧縮で色のにじみ・欠けがはっきり出たブロックは、増える容量に関係なく拡大します (色のずれ ΔE 6 以上。0.01 なら 4.2 以上、0.05 なら 9.5 以上)。\n目安: 0.01 … 細かい箇所を広く拡大 / 0.02 … 目で分かる崩れ (線のにじみ・細かい模様のつぶれ) を拡大 / 0.05 以上 … ひどく崩れた箇所だけ。",
            "小さくするほど多くの箇所を拡大し、画質が上がります。",
            "小さくするほどインデックスが大きくなります。",
            "The line that decides which blocks get magnified, based on how much they break when built without magnifying and drawn back (0.01–0.2, default 0.02).\nFor each block, the amount of breakage that magnifying should fix is compared with the bytes magnifying adds; the block is magnified when breakage ÷ added bytes is at least this value. Smaller values magnify even slight breakage; larger values magnify only badly broken areas.\nIn sets without variants, with at least 1 palette/index refine pass, blocks where compression clearly bleeds or loses color are magnified regardless of the bytes added (color shift of ΔE 6 or more; 4.2 at 0.01, 9.5 at 0.05).\nGuide: 0.01 … magnify fine detail widely / 0.02 … magnify visible breakage (blurred lines, crushed fine patterns) / 0.05+ … only badly broken areas.",
            "Lower values magnify more areas and improve quality.",
            "Lower values make the index larger.");

        public static readonly LocText MagnifyPattern = S("繊細な模様を拡大記録", "Magnify fine patterns",
            "織り目・斜線・格子など、1〜2 画素ごとに明暗が入れ替わる繊細な模様を見つけ、「拡大記録の基準」に関係なく拡大記録します (0〜100。既定 50、0 = しない)。\nまわりが細い筋で埋まっている箇所だけを模様とみなすので、1 本の輪郭線や文字は対象になりません。値は、模様とみなす明暗差の下限を決めます。50 なら明暗差 4% 以上、25 増やすごとに半分 (75 で 2%、100 で 1%)、25 減らすごとに 2 倍です。",
            "縮小や圧縮で、模様がつぶれたり、ある箇所とない箇所ができたりするのを防ぎます。大きくすると、薄い模様も拡大します。",
            "拡大した箇所の分だけインデックスが大きくなります。大きくしすぎると、布や木目のざらつきまで広く拡大します。",
            "Finds fine patterns whose light and dark alternate every 1-2 pixels (weaves, hatching, lattices) and magnifies them regardless of \"Magnify criterion\" (0-100, default 50, 0 = off).\nOnly places filled with thin streaks count as a pattern, so single outlines and text are not included. The value sets the lowest contrast treated as a pattern: 4% at 50, halved for every +25 (2% at 75, 1% at 100) and doubled for every -25.",
            "Keeps patterns from being crushed, or from surviving in some spots and vanishing in others. Higher values magnify fainter patterns too.",
            "The index grows by the magnified areas. Too high also magnifies the grain of cloth and wood widely.");

        public static readonly LocText UpscaleHint = S("waifu2x の参考度合い", "waifu2x reference strength",
            "元画像を、イラスト向けの拡大 AI「waifu2x」で 2 倍に拡大し、「元画像は、もっと大きな絵を縮小したもの」とみなして参考にします (0〜100。既定 50、0 = 使わない)。計算はこの PC の中だけで行い、画像を外に送りません。\n・拡大記録: テクセルを、元画像だけでなく拡大した絵にも合わせます。値はその度合いです。\n・通常の記録・縮小記録: 描いたときに拡大した絵に近づくよう、値の半分の度合いで合わせます (全色違いの画素の合計が約 800 万を超える大きなセットと、追加の色違いでは行いません)。\n・FSR 1 とバイリニアの使い分け: 拡大して表示したときの手本を、拡大した絵にします (全色違いの画素の合計が約 800 万を超える大きなセットでは使いません)。",
            "画面に大きく表示したときの輪郭・線が、元の絵を高い解像度で描いたものに近づきます。容量はほとんど変わりません。",
            "大きくしすぎると、等倍で見たときに元画像からわずかに離れます。ビルドの時間が数秒延びます (大きな画像 1 枚の全体で約 1.5 秒)。写真のような絵では効果が小さいことがあります。",
            "Upscales the source 2x with waifu2x, an upscaling AI for illustrations, and uses the result as a reference (0-100, default 50, 0 = off). It runs only on this PC; images are not sent anywhere.\nThe source is treated as a reduced version of a larger picture.\n- Magnified areas: texels are fitted to the upscaled image as well as to the source. The value is how strongly.\n- Normal and shrunk areas: fitted at half that strength (not for sets above about 8 million pixels over all variants, nor for add-ons).\n- Choosing between FSR 1 and bilinear: the upscaled image is the reference for enlarged display (not used for large sets, above about 8 million pixels over all variants).\nRight-click the name to save and view the images that quality is compared with (the original and its enlargement).",
            "Outlines and lines look closer to artwork drawn at a higher resolution when shown enlarged. The size hardly changes.",
            "Too high moves the 1:1 look slightly away from the source. Building takes a few seconds longer (about 1.5 s for one whole large image). Photo-like images may benefit less.");

        public static readonly LocText DiceBlockCustom = S("ブロックの一辺 (px)", "Block size (px)",
            "ダイシングのブロックの一辺を自由に指定します (8〜256)。実際の大きさは、インデックスの圧縮のブロック (ASTC 6x6 なら 6 px) の倍数からのりしろ 2 px を引いたものに切り上げます (圧縮のブロックをまたがないようにするため)。自動では、決まった候補を試したあと、一番良かった大きさのとなり (圧縮のブロック 1 つ分大きい・小さい) も試します。",
            "絵の模様の繰り返しや対称な部分の大きさに合わせると、共有されやすくなることがあります。",
            "合わない大きさだと、自動より大きくなることがあります。",
            "Sets the dicing block size freely (8–256). The actual size is rounded up to a multiple of the index compression block (6 px for ASTC 6x6) minus the 2 px margin, so blocks don't straddle compression blocks. Auto tries the fixed candidates, then the neighbors (one compression block larger and smaller) of the best one.",
            "Matching the size of repeating patterns or symmetric parts can share more blocks.",
            "A poorly matching size can be larger than auto.");

        public static readonly LocText SeamBlend = S("解像度の境目をなじませる度合い (%)", "Blend resolution seams (%)",
            "解像度が違うブロックの境目 (ふつうのブロックと縮小したブロックの間も) で、解像度が高い側の色を、となりのテクセル 1 つ分の幅でぼかした色に近づけます (境目で一番強く、度合い × ブロックの大きさ離れた箇所で 0)。混ぜるのは色の近い画素 (縮小記録の許容色変化量の 2 倍まで) だけなので、線・輪郭は滲みません。拡大記録したブロックと、となりのふつう (縮小率で縮小した) のブロックの境目では、拡大した側を、境目に近いほどとなりと同じ細かさに近づけます (こちらは線・輪郭も含む)。不透明度は変えません。共有するブロックとその元・色違いごとのブロックは変えません。",
            "くっきりした箇所とぼやけた箇所がいきなり切り替わる段差が目立たなくなります。",
            "境目の近くの単純な面が元の絵より少しなだらかになり、品質レポートの画質は少し下がります。",
            "At the boundary between blocks of different resolution (including between a normal block and a shrunk one), the higher-resolution side's color is moved toward its blur over one neighbor texel (strongest at the boundary, zero at this value × the block size). Only pixels of similar color (within twice the shrink tolerance) are mixed, so lines and outlines don't bleed. Where a magnified block meets a normal (downscaled) one, the magnified side fades to its neighbor's level of detail toward the boundary (lines and outlines included). Opacity is unchanged. Shared blocks, their sources and per-variant blocks are left unchanged.",
            "Sudden switches between sharp and blurry areas become less visible.",
            "Plain areas near boundaries become slightly smoother than the original, so the reported quality drops a little.");

        public static readonly LocText NoiseTolerance = S("ノイズ許容度 (%)", "Noise tolerance (%)",
            "共有の判定で、見た目に影響しにくい細かな違いをどれだけ無視するかです (0〜100 %)。手描きの左右や拡縮した絵では、線や色の変わり目が所々 1 画素ずれていて、見た目は同じでも画素ごとの差が大きくなります。画素ごとの差を、この割合だけ「3x3 でぼかした絵どうしの差」に寄せ、さらに孤立した 1 画素の誤差 (まわり 8 画素の最大を超える分) をこの割合だけ差し引いてから、許容誤差と比べます。ずれの平均 (陰影の違い) はぼかさずに比べます。\nカラーシフトでは、専用のブロックにするかの判定にも使います: その絵をそのまま圧縮しても出る差 × この割合の 2 倍までは、許容誤差を超えても見逃します (専用にしても良くならないため)。",
            "1 画素のずれや点のノイズで共有できなくなるのを防ぎ、共有が増えます。",
            "大きくすると、細い線や点のような小さな違いまで同じとみなし、画質が下がります。",
            "How much fine differences that barely affect the look are ignored when judging sharing (0–100 %). Hand-drawn left/right halves and scaled pictures have lines and color changes off by a pixel here and there, so per-pixel differences are large even when they look the same. Each pixel's difference is moved by this ratio toward the difference of the 3×3-blurred pictures, and isolated single-pixel errors (above the largest of the 8 neighbors) are reduced by this ratio, before comparing with the tolerance. The mean offset (shading differences) is compared without blurring.\nColor Shift also uses it to decide own blocks: differences up to twice this ratio × what compression alone causes are let through even above the tolerance, since an own block would not look better.",
            "Stops 1-pixel offsets and dot noise from preventing sharing, so more blocks are shared.",
            "Larger treats small differences such as thin lines and dots as the same and lowers quality.");

        public static readonly LocText MirrorDiffTolerance = S("線対称の許容度 (ΔE)", "Symmetry tolerance (ΔE)",
            "線対称の絵で、左右・上下の対になる箇所を共有する基準です (目立ち度の ΔE、0〜50。既定 10。0 で使わない)。絵を反転して元と重ね、目立ち度がこれを超える画素と、そこからつながる違いのまとまりを「対称でない箇所」とします。それにかからないブロックは、反対側を反転して共有します。\n目立ち度は、描かれる色と本当の色の見た目の差 (ΔE) です。1 画素の位置ずれで説明できる分と、輪郭・模様の箇所の差は割り引きます。平均ではなく最大で見るので、1 画素でも目立つ差があれば通りません。\n左右は、1 画素ずらした重ね方も試します。共有したブロックの画質は、共有元の画質で代えます。",
            "陰影や描き込みが少し違うだけの箇所 (袖・フリルなど) も共有され、インデックスが小さくなります。",
            "共有した箇所は反対側の絵がそのまま写るので、元の絵と少し違う見た目 (対称) になります。描き分けている箇所が大きいなら、値を下げてください。",
            "The criterion for sharing paired areas of symmetric pictures (left/right and up/down) (visibility ΔE, 0–50, default 10; 0 = off). The picture is flipped and overlaid on itself; pixels above this visibility and the connected difference around them count as asymmetric. Blocks not touching an asymmetric place are shared as flips of the other side.\nVisibility is the perceptual difference (ΔE) between the drawn and the true color. The part explained by a 1-pixel offset and differences on edges and patterns are discounted. It uses the maximum, not an average, so even one conspicuous pixel fails.\nFor left/right, the overlay shifted by one pixel is also tried. The quality of blocks shared this way is taken from their source.",
            "Areas whose shading or detail differ only slightly (sleeves, frills, etc.) get shared, making the index smaller.",
            "Shared areas show the other side's picture as is, so they look slightly different (symmetric). Lower this if large areas are drawn differently.");

        public static readonly LocText MirrorFlipExceptDiff = S("線対称は共有を前提とする", "Assume mirror sharing",
            "線対称の絵で、反対側と違う塊 (模様・バッジ・非対称な飾りなど。差の目立ち度が線対称の許容度を超える箇所を種に、半分以上でつながる全体) とそのまわり以外は、後の側の絵を、最初の側を反転したものそのものにします (全部の色違い・不透明度も)。塊から「塊のまわりのなじませ幅」の画素数かけて、元の絵から反転した絵へなめらかに移ります。オリジナル維持度を 50 以下にするとオンになります。自動調整・画像の特徴から値を設定 では、線対称の一致度 (%) がオリジナル維持度を超えたときにオンにします。",
            "陰影・描き込みの小さな違いが消えるので、ほとんどのブロックを反対側と共有でき、インデックスが小さくなります。",
            "後の側の小さな描き分け (塊にならない程度の違い) は失われ、反対側と同じ見た目になります。",
            "For symmetric pictures, everything except blobs that differ from the other side (patterns, badges, asymmetric ornaments: seeded where the visibility of the difference exceeds the symmetry tolerance, grown over connected pixels at half of it or more) and their surroundings is replaced on the later side by the mirrored first side (all variants, including opacity). The picture blends from the original to the mirrored one over the \"blend width\". Turned on when Original fidelity is set to 50 or less. Auto-tune and \"Set values from the image\" turn it on when the symmetry match (%) exceeds Original fidelity.",
            "Small differences in shading and detail disappear, so most blocks can be shared with the other side and the index gets smaller.",
            "Small hand-drawn differences on the later side (not big enough to form a blob) are lost; it looks the same as the other side.");

        public static readonly LocText MirrorBlendWidth = new LocText("塊のまわりのなじませ幅 (px)", "Blend width (px)",
            "なじませる幅 (0〜16 px)。「つなぎ目をなじませる基準」が「しない」のとき、共有したブロックとのつなぎ目では、描かれる色と元の色のずれを、となりの共有しないブロックへこの幅でなじませます (色の近い画素どうしの間だけを伝わせて、線・色の境目を越えずに面に沿って。なじませるときは、つなぎ目は最適加工でなじませます)。「線対称は共有を前提とする」では、反対側と違う塊から、この幅をかけて元の絵から反転した絵へ移ります。0 なら、なじませずに塊の境で切り替えます。",
            "Blend width (0–16 px). When \"Blend seams above\" is off, at seams with shared blocks, the offset between drawn and original colors is blended into the neighboring unshared blocks over this width (only between similar-colored pixels, so it follows surfaces without crossing lines or color edges; otherwise, seams are blended by the optimization instead). With \"Assume mirror sharing\", the picture moves from the original to the mirrored one over this width around differing blobs. 0 switches at the blob edge without blending.");

        public static readonly LocText SameSpotTolerance = S("同一箇所の許容誤差 (ΔE)", "Same-spot tolerance (ΔE)",
            "色違いの同じ箇所を、共通のブロックで描くか、その色違い専用のブロックにするかの基準です (目立ち度の ΔE、0〜30。既定 5)。その色違いの絵と、ほかの色違いから予測した色の差の目立ち度が、どの画素でもこれ以下なら共通のブロックを使います。1 画素でも超えれば専用のブロックにします。\n目立ち度は、見た目の色の差 (ΔE) で、輪郭・模様の箇所の差は割り引きます。",
            "同じ箇所なのに見分けにくい違い (アンチエイリアスのにじみなど) で色違いごとのブロックになるのを防ぎ、インデックスと四角形が減ります。",
            "大きくすると、うすい違いが色違いごとのブロックにならず、ほかの色違いの色に寄って見えることがあります。",
            "Whether the same spot of a variant is drawn with the common block or gets its own per-variant block (visibility ΔE, 0–30, default 5). The common block is used when the visibility of the difference between that variant's picture and the color predicted from the other variants is at most this at every pixel; one pixel over makes it per-variant.\nVisibility is the perceptual color difference (ΔE), discounted on edges and patterns.",
            "Keeps blocks at the same spot from becoming per-variant blocks over hard-to-see differences (such as anti-aliasing), saving index and quads.",
            "Larger can let faint differences fall back to the common block, drifting toward the other variants' colors.");


        public static readonly LocText ShareNatural = S("オリジナル維持度", "Original fidelity",
            "元の見た目を保つか、多少違ってもきれいなら許すかを決めます (0〜100。既定 100)。動かすと、「詰め方と共有」の詳しい設定 (線の途切れ・まとまった差で判定、まとまった差の許容度、ずれ・陰影の緩さ、線対称は共有を前提とする) をまとめて設定します。\n100 … つなぎ目も中身も元画像に近いブロックだけを共有します。\n下げるほど … 陰影や色味のわずかな違い・細かなノイズは無視し、まとまった差のあるブロックと、つなぎ目で線や輪郭が途切れるブロックだけは共有しません。50 以下なら「線対称は共有を前提とする」もオンにします。下げた分だけ RDO (LZ4 向け) も強めます (100 で ΔE 1、50 で 1.5、0 で 2)。",
            "下げるほど共有されるブロックが増え、容量が減ります。",
            "下げるほど、陰影・色味の細かな違いなど、元画像の細部の一部が失われます (元画像との差は大きくなります)。",
            "Whether to keep the original's look, or accept a slightly different result if it looks clean (0–100, default 100). Moving it sets the advanced sharing checks together (judge by broken lines and clumps, clump tolerance, shift/shading looseness, assume mirror sharing).\n100 … only blocks whose seams and contents are close to the original are shared.\nLower … slight shading/tint differences and fine noise are ignored; only blocks with a clump of differences or where lines/outlines would break at the seam are not shared. At 50 or less, \"Assume mirror sharing\" is turned on too. RDO (for LZ4) also gets stronger as it goes down (ΔE 1 at 100, 1.5 at 50, 2 at 0).",
            "Lower shares more blocks, so the data shrinks.",
            "Lower loses more details of the original (slight shading/tint differences; the difference from the original grows).");

        public static readonly LocText ShareByLines = S("線の途切れ・まとまった差で判定", "Judge by broken lines and clumps",
            "共有の判定で、画素ごとの見た目の差ではなく、つなぎ目で線・輪郭が途切れるか (辺の画素で、輪郭や模様の箇所なのに色が大きく違う) と、まとまった差 (目立ち度が許容誤差を超える画素の塊) があるかだけを見ます。1 画素のずれの判定もしません (オリジナル維持度 100 未満でオン)。なめらかな箇所の面のずれ (ブロックごとの色のずれ) は、このときも調べます。",
            "陰影や色味のわずかな違い・細かなノイズのあるブロックも共有され、容量が減ります。",
            "元画像の細かな違いが失われます。",
            "The sharing check looks only at whether lines/outlines break at the seam (edge pixels that are on an outline or pattern but differ a lot) and whether there is a clump of differences (pixels above the tolerance), not at each pixel's difference. The 1-pixel misalignment check is skipped too (on when Original fidelity is below 100). Per-block color shifts in smooth areas are still checked.",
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




        public static readonly LocText ShiftShare = S("1 画素ずらした共有", "Shifted sharing",
            "線対称な絵で、対称な位置のブロックと比べるとき、共有元を横に 1 画素ずらしたものも試します。手描きの左右では、対称線が所々 1 画素ずれていることが多く、ずらすと許容誤差に収まることがあります。ずらした分の 1 列は、となりのアトラスに入るブロックから読みます (そのブロックも同じ区間・同じ倍率に保ちます)。90° 回転する共有ではずらしません。共有元を上下左右に 1 画素ずらした方がずっと合うブロックは、線が 1 画素ずれて見えるので共有しません。オンなら、横にずらして合うものはずらして共有します。",
            "対称線が少しずれた絵でも、線をそろえて左右を共有するので、容量はほぼそのままで画質が上がります。",
            "共有元のとなりのブロックが縮小・拡大・色違いごとのブロックにしにくくなります。",
            "When comparing a block with its mirrored counterpart in a symmetric picture, also tries the source shifted horizontally by one pixel. Hand-drawn left/right halves often have the symmetry line off by a pixel in places, and shifting can bring them within the tolerance. The extra column is read from the neighboring atlas block (which is kept in the same piece and scale). Not used for 90° rotations.",
            "Even when the symmetry line is slightly off, left/right halves are shared with their lines aligned, raising quality at almost the same size.",
            "The neighbor block of the source becomes less likely to be shrunk, magnified or turned into a per-variant block.");

        public static readonly LocText ReuseTolerance = S("共有の許容誤差 (ΔE)", "Sharing tolerance (ΔE)",
            "別の場所の同じ絵とみなす差の上限です (目立ち度の ΔE、0〜30。既定 3)。共有するとどの色違いも元のブロックの絵で描かれるので、どの色違いのどの画素でも目立ち度がこれ以下のときだけ共有します。\n目立ち度は、描かれる色と本当の色の見た目の差 (ΔE) です。1 画素の位置ずれで説明できる分と、輪郭・模様の箇所の差は割り引きます。平均ではなく最大で見るので、1 画素でも目立つ差があれば通りません。\nブロック全体の誤差と、全体の明るさのずれが小さいことも確かめます。なめらかな箇所では、6 px 四方ごとの色の平均のずれが許容誤差の 3 割 (既定の 3 なら約 1 ΔE) を超えると共有しません (ブロックごとの面のずれは、四角い継ぎはぎに見えるため)。共有元にだけある点・線 (共有先の平らな箇所に持ち込まれる模様) は、元のまわりに本当の色があっても目立つ差として数えます。インデックスを作る前の元画像で比べるので、パレットの誤差に左右されません。",
            "大きくすると共有されるブロックが増え、インデックスが小さくなります。",
            "大きくすると、少し違う絵どうしが同じになり、細部が変わって見えることがあります。",
            "The largest difference treated as the same picture elsewhere (visibility ΔE, 0–30, default 3). A shared block draws every variant with the source block's picture, so a block is shared only if visibility is at most this at every pixel of every variant.\nVisibility is the perceptual difference (ΔE) between the drawn and the true color. The part explained by a 1-pixel offset and differences on edges and patterns are discounted. It uses the maximum, not an average, so even one conspicuous pixel fails.\nThe block's overall error and brightness offset must also be small. In smooth areas a block is not shared if the average color in any 6 px square shifts by more than 30 % of the tolerance (about 1 ΔE at the default 3), since per-block shifts look like a rectangular patchwork. Dots and lines that exist only in the source block (a pattern carried onto a flat area) count as conspicuous even if the true color appears near the source pixel. The source images are compared before the index is made, so palette error doesn't affect it.",
            "Larger shares more blocks, making the index smaller.",
            "Larger can merge slightly different pictures, changing small details.");
        public static readonly LocText NoVariants = S("単純描画 (パレット不使用)", "Simple drawing (no palette)",
            "色違いが無く、今後も作る予定がないときに使います。画像が 1 枚のときと、「サブアセットの正規表現」で全部が別々の Sprite になるとき (例: ^(?<sub>.+)$) に使えます。色違いが 2 つ以上あるときと追加の色違いでは効かず、オフとして作ります。パレットを使わず、元画像の色をそのまま (インデックスの形式で) 圧縮して素直に描きます。ダイシング・共有・縮小記録と一緒に使えます。",
            "パレットの分だけ小さくなり、色の再現も元画像を直接圧縮したのと同じになります。ダイシング・共有・透明な外側の切り取りで、普通の Sprite より小さくできます。",
            "あとから色違いを足せません (追加の色違いのベースにもできません)。作り直しが必要です。",
            "Use when there are no color variants and none are planned: with a single image, or when \"Sub-asset regex\" makes every image a separate sprite (such as ^(?<sub>.+)$). With two or more variants, or in an add-on set, it has no effect. No palette is used: the original's colors are compressed as is (in the index format) and drawn directly. Works with dicing, sharing and shrinking.",
            "Saves the palette, and colors match compressing the original directly. With dicing, sharing and cropping it can be smaller than a normal sprite.",
            "Color variants cannot be added later (it cannot be a base for add-ons either); it has to be rebuilt.");

        public static readonly LocText ColorMethod = S("色違いの持ち方", "How variants are stored",
            "色違いを小さく持つやり方を選びます。\n・自動判定: 絵を見て、下の 2 つから決めます (結果は下に出ます)。パレットの色数で足りるならカラーパレット、色が多く、絵の違いを色の変化で表せるならカラーシフトです。\n・カラーパレット: 「どの色か」の番号の絵 1 枚と、色違いごとのパレットで描きます。衣装や小物の色替えなど、色数の少ないイラスト向けです。\n・カラーシフト: 基準の 1 枚と、「基準の色をどう変えるか」を粗い間隔で持つ「カラーシフト区画」で描きます。カラーシフト区画で表せない箇所だけ、その絵の専用のブロックを足します。背景の朝・昼・夜や季節違いなど、写真のように色の多い絵向けです。基準の絵は自動で選びます。",
            "カラーパレットは、色違いが増えてもパレットの分しか増えません。カラーシフトは、色の多い絵でも色が足りなくなりません。",
            "カラーパレットは、写真のように色の多い絵では色が足りず、荒れます。カラーシフトは、大きさと構図が同じ絵だけで使えます (60 枚まで)。透明な箇所があっても使えますが、形 (不透明度) の違う箇所は専用のブロックになります。違う箇所が多い絵では容量がほとんど減りません。拡大記録と最適加工は、容量や時間のわりに画質が上がりにくいので、固定していなければ使いません (カラーシフトを自分で選んだときは、あとからオンにできます)。小さな文字や細い線がつぶれるときだけ、拡大記録をオンにしてください。",
            "How color variants are stored.\n- Auto: looks at the images and picks one of the two below (the result is shown underneath). Images with few enough colors use Color Palette; images with many colors that differ by smooth color changes use Color Shift.\n- Color Palette: one image of color numbers plus a palette per variant. For illustrations with fewer colors, such as recolored outfits and items.\n- Color Shift: one base image plus a coarse map of how its colors change. Only places the map cannot express get their own blocks. For photo-like images with many colors, such as a background at day, evening and night or in different seasons. The base image is chosen automatically.",
            "Color Palette grows only by a palette per extra variant. Color Shift does not run out of colors.",
            "Color Palette runs out of colors on photo-like images. Color Shift needs images of the same size and composition (up to 60). Transparency is fine, but places whose shape (opacity) differs get their own blocks. It saves almost nothing when they differ in many places. Magnify and image optimization gain little there for the size or time they add, so they are not used unless locked (if you choose Color Shift yourself, you can turn them back on). Turn Magnify on only when small text, such as clock digits, or thin lines get lost.");

        public static readonly LocText SharedTolerance = S("カラーシフトの許容誤差 (%)", "Color shift tolerance (%)",
            "カラーシフト区画で描いた絵と元画像の、見て気づく差 (FLIP) がこれを超えるブロックを、その絵の専用のブロックにします。細かい柄では、圧縮するだけでもこれを超えるので、「ノイズ許容度」の分だけ見逃します (50 % で、圧縮だけで出る差と同じまで)。",
            "小さくするほど、細かい違い (星・影の縁など) が残ります。",
            "小さくするほど専用のブロックが増え、容量が増えます。",
            "Blocks where the visible difference (FLIP) between the image drawn with the grid and the original exceeds this get their own block. Fine patterns exceed it from compression alone, so \"Noise tolerance\" lets that much pass (at 50 %, up to the difference compression alone makes).",
            "Lower values keep small differences (stars, shadow edges).",
            "Lower values add more own blocks and size.");

        public static readonly LocText SharedMiddle = S("中間の見た目の許容誤差 (%)", "Middle look tolerance (%)",
            "カラーシフトの許容誤差を少し超えただけのブロックを、「どの色違いから見てもほどほどに近い、中間の見た目」1 つで済ませる基準です。基準の絵のその箇所を中間の見た目に描き換え、すべての色違い (基準の絵も) の差がこの値に収まれば、専用のブロックを作りません。\n値は「カラーシフトの許容誤差」に対する割合です (許容誤差 5 % なら、140 % で差 7 % まで)。0 で使いません。",
            "専用のブロックが減って、容量が減ります。差が 1 枚に集まらず、色違いの間で分け合われます。",
            "大きくすると、ほかの色違いの雲や影などがうっすら混ざり、基準の絵の画質も少し下がります。200 % 以上にするよりは、カラーシフトの許容誤差を上げる方が、同じ容量で画質が残ります。絵の大部分が同じ組 (トランプなど) では使いません。",
            "Covers blocks just over the Color shift tolerance with one middle look that is reasonably close to every variant. That spot of the base image is redrawn halfway between the variants; if every variant (the base too) then stays within this difference, no own block is made.\nThe value is a percentage of the Color shift tolerance (with a tolerance of 5 %, 140 % allows a difference of 7 %). 0 turns it off.",
            "Fewer own blocks and a smaller size. The difference is split between the variants instead of falling on one.",
            "Higher values let faint traces of other variants (clouds, shadows) show, and the base image loses a little quality. Rather than going to 200 % or more, raise the Color shift tolerance: it keeps more quality at the same size. Not used for sets that are mostly the same picture (playing cards).");

        public static readonly LocText SharedMapCell = S("カラーシフト区画の間隔 (px)", "Color shift grid spacing (px)",
            "カラーシフト区画 1 つの大きさです (区画の点と点の間隔、元画像の画素)。\n自動 (既定) … 何通りかの間隔で「区画の大きさ + 専用のブロックの大きさ」を見積もり、一番小さくなるものを選びます。\nASTC のブロック (8 など) の倍数に合わせる必要はありません。合わせても画質は変わりませんでした。区画そのものを圧縮するときだけ、自動の間隔では点の数を圧縮のブロックにそろえます。",
            "小さくすると、細かい影や光の変化まで表せて、専用のブロックが減ります。その分、全体が小さくなることもあります。",
            "小さくすると区画の数が増えます (間隔が半分で 4 倍)。",
            "Size of one grid cell (distance between its nodes), in source pixels.\nAuto (default) … estimates grid size + own-block size for several spacings and picks the smallest.\nThere is no need to match a multiple of the ASTC block (such as 8): it made no difference to quality. Only when the grid itself is compressed does Auto round its node count to the compression block.",
            "Smaller spacing follows finer light and shadow changes, so fewer own blocks are needed. The whole set can even get smaller.",
            "Smaller spacing makes the grid larger (half the spacing = 4 times).");

        public static readonly LocText SharedMapFormat = S("カラーシフト区画の圧縮", "Color shift grid compression",
            "カラーシフトで使う「カラーシフト区画」を、スマホ向けの ASTC 形式で圧縮するかです。\n自動 (既定) … 圧縮したカラーシフト区画で実際に描いて比べ、画質があまり下がらない (カラーシフト区画で描く箇所の FLIP で平均 1 dB まで) 中で一番小さい形式にします。下がるなら無圧縮のままです。\n無圧縮 … 1 点 4 バイト / 4x4 … 4 分の 1 / 6x6 … 約 9 分の 1 / 8x8 … 16 分の 1 / 12x12 … 約 36 分の 1\n選ばれた形式は、作ったあとの品質レポートの「カラーシフト区画」に出ます。PC 向け (ASTC が使えない GPU) には、圧縮して展開した値を無圧縮で持ちます。",
            "数字を大きくするほどカラーシフト区画が小さくなります。「カラーシフト区画の間隔」を細かくしたときほど効きます。",
            "カラーシフト区画の 1 点の誤差は広い面に広がるので、なだらかな箇所に色のむらが出やすくなります。風景の時間帯違いでは、4x4 でもカラーシフト区画で描く箇所の画質が 1〜3 dB 下がり、同じ容量なら無圧縮のまま「カラーシフト区画の間隔」を広げる方がきれいでした。全体の色味だけが変わる絵でも 1〜2 dB 下がったので、自動では無圧縮のままになることが多いです。",
            "Whether the color shift grid used by Color Shift is compressed with ASTC for mobile.\nAuto (default) … draws with the compressed grid, compares, and uses the smallest format that lowers quality only a little (up to 1 dB FLIP on average where the grid is used). Otherwise the grid stays uncompressed.\nUncompressed … 4 bytes per node / 4x4 … a quarter / 6x6 … about 1/9 / 8x8 … 1/16 / 12x12 … about 1/36\nThe chosen format is shown under \"Color shift grid\" in the quality report. For PC (GPUs without ASTC), the decoded values are stored uncompressed.",
            "Larger numbers make the grid smaller. The finer the grid spacing, the more this helps.",
            "An error in one node spreads over a wide area, so smooth areas easily get blotches of color. On day/night versions of scenery even 4x4 lost 1-3 dB where the grid is used, and at the same size an uncompressed grid with wider spacing looked better. Even when only the overall tint changed it lost 1-2 dB, so Auto usually leaves the grid uncompressed.");

        public static readonly LocText Quality = S("ASTC 圧縮の丁寧さ", "ASTC encoding effort",
            "圧縮するときにどれだけ時間をかけて丁寧に作るかです (0〜100)。データの大きさは変わりません。",
            "大きいほど、同じ大きさのままきれいになります。",
            "大きいほどビルドに時間がかかります。大量に試すときだけ 50 くらいに下げると速くなります。",
            "How much time the encoder spends to get a good result (0–100). The data size does not change.",
            "Higher gives better quality at the same size.",
            "Higher builds take longer. Lower it to around 50 only when building many sets for testing.");

        public static readonly LocText OptimizeEnabled = S("最適加工を行う", "Optimize the image",
            "ビルドの最初に、圧縮やブロックの共有で扱いやすいように、元画像をわずかに描き直します (元のファイルは変えません)。オフにすると下の項目をまとめて使わなくなり、値は残るので、オンに戻せば元どおりです。",
            "ノイズや小さな揺れが減り、共有・縮小できる箇所が増えて容量が減ります。",
            "細かい質感や、意図したディザが少し失われることがあります。",
            "At the start of the build, slightly redraws the source so that compression and block sharing work better (the files are untouched). Turning it off disables all the items below at once; their values are kept, so turning it back on restores them.",
            "Less noise and small wobble, so more is shared and shrunk and the data gets smaller.",
            "Fine texture and intended dithering may be slightly lost.");

        public static readonly LocText OptimizeSmooth = S("似た色をならす (ΔE)", "Smooth similar colors (ΔE)",
            "ビルドの最初に、見分けにくい色の揺れ・ノイズ・ディザを均します。となりの画素との色の差がこの値くらいまでを「同じ色の揺れ」とみなします (ΔE 0〜12。既定 4。0 = しない)。線や模様など、差がこれより大きい箇所は残します。大きなグラデーションの一部は見分けて、色の傾きに沿って均します (段になりません)。全部の色違いをまとめて加工し、不透明度は変えません。",
            "ノイズやディザが消えて圧縮のノイズが減り、ブロックの共有・縮小記録もされやすくなります。",
            "細かい質感や意図したディザも均されます。上げすぎるとのっぺりします。絵の大半 (6 割以上) がなだらかなグラデーションなら、その箇所の細かな揺れは均しません (ディザの役をしていて、均すと色の段が見えるため)。",
            "At the start of the build, evens out barely visible color wobble, noise and dithering. Neighboring pixels whose color differs by up to about this much count as the same color wobbling (ΔE 0–12, default 4, 0 = off). Lines and patterns that differ more are kept. Parts of a large gradient are detected and smoothed along its slope, so no steps appear. All variants are processed together, and opacity is unchanged.",
            "Removes noise and dithering, reducing compression noise and making block sharing and shrinking more likely.",
            "Fine texture and intended dithering are smoothed too; too high looks flat. When most of the picture (60% or more) is gentle gradients, their fine variation is kept (it acts as dithering; smoothing it makes color steps visible).");

        public static readonly LocText OptimizeFlat = S("平らな箇所を 1 色にそろえる (ΔE)", "Unify flat areas (ΔE)",
            "塗りつぶしの箇所に残ったわずかな揺れを、まわりの平均の色にそろえます。色の揺れがこの値以下の箇所を「平ら」とみなします (ΔE 0〜3。既定 0.5。0 = しない)。大きなグラデーションの一部とわかった箇所は、1 色にそろえません。",
            "塗りつぶしの箇所がきれいに 1 色になり、小さく記録できます。",
            "上げすぎると、見分けられないほど薄い、または狭いグラデーションが段になって見えることがあります。",
            "Replaces the faint wobble left in filled areas with the local average color. Areas whose colors vary by at most this much count as flat (ΔE 0–3, default 0.5, 0 = off). Parts of a large gradient are detected and never unified.",
            "Filled areas become truly one color and are stored small.",
            "Too high can turn gradients that are too faint or too small to detect into visible steps.");

        public static readonly LocText OptimizeMirror = S("線対称の差をそろえる (ΔE)", "Even out mirrored pixels (ΔE)",
            "線対称の絵で、左右 (上下) で対になる画素の色の差がこの値以下なら、間の色にそろえます (ΔE 0〜6。既定 2。0 = しない)。線対称でない絵では何もしません。",
            "反対側のブロックを共有しやすくなり、容量が減ります。",
            "上げるほど、左右のわずかな陰影の違いが失われます。",
            "In symmetric pictures, a pair of mirrored pixels whose colors differ by at most this much is set to the color in between (ΔE 0–6, default 2, 0 = off). Does nothing to pictures that are not symmetric.",
            "Blocks are shared with the other side more easily, so the data shrinks.",
            "Higher loses slight shading differences between the sides.");

        public static readonly LocText OptimizeRedraw = S("外れた画素の描き直し (画素)", "Redraw outlying pixels (px)",
            "ほんの数画素だけ合わないせいで縮小・共有できないブロックで、その画素を描き直して、縮小・共有できるようにします。16 x 16 のブロックあたり、描き直してよい画素の数です (0〜16。既定 3。0 = しない)。",
            "縮小・共有できるブロックが増え、容量が減ります。",
            "上げるほど、小さな点や線の端が消えやすくなります。",
            "When a block cannot be shrunk or shared only because a few pixels do not fit, redraws those pixels so that it can. This is how many pixels may be redrawn per 16 x 16 block (0–16, default 3, 0 = off).",
            "More blocks are shrunk and shared, so the data shrinks.",
            "Higher makes small dots and line ends disappear more easily.");

        public static readonly LocText OptimizeStray = S("はぐれた画素を消す基準 (ΔE)", "Remove stray pixels above (ΔE)",
            "まわりのどの色とも違う、1 画素だけのはぐれた点を、まわりの色にします。まわりとの差がこの値以上の点が対象です (ΔE 10〜100。既定 80。100 = しない)。下げるほど、目立たない点まで消します。",
            "ごみのような点が消え、圧縮で周りがにじむのも防げます。",
            "下げすぎると、瞳のハイライトや星など、意図した 1 画素の点も消えます。",
            "Replaces lone single pixels unlike any color around them with the surrounding color. Applies to dots that differ from their surroundings by at least this much (ΔE 10–100, default 80, 100 = off). Lower removes less noticeable dots too.",
            "Removes speck-like dots, and keeps compression from smearing around them.",
            "Too low also removes intended one-pixel dots, such as eye highlights and stars.");

        public static readonly LocText OptimizeSpot = S("共有で現れる点を薄める基準 (ΔE)", "Soften dots from sharing above (ΔE)",
            "共有したブロックで、共有元にだけある点や小さな模様が、別の場所にも現れるのを薄めます。本来の色との差がこの値以上の点が対象です (ΔE 1〜10。既定 8。10 = しない)。下げるほど、小さな差まで薄めます。",
            "共有のせいで、無いはずの点が見えるのを防ぎます。",
            "下げるほど、共有元の側の小さな点や模様も薄くなります。",
            "Softens dots and small patterns that exist only in the source of a shared block but show up elsewhere. Applies to dots that differ from the proper color by at least this much (ΔE 1–10, default 8, 10 = off). Lower softens smaller differences too.",
            "Keeps dots that should not be there from appearing because of sharing.",
            "Lower also fades small dots and patterns in the source itself.");

        public static readonly LocText OptimizeSeam = S("つなぎ目をなじませる基準 (ΔE)", "Blend seams above (ΔE)",
            "共有したブロックと、となりのブロックとの境目の色のずれをなじませます。ずれがこの値以上の境目が対象です (ΔE 1〜10。既定 8。10 = しない)。下げるほど、小さなずれまでなじませます。",
            "ブロックの形の境目が見えにくくなります。",
            "下げるほど、境目のまわりの色が元の絵から少しずつ変わり、圧縮で縮みにくくなることがあります。",
            "Blends color offsets at the borders between shared blocks and their neighbors. Applies to borders whose offset is at least this much (ΔE 1–10, default 8, 10 = off). Lower blends smaller offsets too.",
            "Block-shaped borders become harder to see.",
            "Lower shifts more colors around the borders away from the original, which may compress slightly worse.");

        public static readonly LocText Lz4AwareCost = S("LZ4 で圧縮したあとの大きさで損得を判断", "Judge costs after LZ4",
            "縮小・共有・区間の分け方などの損得を、AssetBundle の LZ4 で圧縮したあとの大きさで判断します。Sprite の頂点・三角形のデータは LZ4 でよく縮み (約 55 %)、インデックスの ASTC はあまり縮まない (約 85 %) ので、四角形 1 つの重みを約 0.65 倍にします。",
            "配布サイズ (LZ4 の AssetBundle) が少し小さくなります。処理時間はほぼ変わりません。",
            "四角形 (区間) が増え、圧縮前の大きさ・描く頂点の数は少し増えることがあります。縮小が増える分、画質が少し下がることがあります。",
            "Judges the trade-offs of shrinking, sharing and splitting areas by their size after the AssetBundle's LZ4 compression. Sprite vertex/triangle data shrinks well with LZ4 (about 55 %) while the index's ASTC barely does (about 85 %), so one quad is weighted about 0.65×.",
            "Slightly smaller download size (LZ4 AssetBundles). Build time is about the same.",
            "More quads (areas): the uncompressed size and vertex count may grow a little. More shrinking may lower quality slightly.");

        public static readonly LocText NoPadding = S("のりしろを用いない (ポイント推奨)", "No padding (Point recommended)",
            "インデックスの区間のまわりに、となりの画素の色を入れた 1px ののりしろ (バイリニアでとなりの区間の色を拾わないためのもの。色違いなしで FSR 1 なら 2px) を作らず、区間を詰めて並べます。帯の高さも、のりしろの分だけ高くなります (圧縮のブロックの倍数)。補間しない (Point) では見た目は変わりません。",
            "インデックスが小さくなります (区間・帯ごとの 2px の分。目安 5〜10 %)。",
            "バイリニアでは、区間の境目でとなりの区間の色を半テクセル分拾い、境目に細い筋が出ることがあります (補間しない (Point) 向け)。追加の色違いではベースと同じです。",
            "Packs index areas without the 1 px padding of neighbor colors around each area (which keeps bilinear filtering from picking up a neighboring area; 2 px with FSR 1 in sets without variants). Bands also grow by the padding (a multiple of the compression block). No visual change with Point filtering.",
            "Smaller index (2 px per area and band; roughly 5–10 %).",
            "With bilinear filtering, area borders pick up half a texel of the neighboring area and may show thin lines (meant for Point). Additional variants use the base's setting.");

        public static readonly LocText QualityMetric = S("画質の測り方", "Quality metric",
            "品質レポート・自動調整の判定・パレットの圧縮の選び方で、元画像との近さを何で測るかです (既定 FLIP)。どれも dB で表し、大きいほど近いです。\n・FLIP: 2 枚を同じ場所で切り替えて見たときに気づく差。目の解像度で見えない細かさを落としてから比べます。\n・SSIM: 明るさ・コントラスト・模様の似かた (7 × 7 の窓)。\n・PSNR: 画素ごとの誤差の大きさ。",
            "FLIP は、わずかに縮小したときのような、見た目ではほとんど分からない輪郭の変化を PSNR・SSIM ほど重く見ません。",
            "測り方を変えると、目標 (目安より何 dB 上) の意味も変わります。FLIP は計算が少し重めです。",
            "What measures closeness to the originals in the quality report, auto-tune judging and palette compression choice (default FLIP). All are in dB; higher is closer.\n- FLIP: the difference you notice when flipping between the two images; detail the eye cannot resolve is filtered out first.\n- SSIM: similarity of brightness, contrast and structure (7 × 7 window).\n- PSNR: per-pixel error.",
            "FLIP does not punish barely visible edge changes, such as a slight downscale, as hard as PSNR and SSIM.",
            "Changing the metric also changes what the target (dB above the reference) means. FLIP takes a little longer to compute.");
        public static readonly LocText SubAssetPattern = new LocText("サブアセットの正規表現", "Sub-asset regex",
            "1 枚の画像 (1 つの .svcset) に複数の Sprite を入れるときに使います。画像の名前 (拡張子なし) に当てて、(?<group>…) を組 (色違い)、(?<sub>…) をサブアセット (Sprite) の名前にします。\n例: red_1, red_2, blue_1, blue_2 → ^(?<group>.+)_(?<sub>\\d+)$ で、色違い 2 つ (red, blue)・Sprite 2 つ (1, 2)。\n同じサブアセットの画像は、どの組でも同じ大きさにしてください。画像の無い組み合わせ (def_2 が無いなど) があってもビルドできます (ほかの色違いの絵を使います)。(?<group>…) を書かなければ、全部が別々の Sprite (色違いなし) です。空欄なら、1 つの Sprite の色違いとして作ります。",
            "Puts several sprites into one image (one .svcset). The regex is matched against each image name (no extension): (?<group>…) is the group (color variant) and (?<sub>…) the sub-asset (sprite) name.\nExample: red_1, red_2, blue_1, blue_2 with ^(?<group>.+)_(?<sub>\\d+)$ gives 2 variants (red, blue) and 2 sprites (1, 2).\nImages of the same sub-asset must have the same size in every group. Missing combinations (no def_2, for example) are fine; another variant's image is used there. Without (?<group>…) every image is a separate sprite. Leave empty for color variants of a single sprite.");
        public static readonly LocText SubAssetGuess = new LocText("サブアセット正規表現を自動入力", "Guess the sub-asset regex",
            "画像の名前から、組 (色違い) とサブアセット (Sprite) に分ける正規表現を推測して入れます。どちらが色違いかは、画像の大きさ・形が似ている方で決めます。単体の画像の色違いなら空欄にします。\nもう一度押すと、今の分け方とは違う候補に順に切り替わります。",
            "Guesses the regex that splits the names into groups (color variants) and sub-assets (sprites). Images alike in size and shape are taken as color variants. Left empty if they are variants of one image.\nPress again to step through the other ways to split them.");
        public static readonly LocText SubAssetSwap = new LocText("組と入れ替え", "Swap with group",
            "正規表現の (?<group>…) と (?<sub>…) を入れ替えます。", "Swaps (?<group>…) and (?<sub>…) in the regex.");
        public static readonly LocText SetSprites = new LocText("Sprite (全部)", "Sprites (all)",
            "このセットに入っている Sprite (サブアセット)。どれも同じインデックス・パレット・マテリアルを使います。", "Sprites (sub-assets) in this set. They share the index, palette and material.");
        public static readonly LocText UniformBlockDeltaE = S("単色とみなす色の差 (ΔE)", "Uniform block tolerance (ΔE)",
            "インデックスの ASTC のブロック (例: 8 × 8 画素) のうち、全部の色違いで描いた色が、ブロックの中のある画素の色からどれもこの差 (ΔE) 以内なら、そのブロックを単色にします (既定 1、0 でしない)。同じ色の単色ブロックはバイト列も同じになるので、LZ4 で縮みます。",
            "上げるほど単色にするブロックが増え、LZ4 で圧縮したあとが小さくなります。",
            "上げすぎると、なめらかなグラデーションが段になって見えることがあります。",
            "Index ASTC blocks (e.g. 8 × 8 pixels) whose colors, drawn in every variant, are all within this ΔE of one pixel in the block become single-color blocks (default 1; 0 = off). Single-color blocks of the same color have identical bytes, so LZ4 shrinks them.",
            "Higher makes more blocks single-color and the LZ4-compressed size smaller.",
            "Too high can make smooth gradients look banded.");
        public static readonly LocText RdoLz4 = S("RDO (LZ4 向け) (ΔE)", "RDO (for LZ4) (ΔE)",
            "配布サイズを減らすために、増えてよい色の誤差です (ΔE 0〜10。既定 1)。ASTC のブロックを、少し前の似たブロックと同じバイト列に置き換えて、LZ4 (AssetBundle の圧縮) で縮みやすくします。実際に描かれる色で比べ、置き換えで増えるブロック内の誤差 (二乗平均) がこの値以内のときだけ置き換えます。ΔE 1 は、並べて見比べてやっと分かるくらいの差です。0 でも、誤差がほとんど増えない置き換えはします (「パレットの位置を丸める」がオンのとき)。モバイル向け (ASTC) のデータだけに効きます。",
            "配布サイズ (LZ4 で圧縮したアセットバンドル) が小さくなります。",
            "上げるほど画質が下がります。2 を超えると、なめらかな箇所でブロックの形が見えやすくなります。実行時のメモリは変わりません。PC 向け (BC7) には効きません。",
            "How much color error may be added to shrink the download (ΔE 0–10, default 1). ASTC blocks are replaced by the exact bytes of a similar recent block so LZ4 (AssetBundle compression) shrinks them better. The colors actually drawn are compared, and a block is replaced only if the error it adds (root mean square within the block) is at most this. ΔE 1 is barely noticeable side by side. Even at 0, replacements that barely change the error are made (when palette positions are snapped). Only affects the mobile (ASTC) data.",
            "Smaller download size (LZ4-compressed AssetBundles).",
            "Higher lowers quality; above 2, block shapes start to show in smooth areas. Runtime memory is unchanged. No effect on PC (BC7).");

        public static readonly LocText SizeTarget = S("配布時の容量の目標 (%)", "Distribution size target (%)",
            "色違いなしのセットの、配布時 (LZ4 圧縮後) の容量比の目標です (0 = 決めない)。品質レポートの「配布時」がこの値に収まるまで、「RDO (LZ4 向け)」を自動で強めます。収まる中で一番弱い度合いを使います。",
            "解像度を下げずに、狙った大きさにできます。背景のような不透明な絵では、縮小率 1・拡大記録オフ・縮小記録オフと組み合わせると、縮小するより細部が残ります。",
            "小さくなるのは配布サイズだけで、実行時のメモリは変わりません (メモリも減らすなら縮小率を下げてください)。崩れが目立つ手前 (RDO ΔE 2) で止めるので、低すぎる値には届かないことがあります。",
            "Target size ratio after LZ4 for sets without variants (0 = none). \"RDO (for LZ4)\" is strengthened automatically until the distribution size in the report fits; the weakest strength that fits is used.",
            "Hits the size you want without lowering the resolution. For opaque images such as backgrounds, use it with downscale 1, magnify off and shrink off: more detail survives than with downscaling.",
            "Only the download size shrinks; runtime memory is unchanged (lower the downscale for that). It stops at RDO ΔE 2, before damage shows, so very low targets may be missed.");

        public static readonly LocText BatchSection = new LocText("まとめて作る", "Batch build",
            "フォルダの中の画像を、名前 (正規表現) か、画像を見比べて「一緒に作る組」に分け、組ごとに .svcset を作ります。",
            "Splits the images in a folder into groups, by name (regex) or by comparing the images, and builds one .svcset per group.");

        public static readonly LocText BatchFolder = new LocText("探すフォルダ", "Folder",
            "画像を探すフォルダ (Assets の中)。空なら Assets 全体。", "Folder to search for images (inside Assets). Empty = all of Assets.");

        public static readonly LocText BatchRecursive = new LocText("下のフォルダも探す", "Include subfolders", "オンなら、下のフォルダの画像も探します。", "When on, images in subfolders are included.");

        public static readonly LocText BatchMode = new LocText("組の作り方", "Group by",
            "名前 (正規表現) = 画像のパスに正規表現を当てて分けます。\n画像を見比べて自動 = 大きさが同じで、形・輪郭の位置・色の分かれ方が似ている画像を、色違いの組にします。名前は、組の中で辞書順の先頭の画像になります。似た画像の無い画像は使いません。",
            "Names (regex) = splits by matching a regular expression against the image paths.\nCompare the images = groups images of the same size whose shape, outline positions and color regions look alike as color variants. The set is named after the first image in dictionary order. Images without a match are skipped.");

        public static readonly LocText BatchSimilarity = new LocText("似ている度の下限 (%)", "Minimum similarity (%)",
            "これ以上似ている画像を色違いの組にします (50〜100。既定 80)。色だけが違う画像はたいてい 90 以上、昼と夜のように明るさが大きく違うものは 80 前後、別の絵は 60 以下になります。別の絵が混ざるなら上げ、色違いが分かれてしまうなら下げてください。「組を確認」のあとに動かすと、すぐ分け直します。",
            "Images at least this similar become color variants (50-100, default 80). Images that differ only in color usually score 90 or more, ones with very different lighting (day and night) around 80, and different pictures 60 or less. Raise it if unrelated pictures get mixed in, lower it if variants are split. Moving it after Preview groups regroups at once.");

        public static readonly LocText BatchSubAssets = new LocText("サブアセットもまとめる", "Combine sub-assets",
            "同じフォルダの組のうち、色違いの名前が共通で部品の名前だけが違うものを、1 つの .svcset (サブアセット) にまとめます。サブアセットの正規表現は組ごとに自動で入ります。\n例: red_1・blue_1 の組と red_2・blue_2 の組 → 色違い 2 × Sprite 2。1 枚だけの red_3 も加わります。\ncoat_1・coat_2 と hat_1・hat_2 のように、番号だけが共通のものは別の品物とみなします。部品が 8 個を超えるときもまとめません。",
            "Combines groups in the same folder that share the variant names and differ only in the part name into one .svcset (sub-assets). The sub-asset regex is filled in for each group.\nExample: the groups red_1, blue_1 and red_2, blue_2 become 2 variants × 2 sprites. A lone red_3 is added too.\nGroups that share only numbers, such as coat_1, coat_2 and hat_1, hat_2, are treated as different items. More than 8 parts are not combined either.");

        public static readonly LocText BatchAcrossFolders = new LocText("別のフォルダの画像とも組にする", "Group across folders",
            "オンなら、red/coat.png と blue/coat.png のように、別のフォルダにある画像も色違いの組にします。オフなら、同じフォルダの画像だけを見比べます。",
            "When on, images in different folders (red/coat.png and blue/coat.png) can be grouped too. When off, only images in the same folder are compared.");

        public static readonly LocText BatchPattern = new LocText("組の正規表現", "Group regex",
            "画像のパス (Assets/… の形) に当てる正規表現。当たらない画像は使いません。名前付きグループ set (?<set>…) の値が同じ画像を 1 組にします (無ければ 1 番目のグループ、それも無ければ当たった文字列全体)。組の中は、パスの順に色違い 0, 1, 2… になります。\n例: /(?<set>[^/]+?)_\\d+\\.png$ → coat_1.png・coat_2.png を「coat」の組に。",
            "A regular expression matched against each image path (Assets/…). Unmatched images are skipped. Images with the same value of the named group set (?<set>…) form one group (else the first group, else the whole match). Within a group, variants are numbered 0, 1, 2… in path order.\nExample: /(?<set>[^/]+?)_\\d+\\.png$ groups coat_1.png and coat_2.png into \"coat\".");

        public static readonly LocText BatchOutput = new LocText("保存先", "Output",
            "組ごとの .svcset のパス (拡張子は省けます)。{dir} = 組の先頭の画像のフォルダ、{set} = 組の名前。正規表現の置換 ($1・${名前}) も使えます (組の先頭の画像に当てた結果)。\n例: {dir}/{set} → 画像と同じフォルダ / Assets/Out/${set}",
            "Path of each group's .svcset (extension optional). {dir} = folder of the group's first image, {set} = group name. Regex substitutions ($1, ${name}) also work (from the first image's match).\nExample: {dir}/{set} → next to the images / Assets/Out/${set}");

        public static readonly LocText BatchSkip = new LocText("変更が無ければ飛ばす", "Skip if up to date",
            "元画像・設定が前に作ったときと同じなら作り直しません。", "Doesn't rebuild when the sources and settings are the same as last time.");

        public static readonly LocText BatchKeepSettings = new LocText("既存のセットの設定を残す", "Keep settings of existing sets",
            "オンなら、保存先に .svcset がすでにある組は、その .svcset に入っている設定 (とプリセット) で作り直します。このウィンドウの設定は、新しく作る組だけに使います。オフなら、すべての組をこのウィンドウの設定で作り直します。",
            "When on, groups whose .svcset already exists are rebuilt with the settings (and preset) stored in it, and this window's settings are used only for new ones. When off, every group uses this window's settings.");

        public static readonly LocText BatchPreview = new LocText("組を確認", "Preview groups", "作らずに、どう組に分けるかを一覧にします。", "Lists the groups without building.");

        public static readonly LocText BatchBuild = new LocText("一括ビルド", "Batch build", "組ごとに .svcset を作ります (作る前に組の数を確認します)。", "Builds a .svcset for each group (asks first, showing the number of groups).");

        public static readonly LocText Preset = new LocText("プリセット", "Preset",
            "写真用・課金スキン用など、用途ごとの設定をまとめたアセットです (Project の Create > Sprite Variant Compressor > Build Preset。git で共有できます)。プリセットで固定した項目は、いつもプリセットの値になり、自動調整も変えません。固定していない項目は、選んだときの最初の値になります。",
            "An asset holding the settings for one kind of image, such as photos or paid skins (Create > Sprite Variant Compressor > Build Preset; shareable with git). Settings locked in the preset always use its value and auto-tune won't change them. Unlocked ones are just starting values.");
        public static readonly LocText UseSkinning = new LocText("Skinning Editor のデータを使う", "Use Skinning Editor data",
            "オンなら、元画像を先頭から見て、最初に見つかった Skinning Editor のメッシュ・ボーン・ウェイト (2D Animation) を、できる Sprite に入れます。元画像と同じボーンなので、元画像用の SpriteSkin とアニメーションがそのまま使えます。\n編集用の画像で取り込んだものがあれば、そちらを優先します。複数の Sprite を入れたセット・追加の色違いでは使えません。",
            "When on, the mesh, bones and weights of the first source image that has Skinning Editor data (2D Animation) are put into the generated Sprite. The bones are the same, so the SpriteSkin and animations made for the source image keep working.\nData imported from the edit image takes priority. Not available for sets with several sprites or add-on sets.");
        public static readonly LocText InspectorTabs = new LocText("設定とビルド", "Settings and build");
        public static readonly LocText InspectorResult = new LocText("結果", "Result");
        public static readonly LocText UiScale = new LocText("UI の拡大率", "UI scale",
            "このウィンドウの文字や項目の大きさです (100〜200 %)。このコンピューターに保存されます。",
            "Size of text and controls in this window (100–200 %). Saved on this computer.");

        public static readonly LocText FilterMode = S("フィルターモード", "Filter mode",
            "このパッケージはインデックスを色にしてから混ぜるので、混ぜる画素の数だけインデックスとパレットを読みます (普通の画像のバイリニアは GPU が 4 画素をまとめて読むので 1 回)。バイリニア … 近くの 4 画素を混ぜる (読み込み 4 + 4) / ポイント … 一番近い 1 画素をそのまま描く (1 + 1。ドット絵向け) / FSR 1 … 拡大して描く箇所 (縮小率・縮小記録した箇所、画面に大きく出したとき) だけ、AMD FidelityFX Super Resolution 1 の拡大 (EASU) で、まわり 12 画素から境目の向きを求めて境目に沿って混ぜる (12 + 12。まわりが同じ色なら 1 + 1)。それ以外はバイリニアと同じです。等倍で描くときはどれも同じ見た目です。\nFSR 1 で縮小率が 1 未満なら、階段状の輪郭・点線になった斜めの線を、縮小する前に線に沿ってならし、そこは拡大記録もしません (そのままだと段が強まって線が濃くなり、まっすぐな線がうねるため)。FSR 1 とバイリニアの使い分けは、下の「FSR 1 を使う条件」で決めます。",
            "ポイントはドット絵がくっきりし、読み込みも 4 分の 1 です。FSR 1 は拡大した箇所の線・境目がぼけにくく、リンギング (境目のまわりの縞) も出ません。縮小率を 1 未満にしたセットでは、試した絵で画質 −0.1〜+1.1 dB・容量 0〜−15 % でした。",
            "ポイントは画素の形が目立ちます。ポイントで縮小記録した箇所は粗い画素で描かれます。FSR 1 は拡大した箇所の読み込みが 3 倍ほどになります。縮小率 1 では縮小記録した箇所しか変わらず、効果はほとんどありません。",
            "Indices are turned into colors before blending, so the index and palette are read once per blended pixel (a normal bilinear image is one read, since the GPU reads the 4 pixels at once). Bilinear … blends the 4 nearest pixels (4 + 4 reads) / Point … draws the nearest pixel as is (1 + 1, for pixel art) / FSR 1 … only where the image is magnified (downscaled or shrunk areas, or when drawn larger on screen), uses the AMD FidelityFX Super Resolution 1 upscaler (EASU): it finds the edge direction from 12 nearby pixels and blends along the edge (12 + 12 reads; 1 + 1 where they all match). Elsewhere it is the same as Bilinear. All look the same at 1:1.\nWith FSR 1 and downscale below 1, stair-stepped edges and slanted lines broken into dots are smoothed along the line before downscaling, and those spots are not recorded magnified (otherwise the steps get stronger, lines look darker and straight lines wobble). \"Use FSR 1\" below sets how it is split with bilinear.",
            "Point keeps pixel art crisp with a quarter of the reads. FSR 1 keeps lines and edges sharper where magnified, without ringing. With downscale below 1, the tested images gave −0.1 to +1.1 dB quality and 0 to −15 % size.",
            "Point shows pixels. Areas shrunk with Point are drawn as coarse pixels. FSR 1 reads about 3 times as much where magnified. At downscale 1 only shrunk areas change, so it has little effect.");

        public static readonly LocText EasuUse = S("FSR 1 を使う条件", "Use FSR 1",
            "FSR 1 で描く箇所の決め方です。\n・バイリニアと使い分ける (既定) … 圧縮まで終わった絵を、ブロックのまとまり (描く四角形) ごとに FSR 1 とバイリニアの両方で描いてみて、元画像に近い方を選びます。拡大記録・通常・縮小記録のどれでも選びます。等倍と、2 倍に拡大した表示の両方で比べ、差がほとんどなければ、読み込みの少ないバイリニアにします。\n・拡大記録には使わない … 拡大記録の箇所はいつもバイリニア。ほかは、拡大して描く箇所を FSR 1 にします。\n・一定以下の倍率で使う … 下の「FSR 1 を使う倍率」だけで決めます (0.88 までの描き方)。\n・常に使う … 等倍や、少し縮小して描く箇所も FSR 1 にします。\n縮小率が 1 未満のとき、上の 2 つでは拡大記録のテクセルを、線をならす前の元画像からバイリニア向きに作り、「常に使う」では FSR 1 で描いた結果が合うように作ります。",
            "小さな文字・細かい模様がにじまず、輪郭は FSR 1 でくっきりします。選んだ結果は頂点の UV の符号に入れるので、画像もデータの量も増えません。",
            "選び方は四角形ごとなので、1 つの四角形の中では使い分けられません。「常に使う」は読み込みが一番多く、縮小して表示したときに少しちらつくことがあります。",
            "How to decide which parts use FSR 1.\n- Choose per area (default): after compression, each drawn quad is rendered with both FSR 1 and bilinear, and the one closer to the original is used, for magnified, normal and shrunk areas alike. It compares at 1:1 and at 2x zoom, and picks bilinear (fewer reads) when they are about equal.\n- Not on magnified areas: magnified-record areas always use bilinear; elsewhere FSR 1 is used where drawn enlarged.\n- Up to a scale: decided only by \"FSR 1 up to scale\" below (how 0.88 and earlier worked).\n- Always: also at 1:1 and when drawn slightly reduced.\nWith downscale below 1, the first two make magnified texels for bilinear from the original before line smoothing; Always makes them match the result drawn by FSR 1.",
            "Small text and fine patterns stay readable while outlines stay crisp with FSR 1. The choice is stored in the sign of the vertex UV, so neither the image nor the data grows.",
            "The choice is per quad, so it can't differ within one quad. Always reads the most and may shimmer slightly when drawn reduced.");

        public static readonly LocText LeaveFsrToScreen = S("画面全体の FSR 1 に任せる", "Leave it to the screen's FSR 1",
            "URP アセットの Render Scale が 1 未満で、Upscaling Filter が FidelityFX Super Resolution 1.0 のカメラでは、画像側の FSR 1 を使わず、バイリニアで描きます。描き終わった画面が、あとで 1 回まとめて FSR 1 で拡大されるためです。\nそれ以外のとき (Render Scale が 1、Overlay の Canvas など) は、画像側の FSR 1 で描きます。描くときに自動で切り替わります。",
            "境目を 2 回くっきりさせて輪郭が硬くなるのを防ぎます。画像ごとの読み込みも 12 + 12 回から 4 + 4 回に減ります。",
            "画面の解像度より大きく引き伸ばした絵は、画面全体の FSR 1 では補えないので、画像側の FSR 1 よりぼけます。",
            "On cameras where the URP asset has Render Scale below 1 and Upscaling Filter set to FidelityFX Super Resolution 1.0, the image is drawn with bilinear instead of its own FSR 1, because the finished screen is upscaled once with FSR 1 afterwards.\nOtherwise (Render Scale 1, Overlay canvases and so on) the image's own FSR 1 is used. It switches automatically when drawing.",
            "Avoids sharpening edges twice, which makes outlines harsh, and cuts the reads per pixel from 12 + 12 to 4 + 4.",
            "The screen's FSR 1 can't make up for images enlarged beyond the render resolution, so those look softer than with the image's own FSR 1.");

        public static readonly LocText EasuMaxScale = S("FSR 1 を使う倍率", "FSR 1 up to scale",
            "「FSR 1 を使う条件」が「一定以下の倍率で使う」のときの値です。描く大きさに対するテクセルの細かさ (1 画面画素に何テクセル入るか。縦横の大きい方) がこの値以下の箇所を FSR 1 で描き、それより細かい箇所はバイリニアで描きます。0.99 なら少しでも拡大して描く箇所だけ (縮小率を下げた箇所・縮小記録の箇所・カメラで拡大した箇所)。1 にすると等倍の箇所も FSR 1 にします。拡大記録の箇所は、等倍で描くときはバイリニア、画面に大きく出したときは FSR 1 です。FSR 1 の重みは倍率によらず同じ (まわりのテクセルの並びだけで決まる) なので、元の画像が何倍だったかではなく、どこから使うかだけを決めます。",
            "元の画像がすでに縮小されたもので、等倍で描くときも境目をくっきりさせたいときに 1 にできます。",
            "等倍の箇所は画素の中心で描くとほぼ元のテクセルのままなので、1 にしても見た目はほとんど変わらず、読み込みだけ増えることがあります。",
            "Used when \"Use FSR 1\" is \"Up to a scale\". Parts drawn with at most this many texels per screen pixel (the larger of x and y) use FSR 1; finer parts use bilinear. 0.99 means only parts drawn magnified at all (downscaled sets, shrunk areas, camera zoom). 1 also covers parts drawn at 1:1. Magnified-record areas use bilinear at 1:1 and FSR 1 when drawn larger on screen. FSR 1's weights don't depend on the scale (only on the surrounding texels), so this only sets where it's used, not how strong it is.",
            "Set it to 1 when the source was already downscaled and you want crisp edges at 1:1 too.",
            "At 1:1, sampling at pixel centers mostly returns the texel itself, so 1 may change little while adding reads.");

        public static readonly LocText SnapPaletteCoords = S("パレットの位置を丸める", "Snap palette lookups",
            "インデックスが指すパレットの位置を、一番近いマスの中心に丸めて読みます。オフなら値どおりの位置で読み、マスの間の色も混ぜて使います (ASTC の誤差でわずかにずれた分も、となりのマスの色が少し混ざります)。",
            "圧縮の誤差が半マス未満なら色が正確に戻ります。インデックスの誤差に強くなり、4 画素が同じ値になる箇所が増えて描画も少し軽くなります。",
            "マスの間の色を使えないので、なめらかなグラデーション (半透明へのぼかしも) が段になることがあります。なだらかなグラデーションが大半の絵は、オフにすると段が見えにくくなります (「画像の特徴から値を設定」がオフにします。パレットの大きさは 48 以下で)。輪郭や模様の多い絵は、オンの方がきれいです。区画のマップの「描画結果」「差」で見比べてください。",
            "Rounds the palette position the index points to to the nearest cell center. If off, the exact position is read and colors between cells are blended (small ASTC errors blend in a bit of the neighboring cell).",
            "Colors come back exactly when the compression error is under half a cell. More robust to index errors, and more places where all 4 pixels match, so drawing gets a bit lighter.",
            "Colors between cells can't be used, so smooth gradients (including fades to transparent) may band. Turn it off for pictures that are mostly gentle gradients (\"Set values from image features\" does so; keep the palette at 48 or smaller). Pictures with many outlines or patterns look better with it on. Compare with the \"Rendered\" and \"Difference\" views of the area map.");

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
            "Tight … 帯ごとの区間の四角形で、透明な箇所をなるべく描かない / Full Rect … 四角形 1 枚 (インデックスは詰めない。uGUI の Sliced などに)。",
            "Tight は透明な箇所を描かないので GPU の負荷が下がり、インデックスも詰められます。Full Rect は 9 スライスなどが使えます。",
            "Tight は四角形 (頂点) が増えます。Full Rect は詰め・縮小・拡大・共有が使えず、透明な箇所も描きます。",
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
        public static readonly LocText DifferenceTuningHelp = new LocText(
            "表情差分のように、ある色違いだけ絵が大きく違うブロックは、共通のブロックとは別に、その色違い専用のインデックスのブロックを持ちます (常に有効。詰めるとき、色違いが 2〜20 のとき)。ほかの色違いはそのブロックを使わず、その色違いは共通のブロックを使いません (描くときに Sprite の四角形を色違いで出し分けます)。\n下は「その色違いだけ違う箇所」の見つけ方です。色違いどうしを比べて、ほかの色違いから予想した色と大きく違う画素を探します。ブロックの不透明な画素のうち 15 % 以上 (16 画素以上) が違えば、その色違い専用のブロックにします。",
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
            "ふちのにじみ (アンチエイリアス) まで違う箇所に入り、境目がきれいになります。",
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
        public static readonly LocText MeasureQuality = S("画質を計測する", "Measure quality",
            "できあがりがどれくらい元画像に近いかを「画質の測り方」で計算して、インスペクタに表示します。ゲームのデータには入りません。自動調整がオンのときは必ず計測します。",
            "設定を変えたときに、画質がどう変わったかを数字で比べられます。",
            "ビルドが少し遅くなります。",
            "Calculates how close the result is to the originals (with \"Quality metric\") and shows it in the Inspector. Not included in the game data. Always measured while auto-tune is on.",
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

        public static readonly LocText SeedTries = S("種を試す数", "Seeds to try",
            "乱数の種を変えて色の並べ方を何通りか作り、描いた絵が一番元画像に近いものを使います。1 = 「乱数の種」だけ。最初の 2 通りの画質がほとんど同じなら、残りは試しません。",
            "既定の 3 で、種による画質のぶれが 1 のときの 6 割ほどになります。4 より増やしても、画質はあまり上がりません。色の少ない絵・グラデーションの絵で、運の悪い並び方を引いたときに効きます。",
            "1 つ試すごとにビルドが約 1 秒延びます。",
            "Builds several color layouts with different random seeds and uses the one whose drawn result is closest to the source. 1 = only the seed below. If the first two are almost the same, the rest are skipped.",
            "The default 3 cuts the quality variation between seeds to about 60 %; going above 4 gains little. Helps when a picture with few colors or smooth gradients gets an unlucky layout.",
            "Each try adds about 1 second to the build.", true);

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
            "1 色目を描いた普通の Sprite 画像 (<名前>_Edit.png) を書き出します。元画像が無くても書き出せます。今の Physics Shape とピボットが設定されているので、Sprite Editor で直してから「取り込む」を押してください。",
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
            "全部の色違いを縦に並べたプレビューをシーンに作ります。", "Creates a preview in the scene with every variant in a column.");

        public static readonly LocText PlaceOriginals = new LocText("シーンにオリジナルを並べる", "Place originals in scene",
            "元画像を、「シーンにプレビューを並べる」の色違いとぴったり重なる位置・大きさで、別の親の下に並べます。親の表示を切り替えると見比べられます。元画像が Sprite として読み込まれている必要があります。",
            "Places the source images under a separate parent, exactly where \"Place preview in scene\" puts the variants. Toggle the parents to compare. The source images must be imported as sprites.");

        public static readonly LocText ImportRetouched = new LocText("手直し画像をインポート", "Import retouched images",
            "ビルドで手本にした絵を、Sprite としてプロジェクトに入れます (.svcset のとなりの「〜_Retouched」フォルダ)。AI などの手直しを当てた元画像で、waifu2x を使うセットでは、それを 2 倍に拡大したものです。シーンでの大きさは元画像と同じです。元画像のファイルは変わりません。\n「waifu2x の参考度合い」が 1 以上か、「ビルドの前に AI に手直しさせる」がオンでビルドしたセットで使えます。",
            "Adds the pictures the build used as its reference to the project as sprites (in a \"..._Retouched\" folder next to the .svcset): the source images with AI or other retouches applied, enlarged 2x if the set uses waifu2x. They appear at the same size as the originals in a scene. The source files are untouched.\nAvailable for sets built with \"waifu2x reference strength\" above 0 or \"Let AI retouch before building\" on.");

        public static readonly LocText PreviewUi = new LocText("シーンにプレビューを並べる (uGUI)", "Place uGUI preview in scene",
            "Canvas を作り、全部の色違いを Image (SpriteVariantImage) で縦に並べます。UI 用マテリアルがあるセットだけ。",
            "Creates a Canvas with every variant in a column as Images (SpriteVariantImage). Only for sets with a UI material.");

    }
}
