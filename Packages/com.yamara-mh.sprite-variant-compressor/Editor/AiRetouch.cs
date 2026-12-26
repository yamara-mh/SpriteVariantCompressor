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
    /// 1 回目に手直しを決め (拡大図を手分けして、同時に見せる)、2 回目に手直しの前後を見比べて、おかしなものを外す。AI ができるのは絵のフォルダを読むことだけで、ファイルは変えない。
    /// 「複雑な箇所を拡大記録」がオンなら、先に試しに作って描き戻し、元画像と並べて見せて、圧縮で崩れた所の拡大記録 (magnify) も同時に決めさせる。
    /// 指示の文は Documentation~/AiRetouch.md と AiMagnify.md。
    /// </summary>
    internal static class AiRetouch
    {
        const string PrefCommand = "SpriteVariantCompressor.AiCommand", PrefModel = "SpriteVariantCompressor.AiModel";
        const int TimeoutSeconds = 900;
        const float EmphasizeMax = 0.4f, EmphasizeWithMagnify = 0.1f;
        const float MagnifyMaxArea = 0.04f; // magnify 1 つの広さの上限 (絵全体に対する割合)
        const int MagnifyMax = 24; // AI が選ぶ magnify の数の上限 (選ぶほど容量が増える)
        const int SheetsPerPart = 20; // 一度に見せる拡大図の数。多いと 1 枚ずつの見方が雑になる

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
                var whole = files.Take(src.Length).ToList();
                var zooms = files.Skip(src.Length).ToList();
                int parts = Math.Max(1, (zooms.Count + SheetsPerPart - 1) / SheetsPerPart);
                var prompts = Enumerable.Range(0, parts).Select(i =>
                {
                    int from = zooms.Count * i / parts, to = zooms.Count * (i + 1) / parts;
                    return Instructions() + about + List(whole.Concat(zooms.Skip(from).Take(to - from))) + (parts == 1 ? "" :
                        "\n\n拡大図は、手分けして見るための一部。全体図は場所と周りをつかむために使い、答えるのは、この拡大図に写っている所だけ。" +
                        "ただし、文字やサインが拡大図の端で切れているときは、全体図で続きを確かめ、切れた先も含めた全体を囲む。");
                }).ToArray();
                var compare = Compare(sourcePaths, src[0], W, H, settings, mine, dir);
                int looks = (compare.Count + SheetsPerPart - 1) / SheetsPerPart;
                int perLook = looks > 0 ? (MagnifyMax + looks - 1) / looks : 0;
                var magnifyPrompts = Enumerable.Range(0, looks).Select(i =>
                {
                    int from = compare.Count * i / looks, to = compare.Count * (i + 1) / looks;
                    return Instructions("AiMagnify.md") + $"\n\n## この絵\n\n元画像は {W} × {H} 画素。指定は多くて {perLook} か所。\n\n絵のファイル (今のフォルダにある。すべて読む):\n" + List(whole.Take(1).Concat(compare.Skip(from).Take(to - from)));
                });
                var answers = Ask(exe, dir, prompts.Concat(magnifyPrompts).ToArray(), SVCLoc.T("AI が元画像を見ています", "The AI is looking at the source images"));
                var items = answers.Take(parts).SelectMany(a => Items(a, W, H)).Where(r => r.tool != "magnify").ToList();
                // 広すぎる範囲は、容量ばかり増えるので使わない
                var magnify = answers.Skip(parts).SelectMany(a => Items(a, W, H).Where(r => r.tool == "magnify" && (long)r.w * r.h <= MagnifyMaxArea * W * H).Take(perLook)).ToList();
                if (items.Count > 0)
                {
                    var after = Retouch.Apply(src[0], W, H, items, 0);
                    var shown = SpriteVariantAgent.PreviewSheets(src[0], after, W, H, items, dir, 8);
                    string check = $"\n\n## 確かめ\n\nこれは 2 回目。1 回目に決めた手直しは次のとおり。\n\n{JsonUtility.ToJson(new SpriteVariantAgent.RetouchList { items = items })}\n\n" +
                                   "0 番の色違いに当てた結果を見て、絵の一部を消した・にじんだ・汚れが残った項目を、外すか直す。同じ物を重ねて直している項目は 1 つにまとめる (サイン全体と、その中の点は別でよい)。よい項目はそのまま入れる。最後に、使う項目すべての JSON を答える。\n" +
                                   "左が前、右が後。左上の赤い数字は一覧の番号 (0 から):\n" + List(shown) + "\n周りに似たものがあるかを確かめるときに見る全体図:\n" + List(whole.Take(1));
                    items = Items(Ask(exe, dir, new[] { Instructions() + about.Replace("すべて読む", "必要なものだけ読む") + List(files) + check }, SVCLoc.T("AI が手直しの結果を確かめています", "The AI is checking its retouches"))[0], W, H).Where(r => r.tool != "magnify").ToList();
                }

                if (compare.Count > 0)
                    foreach (var r in items.Where(r => r.tool == "emphasize").ToList())
                    {
                        // 消えそうな文字・点は、強めるより細かく記録する方が元の見た目のまま残る
                        r.strength = Mathf.Min(r.strength, EmphasizeWithMagnify);
                        magnify.Add(new SVCRetouch { tool = "magnify", x = r.x, y = r.y, w = r.w, h = r.h, variant = r.variant, by = "ai", note = r.note });
                    }

                items.AddRange(magnify);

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

        /// <summary>試しに作って描き戻し、元画像と並べた拡大図を書く (拡大記録を使わない設定なら空)。</summary>
        static List<string> Compare(string[] sourcePaths, Color32[] src, int W, int H, SpriteVariantBuildSettings settings, List<SVCRetouch> mine, string dir)
        {
            settings = ColorMethod.Resolve(settings, sourcePaths);
            if (!MeasuredRefine.Enabled(settings)) return new List<string>();
            EditorUtility.DisplayProgressBar("Sprite Variant Compressor", SVCLoc.T("AI に見せるために、試しに作っています…", "Making a trial build to show the AI…"), 0.05f);
            var s = settings.Clone();
            s.retouch = mine;
            s.measureQuality = s.measureBaseline = false;
            var data = SpriteVariantBuilder.BuildData(sourcePaths.Select(AssetDatabase.LoadAssetAtPath<Texture2D>).ToArray(), sourcePaths, s, sourcePaths.Select(Path.GetFileNameWithoutExtension).ToArray(), out _);
            var ren = SVCRender.RenderVariant(data, 0, 2, out int rw, out int rh);
            return ren != null && rw == W * 2 && rh == H * 2 ? SpriteVariantAgent.CompareSheets(src, ren, W, H, dir) : new List<string>();
        }

        static string List(IEnumerable<string> files) => string.Join("\n", files.Select(f => "- " + Path.GetFileName(f)));

        static string Instructions(string file = "AiRetouch.md")
        {
            var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(AiRetouch).Assembly);
            string s = File.ReadAllText(Path.Combine(info.resolvedPath, "Documentation~", file)).Replace("\r\n", "\n");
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
            foreach (var r in items)
            {
                r.by = "ai";
                // 強めすぎると、元の絵に無い濃い点・線になる
                if (r.tool == "emphasize") r.strength = Mathf.Min(r.strength, EmphasizeMax);
            }

            return items;
        }

        static string Short(string s) => s.Length > 600 ? s.Substring(0, 600) + "…" : s;

        /// <summary>指示ごとに AI を 1 つずつ、同時に動かし、答えを同じ順に返す。</summary>
        static string[] Ask(string exe, string dir, string[] prompts, string label)
        {
            var answerFiles = prompts.Select((_, i) => Path.Combine(dir, $"answer_{i}.json")).ToArray();
            var jobs = new List<Job>();
            try
            {
                for (int i = 0; i < prompts.Length; i++)
                {
                    if (File.Exists(answerFiles[i])) File.Delete(answerFiles[i]);
                    string file, args;
                    if (exe != null)
                    {
                        // 絵を読むだけにし、プロジェクトの CLAUDE.md・フック・MCP は読み込まない
                        (file, args) = (exe, "-p \"Follow the instructions given on stdin.\" --safe-mode --tools Read --allowedTools Read --output-format json --no-session-persistence --max-turns 80 --effort high");
                        if (Model.Length > 0) args += " --model \"" + Model.Replace("\"", "") + "\"";
                    }
                    else (file, args) = Shell(Command.Replace("{answer}", answerFiles[i]));

                    jobs.Add(new Job(file, args, dir, prompts[i]));
                }

                Wait(jobs, label, TimeoutSeconds);
            }
            finally
            {
                foreach (var j in jobs) j.Dispose();
            }

            // 失敗したものがあれば、待たずに止めたほかのものではなく、それを知らせる
            int bad = jobs.FindIndex(j => j.finished && j.code != 0);
            return bad >= 0 ? new[] { Answer(bad) } : jobs.Select((_, i) => Answer(i)).ToArray();

            string Answer(int i)
            {
                var j = jobs[i];
                if (exe != null)
                {
                    ClaudeAnswer r = null;
                    try { r = JsonUtility.FromJson<ClaudeAnswer>(j.stdout); }
                    catch (ArgumentException) { }
                    if (r == null || r.is_error || j.code != 0) throw new InvalidOperationException($"Claude Code ({j.code}): " + Short(r?.result is { Length: > 0 } t ? t : j.stdout + "\n" + j.stderr));
                    return r.result ?? "";
                }

                if (j.code != 0) throw new InvalidOperationException($"{Command} ({j.code}):\n" + Short(j.stderr + "\n" + j.stdout));
                return File.Exists(answerFiles[i]) ? File.ReadAllText(answerFiles[i]) : j.stdout;
            }
        }

        static bool Windows => Application.platform == RuntimePlatform.WindowsEditor;

        static (string, string) Shell(string command) =>
            Windows ? ("cmd.exe", "/d /s /c \"" + command + "\"") : ("/bin/sh", "-c \"" + command.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("$", "\\$").Replace("`", "\\`") + "\"");

        /// <summary>動いている 1 つのコマンド。</summary>
        sealed class Job : IDisposable
        {
            readonly Process _p;
            readonly System.Threading.Tasks.Task<string> _out, _err;
            readonly System.Threading.Tasks.Task _write;
            public string stdout = "", stderr = "";
            public int code = -1;
            public bool finished;

            public Job(string file, string args, string dir, string input)
            {
                var info = new ProcessStartInfo(file, args)
                {
                    WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                };
                // API キーがあると定額プランより優先され、使った分だけ請求されるので、渡さない
                if (Command.Length == 0)
                    foreach (string v in new[] { "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN" }) info.EnvironmentVariables.Remove(v);
                var p = _p = Process.Start(info) ?? throw new InvalidOperationException("Cannot start " + file);
                _out = Read(p.StandardOutput.BaseStream);
                _err = Read(p.StandardError.BaseStream);
                var bytes = new UTF8Encoding(false).GetBytes(input ?? "");
                _write = System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        p.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                        p.StandardInput.Close();
                    }
                    catch (IOException) { } // 読まずに終わった
                });
            }

            public bool Exited(int milliseconds) => _p.WaitForExit(milliseconds);

            public void Finish()
            {
                System.Threading.Tasks.Task.WaitAll(new[] { _out, _err, _write }, 5000);
                stdout = _out.IsCompleted ? _out.Result : "";
                stderr = _err.IsCompleted ? _err.Result : "";
                code = _p.ExitCode;
                finished = true;
            }

            /// <summary>まだ動いていれば、子も含めて止める。</summary>
            public void Dispose()
            {
                try
                {
                    if (!_p.HasExited) Kill(_p);
                }
                catch (InvalidOperationException) { }
                _p.Dispose();
            }
        }

        /// <summary>すべて終わるまで待つ (label があれば進み具合を出し、キャンセルで止める)。どれかが失敗したら、残りは待たない。</summary>
        static void Wait(List<Job> jobs, string label, int timeout)
        {
            var t = Stopwatch.StartNew();
            var left = new List<Job>(jobs);
            while (left.Count > 0)
            {
                if (left[0].Exited(200) || left.Any(j => j.Exited(0)))
                {
                    foreach (var j in left.Where(j => j.Exited(0)).ToList())
                    {
                        j.Finish();
                        left.Remove(j);
                        if (j.code != 0) return;
                    }

                    continue;
                }

                double s = t.Elapsed.TotalSeconds;
                string done = jobs.Count > 1 ? $" ({jobs.Count - left.Count}/{jobs.Count})" : "";
                if (label != null && EditorUtility.DisplayCancelableProgressBar("Sprite Variant Compressor", $"{label}{done}… {(int)s / 60}:{(int)s % 60:00}", 1 - Mathf.Exp((float)-s / 120)))
                    throw new OperationCanceledException();
                if (s >= timeout) throw new TimeoutException(SVCLoc.T($"{timeout} 秒待っても終わりませんでした。", $"Not finished after {timeout} seconds."));
            }
        }

        static int Exec(string file, string args, string dir, int timeout)
        {
            using var job = new Job(file, args, dir, null);
            Wait(new List<Job> { job }, null, timeout);
            return job.code;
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
            if (Exec(exe, "auth status", Path.GetTempPath(), 30) != 0)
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
