using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 「ビルドの前に AI に手直しさせる」: この PC の Claude Code (または指定のコマンド) に元画像を見せ、手直し (SVCRetouch) を JSON で答えさせる。
    /// 1 回目に手直しを決め、2 回目に手直しの前後を見比べて、おかしなものを外す。AI ができるのは絵のフォルダを読むことだけで、ファイルは変えない。
    /// 指示の文は Documentation~/AiRetouch.md。
    /// </summary>
    internal static class AiRetouch
    {
        const string PrefCommand = "SpriteVariantCompressor.AiCommand", PrefModel = "SpriteVariantCompressor.AiModel";
        const int TimeoutSeconds = 900;

        internal static string Command
        {
            get => EditorPrefs.GetString(PrefCommand, "");
            set { if (value != Command) EditorPrefs.SetString(PrefCommand, value.Trim()); }
        }

        internal static string Model
        {
            get => EditorPrefs.GetString(PrefModel, "");
            set { if (value != Model) EditorPrefs.SetString(PrefModel, value.Trim()); }
        }

        internal sealed class Result
        {
            public List<SVCRetouch> items;
            public string key;
        }

        /// <summary>AI のコマンドが無い・ログインしていない。</summary>
        internal sealed class NotReadyException : Exception
        {
            public readonly bool canLogin;
            public NotReadyException(string message, bool canLogin) : base(message) => this.canLogin = canLogin;
        }

        [Serializable]
        sealed class ClaudeAnswer
        {
            public bool is_error;
            public string result;
        }

        /// <summary>新しい手直しの一覧 (人やエージェントが入れたものは残し、AI のものだけを入れ替える)。前に見た絵と同じなら null。</summary>
        internal static Result Run(string[] sourcePaths, SpriteVariantBuildSettings settings)
        {
            var mine = (settings.retouch ?? new List<SVCRetouch>()).Where(r => r.by != "ai").ToList();
            int W = 0, H = 0;
            var src = new Color32[sourcePaths.Length][];
            for (int k = 0; k < src.Length; k++)
            {
                src[k] = SpriteVariantAgent.ReadSource(sourcePaths[k], out int w, out int h) ?? throw new InvalidOperationException("Cannot read " + sourcePaths[k]);
                if (k > 0 && (w != W || h != H)) throw new InvalidOperationException(SVCLoc.T("元画像の大きさがそろっていません。", "The source images differ in size."));
                (W, H) = (w, h);
                src[k] = Retouch.Apply(src[k], w, h, mine, k);
            }

            var hash = new Hash128();
            hash.Append(W);
            foreach (var s in src) hash.Append(s);
            string key = hash.ToString();
            if (key == settings.aiRetouchKey) return null;

            string exe = null;
            if (Command.Length == 0) exe = ReadyClaude();
            string dir = Path.GetFullPath("Temp/SpriteVariantCompressorAi/" + key);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            try
            {
                var files = SpriteVariantAgent.AiSheets(src, W, H, dir);
                string about = $"\n\n## この絵\n\n元画像は {W} × {H} 画素、色違い {src.Length} 枚。縮小率 {settings.downscale:0.##} で縮小・圧縮して表示する。拡大図は 0 番の色違い。\n\n絵のファイル (今のフォルダにある。すべて読む):\n";
                string answer = Ask(exe, dir, Instructions() + about + List(files), SVCLoc.T("AI が元画像を見ています", "The AI is looking at the source images"));
                var items = Items(answer, W, H);
                if (items.Count > 0)
                {
                    var after = Retouch.Apply(src[0], W, H, items, 0);
                    var shown = SpriteVariantAgent.PreviewSheets(src[0], after, W, H, items, dir, 8);
                    string check = $"\n\n## 確かめ\n\nこれは 2 回目。1 回目に決めた手直しは次のとおり。\n\n{JsonUtility.ToJson(new SpriteVariantAgent.RetouchList { items = items })}\n\n" +
                                   "0 番の色違いに当てた結果を見て、絵の一部を消した・にじんだ・汚れが残った項目を、外すか直す。よい項目はそのまま入れる。最後に、使う項目すべての JSON を答える。\n" +
                                   "左が前、右が後。左上の赤い数字は一覧の番号 (0 から):\n" + List(shown) + "\n周りに似たものがあるかを確かめるときに見る全体図:\n" + List(files.Take(1));
                    items = Items(Ask(exe, dir, Instructions() + about.Replace("すべて読む", "必要なものだけ読む") + List(files) + check, SVCLoc.T("AI が手直しの結果を確かめています", "The AI is checking its retouches")), W, H);
                }

                UnityEngine.Debug.Log($"[SpriteVariantCompressor] AI retouch: {items.Count}\n" + string.Join("\n", items.Select(r => $"  {r.tool} ({r.x:0}, {r.y:0}) {r.note}")));
                return new Result { items = mine.Concat(items).ToList(), key = key };
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
                catch (IOException) { }
            }
        }

        static string List(IEnumerable<string> files) => string.Join("\n", files.Select(f => "- " + Path.GetFileName(f)));

        static string Instructions()
        {
            var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(AiRetouch).Assembly);
            string s = File.ReadAllText(Path.Combine(info.resolvedPath, "Documentation~/AiRetouch.md")).Replace("\r\n", "\n");
            return s.Substring(s.IndexOf("\n---\n", StringComparison.Ordinal) + 5).Trim();
        }

        /// <summary>答えの文から手直しを読む。おかしな項目は外して知らせる。</summary>
        internal static List<SVCRetouch> Items(string answer, int W, int H)
        {
            int a = answer.IndexOf("{\"items\"", StringComparison.Ordinal), b = answer.LastIndexOf('}');
            if (a < 0) a = answer.IndexOf('{');
            if (a < 0 || b <= a || answer.IndexOf("\"items\"", StringComparison.Ordinal) < 0)
                throw new FormatException(SVCLoc.T("AI の答えに手直しの一覧がありません:\n", "The AI's answer has no retouch list:\n") + Short(answer));
            List<SVCRetouch> items;
            try { items = SpriteVariantAgent.ParseRetouch(answer.Substring(a, b - a + 1), W, H, out var errors); if (errors.Count > 0) UnityEngine.Debug.LogWarning("[SpriteVariantCompressor] AI retouch skipped:\n" + string.Join("\n", errors)); }
            catch (ArgumentException e) { throw new FormatException(SVCLoc.T("AI の答えを読めません: ", "Cannot read the AI's answer: ") + e.Message + "\n" + Short(answer)); }
            items = items.Where(r => Retouch.Check(r, W, H) == null).ToList();
            foreach (var r in items) r.by = "ai";
            return items;
        }

        static string Short(string s) => s.Length > 600 ? s.Substring(0, 600) + "…" : s;

        static string Ask(string exe, string dir, string prompt, string label)
        {
            string answerFile = Path.Combine(dir, "answer.json");
            if (File.Exists(answerFile)) File.Delete(answerFile);
            string file, args;
            if (exe != null)
            {
                // 絵を読むだけにし、プロジェクトの CLAUDE.md・フック・MCP は読み込まない
                (file, args) = (exe, "-p \"Follow the instructions given on stdin.\" --safe-mode --tools Read --allowedTools Read --output-format json --no-session-persistence --max-turns 60");
                if (Model.Length > 0) args += " --model \"" + Model.Replace("\"", "") + "\"";
            }
            else (file, args) = Shell(Command.Replace("{answer}", answerFile));

            int code = Exec(file, args, dir, prompt, label, TimeoutSeconds, out string stdout, out string stderr);
            if (exe != null)
            {
                ClaudeAnswer r = null;
                try { r = JsonUtility.FromJson<ClaudeAnswer>(stdout); }
                catch (ArgumentException) { }
                if (r == null || r.is_error || code != 0) throw new InvalidOperationException($"Claude Code ({code}): " + Short(r?.result is { Length: > 0 } t ? t : stdout + "\n" + stderr));
                return r.result ?? "";
            }

            if (code != 0) throw new InvalidOperationException($"{Command} ({code}):\n" + Short(stderr + "\n" + stdout));
            return File.Exists(answerFile) ? File.ReadAllText(answerFile) : stdout;
        }

        static bool Windows => Application.platform == RuntimePlatform.WindowsEditor;

        static (string, string) Shell(string command) =>
            Windows ? ("cmd.exe", "/d /s /c \"" + command + "\"") : ("/bin/sh", "-c \"" + command.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("$", "\\$").Replace("`", "\\`") + "\"");

        /// <summary>終わるまで待つ (label があれば進み具合を出し、キャンセルで止める)。</summary>
        static int Exec(string file, string args, string dir, string input, string label, int timeout, out string stdout, out string stderr)
        {
            var info = new ProcessStartInfo(file, args)
            {
                WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            // API キーがあると定額プランより優先され、使った分だけ請求されるので、渡さない
            if (Command.Length == 0)
                foreach (string v in new[] { "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN" }) info.EnvironmentVariables.Remove(v);
            using var p = Process.Start(info) ?? throw new InvalidOperationException("Cannot start " + file);
            var o = Read(p.StandardOutput.BaseStream);
            var e = Read(p.StandardError.BaseStream);
            var bytes = new UTF8Encoding(false).GetBytes(input ?? "");
            var write = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    p.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                    p.StandardInput.Close();
                }
                catch (IOException) { } // 読まずに終わった
            });
            var t = Stopwatch.StartNew();
            while (!p.WaitForExit(200))
            {
                double s = t.Elapsed.TotalSeconds;
                bool cancel = label != null && EditorUtility.DisplayCancelableProgressBar("Sprite Variant Compressor", $"{label}… {(int)s / 60}:{(int)s % 60:00}", 1 - Mathf.Exp((float)-s / 120));
                if (!cancel && s < timeout) continue;
                Kill(p);
                if (cancel) throw new OperationCanceledException();
                throw new TimeoutException(SVCLoc.T($"{timeout} 秒待っても終わりませんでした。", $"Not finished after {timeout} seconds."));
            }

            System.Threading.Tasks.Task.WaitAll(new System.Threading.Tasks.Task[] { o, e, write }, 5000);
            stdout = o.IsCompleted ? o.Result : "";
            stderr = e.IsCompleted ? e.Result : "";
            return p.ExitCode;
        }

        static System.Threading.Tasks.Task<string> Read(Stream s) => System.Threading.Tasks.Task.Run(() =>
        {
            using var m = new MemoryStream();
            s.CopyTo(m);
            // UTF-8 でなければ (cmd の知らせなど)、この PC の文字コード
            try { return new UTF8Encoding(false, true).GetString(m.ToArray()); }
            catch (DecoderFallbackException) { return Encoding.GetEncoding(System.Globalization.CultureInfo.InstalledUICulture.TextInfo.OEMCodePage).GetString(m.ToArray()); }
        });

        /// <summary>始めたプロセスと、その子を止める。</summary>
        static void Kill(Process p)
        {
            try
            {
                if (Windows) Process.Start(new ProcessStartInfo("taskkill", $"/PID {p.Id} /T /F") { UseShellExecute = false, CreateNoWindow = true })?.WaitForExit(5000);
                if (!p.HasExited) p.Kill();
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception) { }
        }

        /// <summary>使える Claude Code の場所。無い・ログインしていなければ NotReadyException。</summary>
        static string ReadyClaude()
        {
            string exe = FindClaude() ?? throw new NotReadyException(SVCLoc.T(
                "Claude Code が見つかりません。\nhttps://code.claude.com/docs/en/setup の手順で入れるか、「AI のコマンド」にほかの AI のコマンドを入れてください。",
                "Claude Code was not found.\nInstall it (https://code.claude.com/docs/en/setup) or set another AI in \"AI command\"."), false);
            if (Exec(exe, "auth status", Path.GetTempPath(), null, null, 30, out _, out _) != 0)
                throw new NotReadyException(SVCLoc.T("Claude Code にログインしていません (デスクトップアプリのログインとは別です)。\n「ログインする」を押すと画面が開きます。終わったら、もう一度「ビルド」を押してください。",
                    "Claude Code isn't signed in (separate from the desktop app's sign-in).\nPress Sign in, finish it in the window that opens, then press Build again."), true);
            return exe;
        }

        internal static void OpenLogin()
        {
            string exe = FindClaude();
            if (exe == null) return;
            if (Windows) Process.Start(new ProcessStartInfo(exe, "auth login") { UseShellExecute = true });
            else EditorUtility.DisplayDialog("Sprite Variant Compressor", SVCLoc.T("ターミナルで次を実行してください:\n", "Run this in a terminal:\n") + $"\"{exe}\" auth login", "OK");
        }

        /// <summary>PATH → 公式のインストール先 → npm → デスクトップアプリに入っているもの (新しい順)。</summary>
        internal static string FindClaude()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var names = Windows ? new[] { "claude.exe", "claude.cmd" } : new[] { "claude" };
            var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Where(d => d.Length > 0).Select(d => d.Trim('"')).ToList();
            dirs.Add(Path.Combine(home, ".local", "bin"));
            string app = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (Windows) dirs.Add(Path.Combine(app, "npm"));
            else dirs.AddRange(new[] { "/opt/homebrew/bin", "/usr/local/bin" });
            foreach (string d in dirs)
                foreach (string n in names)
                {
                    string f;
                    try { f = Path.Combine(d, n); }
                    catch (ArgumentException) { continue; }
                    if (File.Exists(f)) return f;
                }

            string bundled = Path.Combine(app, "Claude", "claude-code");
            if (!Windows || !Directory.Exists(bundled)) return null;
            return Directory.GetFiles(bundled, "claude.exe", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        }
    }
}
