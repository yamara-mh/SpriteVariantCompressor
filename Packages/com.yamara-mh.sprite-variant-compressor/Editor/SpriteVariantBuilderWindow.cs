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
        [SerializeField] List<Texture2D> sources = new List<Texture2D>();
        [SerializeField] string setName = "";
        [SerializeField] DefaultAsset outputFolder;
        [SerializeField] SpriteVariantBuildSettings settings = new SpriteVariantBuildSettings();
        [SerializeField] SpriteVariantSet lastSet;
        [SerializeField] bool showAdvanced;

        ReorderableList _list;
        SerializedObject _so;
        Vector2 _scroll;

        [MenuItem("Window/Sprite Variant Compressor/Builder")]
        public static SpriteVariantBuilderWindow Open()
        {
            var w = GetWindow<SpriteVariantBuilderWindow>("Sprite Variant Compressor");
            w.minSize = new Vector2(380, 420);
            return w;
        }

        [MenuItem("Assets/Sprite Variant Compressor/Build Variant Set From Selection", false, 2000)]
        static void BuildFromSelection()
        {
            var w = Open();
            w.sources = Selection.GetFiltered<Texture2D>(SelectionMode.Assets).OrderBy(t => t.name).ToList();
            w.AutoFill();
            w.Rebind();
        }

        [MenuItem("Assets/Sprite Variant Compressor/Build Variant Set From Selection", true)]
        static bool BuildFromSelectionValidate() => Selection.GetFiltered<Texture2D>(SelectionMode.Assets).Length > 0;

        /// <summary>既存セットの設定・元画像をウィンドウに読み込む。</summary>
        public static void OpenForRebuild(SpriteVariantSet set)
        {
            var w = Open();
            w.sources = (set.sourceGuids ?? Array.Empty<string>())
                .Select(g => AssetDatabase.LoadAssetAtPath<Texture2D>(AssetDatabase.GUIDToAssetPath(g)))
                .Where(t => t != null).ToList();
            if (!string.IsNullOrEmpty(set.buildSettingsJson))
                JsonUtility.FromJsonOverwrite(set.buildSettingsJson, w.settings);
            string path = AssetDatabase.GetAssetPath(set);
            w.setName = Path.GetFileNameWithoutExtension(path);
            w.outputFolder = AssetDatabase.LoadAssetAtPath<DefaultAsset>(Path.GetDirectoryName(path)?.Replace('\\', '/'));
            w.lastSet = set;
            w.Rebind();
        }

        void OnEnable() => Rebind();

        void Rebind()
        {
            _so = new SerializedObject(this);
            _list = new ReorderableList(_so, _so.FindProperty(nameof(sources)), true, true, true, true)
            {
                drawHeaderCallback = r => EditorGUI.LabelField(r, "色違い画像 (同じサイズ)"),
                drawElementCallback = (r, i, active, focused) =>
                {
                    var p = _list.serializedProperty.GetArrayElementAtIndex(i);
                    r.height = EditorGUIUtility.singleLineHeight;
                    r.y += 1;
                    EditorGUI.ObjectField(r, p, typeof(Texture2D), GUIContent.none);
                },
            };
            Repaint();
        }

        void AutoFill()
        {
            if (sources.Count == 0) return;
            if (string.IsNullOrEmpty(setName))
            {
                string n = CommonPrefix(sources.Where(s => s != null).Select(s => s.name).ToList()).TrimEnd('_', '-', ' ');
                setName = string.IsNullOrEmpty(n) ? sources[0].name + "_Variants" : n + "_Variants";
            }

            if (outputFolder == null && sources[0] != null)
            {
                string dir = Path.GetDirectoryName(AssetDatabase.GetAssetPath(sources[0]))?.Replace('\\', '/');
                if (!string.IsNullOrEmpty(dir)) outputFolder = AssetDatabase.LoadAssetAtPath<DefaultAsset>(dir);
            }
        }

        static string CommonPrefix(List<string> names)
        {
            if (names.Count == 0) return "";
            string p = names[0];
            foreach (var n in names)
            {
                int i = 0;
                while (i < p.Length && i < n.Length && p[i] == n[i]) i++;
                p = p.Substring(0, i);
            }

            return p;
        }

        void OnGUI()
        {
            if (_so == null || _list == null) Rebind();
            _so.Update();
            _scroll = EditorGUILayout.BeginScrollView(_scroll);

            EditorGUILayout.HelpBox(
                "同じ形で色・装飾だけ違う画像をまとめ、共通のインデックス画像 (ASTC) と色違いごとの 2D パレットに変換します。",
                MessageType.None);

            _list.DoLayoutList();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("選択中のテクスチャを追加"))
                {
                    _so.ApplyModifiedProperties();
                    foreach (var t in Selection.GetFiltered<Texture2D>(SelectionMode.Assets).OrderBy(t => t.name))
                        if (!sources.Contains(t)) sources.Add(t);
                    AutoFill();
                    Rebind();
                    GUIUtility.ExitGUI();
                }

                if (GUILayout.Button("クリア", GUILayout.Width(60)))
                {
                    sources.Clear();
                    Rebind();
                    GUIUtility.ExitGUI();
                }
            }

            _so.ApplyModifiedProperties();

            EditorGUILayout.Space();
            setName = EditorGUILayout.TextField("名前", setName);
            outputFolder = (DefaultAsset)EditorGUILayout.ObjectField("出力フォルダ", outputFolder, typeof(DefaultAsset), false);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("設定", EditorStyles.boldLabel);
            settings.indexBlock = (IndexBlockSize)EditorGUILayout.EnumPopup(
                new GUIContent("インデックス形式", "Android / iOS での ASTC ブロックサイズ"), settings.indexBlock);
            settings.gridSize = EditorGUILayout.IntPopup("パレットサイズ", settings.gridSize,
                new[] { "16 x 16", "32 x 32", "48 x 48", "64 x 64" }, new[] { 16, 32, 48, 64 });
            settings.cropToContent = EditorGUILayout.Toggle("透明な外周を切り詰め", settings.cropToContent);

            showAdvanced = EditorGUILayout.Foldout(showAdvanced, "詳細設定", true);
            if (showAdvanced)
            {
                EditorGUI.indentLevel++;
                settings.smoothness = EditorGUILayout.FloatField("座標の平滑化", settings.smoothness);
                settings.smoothIterations = EditorGUILayout.IntSlider("平滑化の反復", settings.smoothIterations, 0, 100);
                settings.somIterations = EditorGUILayout.IntSlider("SOM 反復", settings.somIterations, 5, 60);
                settings.somSamples = EditorGUILayout.IntField("SOM 学習画素数", settings.somSamples);
                settings.somFinalSigma = EditorGUILayout.Slider("SOM 最終近傍幅", settings.somFinalSigma, 0.3f, 4f);
                settings.paletteSmoothness = EditorGUILayout.FloatField("パレット平滑化", settings.paletteSmoothness);
                settings.compressionQuality = EditorGUILayout.IntSlider("ASTC 圧縮品質", settings.compressionQuality, 0, 100);
                settings.standaloneUseBC7 = EditorGUILayout.Toggle("PC は BC7", settings.standaloneUseBC7);
                settings.baselineBlock = (IndexBlockSize)EditorGUILayout.EnumPopup("比較ベースライン", settings.baselineBlock);
                settings.seed = EditorGUILayout.IntField("シード", settings.seed);
                if (GUILayout.Button("既定値に戻す")) settings = new SpriteVariantBuildSettings();
                EditorGUI.indentLevel--;
            }

            EditorGUILayout.Space();
            string problem = Validate();
            if (problem != null) EditorGUILayout.HelpBox(problem, MessageType.Warning);
            using (new EditorGUI.DisabledScope(problem != null))
            {
                if (GUILayout.Button("ビルド", GUILayout.Height(32)))
                {
                    try
                    {
                        string folder = AssetDatabase.GetAssetPath(outputFolder);
                        var result = SpriteVariantBuilder.Build(sources, folder, setName, settings);
                        lastSet = result.set;
                        EditorGUIUtility.PingObject(lastSet);
                        Selection.activeObject = lastSet;
                    }
                    catch (OperationCanceledException)
                    {
                        Debug.Log("[SpriteVariantCompressor] キャンセルしました");
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                        EditorUtility.DisplayDialog("Sprite Variant Compressor", "ビルドに失敗しました:\n" + e.Message, "OK");
                    }

                    GUIUtility.ExitGUI();
                }
            }

            if (lastSet != null)
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("結果", EditorStyles.boldLabel);
                EditorGUILayout.ObjectField(lastSet, typeof(SpriteVariantSet), false);
                SpriteVariantSetEditor.DrawReport(lastSet);
            }

            EditorGUILayout.EndScrollView();
        }

        string Validate()
        {
            if (sources.Count == 0 || sources.Any(s => s == null)) return "色違い画像を 1 枚以上指定してください。";
            if (string.IsNullOrWhiteSpace(setName)) return "名前を入力してください。";
            if (setName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "名前に使えない文字が含まれています。";
            if (outputFolder == null || !AssetDatabase.IsValidFolder(AssetDatabase.GetAssetPath(outputFolder)))
                return "出力フォルダ (Assets 内) を指定してください。";
            return null;
        }
    }
}
