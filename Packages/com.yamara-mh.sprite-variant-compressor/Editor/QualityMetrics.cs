using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;

namespace SpriteVariantCompressor.Editor
{
    public static partial class Quality
    {
        /// <summary>SSIM・VMAF の値 (0〜1) → dB (−10 log10 (1 − 値)。上限 60)。</summary>
        public static float ToDb(double v) => (float)Math.Min(MaxCellPsnr, -10.0 * Math.Log10(Math.Max(1e-6, 1.0 - v)));

        /// <summary>
        /// PSNR 以外の測り方 (dB): 乗算済み RGBA の 2 枚 (W × H) を、黒と白の背景に合成した RGB で比べる。
        /// 元画像か比べる画像のどちらかが不透明な画素の範囲で平均する。区画は SSIM の平均。
        /// </summary>
        static float OtherMetric(float[] o, float[] d, int W, int H, Grid grid, out float[] cells)
        {
            var mask = new bool[W * H];
            for (int i = 0; i < W * H; i++) mask[i] = o[i * 4 + 3] > 0 || d[i * 4 + 3] > 0;
            var map = SsimMap(o, d, W, H);
            int nc = Grid.N * Grid.N;
            var sum = new double[nc];
            var cnt = new long[nc];
            double all = 0;
            long n = 0;
            for (int i = 0; i < W * H; i++)
            {
                if (!mask[i]) continue;
                all += map[i];
                n++;
                int c = grid.Cell(i % W, i / W);
                if (c < 0) continue;
                sum[c] += map[i];
                cnt[c]++;
            }

            cells = new float[nc];
            long min = Math.Max(16, grid.Area / 20);
            for (int c = 0; c < nc; c++) cells[c] = cnt[c] < min ? float.NaN : ToDb(sum[c] / cnt[c]);
            if (n == 0) return float.PositiveInfinity;
            if (UsedMetric == SVCMetric.Vmaf)
            {
                float v = Vmaf.Score(o, d, W, H);
                if (!float.IsNaN(v)) return ToDb(v / 100.0);
            }

            return ToDb(all / n);
        }

        /// <summary>画素ごとの SSIM (7 × 7 の窓、黒・白の背景 × RGB の 6 つの平均)。</summary>
        static float[] SsimMap(float[] o, float[] d, int W, int H)
        {
            const double C1 = 0.01 * 0.01, C2 = 0.03 * 0.03;
            const int R = 3;
            var res = new float[W * H];
            int W1 = W + 1;
            var sx = new double[W1 * (H + 1)];
            var sy = new double[W1 * (H + 1)];
            var sxx = new double[W1 * (H + 1)];
            var syy = new double[W1 * (H + 1)];
            var sxy = new double[W1 * (H + 1)];
            foreach (float bg in new[] { 0f, 1f })
                for (int ch = 0; ch < 3; ch++)
                {
                    for (int y = 0; y < H; y++)
                    {
                        double rx = 0, ry = 0, rxx = 0, ryy = 0, rxy = 0;
                        for (int x = 0; x < W; x++)
                        {
                            int i = y * W + x;
                            double a = o[i * 4 + ch] + bg * (1 - o[i * 4 + 3]);
                            double b = d[i * 4 + ch] + bg * (1 - d[i * 4 + 3]);
                            rx += a; ry += b; rxx += a * a; ryy += b * b; rxy += a * b;
                            int q = (y + 1) * W1 + x + 1, u = y * W1 + x + 1;
                            sx[q] = sx[u] + rx; sy[q] = sy[u] + ry; sxx[q] = sxx[u] + rxx; syy[q] = syy[u] + ryy; sxy[q] = sxy[u] + rxy;
                        }
                    }

                    System.Threading.Tasks.Parallel.For(0, H, y =>
                    {
                        int y0 = Math.Max(0, y - R), y1 = Math.Min(H, y + R + 1);
                        for (int x = 0; x < W; x++)
                        {
                            int x0 = Math.Max(0, x - R), x1 = Math.Min(W, x + R + 1);
                            double nn = (x1 - x0) * (y1 - y0);
                            double S(double[] s) => s[y1 * W1 + x1] - s[y0 * W1 + x1] - s[y1 * W1 + x0] + s[y0 * W1 + x0];
                            double mx = S(sx) / nn, my = S(sy) / nn;
                            double vx = Math.Max(0, S(sxx) / nn - mx * mx), vy = Math.Max(0, S(syy) / nn - my * my), cxy = S(sxy) / nn - mx * my;
                            double v = (2 * mx * my + C1) * (2 * cxy + C2) / ((mx * mx + my * my + C1) * (vx + vy + C2));
                            res[y * W + x] += (float)(v / 6);
                        }
                    });
                }

            return res;
        }

