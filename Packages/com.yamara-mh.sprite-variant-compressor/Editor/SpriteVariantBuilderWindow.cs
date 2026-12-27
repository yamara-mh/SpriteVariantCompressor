using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// まとめて .svcset を作るウィンドウ。1 つずつの設定・作り直しは、.svcset を選んだときのインスペクタ (SVCSetPanel) で行う。
    /// </summary>
    public sealed class SpriteVariantBuilderWindow : EditorWindow
    {
        [SerializeField] SpriteVariantBuildSettings settings = new SpriteVariantBuildSettings();
        [SerializeField] bool started;
        [SerializeField] DefaultAsset batchFolder;
        [SerializeField] string batchPattern = @"/(?<set>[^/]+?)_\d+\.(png|psd|tga)$";
        [SerializeField] string batchOutput = "{dir}/{set}";
        [SerializeField] bool batchBySimilarity;
        [SerializeField] float batchSimilarity = SVCSimilarImages.DefaultThreshold;
        [SerializeField] bool batchAcrossFolders;
        [SerializeField] bool batchSubAssets = true;
        [SerializeField] bool batchRecursive = true;
        [SerializeField] bool batchSkipUpToDate = true;
        [SerializeField] bool batchKeepSettings = true;
        readonly SVCSubAssetField _sub = new SVCSubAssetField();
        SVCSettingsGUI _gui;
        List<SVCBatch.Group> _batchPlan;
        List<Texture2D> _firstGroup = new List<Texture2D>(); // サブアセットの正規表現の候補・表に使う
        int _batchAlone;
        string _batchError;
        Vector2 _batchScroll, _scroll;

        [MenuItem("Window/2D/Sprite Variant Compressor Builder")]
        public static SpriteVariantBuilderWindow Open()
        {
            var w = GetWindow<SpriteVariantBuilderWindow>("Sprite Variant Compressor");
            w.minSize = new Vector2(400, 460);
            return w;
        }

        void OnEnable()
        {
            if (!started) // 初めて開いたとき
            {
                started = true;
                settings = SVCPresets.NewSettings();
            }

            _gui = new SVCSettingsGUI
            {
                repaint = Repaint, record = () => Undo.RecordObject(this, "Sprite Variant Settings"),
                presetFolder = () => batchFolder != null ? AssetDatabase.GetAssetPath(batchFolder) : null,
            };
        }

        void OnSelectionChange() => Repaint();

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
            // 横のスクロールは出さない (狭いときは行を分ける)
            _scroll = EditorGUILayout.BeginScrollView(_scroll, GUIStyle.none, GUI.skin.verticalScrollbar);
            void Scale()
            {
                GUILayout.Label(SVCTexts.UiScale, EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                int ui = Mathf.RoundToInt(GUILayout.HorizontalSlider(UiScale, 100, 200, GUILayout.Width(80)) / 10f) * 10;
                GUILayout.Label($"{ui}%", EditorStyles.miniLabel, GUILayout.Width(36));
                if (ui == UiScale) return;
                UiScale = ui;
                Repaint();
            }

            bool narrow = ViewWidth < 520;
            if (narrow)
                using (new EditorGUILayout.HorizontalScope())
                {
                    Scale();
                    GUILayout.FlexibleSpace();
                }

            SVCLoc.LanguagePopup(narrow ? null : (Action)Scale, null);

            // 1 つだけ作る: .svcset を作って、そのインスペクタへ
            EditorGUILayout.LabelField(SVCLoc.T("1 つだけ作る", "Make one set"), EditorStyles.boldLabel);
            EditorGUILayout.LabelField(SVCTexts.WindowIntro.Text, EditorStyles.wordWrappedMiniLabel);
            int n = SVCSetMenu.SelectedTextures().Count;
            using (new EditorGUI.DisabledScope(n == 0))
                if (GUILayout.Button(n == 0 ? SVCLoc.T("Project で画像を選ぶと .svcset を作れます", "Select images in the Project window to create a .svcset")
                        : SVCLoc.T($"選んだ画像 {n} 枚から .svcset を作る", $"Create a .svcset from the {n} selected images"), GUILayout.Height(24)))
                {
                    SVCSetMenu.CreateFromSelection();
                    GUIUtility.ExitGUI();
                }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField(SVCTexts.BatchSection, EditorStyles.boldLabel);
            DrawBatchFields();
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(batchKeepSettings ? SVCLoc.T("新しく作るセットの設定", "Settings for new sets") : SVCLoc.T("作るセット全部の設定", "Settings for every set"), EditorStyles.boldLabel);
            if (!batchBySimilarity) _sub.Draw(settings, _firstGroup, _gui.record); // 見比べるときは、組ごとに決まる
            SVCSetPanel.DrawBase(settings);
            _gui.settings = settings;
            _gui.sources = _firstGroup;
            _gui.groupPattern = _batchPlan != null && _batchPlan.Count > 0 ? _batchPlan[0].subAssetPattern : null;
            _gui.Draw();
            settings = _gui.settings;
            SVCSetPanel.DrawFooter(settings);
            EditorGUILayout.EndScrollView();
            DrawBuildBar();

            // 何も無いところをクリックしたら入力欄のフォーカスを外す
            if (Event.current.type == EventType.MouseDown)
            {
                GUI.FocusControl(null);
                Repaint();
            }
        }

        /// <summary>ビルドのボタン: 設定のどこを見ていても押せるよう、スクロールしない下の段に置く。</summary>
        void DrawBuildBar()
        {
            EditorGUI.DrawRect(GUILayoutUtility.GetRect(1f, 1f, GUILayout.ExpandWidth(true)), EditorGUIUtility.isProSkin ? new Color(0, 0, 0, 0.5f) : new Color(0, 0, 0, 0.25f));
            using (new EditorGUI.DisabledScope(!batchBySimilarity && string.IsNullOrWhiteSpace(batchPattern)))
                if (GUILayout.Button(SVCTexts.BatchBuild, GUILayout.Height(30))) DoBatchBuild();
            GUILayout.Space(3);
        }

        void DrawBatchFields()
        {
            EditorGUILayout.LabelField(SVCTexts.BatchSection.Tooltip, EditorStyles.wordWrappedMiniLabel);
            batchFolder = (DefaultAsset)EditorGUILayout.ObjectField(SVCTexts.BatchFolder, batchFolder, typeof(DefaultAsset), false);
            batchRecursive = EditorGUILayout.Toggle(SVCTexts.BatchRecursive, batchRecursive);
            int mode = EditorGUILayout.Popup(SVCTexts.BatchMode, batchBySimilarity ? 1 : 0, new[] { new GUIContent(SVCLoc.T("名前 (正規表現)", "Names (regex)")), new GUIContent(SVCLoc.T("画像を見比べて自動", "Compare the images")) });
            if (mode == 1 != batchBySimilarity)
            {
                batchBySimilarity = mode == 1;
                _batchPlan = null;
                _batchError = null;
            }

            if (batchBySimilarity)
            {
                EditorGUI.BeginChangeCheck();
                batchSimilarity = EditorGUILayout.IntSlider(SVCTexts.BatchSimilarity, Mathf.RoundToInt(batchSimilarity * 100), 50, 100) / 100f;
                batchSubAssets = EditorGUILayout.Toggle(SVCTexts.BatchSubAssets, batchSubAssets);
                batchAcrossFolders = EditorGUILayout.Toggle(SVCTexts.BatchAcrossFolders, batchAcrossFolders);
                if (EditorGUI.EndChangeCheck() && _batchPlan != null) PlanBatch(); // 一度調べた画像は覚えているので、すぐ分け直せる
            }
            else batchPattern = EditorGUILayout.TextField(SVCTexts.BatchPattern, batchPattern);
            batchOutput = EditorGUILayout.TextField(SVCTexts.BatchOutput, batchOutput);
            batchKeepSettings = EditorGUILayout.Toggle(SVCTexts.BatchKeepSettings, batchKeepSettings);
            batchSkipUpToDate = EditorGUILayout.Toggle(SVCTexts.BatchSkip, batchSkipUpToDate);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(SVCTexts.BatchPreview, GUILayout.Width(160)))
                {
                    PlanBatch();
                    GUIUtility.ExitGUI();
                }
            }

            if (!string.IsNullOrEmpty(_batchError)) EditorGUILayout.HelpBox(_batchError, MessageType.Warning);
            if (_batchPlan == null || _batchPlan.Count == 0) return;
            int exist = _batchPlan.Count(g => File.Exists(g.output));
            EditorGUILayout.LabelField(SVCLoc.T($"{_batchPlan.Count} 組 (新しく作る {_batchPlan.Count - exist}・すでにある {exist})・画像 {_batchPlan.Sum(g => g.images.Length)} 枚",
                $"{_batchPlan.Count} groups ({_batchPlan.Count - exist} new, {exist} existing), {_batchPlan.Sum(g => g.images.Length)} images") +
                (batchBySimilarity && _batchAlone > 0 ? SVCLoc.T($"・似た画像の無い {_batchAlone} 枚は使いません", $", {_batchAlone} without a match are skipped") : ""), EditorStyles.miniLabel);
            _batchScroll = EditorGUILayout.BeginScrollView(_batchScroll, GUILayout.Height(Mathf.Min(160, _batchPlan.Count * 20 + 4)));
            foreach (var g in _batchPlan.Take(500))
                EditorGUILayout.LabelField(new GUIContent($"{g.set}  ({g.images.Length}{SubsLabel(g)})  →  {g.output}", string.Join("\n", g.images.Take(40).Select(Path.GetFileName))), EditorStyles.miniLabel);
            EditorGUILayout.EndScrollView();
        }

        /// <summary>一覧に出す、サブアセットの数 (分けない組では空)。</summary>
        static string SubsLabel(SVCBatch.Group g)
        {
            if (string.IsNullOrEmpty(g.subAssetPattern)) return "";
            var t = SubAssets.Parse(g.images.Select(Path.GetFileNameWithoutExtension).ToList(), g.subAssetPattern);
            return SVCLoc.T($": 色違い {t.groups.Length} × Sprite {t.subs.Length}", $": {t.groups.Length} variants × {t.subs.Length} sprites");
        }

        void PlanBatch()
        {
            _firstGroup = new List<Texture2D>();
            try
            {
                string folder = batchFolder != null ? AssetDatabase.GetAssetPath(batchFolder) : "Assets";
                _batchPlan = batchBySimilarity ? SVCSimilarImages.Plan(folder, batchSimilarity, batchOutput, batchRecursive, batchAcrossFolders, batchSubAssets, out _batchAlone)
                    : SVCBatch.Plan(folder, batchPattern, batchOutput, batchRecursive);
                _batchError = _batchPlan.Count > 0 ? null : batchBySimilarity ? SVCLoc.T("色違いになりそうな画像の組がありません。", "No images look like color variants of each other.") : SVCLoc.T("当てはまる画像がありません。", "No images matched.");
                if (_batchPlan.Count > 0) _firstGroup = _batchPlan[0].images.Select(AssetDatabase.LoadAssetAtPath<Texture2D>).Where(t => t != null).ToList();
            }
            catch (Exception e)
            {
                _batchPlan = null;
                _batchError = e.Message;
            }
        }

        void DoBatchBuild()
        {
            PlanBatch();
            if (_batchPlan == null || _batchPlan.Count == 0)
            {
                EditorUtility.DisplayDialog("Sprite Variant Compressor", _batchError ?? SVCLoc.T("当てはまる画像がありません。", "No images matched."), "OK");
                GUIUtility.ExitGUI();
            }

            var counts = _batchPlan.Select(g => g.images.Length).OrderBy(n => n).ToList();
            double median = counts.Count % 2 == 1 ? counts[counts.Count / 2] : (counts[counts.Count / 2 - 1] + counts[counts.Count / 2]) / 2.0;
            if (EditorUtility.DisplayDialog("Sprite Variant Compressor",
                    SVCLoc.T((batchBySimilarity ? "画像を見比べて" : "正規表現で") + $"{_batchPlan.Count}組のグループを検知しました(組の画像の数の中央値:{median:0.#})\n一括ビルドしますか？",
                        $"Detected {_batchPlan.Count} groups {(batchBySimilarity ? "by comparing the images" : "with the regex")} (median images per group: {median:0.#}).\nBuild them all?"),
                    SVCLoc.T("一括ビルド", "Build all"), SVCLoc.T("やめる", "Cancel")))
                ShowNotification(new GUIContent(SVCBatch.Log(SVCBatch.Build(_batchPlan, settings, batchSkipUpToDate, true, batchKeepSettings))), 4);
            GUIUtility.ExitGUI();
        }
    }
}
