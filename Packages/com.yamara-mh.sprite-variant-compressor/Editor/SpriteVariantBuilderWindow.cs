using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    public sealed class SpriteVariantBuilderWindow : EditorWindow
    {
        const string NameControl = "SVC_SetName";

        [SerializeField] List<Texture2D> sources = new List<Texture2D>();
        [SerializeField] string setName = "";
        [SerializeField] DefaultAsset outputFolder;
        [SerializeField] SpriteVariantBuildSettings settings = new SpriteVariantBuildSettings();
        [SerializeField] string lastPath;
        // 正規表現でまとめて作る
        [SerializeField] bool batchOpen;
        [SerializeField] DefaultAsset batchFolder;
        [SerializeField] string batchPattern = @"/(?<set>[^/]+?)_\d+\.(png|psd|tga)$";
        [SerializeField] string batchOutput = "{dir}/{set}";
        [SerializeField] bool batchRecursive = true;
        [SerializeField] bool batchSkipUpToDate = true;
        List<SVCBatch.Group> _batchPlan;
        string _batchError;
        Vector2 _batchScroll;

        ReorderableList _list;
        SerializedObject _so;
        Vector2 _scroll;
        string _lastFocused;


        [MenuItem("Window/2D/Sprite Variant Compressor Builder")]
        public static SpriteVariantBuilderWindow Open()
        {
            var w = GetWindow<SpriteVariantBuilderWindow>("Sprite Variant Compressor");
            w.minSize = new Vector2(400, 460);
            return w;
        }

        [MenuItem("Assets/Sprite Variant Compressor/Build Variant Set From Selection", false, 2000)]
        static void BuildFromSelection()
        {
            var w = Open();
            w.sources = Selection.GetFiltered<Texture2D>(SelectionMode.Assets).OrderBy(t => t.name).ToList();
            w.setName = "";
            w.AutoFill();
            w.Rebind();
        }

        [MenuItem("Assets/Sprite Variant Compressor/Build Variant Set From Selection", true)]
        static bool BuildFromSelectionValidate() => Selection.GetFiltered<Texture2D>(SelectionMode.Assets).Length > 0;

        /// <summary>.svcset の元画像・設定をウィンドウに読み込む (作り直し用)。</summary>
        /// <summary>
        /// ほか (エージェント用 API など) で作り直したセットを、開いているウィンドウが同じセットを指していれば、設定に読み込み直す
        /// (ウィンドウの古い設定で作り直して、ブロックの指定などを消さないように)。
        /// </summary>
        internal static void NotifyExternalBuild(string svcsetPath)
        {
            foreach (var w in Resources.FindObjectsOfTypeAll<SpriteVariantBuilderWindow>())
            {
                string folder = w.OutFolder(w.sources);
                if (folder == null || string.IsNullOrWhiteSpace(w.setName)) continue;
                string path = $"{folder}/{w.setName.Trim()}.{SvcSetFile.Extension}";
                if (!string.Equals(path, svcsetPath.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)) continue;
                var d = SvcSetFile.ReadCached(svcsetPath);
                if (d?.settings != null) w.settings = d.settings.Clone();
                w.Repaint();
            }
        }

        public static void OpenForRebuild(string svcsetPath)
        {
            var data = SvcSetFile.ReadCached(svcsetPath);
            if (data == null) return;
            Load(data.InputGuids, data.InputPaths, data.settings, Path.GetFileNameWithoutExtension(svcsetPath),
                Path.GetDirectoryName(svcsetPath), svcsetPath);
        }

        /// <summary>元画像 (GUID) と設定を指定して開く。</summary>
        public static void Load(IList<string> guids, IList<string> fallbackPaths, SpriteVariantBuildSettings s,
            string name, string folder, string lastPath = null)
        {
            var w = Open();
            w.sources = new List<Texture2D>();
            for (int i = 0; i < (guids?.Count ?? 0); i++)
            {
                string p = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (string.IsNullOrEmpty(p) && fallbackPaths != null && i < fallbackPaths.Count) p = fallbackPaths[i];
                var t = string.IsNullOrEmpty(p) ? null : AssetDatabase.LoadAssetAtPath<Texture2D>(p);
                if (t != null) w.sources.Add(t);
            }

            w.settings = s != null ? s.Clone() : new SpriteVariantBuildSettings();
            w.setName = name;
            w.outputFolder = AssetDatabase.LoadAssetAtPath<DefaultAsset>(folder?.Replace('\\', '/'));
            w.lastPath = lastPath;
            w.Rebind();
        }

        void OnEnable()
        {
            Rebind();
            Selection.selectionChanged -= OnSelectionChanged;
            Selection.selectionChanged += OnSelectionChanged;
        }

        void OnDisable() => Selection.selectionChanged -= OnSelectionChanged;

        /// <summary>選択中の .svcset に切り替える (オンなら、Project で .svcset を選ぶたびに、そのビルド設定をウィンドウに読み込む)。</summary>
        static bool FollowSelection
        {
            get => EditorPrefs.GetBool("SpriteVariantCompressor.FollowSelection", true);
            set => EditorPrefs.SetBool("SpriteVariantCompressor.FollowSelection", value);
        }

        string _followedPath;

        void OnSelectionChanged()
        {
            if (!FollowSelection) return;
            string path = AssetDatabase.GetAssetPath(Selection.activeObject);
            if (string.IsNullOrEmpty(path) || !path.EndsWith("." + SvcSetFile.Extension, StringComparison.OrdinalIgnoreCase)) return;
            if (path == _followedPath) return;
            var data = SvcSetFile.ReadCached(path);
            if (data == null) return;
            _followedPath = path;
            sources = new List<Texture2D>();
            for (int i = 0; i < (data.InputGuids?.Length ?? 0); i++)
            {
                string p = AssetDatabase.GUIDToAssetPath(data.InputGuids[i]);
                if (string.IsNullOrEmpty(p) && data.InputPaths != null && i < data.InputPaths.Length) p = data.InputPaths[i];
                var t = string.IsNullOrEmpty(p) ? null : AssetDatabase.LoadAssetAtPath<Texture2D>(p);
                if (t != null) sources.Add(t);
            }

            if (data.settings != null) settings = data.settings.Clone();
            setName = Path.GetFileNameWithoutExtension(path);
            outputFolder = AssetDatabase.LoadAssetAtPath<DefaultAsset>(Path.GetDirectoryName(path)?.Replace('\\', '/'));
            lastPath = path;
            Rebind();
        }

        void Rebind()
        {
            _so = new SerializedObject(this);
            _list = new ReorderableList(_so, _so.FindProperty(nameof(sources)), true, true, true, true)
            {
                drawHeaderCallback = r => EditorGUI.LabelField(r, SVCTexts.Sources),
                drawElementCallback = (r, i, active, focused) =>
                {
                    var p = _list.serializedProperty.GetArrayElementAtIndex(i);
                    r.height = EditorGUIUtility.singleLineHeight;
                    r.y += 1;
                    var label = new Rect(r.x, r.y, 22, r.height);
                    GUI.Label(label, i.ToString(), EditorStyles.miniLabel);
                    EditorGUI.ObjectField(new Rect(r.x + 24, r.y, r.width - 24, r.height), p, typeof(Texture2D), GUIContent.none);
                },
            };
            Repaint();
        }

        void AutoFill()
        {
            if (sources.Count == 0) return;
            if (string.IsNullOrWhiteSpace(setName)) setName = SuggestName();
        }

        /// <summary>選択中の画像 (色違い画像の一覧が空のとき、ビルドに使う)。</summary>
        static List<Texture2D> SelectedTextures() => Selection.GetFiltered<Texture2D>(SelectionMode.Assets).OrderBy(t => t.name).ToList();

        /// <summary>ビルドに使う画像: 一覧、それが空なら選択中の画像 (一覧には追加しない)。</summary>
        List<Texture2D> BuildSources => sources.Count > 0 ? sources : SelectedTextures();

        /// <summary>出力フォルダ (未設定なら、先頭の色違い画像と同じフォルダ)。</summary>
        string OutFolder(IList<Texture2D> srcs)
        {
            if (outputFolder != null) return AssetDatabase.GetAssetPath(outputFolder);
            var first = srcs?.FirstOrDefault(x => x != null);
            return first == null ? null : Path.GetDirectoryName(AssetDatabase.GetAssetPath(first))?.Replace('\\', '/');
        }

        /// <summary>名前 (未入力なら、画像の名前の先頭の共通部分)。</summary>
        string NameFor(IList<Texture2D> srcs) => !string.IsNullOrWhiteSpace(setName) ? setName.Trim() : SuggestName(srcs);

        string SuggestName() => SuggestName(sources);

        static string SuggestName(IList<Texture2D> list)
        {
            var names = list.Where(s => s != null).Select(s => s.name).ToList();
            if (names.Count == 0) return "";
            string n = SpriteVariantBuilder.CommonPrefix(names);
            return string.IsNullOrEmpty(n) ? names[0] : n;
        }

        /// <summary>ウィンドウ内の UI の拡大率 (%。100〜200。このコンピューターに保存)。</summary>
        static int UiScale
        {
            get => Mathf.Clamp(EditorPrefs.GetInt("SpriteVariantCompressor.UiScale", 100), 100, 200);
            set => EditorPrefs.SetInt("SpriteVariantCompressor.UiScale", Mathf.Clamp(value, 100, 200));
        }

        /// <summary>拡大率を考えた、描ける幅 (EditorGUIUtility.currentViewWidth の代わり)。</summary>
        public static float ViewWidth => EditorGUIUtility.currentViewWidth / (_drawingScale > 0 ? _drawingScale : 1f);

        static float _drawingScale = 1f;

        void OnGUI()
        {
            float sc = UiScale / 100f;
            if (sc <= 1.001f)
            {
                _drawingScale = 1f;
                DrawWindow();
                return;
            }

            // 全体を拡大して描く (描ける範囲は拡大率で割った大きさ)
            var m = GUI.matrix;
            _drawingScale = sc;
            GUIUtility.ScaleAroundPivot(Vector2.one * sc, Vector2.zero);
            GUILayout.BeginArea(new Rect(0, 0, position.width / sc, position.height / sc));
            try
            {
                DrawWindow();
            }
            finally
            {
                GUILayout.EndArea();
                GUI.matrix = m;
                _drawingScale = 1f;
            }
        }

        void DrawWindow()
        {
            if (_so == null || _list == null) Rebind();
            _so.Update();
            // 横のスクロールは出さない (狭いときは行を分ける)
            _scroll = EditorGUILayout.BeginScrollView(_scroll, GUIStyle.none, GUI.skin.verticalScrollbar);

            // 1 行目: 選択中の .svcset に切替・UI の拡大率 (左) と 詳しいヒント・言語 (右)。狭いときは 2 行に
            bool narrowTop = ViewWidth < 640;
            Action topLeft = () =>
            {
                bool follow = GUILayout.Toggle(FollowSelection, SVCTexts.FollowSelection, GUILayout.ExpandWidth(false));
                if (follow != FollowSelection) FollowSelection = follow;
                GUILayout.Space(12);
                GUILayout.Label(SVCTexts.UiScale, EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                int ui = Mathf.RoundToInt(GUILayout.HorizontalSlider(UiScale, 100, 200, GUILayout.Width(80)) / 10f) * 10;
                GUILayout.Label($"{ui}%", EditorStyles.miniLabel, GUILayout.Width(36));
                if (ui != UiScale)
                {
                    UiScale = ui;
                    Repaint();
                }
            };
            if (narrowTop)
                using (new EditorGUILayout.HorizontalScope())
                {
                    topLeft();
                    GUILayout.FlexibleSpace();
                }

            SVCLoc.LanguagePopup(narrowTop ? null : topLeft, null);
            EditorGUILayout.HelpBox(SVCTexts.WindowIntro.Text, MessageType.None);
            DrawKindLegend();

            // 色違い画像 (1 組を作る) と 正規表現でまとめて作る を切り替える (選んでいる方でビルドする)
            int st = GUILayout.Toolbar(BatchMode ? 1 : 0, new[] { SVCTexts.Sources.Content, SVCTexts.BatchSection.Content });
            if ((st == 1) != BatchMode) BatchMode = st == 1;
            if (BatchMode) DrawBatchFields();
            else
            {
            _list.DoLayoutList();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(SVCTexts.AddSelected))
                {
                    _so.ApplyModifiedProperties();
                    foreach (var t in Selection.GetFiltered<Texture2D>(SelectionMode.Assets).OrderBy(t => t.name))
                        if (!sources.Contains(t)) sources.Add(t);
                    AutoFill();
                    Rebind();
                    GUIUtility.ExitGUI();
                }

                if (GUILayout.Button(SVCTexts.Clear, GUILayout.Width(80)))
                {
                    sources.Clear();
                    Rebind();
                    GUIUtility.ExitGUI();
                }
            }

            _so.ApplyModifiedProperties();
            DrawSubAssets();

            EditorGUILayout.Space();
            GUI.SetNextControlName(NameControl);
            setName = EditorGUILayout.TextField(SVCTexts.Name, setName);
            HandleNameBlur();
            outputFolder = (DefaultAsset)EditorGUILayout.ObjectField(SVCTexts.OutputFolder, outputFolder, typeof(DefaultAsset), false);
            }

            // 追加の色違い: ベースのセット
            string basePath = settings.HasBase ? AssetDatabase.GUIDToAssetPath(settings.baseSetGuid) : null;
            var baseSet = string.IsNullOrEmpty(basePath) ? null : AssetDatabase.LoadAssetAtPath<SpriteVariantSet>(basePath);
            var newBase = (SpriteVariantSet)EditorGUILayout.ObjectField(SVCTexts.BaseSet, baseSet, typeof(SpriteVariantSet), false);
            if (newBase != baseSet)
            {
                string np = newBase != null ? AssetDatabase.GetAssetPath(newBase) : null;
                settings.baseSetGuid = np != null && np.EndsWith("." + SvcSetFile.Extension, StringComparison.OrdinalIgnoreCase)
                    ? AssetDatabase.AssetPathToGUID(np)
                    : "";
            }

            if (settings.HasBase)
                EditorGUILayout.HelpBox(SVCLoc.T("追加の色違いとして作ります。インデックス画像はベースのセットのものを使い、パレットと差分タイルだけを作ります。灰色の項目はベースと同じになります。",
                    "Builds add-on variants: the base set's index image is shared and only palettes and difference tiles are made. Grayed-out items follow the base."), MessageType.Info);

            DrawSettings();

            EditorGUILayout.Space();
            string problem = Validate();
            if (problem != null) EditorGUILayout.HelpBox(problem, MessageType.Warning);
            using (new EditorGUI.DisabledScope(problem != null))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (BatchMode)
                    {
                        if (GUILayout.Button(SVCTexts.BatchBuild, GUILayout.Height(32))) DoBatchBuild();
                    }
                    else
                    {
                        if (GUILayout.Button(SVCTexts.Build, GUILayout.Height(32))) DoBuild();
                        if (GUILayout.Button(SVCTexts.PredictMap, GUILayout.Height(32), GUILayout.Width(170))) DoPredict();
                    }
                }
            }

            if (!BatchMode && problem == null && sources.Count == 0)
                EditorGUILayout.LabelField(SVCLoc.T($"色違い画像の一覧が空なので、選択中の画像 {BuildSources.Count} 枚で作ります (一覧には追加しません)。",
                    $"The image list is empty, so the {BuildSources.Count} selected images are used (not added to the list)."), EditorStyles.wordWrappedMiniLabel);

            if (!BatchMode) DrawPrediction();

            // GPU で高速化 (左) と 途中結果のキャッシュ・上限 (右)
            using (new EditorGUILayout.HorizontalScope())
            {
                settings.useGpu = GUILayout.Toggle(settings.useGpu, SVCTexts.UseGpu, GUILayout.ExpandWidth(false));
                if (settings.useGpu && !SpriteVariantCompressor.Editor.Core.GpuBmu.Available)
                    GUILayout.Label(SVCLoc.T("(この環境では CPU)", "(CPU here)"), EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();
                GUILayout.Label(new GUIContent(SVCLoc.T($"途中結果のキャッシュ: {BuildCache.Bytes / (1024f * 1024f):F0} MB",
                        $"Cached intermediate results: {BuildCache.Bytes / (1024f * 1024f):F0} MB"), SVCTexts.ClearCache.Tooltip),
                    EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                GUILayout.Label(SVCTexts.CacheLimit, EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                BuildCache.MaxMegabytes = EditorGUILayout.DelayedIntField(BuildCache.MaxMegabytes, EditorStyles.miniTextField, GUILayout.Width(56));
                GUILayout.Label("MB", EditorStyles.miniLabel, GUILayout.Width(24));
                if (GUILayout.Button(SVCTexts.ClearCache, EditorStyles.miniButton, GUILayout.Width(120))) BuildCache.Clear();
            }

            DrawResult();
            EditorGUILayout.EndScrollView();

            // 何も無いところをクリックしたら入力欄のフォーカスを外す (名前欄の自動補完が働くように)
            if (Event.current.type == EventType.MouseDown)
            {
                GUI.FocusControl(null);
                Repaint();
            }
        }

        bool _subOpen = true;
        string _subMessage;
        SubAssets.Table _subTable;
        string _subTableKey;

        /// <summary>今の画像と正規表現での、組 × サブアセットの表 (正規表現が空なら null)。</summary>
        SubAssets.Table SubTable()
        {
            if (string.IsNullOrEmpty(settings.subAssetPattern)) return null;
            var srcs = BuildSources;
            if (srcs.Count == 0 || srcs.Any(x => x == null)) return null;
            string key = settings.subAssetPattern + "\n" + string.Join("\n", srcs.Select(x => x.name));
            if (_subTable == null || key != _subTableKey)
            {
                _subTable = SubAssets.Parse(srcs.Select(x => x.name).ToList(), settings.subAssetPattern);
                _subTableKey = key;
            }

            return _subTable;
        }

        /// <summary>1 セットに複数の Sprite を入れる: 正規表現・自動入力・分け方の表。</summary>
        void DrawSubAssets()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                settings.subAssetPattern = EditorGUILayout.TextField(SVCTexts.SubAssetPattern, settings.subAssetPattern ?? "");
                if (EditorGUI.EndChangeCheck()) _subMessage = null;
                using (new EditorGUI.DisabledScope(!settings.subAssetPattern.Contains("(?<group>")))
                    if (GUILayout.Button(SVCTexts.SubAssetSwap, GUILayout.Width(100)))
                    {
                        settings.subAssetPattern = settings.subAssetPattern.Replace("(?<group>", "(?<_>").Replace("(?<sub>", "(?<group>").Replace("(?<_>", "(?<sub>");
                        _subMessage = null;
                        GUI.FocusControl(null);
                    }
            }

            var srcs = BuildSources;
            using (new EditorGUI.DisabledScope(srcs.Count < 2 || srcs.Any(x => x == null)))
                if (GUILayout.Button(SVCTexts.SubAssetGuess))
                {
                    GUI.FocusControl(null);
                    try
                    {
                        settings.subAssetPattern = SubAssets.Guess(srcs, out _subMessage);
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                        _subMessage = e.Message;
                    }

                    GUIUtility.ExitGUI();
                }

            var t = SubTable();
            if (_subMessage != null && t?.error == null) EditorGUILayout.LabelField(_subMessage, EditorStyles.wordWrappedMiniLabel);
            if (t == null || t.error != null) return; // 間違いは下の警告に出す
            _subOpen = EditorGUILayout.Foldout(_subOpen, SVCLoc.T($"色違い {t.groups.Length} × Sprite {t.subs.Length}", $"{t.groups.Length} variants × {t.subs.Length} sprites"), true);
            if (!_subOpen) return;
            EditorGUI.indentLevel++;
            for (int s = 0; s < Mathf.Min(20, t.subs.Length); s++)
                EditorGUILayout.LabelField(t.subs[s], string.Join(", ", t.images.Select(g => srcs[g[s]].name)), EditorStyles.miniLabel);
            if (t.subs.Length > 20) EditorGUILayout.LabelField($"… (+{t.subs.Length - 20})", EditorStyles.miniLabel);
            EditorGUI.indentLevel--;
        }

        /// <summary>名前欄が空のままフォーカスが外れたら、元画像名の共通部分を入れる。</summary>
        void HandleNameBlur()
        {
            string focused = GUI.GetNameOfFocusedControl();
            if (Event.current.type == EventType.Repaint || Event.current.type == EventType.Layout)
            {
                if (_lastFocused == NameControl && focused != NameControl && string.IsNullOrWhiteSpace(setName))
                {
                    setName = SuggestName();
                    Repaint();
                }

                _lastFocused = focused;
            }
        }

        void DrawSettings()
        {
            var s = settings;

            bool locked = s.autoTune;
            bool baseLocked = s.HasBase; // 追加の色違いでは、インデックスに関わる項目はベースと同じ

            // ---- タブ
            EditorGUILayout.Space();
            DrawTabs(s);
            s_tabMode = true;
            try
            {
            // ---- 自動調整
            if (Section("autotune", SVCTexts.SectionAutoTune, s.autoTune,
                    (s.autoTune ? SVCLoc.T($"試行時間 {s.autoTuneMinutes:0.##} 分・バランス {s.autoTuneBalance:0.00}", $"{s.autoTuneMinutes:0.##} min, balance {s.autoTuneBalance:0.00}") : SVCLoc.T("オフ", "Off")) +
                    SVCLoc.T($"・維持度 {s.originalFidelity}", $", fidelity {s.originalFidelity}")))
            {
            s.autoTune = EditorGUILayout.Toggle(SVCTexts.AutoTune, s.autoTune);
            using (new EditorGUI.DisabledScope(!s.autoTune))
            {
                using (Tint(Kind.Quality))
                    s.autoTuneMinutes = Mathf.Max(0.05f, Mathf.Round(EditorGUILayout.FloatField(SVCTexts.AutoTuneMinutes, s.autoTuneMinutes) * 100f) / 100f);
                using (Tint(Kind.Tradeoff)) s.autoTuneBalance = EditorGUILayout.Slider(SVCTexts.AutoTuneBalance, s.autoTuneBalance, 0f, 1f);
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(EditorGUIUtility.labelWidth);
                    GUILayout.Label(SVCLoc.T("← サイズ重視", "← Smaller"), EditorStyles.miniLabel);
                    GUILayout.FlexibleSpace();
                    GUILayout.Label(SVCLoc.T("画質重視 →", "Better quality →"), EditorStyles.miniLabel);
                    GUILayout.Space(56);
                }

                using (new EditorGUI.DisabledScope(s.HasBase))
                    using (Tint(Kind.Tradeoff)) s.autoTuneDownscale = EditorGUILayout.Toggle(SVCTexts.AutoTuneDownscale, s.autoTuneDownscale);
            }

            // オリジナル維持度: 上級者向けの共有の判定をまとめて決める (自動調整・画像の特徴から値を設定でも使う)
            using (new EditorGUI.DisabledScope(!s.reuseBlocks || s.diceBlockSize < 0))
            {
                EditorGUI.BeginChangeCheck();
                using (Tint(Kind.Tradeoff)) s.originalFidelity = EditorGUILayout.IntSlider(SVCTexts.ShareNatural, s.originalFidelity, 0, 100);
                if (EditorGUI.EndChangeCheck()) s.ApplyOriginalFidelity();
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(EditorGUIUtility.labelWidth);
                    GUILayout.Label(SVCLoc.T("← 多少違ってもきれいなら", "← Clean is enough"), EditorStyles.miniLabel);
                    GUILayout.FlexibleSpace();
                    GUILayout.Label(SVCLoc.T("元の見た目を維持 →", "Keep the original look →"), EditorStyles.miniLabel);
                    GUILayout.Space(56);
                }
            }

            // 共有の判定の詳細 (オリジナル維持度でまとめて決まる) と、パレットの学習の詳細 (自動調整で決まる)。ふだんは折りたたむ
            s_shareDetailOpen = EditorGUILayout.Foldout(s_shareDetailOpen,
                SVCLoc.T("共有の判定の詳細 (オリジナル維持度でまとめて決まる)", "Sharing check details (set by Original fidelity)"), true);
            if (s_shareDetailOpen)
            {
                EditorGUI.indentLevel++;
                using (new EditorGUI.DisabledScope(baseLocked || !s.reuseBlocks))
                {
                    using (Tint(Kind.Tradeoff)) s.shareCenterLooseness = EditorGUILayout.Slider(SVCTexts.ShareCenterLooseness, s.shareCenterLooseness, 0f, 3f);
                    using (Tint(Kind.PerImage)) s.shiftShare = EditorGUILayout.Toggle(SVCTexts.ShiftShare, s.shiftShare);
                    using var fidLock = new EditorGUI.DisabledScope(locked);
                    using (Tint(Kind.Tradeoff)) s.shareByLines = EditorGUILayout.Toggle(SVCTexts.ShareByLines, s.shareByLines);
                    using (new EditorGUI.DisabledScope(!s.shareByLines))
                        using (Tint(Kind.Tradeoff)) s.shareClumpTolerance = Mathf.Round(EditorGUILayout.Slider(SVCTexts.ShareClumpTolerance, s.shareClumpTolerance, 0f, 1f) * 100f) / 100f;
                    using (Tint(Kind.Tradeoff)) s.shareLooseness = Mathf.Round(EditorGUILayout.Slider(SVCTexts.ShareLooseness, s.shareLooseness, 0f, 1f) * 100f) / 100f;
                    using (Tint(Kind.Quality)) s.featherAlongSurfaces = EditorGUILayout.Toggle(SVCTexts.FeatherAlongSurfaces, s.featherAlongSurfaces);
                    using (new EditorGUI.DisabledScope(s.mirrorDeltaE <= 0))
                        using (Tint(Kind.Tradeoff)) s.mirrorFlipExceptDiff = EditorGUILayout.Toggle(SVCTexts.MirrorFlipExceptDiff, s.mirrorFlipExceptDiff);
                }
                EditorGUI.indentLevel--;
            }

            s_somDetailOpen = EditorGUILayout.Foldout(s_somDetailOpen,
                SVCLoc.T("パレットの学習の詳細 (自動調整で決まる)", "Palette training details (set by auto-tune)"), true);
            if (s_somDetailOpen)
            {
                EditorGUI.indentLevel++;
                using (new EditorGUI.DisabledScope(locked || baseLocked))
                {
                    using (Tint(Kind.PerImage)) s.smoothness = EditorGUILayout.FloatField(SVCTexts.Smoothness, s.smoothness);
                    using (Tint(Kind.Quality)) s.smoothIterations = EditorGUILayout.IntSlider(SVCTexts.SmoothIterations, s.smoothIterations, 0, 100);
                    using (Tint(Kind.Quality)) s.paletteRefinePasses = EditorGUILayout.IntSlider(SVCTexts.PaletteRefinePasses, s.paletteRefinePasses, 0, 3);
                    using (Tint(Kind.Quality)) s.somBlendSamples = EditorGUILayout.Slider(SVCTexts.SomBlendSamples, s.somBlendSamples, 0f, 1f);
                    using (Tint(Kind.PerImage)) s.somContrastWeight = EditorGUILayout.Slider(SVCTexts.SomContrastWeight, s.somContrastWeight, 0f, 64f);
                    using (Tint(Kind.Quality)) s.somIterations = EditorGUILayout.IntSlider(SVCTexts.SomIterations, s.somIterations, 10, 100);
                    using (Tint(Kind.Quality)) s.somSamples = EditorGUILayout.IntField(SVCTexts.SomSamples, s.somSamples);
                    using (Tint(Kind.Quality)) s.somFinalSigma = EditorGUILayout.Slider(SVCTexts.SomSigma, s.somFinalSigma, 0.3f, 4f);
                    s.seed = EditorGUILayout.IntField(SVCTexts.Seed, s.seed);
                    using (Tint(Kind.PerImage)) s.paletteSmoothness = EditorGUILayout.FloatField(SVCTexts.PaletteSmoothness, s.paletteSmoothness);
                }
                EditorGUI.indentLevel--;
            }

            // その他の詳細 (元は上級者向け): 灰色の項目は自動調整で決まる
            s_otherDetailOpen = EditorGUILayout.Foldout(s_otherDetailOpen,
                SVCLoc.T("その他の詳細 (位置ズレ・最適加工・RDO・単色ブロック・のりしろ・LZ4)", "Other details (alignment, optimization, RDO, uniform blocks, padding, LZ4)"), true);
            if (s_otherDetailOpen)
            {
                EditorGUI.indentLevel++;
                using (new EditorGUI.DisabledScope(baseLocked))
                    using (Tint(Kind.Quality)) s.alignVariants = EditorGUILayout.Toggle(SVCTexts.AlignVariants, s.alignVariants);
                using (new EditorGUI.DisabledScope(s.HasBase || locked))
                    using (Tint(Kind.Tradeoff)) s.optimizeImage = EditorGUILayout.IntSlider(SVCTexts.OptimizeImage, s.optimizeImage, 0, 100);
                using (new EditorGUI.DisabledScope(locked))
                    using (Tint(Kind.Tradeoff)) s.rdoLz4 = EditorGUILayout.IntSlider(SVCTexts.RdoLz4, s.rdoLz4, 0, 100);
                using (new EditorGUI.DisabledScope(baseLocked))
                    using (Tint(Kind.Tradeoff)) s.uniformBlockDeltaE = DeltaESlider(SVCTexts.UniformBlockDeltaE, s.uniformBlockDeltaE, 5f);
                using (new EditorGUI.DisabledScope(baseLocked || locked))
                    using (Tint(s.filterMode == SVCFilter.Point ? Kind.PerImage : Kind.Tradeoff)) s.noPadding = EditorGUILayout.Toggle(SVCTexts.NoPadding, s.noPadding);
                PaddingInfo(s);
                using (new EditorGUI.DisabledScope(baseLocked))
                    using (Tint(Kind.PerImage)) s.lz4AwareCost = EditorGUILayout.Toggle(SVCTexts.Lz4AwareCost, s.lz4AwareCost);
                using (new EditorGUI.DisabledScope(baseLocked || !(s.filterMode == SVCFilter.Point || s.noPadding)))
                    using (Tint(Kind.Tradeoff)) s.edgeInset = EditorGUILayout.Slider(SVCTexts.EdgeInset, s.edgeInset, 0f, 0.5f);
                EditorGUI.indentLevel--;
            }

            // 画像の特徴・バランス・維持度から値を決める (ビルドしない) と、おすすめの項目
            using (new EditorGUI.DisabledScope(sources.Count == 0 || sources.Any(x => x == null)))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(EditorGUIUtility.labelWidth);
                    if (GUILayout.Button(SVCTexts.SuggestSettings)) SuggestSettings();
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(EditorGUIUtility.labelWidth);
                    if (GUILayout.Button(SVCTexts.RecommendQuality)) Recommend(true);
                    if (GUILayout.Button(SVCTexts.RecommendSize)) Recommend(false);
                }
            }

            if (_recommend != null)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.HelpBox(_recommend, MessageType.Info);
                    if (GUILayout.Button("×", GUILayout.Width(22))) _recommend = null;
                }
            }

            if (s.autoTune)
            {
                float m = SpriteVariantAutoTuner.TargetMargin(s.autoTuneBalance);
                EditorGUILayout.HelpBox(SVCLoc.T(
                    $"目標: すべての色違いで、目安の画質 ({s.baselineBlock}、品質レポートで変更) より {m:+0.00;-0.00} dB 以上きれいにする。灰色の項目は自動で決まります (ビルド後に選ばれた値が表示されます)。",
                    $"Target: every variant at least {m:+0.00;-0.00} dB better than the reference quality ({s.baselineBlock}, set under Quality report). Grayed-out items are chosen automatically (the chosen values are shown after building)."), MessageType.None);
            }
            }

            // ---- 基本
            EditorGUILayout.Space();
            string pack = s.meshType == SVCMeshType.FullRect || s.diceBlockSize < 0 ? SVCLoc.T("詰めない", "no pack")
                : s.diceBlockSize == 0 ? SVCLoc.T("詰める 自動", "pack auto") : SVCLoc.T($"詰める {s.diceBlockSize} px", $"pack {s.diceBlockSize} px");
            if (Section("basic", SVCTexts.SectionBasic, true,
                    $"{SVCFormats.Label(s.indexBlock)}・" + (PlainActive ? SVCLoc.T("パレットなし", "no palette") : SVCLoc.T($"パレット {s.gridSize}", $"palette {s.gridSize}") +
                        (s.paletteFormat == SVCPaletteFormat.Uncompressed ? SVCLoc.T(" 無圧縮", " uncompressed") : $" {(int)s.paletteFormat}x{(int)s.paletteFormat}")) +
                    $"・{pack}" + (s.shrinkSimpleAreas && s.diceBlockSize >= 0 ? SVCLoc.T($"・縮小 ΔE{s.shrinkDeltaE:0.#}", $", shrink ΔE{s.shrinkDeltaE:0.#}") : "") + (s.reuseBlocks && s.diceBlockSize >= 0 ? SVCLoc.T($"・共有 ΔE{s.shareDeltaE:0.#}", $", share ΔE{s.shareDeltaE:0.#}") : "") +
                    (s.alignVariants ? SVCLoc.T("・位置合わせ", ", align") : "") + (s.cropToContent ? SVCLoc.T("・切り取り", ", crop") : "") +
                    (s.generateUiMaterial ? "・uGUI" : "") + (s.variantMaterials ? SVCLoc.T("・色違いのマテリアル", ", variant materials") : "")))
            {
            using (new EditorGUI.DisabledScope(locked || baseLocked))
            {
                using (Tint(Kind.Tradeoff)) s.indexBlock = FormatPopup(SVCTexts.IndexBlock, s.indexBlock);
            }

            // 色違いが 1 枚だけのときだけ: 単純描画 (パレット不使用)。パレットの大きさの上に太字で
            if (sources.Count == 1 && !s.HasBase)
            {
                var field = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(), SVCTexts.NoVariants, EditorStyles.boldLabel);
                s.noVariants = EditorGUI.Toggle(field, s.noVariants);
            }

            using (new EditorGUI.DisabledScope(locked || baseLocked))
            {
                using (new EditorGUI.DisabledScope(PlainActive))
                using (Tint(Kind.Tradeoff)) s.gridSize = EditorGUILayout.IntPopup(SVCTexts.GridSize, s.gridSize,
                    new[] { new GUIContent("16 x 16"), new GUIContent("32 x 32"), new GUIContent("48 x 48"), new GUIContent("64 x 64") },
                    new[] { 16, 32, 48, 64 });
            }

            using (new EditorGUI.DisabledScope(locked || PlainActive))
            using (Tint(Kind.Tradeoff))
                s.paletteFormat = (SVCPaletteFormat)EditorGUILayout.IntPopup(SVCTexts.PaletteFormat, (int)s.paletteFormat, PaletteFormatLabels, PaletteFormatValues);

            using (new EditorGUI.DisabledScope(locked))
                using (Tint(Kind.Quality)) s.compressionQuality = EditorGUILayout.IntSlider(SVCTexts.Quality, s.compressionQuality, 0, 100);
            // 判定精度: 自動調整では試行ごとに自動調整が決めるので使わない
            using (new EditorGUI.DisabledScope(locked))
                using (Tint(Kind.Tradeoff)) s.precision = EditorGUILayout.IntSlider(SVCTexts.Precision, s.precision, 0, 100);

            // 元画像の扱い
            Separator();
            using (new EditorGUI.DisabledScope(baseLocked))
            {
                using (Tint(Kind.PerImage)) s.cropToContent = EditorGUILayout.Toggle(SVCTexts.Crop, s.cropToContent);
                using (Tint(Kind.Tradeoff)) s.downscale = Mathf.Round(EditorGUILayout.Slider(SVCTexts.Downscale, s.downscale, 0.1f, 1f) * 100f) / 100f;
                using (new EditorGUI.DisabledScope(locked))
                    using (Tint(Kind.PerImage)) s.downscaleMethod = (SVCDownscale)EditorGUILayout.IntPopup(SVCTexts.DownscaleMethod, (int)s.downscaleMethod,
                        new[]
                        {
                            new GUIContent(SVCLoc.T("復元に合わせて強調 (既定)", "Emphasize for restoring (default)")), new GUIContent(SVCLoc.T("エリア平均法", "Area average")),
                            new GUIContent(SVCLoc.T("Lanczos (くっきり。線・文字)", "Lanczos (sharp; lines, text)")), new GUIContent(SVCLoc.T("最近傍 (色を混ぜない。ドット絵)", "Nearest (no blending; pixel art)")),
                        },
                        new[] { (int)SVCDownscale.Fit, (int)SVCDownscale.Area, (int)SVCDownscale.Lanczos, (int)SVCDownscale.Nearest });
                if (s.downscale < 1f)
                    EditorGUILayout.HelpBox(SVCLoc.T(
                        $"{s.downscale:0.##} 倍に縮小して作り、表示の大きさが変わらないよう Pixels Per Unit も {s.downscale:0.##} 倍にします。拡大記録のブロックは元の解像度の画像から作るので、細かい所は拡大記録で取り戻せます (今の倍率 {s.MagnifyFactorFor(BlockSide(s)):0.##}。元の解像度は {1f / s.downscale:0.##} 倍)。画質は元画像の大きさで描いて元画像と比べるので、縮小しすぎると画質の判定が下がります。",
                        $"Built at {s.downscale:0.##}x, with Pixels Per Unit scaled by {s.downscale:0.##} so the display size stays the same. Magnified blocks are made from the original-resolution image, so magnify recording restores fine detail (factor now {s.MagnifyFactorFor(BlockSide(s)):0.##}; the original resolution is {1f / s.downscale:0.##}x). Quality is measured by drawing at the original size against the original, so downscaling too far lowers it."), MessageType.None);
            }

            // 作るもの
            Separator();
            s.generateUiMaterial = EditorGUILayout.Toggle(SVCTexts.GenerateUiMaterial, s.generateUiMaterial);
            using (Tint(Kind.Tradeoff)) s.variantMaterials = EditorGUILayout.Toggle(SVCTexts.VariantMaterials, s.variantMaterials);

            // 描画用の Sprite・テクスチャ
            Separator();
            DrawSpriteFields(s, baseLocked);

            // 品質レポート (目安の画質は自動調整の目標にも使う)
            Separator();
            using (new EditorGUI.DisabledScope(locked))
                s.measureQuality = EditorGUILayout.Toggle(SVCTexts.MeasureQuality, s.measureQuality || locked);
            using (new EditorGUI.DisabledScope(locked))
                s.measureBaseline = EditorGUILayout.Toggle(SVCTexts.MeasureBaseline, s.measureBaseline || locked);
            using (new EditorGUI.DisabledScope(!s.measureBaseline))
                s.baselineBlock = FormatPopup(SVCTexts.BaselineBlock, s.baselineBlock);
            s.qualityMetric = (SVCMetric)EditorGUILayout.IntPopup(SVCTexts.QualityMetric, (int)s.qualityMetric,
                new[] { new GUIContent("PSNR"), new GUIContent("SSIM"), new GUIContent(SVCLoc.T("FLIP (既定。見た目の差)", "FLIP (default; visible difference)")) },
                new[] { 0, 1, 3 });
            }

            // ---- ダイシング設定 (詰める・共有・ブロックごとの解像度・色違いごとのブロック)
            if (Section("blocks", SVCTexts.SectionBlocks, true, null))
            {
            using (new EditorGUI.DisabledScope(baseLocked || s.meshType == SVCMeshType.FullRect))
            {
                // インデックスを詰める (ダイシング)
                Separator();
                // 自由に指定 (-2): 一覧にない大きさ
                const int Custom = -2;
                bool custom = s.diceBlockSize > 0 && Array.IndexOf(SpriteVariantBuildSettings.DiceBlockChoices, s.diceBlockSize) < 0;
                var choices = new[] { 0, -1 }.Concat(SpriteVariantBuildSettings.DiceBlockChoices).Concat(new[] { Custom }).ToArray();
                var labels = choices.Select(c => new GUIContent(c == 0 ? SVCLoc.T("自動 (一番小さくなるもの)", "Auto (smallest)") : c == Custom ? SVCLoc.T("自由に指定", "Custom") : c < 0 ? SVCLoc.T("詰めない", "Don't pack") : $"{c} px")).ToArray();
                int sel;
                using (Tint(Kind.PerImage)) sel = EditorGUILayout.IntPopup(SVCTexts.DiceBlockSize, custom ? Custom : s.diceBlockSize, labels, choices);
                if (sel == Custom)
                {
                    if (!custom) s.diceBlockSize = 40;
                    using (new EditorGUI.IndentLevelScope())
                    {
                        s.diceBlockSize = Mathf.Clamp(EditorGUILayout.DelayedIntField(SVCTexts.DiceBlockCustom, s.diceBlockSize), 8, 256);
                        int fbk = SVCFormats.Block(s.indexBlock);
                        int actual = SpriteVariantBuilder.DiceBlockActual(s.diceBlockSize, fbk, s.noPadding);
                        EditorGUILayout.LabelField(" ", s.noPadding
                            ? SVCLoc.T($"実際は {actual} px (圧縮のブロック {fbk} px の倍数)", $"actually {actual} px (multiple of the {fbk} px compression block)")
                            : SVCLoc.T($"実際は {actual} px (圧縮のブロック {fbk} px の倍数 − のりしろ 2)", $"actually {actual} px (multiple of the {fbk} px compression block − 2 px margin)"), EditorStyles.miniLabel);
                    }
                }
                else s.diceBlockSize = sel;
                DiceFitInfo(s);
                using (new EditorGUI.DisabledScope(s.diceBlockSize < 0))
                    using (Tint(Kind.Quality)) s.gridSearch = EditorGUILayout.IntSlider(SVCTexts.GridSearch, s.gridSearch, 0, 100);

                // 共有 (色違いの同じ箇所・別の場所・対称な位置)
                Separator();
                using (new EditorGUI.DisabledScope(s.diceBlockSize < 0))
                {
                    using (Tint(Kind.PerImage)) s.reuseBlocks = EditorGUILayout.Toggle(SVCTexts.ReuseBlocks, s.reuseBlocks);
                    // 許容誤差 (目立ち度の上限 ΔE) を並べる
                    using (new EditorGUI.DisabledScope(!s.reuseBlocks || locked))
                        using (Tint(Kind.Tradeoff)) s.shareDeltaE = DeltaESlider(SVCTexts.ReuseTolerance, s.shareDeltaE, 30f);
                    using (new EditorGUI.DisabledScope(locked))
                        using (Tint(Kind.Tradeoff)) s.sameSpotDeltaE = DeltaESlider(SVCTexts.SameSpotTolerance, s.sameSpotDeltaE, 30f);
                    using (new EditorGUI.DisabledScope(!s.reuseBlocks))
                        using (Tint(Kind.Tradeoff)) s.mirrorDeltaE = DeltaESlider(SVCTexts.MirrorDiffTolerance, s.mirrorDeltaE, 50f);
                    using (new EditorGUI.DisabledScope(!s.reuseBlocks))
                    {
                        using (new EditorGUI.DisabledScope(locked))
                            using (Tint(Kind.Tradeoff)) s.noiseTolerance = PercentSlider(SVCTexts.NoiseTolerance, s.noiseTolerance, 100f);
                        using (Tint(Kind.Quality)) s.mirrorBlendWidth = EditorGUILayout.IntSlider(SVCTexts.MirrorBlendWidth, s.mirrorBlendWidth, 0, 16);
                    }
                }

                // ブロックごとの解像度
                Separator();
                using (new EditorGUI.DisabledScope(s.diceBlockSize < 0))
                {
                    using (new EditorGUI.DisabledScope(!s.AllowsScaledAreas || s.meshType == SVCMeshType.FullRect))
                    {
                        using (Tint(Kind.PerImage)) s.shrinkSimpleAreas = EditorGUILayout.Toggle(SVCTexts.ShrinkSimpleAreas, s.shrinkSimpleAreas);
                        using (new EditorGUI.DisabledScope(!s.shrinkSimpleAreas || locked))
                        {
                            using (Tint(Kind.Tradeoff)) s.shrinkDeltaE = DeltaESlider(SVCTexts.ShrinkMaxStep, s.shrinkDeltaE, 25f);
                        }
                    }

                    using (new EditorGUI.DisabledScope(!s.AllowsScaledAreas || s.meshType == SVCMeshType.FullRect))
                    {
                        using (Tint(Kind.Quality)) s.magnifyComplexAreas = EditorGUILayout.Toggle(SVCTexts.MagnifyComplexAreas, s.magnifyComplexAreas);
                        using (new EditorGUI.DisabledScope(!s.magnifyComplexAreas))
                        {
                            using (Tint(Kind.Tradeoff)) MagnifyModePopup(s);
                            if (s.MagnifyMode == SVCMagnifyMode.Manual)
                            {
                            using (Tint(Kind.Tradeoff)) s.magnifyFactor = Mathf.Round(EditorGUILayout.Slider(SVCTexts.MagnifyFactor, Mathf.Min(s.magnifyFactor, s.MaxMagnifyFactor), 1.1f, s.MaxMagnifyFactor) * 1000f) / 1000f;
                            MagnifyFitInfo(s);
                            OriginalResolutionInfo(s);
                            }
                            else MagnifyModeInfo(s);

                            using (new EditorGUI.DisabledScope(locked))
                            using (Tint(Kind.Tradeoff)) s.magnifyLambda = Mathf.Round(EditorGUILayout.Slider(SVCTexts.MagnifyLambda, s.magnifyLambda, 0.005f, 0.2f) * 1000f) / 1000f;
                        }

                        using (new EditorGUI.DisabledScope(!s.magnifyComplexAreas && !s.shrinkSimpleAreas))
                            using (Tint(Kind.Quality)) s.seamBlend = PercentSlider(SVCTexts.SeamBlend, s.seamBlend, 100f);
                    }

                }
            }

            }

            // ---- 色違いごとのブロック (常に有効)。違う所を見つける設定
            EditorGUILayout.Space();
            if (Section("blocks", SVCTexts.SectionDifference, true, null))
            {
                // ダイシング設定のタブの続き: 色違いごとのブロック (違う所を見つける設定)
                Separator();
                EditorGUILayout.LabelField(SVCTexts.SectionDifference, EditorStyles.miniBoldLabel);
                EditorGUILayout.HelpBox(SVCTexts.DifferenceTuningHelp.Text, MessageType.None);
                using (new EditorGUI.DisabledScope(locked))
                {
                    using (Tint(Kind.Tradeoff)) s.differenceThreshold = EditorGUILayout.Slider(SVCTexts.DifferenceThreshold, s.differenceThreshold, 0.02f, 0.9f);
                    using (Tint(Kind.Tradeoff)) s.differenceMinPixels = EditorGUILayout.IntSlider(SVCTexts.DifferenceMinPixels, s.differenceMinPixels, 1, 256);
                    using (Tint(Kind.PerImage)) s.differenceDilate = EditorGUILayout.IntSlider(SVCTexts.DifferenceDilate, s.differenceDilate, 0, 8);
                    using (Tint(Kind.Quality)) s.variantSpread = PercentSlider(SVCTexts.VariantSpread, s.variantSpread, 100f);
                }
            }

            }
            finally
            {
                s_tabMode = false;
            }

            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(SVCTexts.ResetDefaults, GUILayout.Width(160))) settings = new SpriteVariantBuildSettings { subAssetPattern = settings.subAssetPattern };
            }
        }

        bool PlainActive => settings.noVariants && sources.Count == 1 && !settings.HasBase;

        /// <summary>おすすめの項目 (自動調整の中に出す。× で閉じる)。</summary>
        string _recommend;

        /// <summary>同じ元画像で前に作った結果 (無ければ null)。</summary>
        SvcSetData PreviousResult()
        {
            if (OutFolder(sources) == null || string.IsNullOrWhiteSpace(setName)) return null;
            string path = $"{OutFolder(sources)}/{setName.Trim()}.{SvcSetFile.Extension}";
            var d = File.Exists(path) ? SvcSetFile.ReadCached(path) : null;
            var paths = sources.Select(x => AssetDatabase.GetAssetPath(x)).ToArray();
            return d?.InputPaths != null && d.InputPaths.SequenceEqual(paths) ? d : null;
        }

        /// <summary>「おすすめの品質向上項目」「おすすめの容量削減項目」: 画像の特徴・今の設定・前の結果から挙げる (値は変えない)。</summary>
        void Recommend(bool quality)
        {
            try
            {
                var f = SubAssets.WithEffective(sources, settings, x => SpriteVariantAutoTuner.Analyze(x));
                var r = PreviousResult()?.report;
                var items = quality ? SVCRecommend.Quality(settings, f, r) : SVCRecommend.Size(settings, f, r);
                string head = quality
                    ? SVCLoc.T("おすすめの品質向上項目 (◎ = 容量が増えない)", "Suggested quality improvements (◎ = no size increase)")
                    : SVCLoc.T("おすすめの容量削減項目 (◎ = 画質に影響しない)", "Suggested size reductions (◎ = no quality impact)");
                if (r == null) head += SVCLoc.T("。まだ作っていないので、画像の特徴と設定だけから", "; not built yet, so from features and settings only");
                _recommend = items.Count == 0
                    ? head + "\n" + SVCLoc.T("特にありません。", "Nothing in particular.")
                    : head + "\n" + string.Join("\n", items.Select(x => (x.free ? "◎ " : "・ ") + x.text));
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            GUIUtility.ExitGUI();
        }

        /// <summary>
        /// 「画像の特徴から値を設定」: 自動調整の考え方で値を決めてウィンドウに入れる (ビルドはしない)。
        /// 同じ元画像で作った結果があれば、その結果 (目安との差) から値を調整する。
        /// </summary>
        void SuggestSettings()
        {
            try
            {
                string message = null;
                var s = SubAssets.WithEffective(sources, settings, x => SpriteVariantAutoTuner.Suggest(x, settings, out message));
                settings = s;
                ShowNotification(new GUIContent(message), 4);
                Debug.Log("[SpriteVariantCompressor] " + message);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            GUIUtility.ExitGUI();
        }

        /// <summary>
        /// 項目の種類 (項目名の色): 時間をかけて品質を上げる (青)、画質と容量の調整 (赤)、画像によって合う設定が違う (緑)。
        /// Light / Dark のどちらのテーマでも読めるよう、テーマごとに明るさを変える。
        /// </summary>
        enum Kind { Quality, Tradeoff, PerImage }

        static Color KindColor(Kind k) => EditorGUIUtility.isProSkin
            ? k == Kind.Quality ? new Color(0.55f, 0.76f, 1f) : k == Kind.Tradeoff ? new Color(1f, 0.6f, 0.55f) : new Color(0.56f, 0.86f, 0.56f)
            : k == Kind.Quality ? new Color(0.08f, 0.32f, 0.78f) : k == Kind.Tradeoff ? new Color(0.72f, 0.12f, 0.1f) : new Color(0.08f, 0.47f, 0.16f);

        /// <summary>この中で描く項目名 (EditorStyles.label) の色を変える。</summary>
        readonly struct LabelTint : IDisposable
        {
            readonly Color _normal, _hover, _focused, _active;

            public LabelTint(Color c)
            {
                var st = EditorStyles.label;
                _normal = st.normal.textColor;
                _hover = st.hover.textColor;
                _focused = st.focused.textColor;
                _active = st.active.textColor;
                st.normal.textColor = st.hover.textColor = st.focused.textColor = st.active.textColor = c;
            }

            public void Dispose()
            {
                var st = EditorStyles.label;
                st.normal.textColor = _normal;
                st.hover.textColor = _hover;
                st.focused.textColor = _focused;
                st.active.textColor = _active;
            }
        }

        static LabelTint Tint(Kind k) => new LabelTint(KindColor(k));

        /// <summary>色の凡例。</summary>
        static void DrawKindLegend()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                foreach (var (k, ja, en, tipJa, tipEn) in new[]
                         {
                             (Kind.Quality, "■ 時間をかけて品質を上げる", "■ Spend time for quality", "上げるほど作るのに時間がかかり、画質が上がります (容量はほぼ変わりません)", "Higher values take longer to build and improve quality (size barely changes)"),
                             (Kind.Tradeoff, "■ 画質と容量の調整", "■ Quality vs. size", "画質を上げると容量が増え、容量を減らすと画質が下がります", "Better quality costs size, and smaller size costs quality"),
                             (Kind.PerImage, "■ 画像によって合う設定が違う", "■ Depends on the image", "画像によって効いたり効かなかったりします。試して品質レポートで比べてください", "Helps for some images and not others; try it and compare the quality report"),
                         })
                {
                    var st = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = KindColor(k) } };
                    GUILayout.Label(new GUIContent(SVCLoc.T(ja, en), SVCLoc.T(tipJa, tipEn)), st);
                }

                GUILayout.FlexibleSpace();
            }
        }

        static readonly int[] BlockSizes = { 4, 5, 6, 8, 10, 12 };
        static readonly GUIContent[] BlockLabels = BlockSizes.Select(b => new GUIContent($"ASTC {b}x{b}")).ToArray();

        /// <summary>ASTC のブロックの大きさ + 右に HDR のチェック。</summary>
        static readonly int[] PaletteFormatValues = SVCFormats.PaletteFormats.Select(f => (int)f).ToArray();
        static GUIContent[] PaletteFormatLabels => SVCFormats.PaletteFormats.Select(f => new GUIContent(SVCFormats.Label(f))).ToArray();

        static SVCFormat FormatPopup(LocText label, SVCFormat value)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                int b = EditorGUILayout.IntPopup(label, SVCFormats.Block(value), BlockLabels, BlockSizes);
                bool hdr = GUILayout.Toggle(SVCFormats.IsHdr(value), SVCTexts.Hdr, GUILayout.Width(48));
                return SVCFormats.With(b, hdr);
            }
        }

        /// <summary>設定の塊を区切る細い線。</summary>
        static void Separator()
        {
            GUILayout.Space(3);
            var r = EditorGUI.IndentedRect(GUILayoutUtility.GetRect(1f, 1f, GUILayout.ExpandWidth(true)));
            EditorGUI.DrawRect(r, EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, 0.15f) : new Color(0f, 0f, 0f, 0.2f));
            GUILayout.Space(3);
        }

        /// <summary>0〜10 % のスライダー (値は 0〜0.1)。</summary>
        /// <summary>ΔE のスライダー (0.1 刻み)。</summary>
        /// <summary>拡大記録の倍率のテクセルが、のりしろ込みで圧縮のブロックの倍数に切り上げられて無駄が出るなら、ぴったりの倍率を教える。</summary>
        /// <summary>
        /// 補間のしかたを変えたとき: 既定値のままの項目 (縮小記録の許容色変化量・のりしろを用いない) を新しい既定値にする。
        /// そのあとも のりしろを用いない のままで補間するなら、のりしろを用いるか尋ねる。
        /// </summary>
        void OnFilterChanged(SpriteVariantBuildSettings s, SVCFilter from)
        {
            if (s.HasBase) return; // のりしろはベースと同じ
            s.ApplyFilterDefaults(from, s.filterMode);
            if (s.noPadding && s.filterMode != SVCFilter.Point &&
                EditorUtility.DisplayDialog(SVCLoc.T("のりしろを用いますか？", "Use padding?"),
                    SVCLoc.T("バイリニアで補間するときは、のりしろを用いた方がよいです。「のりしろを用いない」のままだと、区間の境目でとなりの区間の色を拾い、細い筋が出ることがあります。",
                        "With Bilinear filtering, padding is recommended. Without it, area borders may pick up the neighboring area's color and show thin lines."),
                    SVCLoc.T("のりしろを用いる", "Use padding"), SVCLoc.T("そのまま", "Keep as is")))
                s.noPadding = false;
        }

        /// <summary>のりしろの設定が補間のしかたと合っていないときのお知らせ (補間のしかた・のりしろを用いない の両方の下に出す)。</summary>
        static void PaddingInfo(SpriteVariantBuildSettings s)
        {
            if (s.HasBase || !s.PaddingMismatch) return;
            bool point = s.filterMode == SVCFilter.Point;
            EditorGUILayout.HelpBox(point
                ? SVCLoc.T("ポイント (補間なし) では、のりしろは要りません。「のりしろを用いない」をオンにすると、見た目は同じまま小さくなります (目安 5〜10 %)。",
                    "With Point (no filter), padding isn't needed. Turning on \"No padding\" makes it smaller with the same look (roughly 5-10 %).")
                : SVCLoc.T("バイリニアで補間するのに、のりしろを用いていません。区間の境目でとなりの区間の色を拾い、細い筋が出ることがあります。",
                    "Bilinear without padding: area borders may pick up the neighboring area's color and show thin lines."), MessageType.Info);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(EditorGUIUtility.labelWidth);
                if (GUILayout.Button(point ? SVCLoc.T("のりしろを用いない にする", "Turn on No padding") : SVCLoc.T("のりしろを用いる にする", "Use padding")))
                    s.noPadding = point;
            }
        }

        /// <summary>
        /// のりしろを用いないとき、ダイシングの大きさは圧縮のブロックの倍数に切り上げて使われる。倍数でなければ知らせ、
        /// 一番近い倍数にするボタンを出す (切り上げより近い倍数が小さい側のこともある)。
        /// </summary>
        static void DiceFitInfo(SpriteVariantBuildSettings s)
        {
            if (!s.noPadding || s.diceBlockSize <= 0) return;
            int fb = Math.Max(1, SVCFormats.Block(s.indexBlock));
            if (s.diceBlockSize % fb == 0) return;
            int near = Math.Max(fb, (int)Math.Round(s.diceBlockSize / (double)fb) * fb);
            int actual = SpriteVariantBuilder.DiceBlockActual(s.diceBlockSize, fb, true);
            EditorGUILayout.HelpBox(SVCLoc.T(
                $"のりしろを用いないときは、帯の高さが圧縮のブロック ({fb} px) の倍数そのものになるので、{s.diceBlockSize} px は {actual} px に切り上げて使われます。倍数で指定すると、思った大きさになります。",
                $"Without padding, the band height is a multiple of the compression block ({fb} px), so {s.diceBlockSize} px is rounded up to {actual} px. Specify a multiple to get the size you expect."), MessageType.Info);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(EditorGUIUtility.labelWidth);
                if (GUILayout.Button(SVCLoc.T($"一番近い倍数 {near} px にする", $"Use the nearest multiple, {near} px")))
                    s.diceBlockSize = near;
            }
        }

        /// <summary>拡大記録の倍率で、テクセルの数をのりしろ込みで圧縮のブロックの倍数に切り上げたときの無駄の割合。</summary>
        static double MagnifyWaste(int B, int T, int fb, int pad)
        {
            int c = Math.Max(fb, (T + pad + fb - 1) / fb * fb);
            return (double)(c - T - pad) / c;
        }

        /// <summary>ダイシングのブロックの実際の一辺 (自動なら 16 のときの値)。</summary>
        static int BlockSide(SpriteVariantBuildSettings s) =>
            SpriteVariantBuilder.DiceBlockActual(s.diceBlockSize > 0 ? s.diceBlockSize : 16, Math.Max(1, SVCFormats.Block(s.indexBlock)), s.noPadding);

        static void MagnifyModePopup(SpriteVariantBuildSettings s)
        {
            var now = s.MagnifyMode;
            var next = (SVCMagnifyMode)EditorGUILayout.IntPopup(SVCTexts.MagnifyMode, (int)now,
                new[]
                {
                    new GUIContent(SVCLoc.T("ブロック基準 (既定。品質優先)", "Fit the block (default; quality first)")),
                    new GUIContent(SVCLoc.T("容量優先", "Size first")),
                    new GUIContent(SVCLoc.T("手動入力", "Manual")),
                }, new[] { (int)SVCMagnifyMode.Block, (int)SVCMagnifyMode.Size, (int)SVCMagnifyMode.Manual });
            if (next == now) return;
            // 手動に変えたら、今まで使っていた倍率から始める
            if (next == SVCMagnifyMode.Manual) s.magnifyFactor = Mathf.Round(s.MagnifyFactorFor(BlockSide(s)) * 1000f) / 1000f;
            s.magnifyMode = next;
        }

        /// <summary>自動で決まる倍率を出す (ダイシングの大きさが自動なら、決まった大きさに合わせて変わる)。</summary>
        static void MagnifyModeInfo(SpriteVariantBuildSettings s)
        {
            int B = BlockSide(s);
            float f = s.MagnifyFactorFor(B);
            string size = s.diceBlockSize > 0 ? "" : SVCLoc.T(" (ダイシングが自動なので、決まった大きさに合わせて変わります)", " (dicing is Auto, so it follows the size that is picked)");
            EditorGUILayout.LabelField(" ", SVCLoc.T($"× {f:0.###}: ブロック {B} px → {Mathf.RoundToInt(B * f)} テクセル{size}", $"× {f:0.###}: block {B} px → {Mathf.RoundToInt(B * f)} texels{size}"), EditorStyles.miniLabel);
        }

        /// <summary>無駄の多い倍率なら知らせ、一番近い推奨の倍率 (無駄 10 % 未満) にするボタンを出す。</summary>
        static void MagnifyFitInfo(SpriteVariantBuildSettings s)
        {
            if (s.diceBlockSize < 0) return;
            int fb = Math.Max(1, SVCFormats.Block(s.indexBlock));
            int pad = s.noPadding ? 0 : 2;
            int B = SpriteVariantBuilder.DiceBlockActual(s.diceBlockSize > 0 ? s.diceBlockSize : 16, fb, s.noPadding);
            int T = Math.Max(B + 1, (int)Math.Round(B * s.magnifyFactor));
            double waste = MagnifyWaste(B, T, fb, pad);
            if (waste < 0.1) return;
            int c = Math.Max(fb, (T + pad + fb - 1) / fb * fb);
            // 推奨: 1.1〜2 倍の範囲で、無駄が 10 % 未満のテクセルの数。今の値に一番近いもの
            var ok = Enumerable.Range((int)Math.Ceiling(B * 1.1), Math.Max(0, (int)Math.Floor(B * 2.0) - (int)Math.Ceiling(B * 1.1) + 1))
                .Where(t => MagnifyWaste(B, t, fb, pad) < 0.1).ToList();
            var fits = Enumerable.Range(1, 64).Select(k => k * fb - pad).Where(t => t > 0 && t >= B * 1.1 && t <= B * 2)
                .Select(t => $"{(double)t / B:0.##} ({t})").ToList();
            EditorGUILayout.HelpBox(SVCLoc.T(
                $"ブロック {B} px → {T} テクセル。のりしろ込みで圧縮のブロック ({fb}) の倍数 {c} に切り上げるので、約 {waste:P0} が無駄になります。" + (fits.Count > 0 ? $"ぴったりの倍率: {string.Join("、", fits)}" : ""),
                $"Block {B} px → {T} texels, rounded up to {c} (a multiple of the {fb} px compression block, with margin): about {waste:P0} wasted." + (fits.Count > 0 ? $" Exact factors: {string.Join(", ", fits)}" : "")),
                MessageType.Info);
            if (ok.Count == 0) return;
            int best = ok.OrderBy(t => Math.Abs(t - B * (double)s.magnifyFactor)).First();
            // 2 桁に丸めても同じテクセルの数になる倍率
            float f = Mathf.Round(best / (float)B * 100f) / 100f;
            if ((int)Math.Round(B * f) != best) f = Mathf.Round(best / (float)B * 1000f) / 1000f;
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(EditorGUIUtility.labelWidth);
                if (GUILayout.Button(SVCLoc.T($"推奨の倍率 {f:0.###} ({best} テクセル) にする", $"Use the recommended factor {f:0.###} ({best} texels)")))
                    s.magnifyFactor = f;
            }
        }

        static float DeltaESlider(LocText label, float value, float max) => Mathf.Round(EditorGUILayout.Slider(label, value, 0f, max) * 10f) / 10f;

        static float PercentSlider(LocText label, float value, float max = 10f)
        {
            float pct = EditorGUILayout.Slider(label, value * 100f, 0f, max);
            return Mathf.Round(pct * 100f) / 10000f;
        }

        /// <summary>縮小したセットで、拡大記録の倍率が元の解像度 (1 / 縮小率) を超えていれば知らせる (元の解像度に合わせるボタン付き)。</summary>
        static void OriginalResolutionInfo(SpriteVariantBuildSettings s)
        {
            float o = s.OriginalMagnifyFactor;
            if (o <= 0f || s.magnifyFactor <= o + 0.005f) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.HelpBox(SVCLoc.T(
                    $"倍率 {s.magnifyFactor:0.##} は元の解像度 (縮小率 {s.downscale:0.##} → ×{o:0.##}) より細かく記録します。元画像に無い細かさは増えませんが、圧縮の誤差は減ります (容量は増えます)。",
                    $"×{s.magnifyFactor:0.##} records finer than the original resolution (downscale {s.downscale:0.##} → ×{o:0.##}). It adds no detail the original lacks, but reduces compression error (at a size cost)."), MessageType.Info);
                if (GUILayout.Button(SVCLoc.T($"×{o:0.##} にする", $"Set ×{o:0.##}"), GUILayout.Width(80), GUILayout.ExpandHeight(true)))
                    s.magnifyFactor = Mathf.Round(o * 1000f) / 1000f;
            }
        }

        /// <summary>描画用の Sprite・テクスチャの設定 (画像のインポート設定に相当)。基本設定の中に描く。</summary>
        void DrawSpriteFields(SpriteVariantBuildSettings s, bool baseLocked)
        {
            s.FixFilter();
            var oldFilter = s.filterMode;
            s.filterMode = (SVCFilter)EditorGUILayout.IntPopup(SVCTexts.FilterMode, (int)s.filterMode,
                new[]
                {
                    new GUIContent(SVCLoc.T("バイリニア (4 画素を混ぜる)", "Bilinear (blend 4 pixels)")),
                    new GUIContent(SVCLoc.T("ポイント (補間なし)", "Point (no filter)")),
                },
                new[] { (int)SVCFilter.Bilinear, (int)SVCFilter.Point });
            if (s.filterMode != oldFilter) OnFilterChanged(s, oldFilter);
            PaddingInfo(s);
            using (new EditorGUI.DisabledScope(s.noVariants))
                using (Tint(Kind.Tradeoff)) s.snapPaletteCoords = EditorGUILayout.Toggle(SVCTexts.SnapPaletteCoords, s.snapPaletteCoords);
            using (new EditorGUI.DisabledScope(baseLocked))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    bool own = EditorGUILayout.Toggle(SVCTexts.PixelsPerUnit, s.pixelsPerUnit > 0);
                    if (!own) s.pixelsPerUnit = 0;
                    else
                    {
                        if (s.pixelsPerUnit <= 0) s.pixelsPerUnit = 100;
                        s.pixelsPerUnit = Mathf.Max(0.01f, EditorGUILayout.FloatField(s.pixelsPerUnit));
                    }
                }

                var pivotNames = SVCLoc.IsJapanese
                    ? new[] { "元画像と同じ", "中央", "左上", "上", "右上", "左", "右", "左下", "下", "右下", "指定" }
                    : new[] { "Same as source", "Center", "Top Left", "Top", "Top Right", "Left", "Right", "Bottom Left", "Bottom", "Bottom Right", "Custom" };
                s.pivot = (SVCPivot)EditorGUILayout.Popup(SVCTexts.Pivot, (int)s.pivot, pivotNames.Select(n => new GUIContent(n)).ToArray());
                if (s.pivot == SVCPivot.Custom)
                {
                    EditorGUI.indentLevel++;
                    s.customPivot = EditorGUILayout.Vector2Field(GUIContent.none, s.customPivot);
                    EditorGUI.indentLevel--;
                }

                s.generatePhysicsShape = EditorGUILayout.Toggle(SVCTexts.GeneratePhysicsShape, s.generatePhysicsShape);
                s.meshType = (SVCMeshType)EditorGUILayout.IntPopup(SVCTexts.MeshType, (int)s.meshType,
                    new[] { new GUIContent("Tight"), new GUIContent("Full Rect") }, new[] { 0, 1 });
            }
        }

        static GUIStyle s_sectionStyle, s_summaryStyle;

        // ---- 設定のタブ
        static bool s_tabMode;
        static bool s_shareDetailOpen, s_somDetailOpen, s_otherDetailOpen; // 自動調整のタブの折りたたみ (既定は閉じる)
        static readonly string[] TabKeys = { "basic", "autotune", "blocks" };

        static string ActiveTab
        {
            get => EditorPrefs.GetString("SpriteVariantCompressor.Tab", "basic");
            set => EditorPrefs.SetString("SpriteVariantCompressor.Tab", value);
        }

        /// <summary>設定のタブ (基本設定・自動調整・ダイシング設定)。狭いときは 1 列。</summary>
        static void DrawTabs(SpriteVariantBuildSettings s)
        {
            var labels = new[]
            {
                new GUIContent(SVCLoc.T("基本設定", "Basic"), SVCTexts.SectionBasic.Tooltip),
                new GUIContent((s.autoTune ? "◉ " : "◯ ") + SVCLoc.T("自動調整", "Auto-tune"), SVCTexts.SectionAutoTune.Tooltip),
                new GUIContent(SVCLoc.T("ダイシング設定", "Dicing"), SVCTexts.SectionBlocks.Tooltip),
            };
            int cur = Array.IndexOf(TabKeys, ActiveTab);
            if (cur < 0)
            {
                cur = 0;
                ActiveTab = TabKeys[0];
            }

            int cols = ViewWidth < 320 ? 1 : 3;
            int sel = GUILayout.SelectionGrid(cur, labels, cols, EditorStyles.miniButton);
            if (sel != cur) ActiveTab = TabKeys[sel];
            GUILayout.Space(4);
        }

        /// <summary>
        /// 折り畳める設定の見出し。先頭に ◉ (有効) / ◯ (無効)。閉じているときは、見出しの後ろに要点を薄い文字で出す。
        /// 開いているか (中身を描くか) を返す。開閉は覚えておく。
        /// </summary>
        static bool Section(string key, LocText title, bool enabled, string summary)
        {
            if (s_sectionStyle == null)
            {
                s_sectionStyle = new GUIStyle(EditorStyles.foldout) { fontStyle = FontStyle.Bold };
                s_summaryStyle = new GUIStyle(EditorStyles.miniLabel) { clipping = TextClipping.Clip };
                s_summaryStyle.normal.textColor = new Color(0.55f, 0.55f, 0.55f);
            }

            // タブで切り替える: そのタブを選んでいるときだけ中身を描く (見出しは出さない)
            if (s_tabMode) return ActiveTab == key;
            string pref = "SpriteVariantCompressor.Fold." + key;
            bool open = EditorPrefs.GetBool(pref, true);
            var rect = EditorGUILayout.GetControlRect();
            var content = new GUIContent((enabled ? "◉ " : "◯ ") + title.Text, title.Tooltip);
            float w = Mathf.Min(rect.width, s_sectionStyle.CalcSize(content).x + 6);
            bool now = EditorGUI.Foldout(new Rect(rect.x, rect.y, w, rect.height), open, content, true, s_sectionStyle);
            if (!now && !string.IsNullOrEmpty(summary))
                EditorGUI.LabelField(new Rect(rect.x + w + 4, rect.y, Mathf.Max(0, rect.width - w - 4), rect.height), summary, s_summaryStyle);
            if (now != open) EditorPrefs.SetBool(pref, now);
            return now;
        }

        SvcSetData _prediction;
        string _predictionLog;
        bool _predictionOpen = true;

        /// <summary>並べ方だけを決めて、区画のマップを予測する (ファイルは書かない)。</summary>
        void DoPredict()
        {
            try
            {
                var srcs = BuildSources;
                var req = SpriteVariantBuilder.BuildRequest.Create(srcs, OutFolder(srcs), string.IsNullOrWhiteSpace(NameFor(srcs)) ? "preview" : NameFor(srcs), settings.Clone());
                var result = SpriteVariantBuilder.Build(req, new SpriteVariantBuilder.BuildOptions { skipIfUpToDate = false, layoutOnly = true, logResult = false });
                _prediction = result.data;
                _predictionLog = result.log;
                _predictionOpen = true;
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                EditorUtility.DisplayDialog("Sprite Variant Compressor", SVCLoc.T("予測に失敗しました:\n", "Prediction failed:\n") + e.Message, "OK");
            }

            GUIUtility.ExitGUI();
        }

        void DrawPrediction()
        {
            if (_prediction == null) return;
            EditorGUILayout.Space();
            _predictionOpen = EditorGUILayout.Foldout(_predictionOpen, SVCTexts.PredictMap.Content, true, EditorStyles.foldoutHeader);
            if (!_predictionOpen) return;
            var d = _prediction;
            int R = (d.diceRects?.Length ?? 0) / 7;
            int shared = 0, shrunk = 0, mag = 0;
            for (int i = 0; i < R; i++)
            {
                int t = d.diceRects[i * 7 + 6];
                if ((t & 8) != 0) shared++;
                double ar = SpriteVariantBuilder.DiceLayout.AreaRatio(d.diceRects, i);
                if ((t & 8) == 0 && ar < 1) shrunk++;
                if ((t & 8) == 0 && ar > 1) mag++;
            }

            EditorGUILayout.LabelField(R == 0
                ? SVCLoc.T("インデックスを詰めない設定なので、縮小・拡大・共有はありません。", "Not packed, so nothing is shrunk, magnified or shared.")
                : SVCLoc.T($"ビルドする前の予測です (設定を変えたら押し直してください)。四角形 {R} (共有 {shared}・縮小 {shrunk}・拡大 {mag})。画質はまだ測っていません。",
                    $"Prediction before building (press again after changing settings). {R} quads ({shared} shared, {shrunk} shrunk, {mag} magnified). Quality isn't measured yet."),
                EditorStyles.wordWrappedMiniLabel);
            if (R > 0)
            {
                SVCInspectorGUI.DrawAreaMap(d);
            }
        }

        void DoBuild()
        {
            try
            {
                // 一覧が空なら選択中の画像で (一覧には追加しない)。出力フォルダが未設定なら、先頭の画像と同じフォルダ
                var srcs = BuildSources;
                var req = SpriteVariantBuilder.BuildRequest.Create(srcs, OutFolder(srcs), NameFor(srcs), settings);
                var result = SpriteVariantBuilder.Build(req, new SpriteVariantBuilder.BuildOptions { skipIfUpToDate = false });
                lastPath = result.path;
                // 自動調整で選ばれた値をウィンドウに表示する
                if (settings.autoTune && result.data?.settings != null)
                {
                    SpriteVariantAutoTuner.CopyTuned(result.data.settings, settings);
                    if (settings.autoTuneDownscale) settings.downscale = result.data.settings.downscale;
                }
                if (result.set != null)
                {
                    EditorGUIUtility.PingObject(result.set);
                    Selection.activeObject = result.set;
                }
            }
            catch (OperationCanceledException)
            {
                Debug.Log("[SpriteVariantCompressor] " + SVCLoc.T("キャンセルしました", "Cancelled"));
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                EditorUtility.DisplayDialog("Sprite Variant Compressor", SVCLoc.T("ビルドに失敗しました:\n", "Build failed:\n") + e.Message, "OK");
            }

            GUIUtility.ExitGUI();
        }

        void DrawResult()
        {
            if (string.IsNullOrEmpty(lastPath)) return;
            var set = AssetDatabase.LoadAssetAtPath<SpriteVariantSet>(lastPath);
            if (set == null) return;
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(SVCTexts.Result, EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(true))
                EditorGUILayout.ObjectField(set, typeof(SpriteVariantSet), false);
            var data = SvcSetFile.ReadCached(lastPath);
            if (data == null) return;
            SVCInspectorGUI.DrawReport(data);
        }

        // ------------------------------------------------------------------ 正規表現でまとめて作る
        /// <summary>色違い画像の代わりに「正規表現でまとめて作る」を選んでいる (このコンピューターに保存)。</summary>
        static bool BatchMode
        {
            get => EditorPrefs.GetBool("SpriteVariantCompressor.BatchMode", false);
            set => EditorPrefs.SetBool("SpriteVariantCompressor.BatchMode", value);
        }

        void DrawBatchFields()
        {
            EditorGUILayout.HelpBox(SVCTexts.BatchSection.Tooltip, MessageType.None);
            batchFolder = (DefaultAsset)EditorGUILayout.ObjectField(SVCTexts.BatchFolder, batchFolder, typeof(DefaultAsset), false);
            batchRecursive = EditorGUILayout.Toggle(SVCTexts.BatchRecursive, batchRecursive);
            batchPattern = EditorGUILayout.TextField(SVCTexts.BatchPattern, batchPattern);
            batchOutput = EditorGUILayout.TextField(SVCTexts.BatchOutput, batchOutput);
            batchSkipUpToDate = EditorGUILayout.Toggle(SVCTexts.BatchSkip, batchSkipUpToDate);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(SVCTexts.BatchPreview, GUILayout.Width(160))) PlanBatch();
            }

            if (_batchError != null) EditorGUILayout.HelpBox(_batchError, MessageType.Warning);
            if (_batchPlan != null && _batchPlan.Count > 0)
            {
                EditorGUILayout.LabelField(SVCLoc.T($"{_batchPlan.Count} 組・画像 {_batchPlan.Sum(g => g.images.Length)} 枚 (設定はこのウィンドウの設定)",
                    $"{_batchPlan.Count} groups, {_batchPlan.Sum(g => g.images.Length)} images (using this window's settings)"), EditorStyles.miniLabel);
                _batchScroll = EditorGUILayout.BeginScrollView(_batchScroll, GUILayout.MaxHeight(160));
                foreach (var g in _batchPlan.Take(500))
                    EditorGUILayout.LabelField($"{g.set}  ({g.images.Length})  →  {g.output}", EditorStyles.miniLabel);
                EditorGUILayout.EndScrollView();
            }
        }

        string BatchFolderPath => batchFolder != null ? AssetDatabase.GetAssetPath(batchFolder) : "Assets";

        void PlanBatch()
        {
            try
            {
                _batchPlan = SVCBatch.Plan(BatchFolderPath, batchPattern, batchOutput, batchRecursive);
                _batchError = _batchPlan.Count == 0 ? SVCLoc.T("当てはまる画像がありません。", "No images matched.") : null;
            }
            catch (Exception e)
            {
                _batchPlan = null;
                _batchError = e.Message;
            }
        }

        void DoBatchBuild()
        {
            try
            {
                PlanBatch();
                if (_batchPlan == null || _batchPlan.Count == 0)
                {
                    EditorUtility.DisplayDialog("Sprite Variant Compressor", _batchError ?? SVCLoc.T("当てはまる画像がありません。", "No images matched."), "OK");
                    GUIUtility.ExitGUI();
                }

                var counts = _batchPlan.Select(g => g.images.Length).OrderBy(n => n).ToList();
                double median = counts.Count % 2 == 1 ? counts[counts.Count / 2] : (counts[counts.Count / 2 - 1] + counts[counts.Count / 2]) / 2.0;
                if (!EditorUtility.DisplayDialog("Sprite Variant Compressor",
                        SVCLoc.T($"正規表現で{_batchPlan.Count}組のグループを検知しました(色違い数の中央値:{median:0.#})\n一括ビルドしますか？",
                            $"Detected {_batchPlan.Count} groups with the regex (median variants per group: {median:0.#}).\nBuild them all?"),
                        SVCLoc.T("一括ビルド", "Build all"), SVCLoc.T("やめる", "Cancel")))
                    GUIUtility.ExitGUI();
                var results = SVCBatch.Build(_batchPlan, settings, batchSkipUpToDate);
                int ok = results.Count(r => r.Succeeded && !r.skipped), skip = results.Count(r => r.skipped), ng = results.Count(r => !r.Succeeded);
                foreach (var r in results.Where(r => !r.Succeeded)) Debug.LogError($"[SpriteVariantCompressor] {r.request?.outputPath}: {r.error?.Message}");
                Debug.Log(SVCLoc.T($"[SpriteVariantCompressor] まとめて作りました: 作成 {ok}・変更なしで飛ばした {skip}・失敗 {ng}", $"[SpriteVariantCompressor] Batch build: built {ok}, skipped {skip} (up to date), failed {ng}"));
                ShowNotification(new GUIContent(SVCLoc.T($"作成 {ok}・飛ばした {skip}・失敗 {ng}", $"built {ok}, skipped {skip}, failed {ng}")), 4);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            GUIUtility.ExitGUI();
        }

        string Validate()
        {
            if (BatchMode)
                return string.IsNullOrWhiteSpace(batchPattern) ? SVCLoc.T("組の正規表現を入力してください。", "Enter the group regex.") : null;
            var srcs = BuildSources;
            if (srcs.Count == 0 || srcs.Any(s => s == null))
                return SVCLoc.T("色違い画像を 1 枚以上指定するか、Project で画像を選んでください。", "Add at least one color variant image, or select images in the Project window.");
            string subError = SubTable()?.error;
            if (subError != null) return subError;
            string name = NameFor(srcs);
            if (string.IsNullOrWhiteSpace(name)) return SVCLoc.T("名前を入力してください。", "Enter a name.");
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return SVCLoc.T("名前に使えない文字が含まれています。", "The name contains invalid characters.");
            string folder = OutFolder(srcs);
            if (folder == null || !AssetDatabase.IsValidFolder(folder))
                return SVCLoc.T("出力フォルダ (Assets 内) を指定してください。", "Choose an output folder inside Assets.");
            if (settings.HasBase && AssetDatabase.GUIDToAssetPath(settings.baseSetGuid) ==
                $"{folder}/{name}.{SvcSetFile.Extension}")
                return SVCLoc.T("自分自身をベースのセットにはできません。名前か出力フォルダを変えてください。",
                    "A set cannot be its own base. Change the name or output folder.");
            return null;
        }
    }
}
