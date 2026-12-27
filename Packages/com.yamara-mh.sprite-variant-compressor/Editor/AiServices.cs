using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 「ビルドの前に AI に手直しさせる」で使える AI サービス。どれも、この PC に入っているコマンドを、画面なし・読み取り専用で 1 回ずつ動かす。
    /// 許可の確認を飛ばすオプション (--dangerously-… など) は使わない。定額プランのログインで動かすため、API キーの環境変数は渡さない。
    /// </summary>
    internal sealed class AiService
    {
        public string id, label;
        public string[] commands;                 // 実行ファイルの名前 (拡張子なし)
        public Func<IEnumerable<string>> places;  // PATH のほかに探すフォルダ
        public Func<string> bundled;              // 最後に探す、ほかのアプリに入っているもの
        public Func<string, bool> skip;           // 使えない実行ファイル (案内だけのものなど)
        public string setupUrl;
        public string loginArgs, statusArgs;      // statusArgs が null = ログインしているかを先に確かめられない
        public string[] keyVariables = new string[0];
        public bool promptInFile;                 // 指示を標準入力ではなく、フォルダの中のファイルで渡す
        public Func<Call, string> args;
        /// <summary>標準出力から答えを取り出す (null = answer のファイル、無ければ標準出力そのまま)。答えが無ければ null を返す。</summary>
        public Func<string, string> read;

        internal sealed class Call
        {
            public string model, answer, prompt; // prompt = 指示のファイルの名前 (promptInFile のときだけ)
            public IList<string> images;         // 指示に出てくる絵 (フォルダの中の名前)
        }

        const string PrefService = "SpriteVariantCompressor.AiService", PrefModel = "SpriteVariantCompressor.AiModel";
        internal const string Custom = "custom";

        static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        static string Roaming => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        static bool Windows => Application.platform == RuntimePlatform.WindowsEditor;
        static string ModelArg(Call c, string option) => c.model.Length > 0 ? $" {option} \"{c.model}\"" : "";

        [Serializable]
        sealed class ClaudeAnswer
        {
            public bool is_error;
            public string result;
        }

        internal static readonly AiService[] All =
        {
            new AiService
            {
                id = "claude", label = "Claude Code", commands = new[] { "claude" }, setupUrl = "https://code.claude.com/docs/en/setup",
                bundled = () => Newest(Path.Combine(Roaming, "Claude", "claude-code"), "claude.exe"),
                loginArgs = "auth login", statusArgs = "auth status", keyVariables = new[] { "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN" },
                // 絵を読むだけにし、プロジェクトの CLAUDE.md・フック・MCP は読み込まない
                args = c => "-p \"Follow the instructions given on stdin.\" --safe-mode --tools Read --allowedTools Read --output-format json --no-session-persistence --max-turns 80 --effort high" + ModelArg(c, "--model"),
                read = o =>
                {
                    try { return JsonUtility.FromJson<ClaudeAnswer>(o) is { is_error: false } r ? r.result ?? "" : null; }
                    catch (ArgumentException) { return null; }
                },
            },
            new AiService
            {
                id = "codex", label = "Codex (ChatGPT)", commands = new[] { "codex" }, setupUrl = "https://developers.openai.com/codex/cli",
                places = () => new[] { Path.Combine(Local, "Programs", "OpenAI", "Codex", "bin") },
                bundled = () => Newest(Path.Combine(Local, "OpenAI", "Codex", "bin"), "codex.exe"),
                loginArgs = "login", statusArgs = "login status", keyVariables = new[] { "OPENAI_API_KEY", "CODEX_API_KEY" },
                // 利用者の設定・ルールは読み込まず、読み取り専用で動かす。-i は続く引数も絵とみなすので、絵を先に並べる
                args = c => "exec" + string.Concat(c.images.Select(i => $" -i \"{i}\"")) + " --sandbox read-only --skip-git-repo-check --ephemeral --ignore-user-config --ignore-rules --color never -c model_reasoning_effort=high" +
                            ModelArg(c, "-m") + $" -o \"{c.answer}\" -",
            },
            new AiService
            {
                id = "copilot", label = "GitHub Copilot", commands = new[] { "copilot" }, setupUrl = "https://docs.github.com/copilot/how-tos/set-up/install-copilot-cli",
                // VS Code が PATH に入れる copilot は、本体を入れるように案内するだけ
                skip = f => f.IndexOf("copilot-shim", StringComparison.OrdinalIgnoreCase) >= 0 || f.IndexOf("copilotCli", StringComparison.OrdinalIgnoreCase) >= 0,
                loginArgs = "login", promptInFile = true,
                args = c => $"-p \"Read the file {c.prompt} in the current folder and follow it. Reply with the JSON only.\" -s --no-ask-user --allow-tool=read --no-auto-update" +
                            string.Concat(c.images.Select(i => $" \"--attachment={i}\"")) + ModelArg(c, "--model"),
            },
            new AiService
            {
                id = "antigravity", label = "Antigravity (Gemini)", commands = new[] { "agy" }, setupUrl = "https://antigravity.google/docs/cli/",
                loginArgs = "", promptInFile = true, keyVariables = new[] { "GEMINI_API_KEY", "GOOGLE_API_KEY" },
                args = c => $"-p \"Read the file {c.prompt} in the current folder and follow it. Reply with the JSON only.\" --mode=plan --sandbox --print-timeout 14m" + ModelArg(c, "--model"),
            },
        };

        // ------------------------------------------------------------------ 選んだサービス (この PC の全セットで共通)

        static string s_default;

        /// <summary>選んでいるサービスの id。まだ選んでいなければ、前に入れたコマンド → この PC にあるもの → Claude Code。</summary>
        internal static string Selected
        {
            get
            {
                string id = EditorPrefs.GetString(PrefService, "");
                if (id == Custom || All.Any(s => s.id == id)) return id;
                if (AiRetouch.Command.Length > 0) return Custom;
                return s_default ??= (All.FirstOrDefault(s => s.Find() != null) ?? All[0]).id;
            }
            set { if (value != Selected) EditorPrefs.SetString(PrefService, value); }
        }

        /// <summary>選んでいるサービス (null = コマンドを自由に指定)。</summary>
        internal static AiService Current => All.FirstOrDefault(s => s.id == Selected);

        string ModelKey => id == "claude" ? PrefModel : PrefModel + "." + id;

        internal string Model
        {
            get => EditorPrefs.GetString(ModelKey, "");
            // コマンドの引数に入れるので、モデル名に使わない文字は落とす
            set { if (value != Model) EditorPrefs.SetString(ModelKey, new string(value.Trim().Where(c => char.IsLetterOrDigit(c) || "-._:/[]@ ".IndexOf(c) >= 0).ToArray())); }
        }

        // ------------------------------------------------------------------ 探す

        string _found;
        double _foundAt = -100;

        /// <summary>画面用: 少し前に探した結果を使う。</summary>
        internal string FindCached()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now - _foundAt > 5) (_found, _foundAt) = (Find(), now);
            return _found;
        }

        /// <summary>PATH → 公式のインストール先 → npm → ほかのアプリに入っているもの。</summary>
        internal string Find()
        {
            var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Where(d => d.Length > 0).Select(d => d.Trim('"')).ToList();
            dirs.Add(Path.Combine(Home, ".local", "bin"));
            if (places != null) dirs.AddRange(places());
            if (Windows) dirs.Add(Path.Combine(Roaming, "npm"));
            else dirs.AddRange(new[] { "/opt/homebrew/bin", "/usr/local/bin" });
            foreach (string d in dirs)
                foreach (string n in commands.SelectMany(c => Windows ? new[] { c + ".exe", c + ".cmd" } : new[] { c }))
                {
                    string f;
                    try { f = Path.Combine(d, n); }
                    catch (ArgumentException) { continue; }
                    if (File.Exists(f) && !(skip?.Invoke(f) ?? false)) return f;
                }

            return Windows ? bundled?.Invoke() : null;
        }

        static string Newest(string dir, string name) =>
            Directory.Exists(dir) ? Directory.GetFiles(dir, name, SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() : null;

        // ------------------------------------------------------------------ 画面

        /// <summary>サービスのプルダウンと、サービスごとの項目。</summary>
        internal static void DrawGUI()
        {
            var ids = All.Select(s => s.id).Append(Custom).ToArray();
            var labels = All.Select(s => new GUIContent(s.label)).Append(new GUIContent(SVCLoc.T("コマンドを指定", "Custom command"))).ToArray();
            Selected = ids[Mathf.Max(0, EditorGUILayout.Popup(SVCTexts.AiService, Array.IndexOf(ids, Selected), labels))];
            var s = Current;
            if (s == null)
            {
                AiRetouch.Command = EditorGUILayout.DelayedTextField(SVCTexts.AiCommand, AiRetouch.Command);
                return;
            }

            s.Model = EditorGUILayout.DelayedTextField(SVCTexts.AiModel, s.Model);
            if (s.FindCached() != null) return;
            EditorGUILayout.HelpBox(SVCLoc.T($"{s.label} のコマンド ({s.commands[0]}) が、この PC に見つかりません。", $"The {s.label} command ({s.commands[0]}) was not found on this PC."), MessageType.Warning);
            if (GUILayout.Button(SVCLoc.T("入れ方のページを開く", "Open the setup page"))) Application.OpenURL(s.setupUrl);
        }
    }
}
