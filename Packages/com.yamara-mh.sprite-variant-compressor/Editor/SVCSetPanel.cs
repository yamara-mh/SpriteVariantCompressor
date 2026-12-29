using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>サブアセットの正規表現の欄: 入力・入れ替え・候補の自動入力・分け方の表 (.svcset のインスペクタとウィンドウで共通)。</summary>
    sealed class SVCSubAssetField
    {
        bool _open = true;
        string _message, _tableKey;
        SubAssets.Table _table;

        /// <summary>今の画像と正規表現での、組 × サブアセットの表 (正規表現が空なら null)。</summary>
        public SubAssets.Table Table(string pattern, IList<Texture2D> srcs)
        {
            if (string.IsNullOrEmpty(pattern) || srcs.Count == 0 || srcs.Any(x => x == null)) return null;
            string key = pattern + "\n" + string.Join("\n", srcs.Select(x => x.name));
            if (_table == null || key != _tableKey)
            {
                _table = SubAssets.Parse(srcs.Select(x => x.name).ToList(), pattern);
                _tableKey = key;
            }

            return _table;
        }

        public void Draw(SpriteVariantBuildSettings settings, IList<Texture2D> srcs, Action record)
        {
            settings.subAssetPattern ??= "";
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                string p = EditorGUILayout.TextField(SVCTexts.SubAssetPattern, settings.subAssetPattern);
                if (EditorGUI.EndChangeCheck()) Set(settings, p, null, record);
                using (new EditorGUI.DisabledScope(!settings.subAssetPattern.Contains("(?<group>")))
                    if (GUILayout.Button(SVCTexts.SubAssetSwap, GUILayout.Width(100)))
                    {
                        Set(settings, SubAssets.Swap(settings.subAssetPattern), null, record);
                        GUI.FocusControl(null);
                    }
            }

            using (new EditorGUI.DisabledScope(srcs.Count < 2 || srcs.Any(x => x == null)))
                if (GUILayout.Button(SVCTexts.SubAssetGuess))
                {
                    GUI.FocusControl(null);
                    try
                    {
                        string p = SubAssets.Guess(srcs, settings.subAssetPattern, _message != null, out string msg);
                        Set(settings, p, msg, record);
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                        _message = e.Message;
                    }

                    GUIUtility.ExitGUI();
                }

            if (_message != null) EditorGUILayout.LabelField(_message, EditorStyles.wordWrappedMiniLabel);
            var t = Table(settings.subAssetPattern, srcs);
            if (t == null) return;
            if (t.error != null)
            {
                EditorGUILayout.HelpBox(t.error, MessageType.Warning);
                return;
            }

            if (t.missing > 0)
                EditorGUILayout.HelpBox(SVCLoc.T($"画像の無い組み合わせが {t.missing} 個あります。このままビルドできます (そこは、ほかの色違いの絵を使います)。\n",
                    $"{t.missing} combinations have no image. You can still build (another variant's image is used there).\n") + SubAssets.MissingList(t), MessageType.Info);
            _open = EditorGUILayout.Foldout(_open, SVCLoc.T($"色違い {t.groups.Length} × Sprite {t.subs.Length}", $"{t.groups.Length} variants × {t.subs.Length} sprites"), true);
            if (!_open) return;
            using (new EditorGUI.IndentLevelScope())
            {
                for (int s = 0; s < Mathf.Min(20, t.subs.Length); s++)
                    EditorGUILayout.LabelField(t.subs[s], string.Join(", ", t.images.Select(g => g[s] < 0 ? SVCLoc.T("(無し)", "(none)") : srcs[g[s]].name)), EditorStyles.miniLabel);
                if (t.subs.Length > 20) EditorGUILayout.LabelField($"… (+{t.subs.Length - 20})", EditorStyles.miniLabel);
            }
        }

        void Set(SpriteVariantBuildSettings settings, string pattern, string message, Action record)
        {
            record?.Invoke();
            settings.subAssetPattern = pattern;
            _message = message;
            GUI.changed = true;
        }
    }

    /// <summary>.svcset のインスペクタの「設定」: 元画像・正規表現・ベース・設定と、ビルド・予測。</summary>
    sealed class SVCSetPanel
    {
        readonly string _path;
        readonly Action _repaint;
        readonly SVCSettingsGUI _gui;
        readonly SVCSubAssetField _sub = new SVCSubAssetField();
        ReorderableList _list;
        SVCDraft _draft;
        SvcSetData _prediction;
        bool _predictionOpen = true;

        public SVCSetPanel(string path, Action repaint)
        {
            _path = path;
            _repaint = repaint;
            _gui = new SVCSettingsGUI
            {
                repaint = repaint, record = Record, legendOutside = true, resetOutside = true, presetFolder = () => Path.GetDirectoryName(path)?.Replace('\\', '/'),
                previousResult = () =>
                {
                    var d = SvcSetFile.ReadCached(path);
                    return d != null && d.IsBuilt ? d : null;
                },
            };
        }

        void Record() => Undo.RecordObject(_draft, "Sprite Variant Settings");

        /// <summary>「既定値に戻す」のボタン (インスペクタの一番上、「詳しいヒント」の行の左)。</summary>
        public void DrawResetButton(SvcSetData data)
        {
            _draft = SVCDraft.For(_path, data);
            _gui.settings = _draft.settings;
            _gui.sources = _draft.sources;
            _gui.DrawResetButton();
            _draft.settings = _gui.settings;
        }

        /// <summary>ビルドのボタンと、まだ反映していない変更の知らせ。settingsTab なら、ボタンの上に色の凡例、下に GPU で高速化 も出す。</summary>
        public void DrawBuildBar(SvcSetData data, bool settingsTab)
        {
            _draft = SVCDraft.For(_path, data);
            if (settingsTab)
            {
                _gui.settings = _draft.settings;
                _gui.sources = _draft.sources;
                _gui.DrawLegend();
                _draft.settings = _gui.settings;
            }

            string problem = Validate();
            using (new EditorGUI.DisabledScope(problem != null))
            using (new EditorGUILayout.HorizontalScope())
            {
                // 描いている途中でアセットを作り直すとインスペクタが壊れるので、描き終わってから
                if (GUILayout.Button(SVCTexts.Build, GUILayout.Height(28))) EditorApplication.delayCall += Build;
                // カラーシフトには、並べ方だけの予測がない
                using (new EditorGUI.DisabledScope(_gui.ShiftActive(_draft.settings, _draft.sources)))
                    if (GUILayout.Button(SVCTexts.PredictMap, GUILayout.Height(28), GUILayout.Width(150))) EditorApplication.delayCall += Predict;
            }

            if (settingsTab) DrawFooter(_draft.settings);
            // 知らせは、出さないときも高さ 0 で描く: 入力の途中で部品の数が変わると、下の入力欄の番号がずれて、カーソルが別の欄に移る
            Collapsible(problem != null, () => EditorGUILayout.HelpBox(problem ?? "", MessageType.Warning));
            if (!data.IsBuilt)
            {
                EditorGUILayout.HelpBox(SVCLoc.T("まだビルドしていません。設定を決めて「ビルド」を押してください。", "Not built yet. Adjust the settings and press Build."), MessageType.Info);
                return;
            }

            bool changed = _draft.Changed(data);
            Collapsible(changed, () => DrawChanged(data, changed && _draft.OnlyLocksChanged(data)));
        }

        /// <summary>show でないときは高さ 0 で描く (部品の数は変わらない)。高さ 0 の枠は中身を切り取らないので、透明にして下のタブと重ならないようにする。</summary>
        static void Collapsible(bool show, Action draw)
        {
            EditorGUILayout.BeginFadeGroup(show ? 1f : 0f);
            var color = GUI.color;
            if (!show) GUI.color = Color.clear;
            using (new EditorGUI.DisabledScope(!show)) draw();
            GUI.color = color;
            EditorGUILayout.EndFadeGroup();
        }

        void DrawChanged(SvcSetData data, bool onlyLocks)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.HelpBox(onlyLocks ? SVCLoc.T("プリセット・固定の変更をまだ保存していません (値は変わっていないので、ビルドは要りません)。", "The preset / lock changes aren't saved yet (no values changed, so no build is needed).")
                    : SVCLoc.T("変更はまだ反映されていません。ビルドすると反映されます。", "Your changes take effect when you build."), MessageType.Info);
                if (onlyLocks)
                {
                    if (GUILayout.Button(SVCLoc.T("保存", "Save"), GUILayout.Width(50), GUILayout.Height(38))) EditorApplication.delayCall += SaveLocks;
                }
                else GUI.Button(new Rect(-10, -10, 1, 1), GUIContent.none, GUIStyle.none); // 部品の数をそろえる
                if (GUILayout.Button(SVCLoc.T("元に戻す", "Revert"), GUILayout.Width(70), GUILayout.Height(38)))
                {
                    Record();
                    _draft.Load(data);
                    GUI.FocusControl(null);
                    GUIUtility.ExitGUI();
                }
            }
        }

        /// <summary>結果のタブの「元画像との差が大きい所」。ボタンは、編集中の設定を変える。</summary>
        public void DrawDiffTour(SvcSetData data)
        {
            _draft = SVCDraft.For(_path, data);
            _gui.settings = _draft.settings;
            _gui.sources = _draft.sources;
            DiffTour.Draw(_path, data, _gui, _draft, _repaint);
            _draft.settings = _gui.settings;
        }

        public void Draw(SvcSetData data)
        {
            _draft = SVCDraft.For(_path, data);
            Record();
            DrawSources();
            _sub.Draw(_draft.settings, _draft.sources, Record);
            DrawBase(_draft.settings);
            _gui.settings = _draft.settings;
            _gui.sources = _draft.sources;
            _gui.Draw();
            _draft.settings = _gui.settings;
            DrawPrediction();
        }

        void DrawSources()
        {
            if (_list == null || _list.list != _draft.sources)
                _list = new ReorderableList(_draft.sources, typeof(Texture2D), true, true, true, true)
                {
                    drawHeaderCallback = r => EditorGUI.LabelField(r, SVCTexts.Sources),
                    drawElementCallback = (r, i, active, focused) =>
                    {
                        if (i >= _draft.sources.Count) return;
                        r.height = EditorGUIUtility.singleLineHeight;
                        r.y += 1;
                        GUI.Label(new Rect(r.x, r.y, 22, r.height), i.ToString(), EditorStyles.miniLabel);
                        _draft.sources[i] = (Texture2D)EditorGUI.ObjectField(new Rect(r.x + 24, r.y, r.width - 24, r.height), _draft.sources[i], typeof(Texture2D), false);
                    },
                    onAddCallback = l => _draft.sources.Add(null),
                };
            bool open = EditorPrefs.GetBool("SpriteVariantCompressor.Open.images", true);
            bool now = EditorGUILayout.Foldout(open, SVCLoc.T($"元画像 ({_draft.sources.Count})", $"Source images ({_draft.sources.Count})"), true);
            if (now != open) EditorPrefs.SetBool("SpriteVariantCompressor.Open.images", now);
            DrawRetouch();
            if (!open) return;
            _list.DoLayoutList();

            // 画像をまとめてドロップして足す
            var e = Event.current;
            if (e.type != EventType.DragUpdated && e.type != EventType.DragPerform || !GUILayoutUtility.GetLastRect().Contains(e.mousePosition)) return;
            var add = DragAndDrop.objectReferences.OfType<Texture2D>().Where(t => !_draft.sources.Contains(t)).OrderBy(t => t.name, StringComparer.Ordinal).ToList();
            if (add.Count == 0) return;
            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (e.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                _draft.sources.AddRange(add);
            }

            e.Use();
        }

        /// <summary>元画像の手直し (AI エージェントが入れる) の数と、消すボタン。</summary>
        void DrawRetouch()
        {
            DrawAiRetouch();
            var list = _draft.settings.retouch;
            if (list == null || list.Count == 0) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                string tip = string.Join("\n", list.Take(30).Select(r => $"{r.tool} ({r.x:0}, {r.y:0}) {r.note}")) + (list.Count > 30 ? "\n…" : "");
                EditorGUILayout.LabelField(new GUIContent(SVCLoc.T($"元画像の手直し: {list.Count} か所 (元のファイルは変えていません)", $"Source retouches: {list.Count} (files are untouched)"), tip));
                if (GUILayout.Button(new GUIContent(SVCLoc.T("手直しを消す", "Remove retouches"), SVCLoc.T("ビルドすると、手直しなしで作り直します。", "Build to rebuild without them.")), GUILayout.ExpandWidth(false)))
                {
                    list.Clear();
                    _draft.settings.aiRetouchKey = "";
                }
            }
        }

        /// <summary>ビルドの前に AI に手直しさせるチェックと、その設定。</summary>
        void DrawAiRetouch()
        {
            var s = _draft.settings;
            bool sub = !string.IsNullOrEmpty(s.subAssetPattern);
            using (new EditorGUI.DisabledScope(sub))
            using (new EditorGUILayout.HorizontalScope())
            {
                s.aiRetouch = EditorGUILayout.ToggleLeft(SVCTexts.AiRetouch, s.aiRetouch && !sub);
                if (s.aiRetouch && !string.IsNullOrEmpty(s.aiRetouchKey) && GUILayout.Button(SVCTexts.AiRetouchAgain, GUILayout.ExpandWidth(false)))
                    s.aiRetouchKey = "";
            }

            if (!s.aiRetouch || sub) return;
            using (new EditorGUI.IndentLevelScope())
            {
                EditorGUILayout.LabelField(string.IsNullOrEmpty(s.aiRetouchKey)
                    ? SVCLoc.T("次の「ビルド」で、元画像を AI のサービスに送って見てもらいます (数分かかります)。", "The next Build sends the source images to the AI service (takes a few minutes).")
                    : SVCLoc.T("AI は確認済みです。元画像を変えるまで、頼み直しません。", "Already checked by the AI. It isn't asked again until the images change."), EditorStyles.wordWrappedMiniLabel);
                AiService.DrawGUI();
            }
        }

        /// <summary>必要なら AI に手直しを頼み、設定に入れる。false = ビルドをやめる。</summary>
        bool RunAiRetouch()
        {
            var s = _draft.settings;
            if (!s.aiRetouch || !string.IsNullOrEmpty(s.subAssetPattern)) return true;
            try
            {
                var r = AiRetouch.Run(_draft.sources.Select(AssetDatabase.GetAssetPath).ToArray(), s);
                if (r == null) return true;
                Record();
                s.retouch = r.items;
                s.aiRetouchKey = r.key;
                return true;
            }
            catch (AiRetouch.NotReadyException e)
            {
                if (!e.canLogin) EditorUtility.DisplayDialog("Sprite Variant Compressor", e.Message, "OK");
                else if (EditorUtility.DisplayDialog("Sprite Variant Compressor", e.Message, SVCLoc.T("ログインする", "Sign in"), SVCLoc.T("やめる", "Cancel"))) AiRetouch.OpenLogin();
                return false;
            }
            catch (Exception e) when (!(e is OperationCanceledException))
            {
                Debug.LogException(e);
                return EditorUtility.DisplayDialog("Sprite Variant Compressor", SVCLoc.T("AI の手直しに失敗しました:\n", "AI retouching failed:\n") + e.Message,
                    SVCLoc.T("手直しを変えずにビルド", "Build without it"), SVCLoc.T("やめる", "Cancel"));
            }
        }

        /// <summary>追加の色違い: ベースのセット。</summary>
        internal static void DrawBase(SpriteVariantBuildSettings settings)
        {
            string basePath = settings.HasBase ? AssetDatabase.GUIDToAssetPath(settings.baseSetGuid) : null;
            var baseSet = string.IsNullOrEmpty(basePath) ? null : AssetDatabase.LoadAssetAtPath<SpriteVariantSet>(basePath);
            var newBase = (SpriteVariantSet)EditorGUILayout.ObjectField(SVCTexts.BaseSet, baseSet, typeof(SpriteVariantSet), false);
            if (newBase != baseSet)
            {
                string np = newBase != null ? AssetDatabase.GetAssetPath(newBase) : null;
                settings.baseSetGuid = np != null && np.EndsWith("." + SvcSetFile.Extension, StringComparison.OrdinalIgnoreCase) ? AssetDatabase.AssetPathToGUID(np) : "";
            }

            if (settings.HasBase)
                EditorGUILayout.HelpBox(ColorMethod.BaseIsShift(settings.baseSetGuid)
                    ? SVCLoc.T("カラーシフトの追加の色違いとして作ります。基準の絵はベースのセットのものを使い、カラーシフト区画だけを作ります。専用のブロックは持てないので、ベースと模様や形の違う箇所は崩れます。自動調整はしません。灰色の項目はベースと同じになります。",
                        "Builds Color Shift add-on variants: the base set's base image is shared and only the color shift grid are made. Add-ons can't have their own blocks, so places whose pattern or shape differs from the base break. Auto-tune is not used. Grayed-out items follow the base.")
                    : SVCLoc.T("追加の色違いとして作ります。インデックス画像はベースのセットのものを使い、パレットだけを作ります。灰色の項目はベースと同じになります。",
                    "Builds add-on variants: the base set's index image is shared and only palettes are made. Grayed-out items follow the base."), MessageType.Info);
        }

        /// <summary>GPU で高速化 (左) と 途中結果のキャッシュ・上限 (右)。</summary>
        internal static void DrawFooter(SpriteVariantBuildSettings settings)
        {
            void Gpu()
            {
                settings.useGpu = GUILayout.Toggle(settings.useGpu, SVCTexts.UseGpu, GUILayout.ExpandWidth(false));
                if (settings.useGpu && !Core.GpuBmu.Available) GUILayout.Label(SVCLoc.T("(この環境では CPU)", "(CPU here)"), EditorStyles.miniLabel);
            }

            bool narrow = SpriteVariantBuilderWindow.ViewWidth < 520;
            if (narrow)
                using (new EditorGUILayout.HorizontalScope()) Gpu();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (!narrow) Gpu();
                GUILayout.FlexibleSpace();
                GUILayout.Label(new GUIContent(SVCLoc.T($"途中結果のキャッシュ: {BuildCache.Bytes / (1024f * 1024f):F0} MB",
                    $"Cached intermediate results: {BuildCache.Bytes / (1024f * 1024f):F0} MB"), SVCTexts.ClearCache.Tooltip), EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                GUILayout.Label(SVCTexts.CacheLimit, EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                BuildCache.MaxMegabytes = EditorGUILayout.DelayedIntField(BuildCache.MaxMegabytes, EditorStyles.miniTextField, GUILayout.Width(56));
                GUILayout.Label("MB", EditorStyles.miniLabel, GUILayout.Width(24));
                if (GUILayout.Button(SVCTexts.ClearCache, EditorStyles.miniButton, GUILayout.Width(100))) BuildCache.Clear();
            }
        }

        string Validate()
        {
            var srcs = _draft.sources;
            if (srcs.Count == 0) return SVCLoc.T("元画像を 1 枚以上入れてください。", "Add at least one source image.");
            if (srcs.Any(s => s == null)) return SVCLoc.T("元画像に空の欄があります (画像が消えたか、まだ選んでいません)。", "A source image slot is empty (deleted, or not chosen yet).");
            if (_sub.Table(_draft.settings.subAssetPattern, srcs)?.error != null)
                return SVCLoc.T("サブアセットの正規表現を直してください (「設定」に理由が出ます)。", "Fix the sub-asset regex (see Settings for the reason).");
            if (_draft.settings.HasBase && AssetDatabase.GUIDToAssetPath(_draft.settings.baseSetGuid) == _path)
                return SVCLoc.T("自分自身をベースのセットにはできません。", "A set cannot be its own base.");
            return null;
        }

        SpriteVariantBuilder.BuildRequest Request()
        {
            var paths = _draft.sources.Select(AssetDatabase.GetAssetPath).ToArray();
            return new SpriteVariantBuilder.BuildRequest
            {
                sourcePaths = paths, outputPath = _path, settings = _draft.settings.Clone(), variantNames = SVCDraft.NamesFor(SvcSetFile.ReadCached(_path), paths),
            };
        }

        internal void Build()
        {
            if (_draft == null) return;
            try
            {
                if (!RunAiRetouch()) return;
                SpriteVariantBuilder.Build(Request(), new SpriteVariantBuilder.BuildOptions { skipIfUpToDate = false });
                _prediction = null;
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

            _repaint();
        }

        internal void SaveLocks()
        {
            var d = SvcSetFile.Read(_path);
            d.settings.presetGuid = _draft.settings.presetGuid;
            d.settings.lockedFields = new List<string>(_draft.settings.lockedFields);
            SvcSetFile.Write(_path, d);
            AssetDatabase.ImportAsset(_path, ImportAssetOptions.ForceUpdate);
            _repaint();
        }

        /// <summary>並べ方だけを決めて、区画のマップを予測する (ファイルは書かない)。</summary>
        internal void Predict()
        {
            if (_draft == null) return;
            try
            {
                _prediction = SpriteVariantBuilder.Build(Request(), new SpriteVariantBuilder.BuildOptions { skipIfUpToDate = false, layoutOnly = true, logResult = false }).data;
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

            _repaint();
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
            if (R > 0) SVCInspectorGUI.DrawAreaMap(d);
        }
    }

    /// <summary>画像から、まだビルドしていない .svcset を作る / 選んだ .svcset を作り直す。</summary>
    static class SVCSetMenu
    {
        const string Root = "Assets/Sprite Variant Compressor/", CreateItem = "Assets/Create/Sprite Variant Compressor/Variant Set From Selection";

        internal static List<Texture2D> SelectedTextures() =>
            Selection.GetFiltered<Texture2D>(SelectionMode.Assets).OrderBy(t => t.name, StringComparer.Ordinal).ToList();

        static List<string> SelectedSets() => Selection.assetGUIDs.Select(AssetDatabase.GUIDToAssetPath)
            .Where(p => p.EndsWith("." + SvcSetFile.Extension, StringComparison.OrdinalIgnoreCase)).ToList();

        [MenuItem(CreateItem, false, 999)]
        internal static void CreateFromSelection()
        {
            string path = Create(SelectedTextures());
            Selection.activeObject = AssetDatabase.LoadMainAssetAtPath(path);
            EditorGUIUtility.PingObject(Selection.activeObject);
        }

        [MenuItem(CreateItem, true)]
        static bool CanCreate() => SelectedTextures().Count > 0;

        [MenuItem(Root + "Rebuild Selected Sets", false, 2001)]
        static void Rebuild() => SVCBatch.Log(SVCBatch.Rebuild(SelectedSets(), false));

        [MenuItem(Root + "Rebuild Selected Sets", true)]
        static bool CanRebuild() => SelectedSets().Count > 0;

        /// <summary>元画像と設定だけが入った .svcset を、先頭の画像と同じフォルダに作る (名前は画像の名前の共通部分)。設定は既定のプリセット。</summary>
        internal static string Create(IList<Texture2D> sources, SpriteVariantBuildSettings settings = null)
        {
            var paths = sources.Select(AssetDatabase.GetAssetPath).ToArray();
            string name = SpriteVariantBuilder.CommonPrefix(sources.Select(s => s.name).ToList());
            if (string.IsNullOrEmpty(name)) name = sources[0].name;
            string path = AssetDatabase.GenerateUniqueAssetPath($"{Path.GetDirectoryName(paths[0])?.Replace('\\', '/')}/{name}.{SvcSetFile.Extension}");
            SvcSetFile.Write(path, new SvcSetData
            {
                settings = settings ?? SVCPresets.NewSettings(), sourcePaths = paths, sourceGuids = paths.Select(AssetDatabase.AssetPathToGUID).ToArray(),
                variantNames = sources.Select(s => s.name).ToArray(),
            });
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            return path;
        }
    }
}