        /// <summary>VMAF (ffmpeg の libvmaf)。灰色の背景に合成した RGB を比べる。</summary>
        internal static class Vmaf
        {
            const string PrefKey = "SpriteVariantCompressor.FfmpegPath";
            static string s_found;
            static bool s_searched;

            /// <summary>ffmpeg (libvmaf 入り) の場所。見つからなければ null。EditorPrefs で指定もできる。</summary>
            internal static string FfmpegPath
            {
                get
                {
                    if (s_searched) return s_found;
                    s_searched = true;
                    var pref = EditorPrefs.GetString(PrefKey, "");
                    if (!string.IsNullOrEmpty(pref) && File.Exists(pref)) return s_found = pref;
                    var exe = Environment.OSVersion.Platform == PlatformID.Win32NT ? "ffmpeg.exe" : "ffmpeg";
                    foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
                    {
                        try
                        {
                            var p = Path.Combine(dir.Trim('"'), exe);
                            if (File.Exists(p) && HasLibvmaf(p)) return s_found = p;
                        }
                        catch (ArgumentException)
                        {
                        }
                    }

                    return null;
                }
            }

            static bool HasLibvmaf(string ffmpeg)
            {
                var (code, _, err) = Run(ffmpeg, "-hide_banner -h filter=libvmaf", 20000);
                return code == 0 && err != null && !err.Contains("Unknown filter");
            }

            static (int code, string stdout, string stderr) Run(string exe, string args, int timeoutMs)
            {
                var psi = new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
                };
                using var p = Process.Start(psi);
                if (p == null) return (-1, null, null);
                var outTask = p.StandardOutput.ReadToEndAsync();
                var errTask = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(); } catch (InvalidOperationException) { }
                    return (-1, null, null);
                }

                return (p.ExitCode, outTask.Result, errTask.Result);
            }

            /// <summary>VMAF (0〜100)。測れなければ NaN。</summary>
            internal static float Score(float[] o, float[] d, int W, int H)
            {
                var ff = FfmpegPath;
                if (ff == null) return float.NaN;
                // libvmaf は偶数の大きさがよいので、右・下を 1 画素足す
                int w = W + (W & 1), h = H + (H & 1);
                var tmp = Path.Combine(Path.GetTempPath(), "svc_vmaf_" + Guid.NewGuid().ToString("N"));
                string fo = tmp + "_ref.rgb", fd = tmp + "_dist.rgb";
                try
                {
                    File.WriteAllBytes(fo, Rgb(o, W, H, w, h));
                    File.WriteAllBytes(fd, Rgb(d, W, H, w, h));
                    string inp(string f) => $"-f rawvideo -pix_fmt rgb24 -s {w}x{h} -i \"{f}\"";
                    var (code, _, err) = Run(ff, $"-hide_banner -nostats {inp(fd)} {inp(fo)} -lavfi \"[0:v]format=yuv444p[d];[1:v]format=yuv444p[r];[d][r]libvmaf\" -f null -", 120000);
                    if (code != 0 || err == null) return float.NaN;
                    var m = Regex.Match(err, @"VMAF score:\s*([0-9.]+)");
                    return m.Success ? float.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : float.NaN;
                }
                finally
                {
                    try { File.Delete(fo); } catch (IOException) { }
                    try { File.Delete(fd); } catch (IOException) { }
                }
            }

            static byte[] Rgb(float[] f, int W, int H, int w, int h)
            {
                var b = new byte[w * h * 3];
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int i = Math.Min(y, H - 1) * W + Math.Min(x, W - 1);
                        float a = f[i * 4 + 3];
                        for (int c = 0; c < 3; c++)
                            b[(y * w + x) * 3 + c] = (byte)Math.Max(0, Math.Min(255, (int)Math.Round((f[i * 4 + c] + 0.5f * (1 - a)) * 255)));
                    }

                return b;
            }
        }
    }
}
