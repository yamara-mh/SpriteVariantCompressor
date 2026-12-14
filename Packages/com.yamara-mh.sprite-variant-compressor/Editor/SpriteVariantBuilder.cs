using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SpriteVariantCompressor.Editor.Core;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// 色違い画像群から「共通インデックス画像 + バリアント別 2D パレット (+ 差分タイル)」を生成し、.svcset ファイルに書き出す。
    ///
    /// 1. 全バリアントの (乗算済み) RGBA を連結した 4K 次元ベクトルを画素ごとに作る
    /// 2. G×G の SOM でそのベクトル群を 2 次元に埋め込み、各画素を連続座標 (u,v) に射影
    /// 3. 座標マップを平滑化 (ASTC で崩れにくくする)
    /// 4. インデックス画像 (RGB=u, A=v) を ASTC で実際に圧縮・展開し、
    ///    展開後の座標で最もよく元画像を再現するようにパレットを最小二乗で解き直す
    ///
    /// 外部のエディタ拡張からも使える:
    /// <code>
    /// var req = SpriteVariantBuilder.BuildRequest.Create(textures, "Assets/Out", "Jacket", settings);
    /// var result = SpriteVariantBuilder.Build(req);           // 1 件
    /// var results = SpriteVariantBuilder.BuildMany(requests); // 大量 (インポートをまとめて 1 回で行う)
    /// </code>
    /// メインスレッドから呼ぶこと (Unity の圧縮 API を使うため)。
    /// </summary>
    public static class SpriteVariantBuilder
    {
        /// <summary>面積の割合で決める判定の基準の面積 (16 x 16 画素)。ブロックが大きくても、許す画素の数はこの面積の割合で決める。</summary>
        public const int AreaRef = 16 * 16;

        /// <summary>共有の判定で、ブロックの辺 (つなぎ目になる一番外の 1 列) で許す差の倍率 (1 より小さい = 厳しい)。検証用に変えられる。</summary>
        public static float EdgeStrictness = 0.8f;

        /// <summary>差のマップによる線対称の共有でも、つなぎ目の目立ち度を調べる (検証用に切り替えられる)。</summary>
        public static bool RegionSeamCheck = true;

        /// <summary>検証用: 差のマップによる共有のつなぎ目の上限の基準 (0 = 共有の許容誤差、1 = 線対称の許容度、2 = 2 つの平均)。</summary>
        public static int RegionSeamBase = 1;

        /// <summary>共有の判定で、ブロックの辺 (つなぎ目) を割り引かない色の差 (ΔE) でも調べる (検証用に切り替えられる)。</summary>
        public static bool EdgeRawCheck = true;

        // ---- 共有の判定を緩めるとき (上級者向けの「まとまった差の許容度」「ずれ・陰影の緩さ」= t)。下の値は t = 1 のとき
        /// <summary>まとまった差とみなす目立ち度 (共有の許容誤差の何倍)。t に比例して 1 → 2。</summary>
        const float NaturalObjectFactor = 2f;
        /// <summary>まとまった差とみなす画素の数 (16 x 16 の面積に対する割合。これを超えたら共有しない)。t に比例して 0 → 2 %。</summary>
        const float NaturalObjectArea = 0.02f;
        /// <summary>輪郭・模様の所とみなす、まわりとの差 (ΔE)。つなぎ目でここの色が大きく違うと、線が途切れて見える。</summary>
        const float NaturalLineContrast = 25f;
        /// <summary>つなぎ目で線が途切れる画素を、いくつまで許すか。</summary>
        const int NaturalSeamAllow = 1;
        /// <summary>全体の誤差・ずれの平均の上限を、何倍まで緩めるか (面のずれは、なじませで消える)。t に比例して 1 → 2。</summary>
        const float NaturalLooseness = 2f;

        public const string BuilderVersion = "0.57.0";

        /// <summary>
        /// RDO: ASTC のブロック (16 バイト) を、ラスタ順で前にある似たブロック (左・上・左上・右上・最近の別のブロック) のバイト列に置き換える。
        /// ASTC のブロックは位置によらず同じ色に展開されるので、置き換え後の展開結果はコピー元の展開結果そのもの。
        /// 目標 (圧縮前のインデックス) との RMS の増え幅が maxIncrease 以内のときだけ置き換える。dec は置き換え後の展開結果に書き換える。
        /// </summary>
        static byte[] RdoAstc(byte[] raw, Color32[] dec, Color32[] target, int w, int h, int bs, float maxIncrease, out int replaced)
        {
            replaced = 0;
            int bx = (w + bs - 1) / bs, by = (h + bs - 1) / bs;
            if (raw.Length != bx * by * 16) return raw;
            var outRaw = (byte[])raw.Clone();
            // 各ブロックの展開結果 (端のはみ出すブロックは持たない → コピー元・先に使わない)
            var blockPx = new Color32[bx * by][];
            for (int b = 0; b < bx * by; b++)
            {
                int x0 = b % bx * bs, y0 = b / bx * bs;
                if (x0 + bs > w || y0 + bs > h) continue;
                var p = new Color32[bs * bs];
                for (int y = 0; y < bs; y++)
                for (int x = 0; x < bs; x++) p[y * bs + x] = dec[(y0 + y) * w + x0 + x];
                blockPx[b] = p;
            }
            double Err(int b, Color32[] p)
            {
                int x0 = b % bx * bs, y0 = b / bx * bs;
                double e = 0;
                for (int y = 0; y < bs; y++)
                for (int x = 0; x < bs; x++)
                {
                    var a = p[y * bs + x];
                    var t = target[(y0 + y) * w + x0 + x];
                    int dr = a.r - t.r, dg = a.g - t.g, db = a.b - t.b, da = a.a - t.a;
                    e += dr * dr + dg * dg + db * db + da * da;
                }
                return Math.Sqrt(e / (bs * bs * 4));
            }
            bool Same(int a, int b)
            {
                for (int i = 0; i < 16; i++) if (outRaw[a * 16 + i] != outRaw[b * 16 + i]) return false;
                return true;
            }
            var recent = new List<int>(); // 最近の別の内容のブロック (新しい順)
            const int RecentMax = 24;
            var cands = new List<int>(32);
            for (int b = 0; b < bx * by; b++)
            {
                int cx = b % bx, cy = b / bx;
                if (blockPx[b] != null)
                {
                    cands.Clear();
                    if (cx > 0) cands.Add(b - 1);
                    if (cy > 0) { cands.Add(b - bx); if (cx > 0) cands.Add(b - bx - 1); if (cx + 1 < bx) cands.Add(b - bx + 1); }
                    cands.AddRange(recent);
                    bool already = false;
                    foreach (int c in cands) if (Same(b, c)) { already = true; break; }
                    if (!already)
                    {
                        double e0 = Err(b, blockPx[b]);
                        int best = -1;
                        double bestE = e0 + maxIncrease;
                        foreach (int c in cands)
                        {
                            if (blockPx[c] == null) continue;
                            double e = Err(b, blockPx[c]);
                            if (e <= bestE) { bestE = e; best = c; }
                        }
                        if (best >= 0)
                        {
                            Buffer.BlockCopy(outRaw, best * 16, outRaw, b * 16, 16);
                            blockPx[b] = blockPx[best];
                            int x0 = cx * bs, y0 = cy * bs;
                            for (int y = 0; y < bs; y++)
                            for (int x = 0; x < bs; x++) dec[(y0 + y) * w + x0 + x] = blockPx[b][y * bs + x];
                            replaced++;
                        }
                    }
                }
                // 最近リストの更新 (同じ内容は 1 つだけ)
                int dup = recent.FindIndex(r => Same(r, b));
                if (dup >= 0) recent.RemoveAt(dup);
                recent.Insert(0, b);
                if (recent.Count > RecentMax) recent.RemoveAt(recent.Count - 1);
            }
            return outRaw;
        }

        /// <summary>
        /// 画像の最適加工 (strength 0〜1): 全部の色違いをまとめて (同じ所を同じように) 加工するので、パレットの番号の対応は崩れない。
        /// 1. 輪郭を残すぼかし (バイリニア・フィルター): となりの画素との色の差 (全色違い・乗算済み RGBA の最大) が小さいものだけを
        ///    混ぜる。ノイズ・ディザの細かい揺れが消え、輪郭は残る。強いほど回数と混ぜる色の差の幅が増える
        /// 2. ほぼ平らな所をそろえる: まわり 8 画素がすべて近い色なら、その平均にする (色の数が減り、圧縮・共有・縮小記録しやすい)
        /// 3. 線対称をそろえる (共有するとき): 対称線が見つかれば、対称な位置の画素の色の差 (全色違い・乗算済みの最大) が小さいものを
        ///    両方とも平均の色にする (ブロックの共有の判定に通りやすくなる。片方の色違いだけ違う所 (バッジなど) は差が大きいので変えない)
        /// 不透明度は変えない (輪郭の形を保つ)。
        /// </summary>
        /// <summary>
        /// 色違いごとの「明らかにものが違う塊」(バッジなど): 色違いごとの差分 (DifferenceDetector) の上下左右につながった塊のうち、
        /// 16 画素以上で、予測した色との差 (RMS) が同一箇所の許容誤差を超えるもの。塊が 1 画素でもかかるブロックは、その色違い専用にする。
        /// </summary>
        internal static bool[][] ConfirmedVariantBlobs(bool[][] vd, float[][] residual, int w, int h, float tolerance /* 目立ち度 ΔE */)
        {
            if (vd == null) return null;
            int n = w * h;
            var res = new bool[vd.Length][];
            var comp = new int[n];
            var members = new List<int>();
            var st = new Stack<int>();
            for (int k = 0; k < vd.Length; k++)
            {
                res[k] = new bool[n];
                var m = vd[k];
                if (m == null) continue;
                Array.Clear(comp, 0, n);
                for (int s0 = 0; s0 < n; s0++)
                {
                    if (!m[s0] || comp[s0] != 0) continue;
                    members.Clear();
                    comp[s0] = 1;
                    st.Push(s0);
                    float vmax = 0;
                    while (st.Count > 0)
                    {
                        int q = st.Pop(), x = q % w;
                        members.Add(q);
                        if (residual != null) vmax = Math.Max(vmax, residual[k][q]);
                        if (x > 0 && m[q - 1] && comp[q - 1] == 0) { comp[q - 1] = 1; st.Push(q - 1); }
                        if (x + 1 < w && m[q + 1] && comp[q + 1] == 0) { comp[q + 1] = 1; st.Push(q + 1); }
                        if (q >= w && m[q - w] && comp[q - w] == 0) { comp[q - w] = 1; st.Push(q - w); }
                        if (q + w < n && m[q + w] && comp[q + w] == 0) { comp[q + w] = 1; st.Push(q + w); }
                    }

                    if (members.Count < 16) continue;
                    if (residual != null && vmax <= tolerance) continue; // 目立つ画素 (目立ち度が許容誤差を超える) が 1 つも無い塊は違うとみなさない
                    foreach (int q in members) res[k][q] = true;
                }
            }

            return res;
        }

        /// <summary>
        /// 違う塊の全体: seedVal が seedThr 以上の画素を種に、grow が growThr 以上の画素を上下左右につながる限り広げ、最後に 1 画素広げる
        /// (ヒステリシスのしきい値。ぼかしで薄くなる塊の縁・細い先も塊に入れる)。
        /// </summary>
        internal static bool[] BlobExtent(float[] seedVal, float[] grow, int w, int h, float seedThr, float growThr)
        {
            int n = w * h;
            var blob = new bool[n];
            var st = new Stack<int>();
            for (int q = 0; q < n; q++)
                if (seedVal[q] >= seedThr && grow[q] >= growThr && !blob[q])
                {
                    blob[q] = true;
                    st.Push(q);
                }

            while (st.Count > 0)
            {
                int q = st.Pop(), x = q % w;
                if (x > 0 && !blob[q - 1] && grow[q - 1] >= growThr) { blob[q - 1] = true; st.Push(q - 1); }
                if (x + 1 < w && !blob[q + 1] && grow[q + 1] >= growThr) { blob[q + 1] = true; st.Push(q + 1); }
                if (q >= w && !blob[q - w] && grow[q - w] >= growThr) { blob[q - w] = true; st.Push(q - w); }
                if (q + w < n && !blob[q + w] && grow[q + w] >= growThr) { blob[q + w] = true; st.Push(q + w); }
            }

            // 種が無くても、ぼかした差が基準以上の所は白 (今までと同じ)
            for (int q = 0; q < n; q++) blob[q] |= seedVal[q] >= seedThr;
            var res = (bool[])blob.Clone();
            for (int q = 0; q < n; q++)
            {
                if (!blob[q]) continue;
                int x = q % w;
                if (x > 0) res[q - 1] = true;
                if (x + 1 < w) res[q + 1] = true;
                if (q >= w) res[q - w] = true;
                if (q + w < n) res[q + w] = true;
            }

            return res;
        }

        /// <summary>
        /// 線対称で反対側と違う塊 (模様・バッジ・非対称な飾り): 反転して重ねた差の目立ち度 (全色違いの最大) が許容度 (ΔE) を超える画素を種に、
        /// 半分以上の画素へ塊の全体を広げる (BlobExtent)。A = 対称線 (画素 i の相手 = A − i)。
        /// </summary>
        static bool[] MirrorDiffBlobs(Color32[][] work, int w, int h, int A, bool vertical, float thr)
        {
            int n = w * h;
            var mx = new float[n];
            foreach (var px in work)
            {
                var pmf = new float[n * 4];
                for (int q = 0; q < n; q++)
                {
                    float a = px[q].a / 255f;
                    pmf[q * 4] = px[q].r / 255f * a;
                    pmf[q * 4 + 1] = px[q].g / 255f * a;
                    pmf[q * 4 + 2] = px[q].b / 255f * a;
                    pmf[q * 4 + 3] = a;
                }

                var lab = DiceLayout.LabPremulImage(pmf);
                var con = DiceLayout.ContrastMap(lab, w, h);
                System.Threading.Tasks.Parallel.For(0, h, y =>
                {
                    for (int x = 0; x < w; x++)
                    {
                        int sx = vertical ? x : A - x, sy = vertical ? A - y : y;
                        int q = y * w + x;
                        float v = DiceLayout.Visibility(lab, q, lab, w, h, sx, sy, con[q]);
                        if (v > mx[q]) mx[q] = v;
                    }
                });
            }

            return BlobExtent(mx, mx, w, h, thr, thr * 0.5f);
        }

        /// <summary>
        /// 線対称の「差分以外を完全に反転」: 反対側と違う塊 (MirrorDiffBlobs) とそのまわり以外は、後の側を最初の側の反転そのものにする
        /// (全部の色違い・不透明度も)。塊から blend 画素かけて、元の絵から反転した絵へなめらかに移る。戻り値 = 変えた画素の数。
        /// </summary>
        static int FlipExceptDiff(Color32[][] work, int w, int h, int A, bool vertical, float thr, int blend)
        {
            int n = w * h;
            var blob = MirrorDiffBlobs(work, w, h, A, vertical, thr);
            // 塊からの距離 (上下左右。blend まで)
            var dist = new int[n];
            var queue = new Queue<int>();
            for (int q = 0; q < n; q++)
            {
                dist[q] = blob[q] ? 0 : int.MaxValue;
                if (blob[q]) queue.Enqueue(q);
            }

            while (queue.Count > 0)
            {
                int q = queue.Dequeue();
                if (dist[q] >= blend) continue;
                int x = q % w;
                foreach (int u in new[] { x > 0 ? q - 1 : -1, x + 1 < w ? q + 1 : -1, q - w, q + w })
                {
                    if (u < 0 || u >= n || dist[u] != int.MaxValue) continue;
                    dist[u] = dist[q] + 1;
                    queue.Enqueue(u);
                }
            }

            int changed = 0;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int sx = vertical ? x : A - x, sy = vertical ? A - y : y;
                    // 後の側だけ (対称線の上の画素は変えない)
                    if (vertical ? sy >= y : sx >= x) continue;
                    if (sx < 0 || sy < 0 || sx >= w || sy >= h) continue;
                    int q = y * w + x, qs = sy * w + sx;
                    int dd = Math.Min(dist[q], dist[qs]);
                    float t = dd == int.MaxValue || blend <= 0 ? 1f : Mathf.Clamp01(dd / (float)(blend + 1));
                    if (t <= 0) continue;
                    bool any = false;
                    foreach (var px in work)
                    {
                        var c = px[q];
                        var m = px[qs];
                        float a1 = c.a / 255f, a2 = m.a / 255f;
                        float a = a1 + (a2 - a1) * t;
                        float r = c.r * a1 + (m.r * a2 - c.r * a1) * t, g = c.g * a1 + (m.g * a2 - c.g * a1) * t, b = c.b * a1 + (m.b * a2 - c.b * a1) * t;
                        var v = a > 0
                            ? new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(r / a), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(g / a), 0, 255),
                                (byte)Mathf.Clamp(Mathf.RoundToInt(b / a), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(a * 255), 0, 255))
                            : new Color32(0, 0, 0, 0);
                        if (v.r != c.r || v.g != c.g || v.b != c.b || v.a != c.a) any = true;
                        px[q] = v;
                    }

                    if (any) changed++;
                }

            return changed;
        }

        /// <summary>
        /// 浮いた画素を消す (画像の最適加工): パレットの位置 (インデックス) がまわりと大きく離れて、圧縮の誤差・色のにじみの元になる
        /// - 3 色の混合点: 3 つの面が接する所で、3 色を混ぜた色になった画素 (となりのどの 2 色の間にも乗らない)
        /// - 1 ドットの珍しい色: まわりのどれとも違い、画像全体でもほとんど無い色の画素
        /// を、まわりの (浮いていない) 画素のうち一番近い色で塗る。となりのどれかに近い画素・2 色の境目のなじみ (2 色の間に乗る色) は残す。
        /// 下限 (ΔE) は加工度 100 で 13、1 で 100 (StrayDeltaE。加工度が高いほど多く消す)。全部の色違いで浮いている画素は、全部の色違いで同じ位置の色で
        /// 塗る (インデックスの対応を崩さない)。一部の色違いだけで浮いている画素は、その色違いだけ絵が違う所 (似ているとなりの並びが
        /// 色違いで違う。バッジなど) なら、その色違いだけ塗る。
        /// まわり 3 × 3 が全部不透明な画素だけ。戻り値 = 塗った画素の数。
        /// </summary>
        /// <summary>最適加工度 (0〜1) → 浮いた画素とみなす色の差の下限 (ΔE)。100 % で 13、1 % で 100 (間は比例)。</summary>
        internal static float StrayDeltaE(float strength) => Mathf.Clamp(100f - 87f * (strength - 0.01f) / 0.99f, 13f, 100f);

        internal static int RemoveStrayPixels(Color32[][] src, int w, int h, float strength, out int mix3, out int rare)
        {
            mix3 = rare = 0;
            if (strength <= 0 || w < 3 || h < 3) return 0;
            float T = StrayDeltaE(strength), T2 = T * T, seg = T * 0.5f, seg2 = seg * seg;
            int K = src.Length, n = w * h;
            var lab = new float[K][];
            var opaque = new bool[n];
            for (int i = 0; i < n; i++)
            {
                bool o = true;
                for (int k = 0; k < K && o; k++) o = src[k][i].a == 255;
                opaque[i] = o;
            }

            // 色の数 (L*a*b* を 5 刻みの升に。色違いごと)
            var hist = new Dictionary<int, int>[K];
            int opaqueN = opaque.Count(o => o);
            int rareN = Math.Max(3, (int)(opaqueN * 0.0003f));
            static int Bin(float v) => Mathf.FloorToInt(v / 5f);
            static int Key(int l, int a, int b) => ((l + 64) << 16) | ((a + 128) << 8) | (b + 128);
            for (int k = 0; k < K; k++)
            {
                lab[k] = new float[n * 3];
                var px = src[k];
                var lk = lab[k];
                System.Threading.Tasks.Parallel.For(0, n, i =>
                {
                    var c = px[i];
                    DiceLayout.ToLab(c.r / 255f, c.g / 255f, c.b / 255f, out lk[i * 3], out lk[i * 3 + 1], out lk[i * 3 + 2]);
                });
                var hk = hist[k] = new Dictionary<int, int>();
                for (int i = 0; i < n; i++)
                {
                    if (!opaque[i]) continue;
                    int key = Key(Bin(lk[i * 3]), Bin(lk[i * 3 + 1]), Bin(lk[i * 3 + 2]));
                    hk.TryGetValue(key, out int cnt);
                    hk[key] = cnt + 1;
                }
            }

            int Count(int k, int i)
            {
                var lk = lab[k];
                int l = Bin(lk[i * 3]), a = Bin(lk[i * 3 + 1]), b = Bin(lk[i * 3 + 2]), sum = 0;
                for (int dl = -1; dl <= 1; dl++)
                    for (int da = -1; da <= 1; da++)
                        for (int db = -1; db <= 1; db++)
                            if (hist[k].TryGetValue(Key(l + dl, a + da, b + db), out int cnt))
                                sum += cnt;
                return sum;
            }

            float D2(float[] l, int i, int j)
            {
                float a = l[i * 3] - l[j * 3], b = l[i * 3 + 1] - l[j * 3 + 1], c = l[i * 3 + 2] - l[j * 3 + 2];
                return a * a + b * b + c * c;
            }

            // 点 p から線分 ab への距離の 2 乗
            float Seg2(float[] l, int p, int a, int b)
            {
                float ux = l[b * 3] - l[a * 3], uy = l[b * 3 + 1] - l[a * 3 + 1], uz = l[b * 3 + 2] - l[a * 3 + 2];
                float vx = l[p * 3] - l[a * 3], vy = l[p * 3 + 1] - l[a * 3 + 1], vz = l[p * 3 + 2] - l[a * 3 + 2];
                float uu = ux * ux + uy * uy + uz * uz;
                float t = uu > 1e-6f ? Mathf.Clamp01((ux * vx + uy * vy + uz * vz) / uu) : 0;
                float dx = vx - ux * t, dy = vy - uy * t, dz = vz - uz * t;
                return dx * dx + dy * dy + dz * dz;
            }

            // 点 p が三角形 abc の中 (平面からの距離が seg 以下で、重心座標がどれも −0.05 以上) か
            bool InTri(float[] l, int p, int a, int b, int c)
            {
                float ux = l[b * 3] - l[a * 3], uy = l[b * 3 + 1] - l[a * 3 + 1], uz = l[b * 3 + 2] - l[a * 3 + 2];
                float vx = l[c * 3] - l[a * 3], vy = l[c * 3 + 1] - l[a * 3 + 1], vz = l[c * 3 + 2] - l[a * 3 + 2];
                float wx = l[p * 3] - l[a * 3], wy = l[p * 3 + 1] - l[a * 3 + 1], wz = l[p * 3 + 2] - l[a * 3 + 2];
                float uu = ux * ux + uy * uy + uz * uz, vv = vx * vx + vy * vy + vz * vz, uv = ux * vx + uy * vy + uz * vz;
                float wu = wx * ux + wy * uy + wz * uz, wv = wx * vx + wy * vy + wz * vz, det = uu * vv - uv * uv;
                if (det < 1e-3f) return false;
                float s1 = (wu * vv - wv * uv) / det, s2 = (wv * uu - wu * uv) / det;
                if (s1 < -0.05f || s2 < -0.05f || s1 + s2 > 1.05f) return false;
                float rx = wx - ux * s1 - vx * s2, ry = wy - uy * s1 - vy * s2, rz = wz - uz * s1 - vz * s2;
                return rx * rx + ry * ry + rz * rz <= seg2;
            }

            int[] Nb(int x, int y) => new[] { (y - 1) * w + x - 1, (y - 1) * w + x, (y - 1) * w + x + 1, y * w + x - 1, y * w + x + 1, (y + 1) * w + x - 1, (y + 1) * w + x, (y + 1) * w + x + 1 };

            // 0 = 浮いていない (となりに近い・2 色の間)、1 = 3 色の混合点、2 = 珍しい色、3 = 浮いているが消さない (よくある色の点)
            var kind = new byte[K][];
            for (int k = 0; k < K; k++) kind[k] = new byte[n];
            System.Threading.Tasks.Parallel.For(1, h - 1, y =>
            {
                for (int x = 1; x < w - 1; x++)
                {
                    int i = y * w + x;
                    if (!opaque[i]) continue;
                    var nb = Nb(x, y);
                    bool allOp = true;
                    foreach (int j in nb) allOp &= opaque[j];
                    if (!allOp) continue;
                    for (int k = 0; k < K; k++)
                    {
                        var l = lab[k];
                        bool near = false;
                        foreach (int j in nb)
                            if (D2(l, i, j) <= T2)
                            {
                                near = true;
                                break;
                            }

                        if (near) continue;
                        bool onSeg = false;
                        for (int a = 0; a < 8 && !onSeg; a++)
                            for (int b = a + 1; b < 8 && !onSeg; b++)
                                onSeg = Seg2(l, i, nb[a], nb[b]) <= seg2;
                        if (onSeg) continue;
                        bool tri = false;
                        for (int a = 0; a < 8 && !tri; a++)
                            for (int b = a + 1; b < 8 && !tri; b++)
                                for (int c = b + 1; c < 8 && !tri; c++)
                                    tri = InTri(l, i, nb[a], nb[b], nb[c]);
                        kind[k][i] = (byte)(tri ? 1 : Count(k, i) < rareN ? 2 : 3);
                    }
                }
            });

            // 似ているとなりの並び (ΔE が下限以下のとなりのビット)。色違いで並びが違う所は、色違いごとに絵が違う所 (バッジなど)
            int SimMask(int k, int x, int y)
            {
                int m = 0, b = 0, i0 = y * w + x;
                foreach (int j in Nb(x, y))
                {
                    if (D2(lab[k], i0, j) <= T2) m |= 1 << b;
                    b++;
                }

                return m;
            }

            // 塗る位置 (色違いごと。−1 = 塗らない)
            var fill = new int[K][];
            for (int k = 0; k < K; k++)
            {
                fill[k] = new int[n];
                for (int i = 0; i < n; i++) fill[k][i] = -1;
            }

            int m3 = 0, rr = 0;
            System.Threading.Tasks.Parallel.For(1, h - 1, y =>
            {
                for (int x = 1; x < w - 1; x++)
                {
                    int i = y * w + x;
                    int cnt = 0;
                    bool isMix = false;
                    for (int k = 0; k < K; k++)
                    {
                        if (kind[k][i] == 1 || kind[k][i] == 2) cnt++;
                        isMix |= kind[k][i] == 1;
                    }

                    if (cnt == 0) continue;
                    int best = -1;
                    if (cnt == K)
                    {
                        // 全部の色違いで浮いている: 全部の色違いで同じ位置の色で塗る (インデックスの対応を崩さない)。浮いていないとなりのうち ΔE の和が最小
                        float bestSum = float.MaxValue;
                        foreach (int j in Nb(x, y))
                        {
                            bool stray = false;
                            for (int k = 0; k < K; k++) stray |= kind[k][j] != 0;
                            if (stray) continue;
                            float sum = 0;
                            for (int k = 0; k < K; k++) sum += (float)Math.Sqrt(D2(lab[k], i, j));
                            if (sum < bestSum)
                            {
                                bestSum = sum;
                                best = j;
                            }
                        }

                        if (best < 0) continue;
                        for (int k = 0; k < K; k++) fill[k][i] = best;
                    }
                    else
                    {
                        // 一部の色違いだけで浮いている: その色違いだけ絵が違う所 (似ているとなりの並びが色違いで違う) なら、その色違いだけ塗る
                        // (並びが同じ所で 1 つの色違いだけ塗ると、色違いの間で絵がずれるので塗らない)
                        bool differs = false;
                        int m0 = SimMask(0, x, y);
                        for (int k = 1; k < K && !differs; k++) differs = SimMask(k, x, y) != m0;
                        if (!differs) continue;
                        for (int k = 0; k < K; k++)
                        {
                            if (kind[k][i] != 1 && kind[k][i] != 2) continue;
                            float bd = float.MaxValue;
                            int bj = -1;
                            foreach (int j in Nb(x, y))
                            {
                                if (kind[k][j] != 0) continue;
                                float d2 = D2(lab[k], i, j);
                                if (d2 < bd)
                                {
                                    bd = d2;
                                    bj = j;
                                }
                            }

                            if (bj < 0) continue;
                            fill[k][i] = bj;
                            best = bj;
                        }

                        if (best < 0) continue;
                    }

                    if (isMix) System.Threading.Interlocked.Increment(ref m3);
                    else System.Threading.Interlocked.Increment(ref rr);
                }
            });

            int changed = 0;
            var orig = src.Select(a => (Color32[])a.Clone()).ToArray();
            for (int i = 0; i < n; i++)
            {
                bool any = false;
                for (int k = 0; k < K; k++)
                {
                    if (fill[k][i] < 0) continue;
                    src[k][i] = orig[k][fill[k][i]];
                    any = true;
                }

                if (any) changed++;
            }

            mix3 = m3;
            rare = rr;
            return changed;
        }

        /// <summary>
        /// わずかなノイズを均す (画像の最適加工): 描くときに 4 画素のインデックスが同じになり、パレットを 1 回だけ読む所を増やすため、
        /// 見分けにくい色の揺れ (加工度 100 で ΔE 2 未満、25 で 0.5 未満。加工度に比例) を消す。
        /// 判定は「3 × 3 の平面のあてはめ」: まわり 3 × 3 の色 (L*a*b*) に傾いた平面を最小二乗であてはめ、
        /// - 中心の画素の平面からのずれが下限未満 (=見分けにくい揺れ。意図した点はずれが大きいので残る)
        /// - 3 × 3 のどの画素も平面からのずれが下限の 2 倍以下 (輪郭・線・模様の近くではない)
        /// を全部の色違いで満たす画素を、平面の中心の値 (= 3 × 3 の平均。なめらかなグラデーションは平面に乗るので変わらない) にする。
        /// 2 回くり返す。不透明でない画素・不透明度は変えない。戻り値 = 変えた画素の数 (のべ)。
        /// </summary>
        internal static int SmoothFlatNoise(Color32[][] src, int w, int h, float strength)
        {
            float thr = 2f * strength;
            if (thr <= 0) return 0;
            int K = src.Length, n = w * h, changed = 0;
            for (int pass = 0; pass < 2; pass++)
            {
                // L*a*b* (色違いごと)
                var lab = new float[K][];
                for (int k = 0; k < K; k++)
                {
                    lab[k] = new float[n * 3];
                    var px = src[k];
                    var lk = lab[k];
                    System.Threading.Tasks.Parallel.For(0, n, i =>
                    {
                        var c = px[i];
                        DiceLayout.ToLab(c.r / 255f, c.g / 255f, c.b / 255f, out lk[i * 3], out lk[i * 3 + 1], out lk[i * 3 + 2]);
                    });
                }

                var ok = new bool[n];
                float thr2 = thr * thr, edge2 = 4 * thr2;
                System.Threading.Tasks.Parallel.For(1, h - 1, y =>
                {
                    for (int x = 1; x < w - 1; x++)
                    {
                        int q = y * w + x;
                        bool good = true;
                        for (int k = 0; k < K && good; k++)
                        {
                            var px = src[k];
                            for (int dy = -1; dy <= 1 && good; dy++)
                                for (int dx = -1; dx <= 1 && good; dx++)
                                    if (px[q + dy * w + dx].a < 250) good = false;
                            if (!good) break;
                            var l = lab[k];
                            // 平面 a + b·dx + c·dy の最小二乗 (3 × 3 で Σdx² = 6。中心の値 a = 3 × 3 の平均)
                            float[] mean = new float[3], gx = new float[3], gy = new float[3];
                            for (int dy = -1; dy <= 1; dy++)
                                for (int dx = -1; dx <= 1; dx++)
                                {
                                    int o = (q + dy * w + dx) * 3;
                                    for (int c = 0; c < 3; c++)
                                    {
                                        mean[c] += l[o + c] / 9f;
                                        gx[c] += l[o + c] * dx / 6f;
                                        gy[c] += l[o + c] * dy / 6f;
                                    }
                                }

                            for (int dy = -1; dy <= 1 && good; dy++)
                                for (int dx = -1; dx <= 1 && good; dx++)
                                {
                                    int o = (q + dy * w + dx) * 3;
                                    float e = 0;
                                    for (int c = 0; c < 3; c++)
                                    {
                                        float r = l[o + c] - (mean[c] + gx[c] * dx + gy[c] * dy);
                                        e += r * r;
                                    }

                                    if (dx == 0 && dy == 0 ? e >= thr2 : e > edge2) good = false;
                                }
                        }

                        ok[q] = good;
                    }
                });

                var next = new Color32[K][];
                int cnt = 0;
                for (int k = 0; k < K; k++)
                {
                    var px = src[k];
                    var nx = (Color32[])px.Clone();
                    for (int q = 0; q < n; q++)
                    {
                        if (!ok[q]) continue;
                        int x = q % w, y = q / w;
                        float r = 0, g = 0, b = 0;
                        for (int dy = -1; dy <= 1; dy++)
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                var c = px[(y + dy) * w + x + dx];
                                r += c.r;
                                g += c.g;
                                b += c.b;
                            }

                        var o = px[q];
                        var v = new Color32((byte)Mathf.RoundToInt(r / 9f), (byte)Mathf.RoundToInt(g / 9f), (byte)Mathf.RoundToInt(b / 9f), o.a);
                        if (k == 0 && (v.r != o.r || v.g != o.g || v.b != o.b)) cnt++;
                        nx[q] = v;
                    }

                    next[k] = nx;
                }

                for (int k = 0; k < K; k++) Array.Copy(next[k], src[k], n);
                changed += cnt;
            }

            changed += FlattenFlatAreas(src, w, h, thr);
            return changed;
        }

        /// <summary>
        /// 平らな所をぴったり同じ色にする (SmoothFlatNoise の続き): 平均しただけでは色がわずかに揺れたまま残り、インデックスも揺れる。
        /// 3 × 3 の平面の傾きがほぼ無い (下限の 1/4 未満) 画素を「平らな画素」とし、平らな画素どうしを、種の画素の色から ΔE が下限未満の
        /// 範囲だけつなげて (グラデーションは傾きがあるので平らな画素にならず、つながらない)、つながった所を平均の色にそろえる (全部の色違いで)。
        /// 戻り値 = 変えた画素の数。
        /// </summary>
        static int FlattenFlatAreas(Color32[][] src, int w, int h, float thr)
        {
            int K = src.Length, n = w * h;
            var lab = new float[K][];
            for (int k = 0; k < K; k++)
            {
                lab[k] = new float[n * 3];
                var px = src[k];
                var lk = lab[k];
                System.Threading.Tasks.Parallel.For(0, n, i =>
                {
                    var c = px[i];
                    DiceLayout.ToLab(c.r / 255f, c.g / 255f, c.b / 255f, out lk[i * 3], out lk[i * 3 + 1], out lk[i * 3 + 2]);
                });
            }

            var flat = new bool[n];
            float g2 = thr * 0.25f * (thr * 0.25f);
            System.Threading.Tasks.Parallel.For(1, h - 1, y =>
            {
                for (int x = 1; x < w - 1; x++)
                {
                    int q = y * w + x;
                    bool good = true;
                    for (int k = 0; k < K && good; k++)
                    {
                        var px = src[k];
                        var l = lab[k];
                        float gg = 0;
                        for (int c = 0; c < 3; c++)
                        {
                            float gx = 0, gy = 0;
                            for (int dy = -1; dy <= 1; dy++)
                                for (int dx = -1; dx <= 1; dx++)
                                {
                                    if (px[q + dy * w + dx].a < 250) good = false;
                                    float v = l[(q + dy * w + dx) * 3 + c];
                                    gx += v * dx / 6f;
                                    gy += v * dy / 6f;
                                }

                            gg += gx * gx + gy * gy;
                        }

                        if (gg >= g2) good = false;
                    }

                    flat[q] = good;
                }
            });

            float Dist2(int a, int b)
            {
                float m = 0;
                for (int k = 0; k < K; k++)
                {
                    var l = lab[k];
                    float d0 = l[a * 3] - l[b * 3], d1 = l[a * 3 + 1] - l[b * 3 + 1], d2 = l[a * 3 + 2] - l[b * 3 + 2];
                    m = Math.Max(m, d0 * d0 + d1 * d1 + d2 * d2);
                }

                return m;
            }

            var comp = new int[n];
            for (int i = 0; i < n; i++) comp[i] = -1;
            float t2 = thr * thr;
            int changed = 0;
            var stack = new Stack<int>();
            var members = new List<int>();
            for (int seed = 0; seed < n; seed++)
            {
                if (!flat[seed] || comp[seed] >= 0) continue;
                members.Clear();
                comp[seed] = seed;
                stack.Push(seed);
                while (stack.Count > 0)
                {
                    int q = stack.Pop();
                    members.Add(q);
                    int x = q % w, y = q / w;
                    foreach (int u in new[] { q - 1, q + 1, q - w, q + w })
                    {
                        if (u < 0 || u >= n || comp[u] >= 0 || !flat[u]) continue;
                        if ((u == q - 1 && x == 0) || (u == q + 1 && x == w - 1)) continue;
                        if (Dist2(seed, u) >= t2) continue;
                        comp[u] = seed;
                        stack.Push(u);
                    }
                }

                if (members.Count < 4) continue;
                for (int k = 0; k < K; k++)
                {
                    var px = src[k];
                    long r = 0, g = 0, b = 0;
                    foreach (int q in members)
                    {
                        r += px[q].r;
                        g += px[q].g;
                        b += px[q].b;
                    }

                    var c = new Color32((byte)((r + members.Count / 2) / members.Count), (byte)((g + members.Count / 2) / members.Count), (byte)((b + members.Count / 2) / members.Count), 255);
                    foreach (int q in members)
                    {
                        if (k == 0 && (px[q].r != c.r || px[q].g != c.g || px[q].b != c.b)) changed++;
                        px[q] = new Color32(c.r, c.g, c.b, px[q].a);
                    }
                }
            }

            return changed;
        }

        static Color32[][] OptimizeImages(Color32[][] src, int w, int h, float strength, bool symmetrize)
        {
            int K = src.Length, n = w * h;
            float sigma = 0.015f + 0.1f * strength;
            int iters = 1 + Mathf.RoundToInt(2 * strength);
            var f = new float[K][];
            for (int k = 0; k < K; k++)
            {
                f[k] = new float[n * 4];
                for (int i = 0; i < n; i++)
                {
                    var c = src[k][i];
                    float a = c.a / 255f;
                    f[k][i * 4] = c.r / 255f * a;
                    f[k][i * 4 + 1] = c.g / 255f * a;
                    f[k][i * 4 + 2] = c.b / 255f * a;
                    f[k][i * 4 + 3] = a;
                }
            }

            float Diff(float[][] g, int p, int q)
            {
                float m = 0;
                for (int k = 0; k < K; k++)
                    for (int c = 0; c < 4; c++)
                        m = Math.Max(m, Math.Abs(g[k][p * 4 + c] - g[k][q * 4 + c]));
                return m;
            }

            for (int it = 0; it < iters + 1; it++)
            {
                bool flatten = it == iters;
                var g = f.Select(a => (float[])a.Clone()).ToArray();
                System.Threading.Tasks.Parallel.For(0, h, y =>
                {
                    for (int x = 0; x < w; x++)
                    {
                        int p = y * w + x;
                        bool any = false;
                        for (int k = 0; k < K && !any; k++) any = f[k][p * 4 + 3] > 0;
                        if (!any) continue;
                        double ws = 0;
                        var acc = new double[K * 3];
                        var sa = new double[K]; // 重みを付けた不透明度の和 (色違いごと)
                        bool allNear = true;
                        for (int dy = -1; dy <= 1; dy++)
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                int qx = x + dx, qy = y + dy;
                                if (qx < 0 || qy < 0 || qx >= w || qy >= h) continue;
                                int q = qy * w + qx;
                                float d = Diff(f, p, q);
                                if (flatten)
                                {
                                    if (d > sigma * 0.5f) allNear = false;
                                    if (d > sigma) continue;
                                }

                                double wt = flatten ? 1 : Math.Exp(-(d / sigma) * (d / sigma));
                                if (wt < 1e-3) continue;
                                // 色は不透明度で重みを付けて混ぜ (乗算済みの和)、元の不透明度に掛け直す
                                for (int k = 0; k < K; k++)
                                {
                                    float a = f[k][q * 4 + 3];
                                    if (a <= 0) continue;
                                    for (int c = 0; c < 3; c++) acc[k * 3 + c] += wt * f[k][q * 4 + c];
                                    sa[k] += wt * a;
                                }

                                ws += wt;
                            }

                        if (flatten && !allNear) continue;
                        if (ws <= 0) continue;
                        for (int k = 0; k < K; k++)
                        {
                            float a = f[k][p * 4 + 3];
                            if (a <= 0 || sa[k] <= 0) continue;
                            // 近い画素の (乗算済みの) 平均を、この画素の不透明度に合わせる
                            for (int c = 0; c < 3; c++) g[k][p * 4 + c] = (float)(acc[k * 3 + c] / sa[k] * a);
                        }
                    }
                });
                f = g;
            }

            if (symmetrize)
            {
                float symTol = 0.01f + 0.04f * strength;
                foreach (bool vert in new[] { true, false })
                {
                    var m = MirrorDetector.DetectAxis(src, w, h, vert);
                    if (m.score < MinMirrorScore) continue;
                    int S = m.sum; // 画素 i の相手 = S − i
                    int len = vert ? w : h, other = vert ? h : w;
                    for (int i = 0; 2 * i < S; i++)
                    {
                        int j = S - i;
                        if (i < 0 || j >= len || i == j) continue;
                        for (int o = 0; o < other; o++)
                        {
                            int p1 = vert ? o * w + i : i * w + o, p2 = vert ? o * w + j : j * w + o;
                            bool near = true;
                            for (int k = 0; k < K && near; k++)
                                for (int c = 0; c < 4 && near; c++)
                                    near = Math.Abs(f[k][p1 * 4 + c] - f[k][p2 * 4 + c]) <= (c == 3 ? 1.5f / 255f : symTol);
                            if (!near) continue;
                            for (int k = 0; k < K; k++)
                            {
                                float a1 = f[k][p1 * 4 + 3], a2 = f[k][p2 * 4 + 3];
                                if (a1 + a2 <= 0) continue;
                                for (int c = 0; c < 3; c++)
                                {
                                    // 色は不透明度で重みを付けて平均し、それぞれの不透明度に掛け直す
                                    float col = (f[k][p1 * 4 + c] + f[k][p2 * 4 + c]) / (a1 + a2);
                                    f[k][p1 * 4 + c] = col * a1;
                                    f[k][p2 * 4 + c] = col * a2;
                                }
                            }
                        }
                    }
                }
            }

            var res = new Color32[K][];
            for (int k = 0; k < K; k++)
            {
                res[k] = new Color32[n];
                for (int i = 0; i < n; i++)
                {
                    float a = f[k][i * 4 + 3];
                    if (a <= 0)
                    {
                        res[k][i] = src[k][i];
                        continue;
                    }

                    res[k][i] = new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(f[k][i * 4] / a * 255f), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(f[k][i * 4 + 1] / a * 255f), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(f[k][i * 4 + 2] / a * 255f), 0, 255), src[k][i].a);
                }
            }

            return res;
        }

        /// <summary>線対称の自動利用で、一致度がこれ未満の向きは対称とみなさない。</summary>
        public const float MinMirrorScore = 0.5f;

        /// <summary>1 セット分のビルド指定。</summary>
        public sealed class BuildRequest
        {
            /// <summary>色違い画像 (同じサイズ)。sourcePaths とどちらか一方を指定。</summary>
            public IList<Texture2D> sources;

            /// <summary>色違い画像のアセットパス (sources の代わり)。</summary>
            public IList<string> sourcePaths;

            /// <summary>出力先 (Assets/…/名前.svcset)。拡張子は省略可。</summary>
            public string outputPath;

            /// <summary>ビルド設定 (null なら既定値)。</summary>
            public SpriteVariantBuildSettings settings;

            /// <summary>色違いの名前 (null なら画像のファイル名)。</summary>
            public IList<string> variantNames;

            public static BuildRequest Create(IList<Texture2D> sources, string outputFolder, string setName,
                SpriteVariantBuildSettings settings = null, IList<string> variantNames = null) => new BuildRequest
            {
                sources = sources,
                outputPath = $"{outputFolder.TrimEnd('/')}/{setName}.{SvcSetFile.Extension}",
                settings = settings,
                variantNames = variantNames,
            };
        }

        public sealed class BuildOptions
        {
            /// <summary>元画像・設定が前回と同じなら作り直さない (ファイル先頭のハッシュで判定)。</summary>
            public bool skipIfUpToDate = true;

            /// <summary>進捗バーを出す (キャンセル可)。</summary>
            public bool showProgress = true;

            /// <summary>結果をコンソールに出す。</summary>
            public bool logResult = true;

            /// <summary>1 件の Build で失敗したとき例外を投げる (BuildMany では各 Result.error に入る)。</summary>
            public bool throwOnError = true;

            /// <summary>
            /// 並べ方 (縮小・拡大・共有・色違いごとのブロック) だけを決めて止める (ファイルは書かない)。
            /// Result.data に、区画のマップを描くのに要るもの (四角形・元画像・切り取り範囲) だけが入る。ビルド前の予測用。
            /// </summary>
            public bool layoutOnly;
        }

        public sealed class Result
        {
            public BuildRequest request;
            public string path;
            public SpriteVariantSet set;
            public SvcSetData data;
            public bool skipped;
            public Exception error;
            public string log;

            public bool Succeeded => error == null;
        }

        // ------------------------------------------------------------------ public API

        /// <summary>1 件ビルド。</summary>
        public static Result Build(BuildRequest request, BuildOptions options = null)
        {
            options = options ?? new BuildOptions();
            var r = BuildMany(new[] { request }, options)[0];
            if (r.error != null && options.throwOnError)
                throw r.error is OperationCanceledException ? r.error : new InvalidOperationException(r.error.Message, r.error);
            return r;
        }

        /// <summary>
        /// まとめてビルド。.svcset の書き出し中は AssetDatabase のインポートを止め、最後に 1 回でまとめてインポートする。
        /// 更新不要なもの (元画像・設定が同じ) は飛ばす。1 件失敗しても残りは続ける。
        /// </summary>
        public static List<Result> BuildMany(IEnumerable<BuildRequest> requests, BuildOptions options = null)
        {
            options = options ?? new BuildOptions();
            var list = requests.ToList();
            var results = new List<Result>(list.Count);
            s_showProgress = options.showProgress;
            bool cancelled = false;
            var total = System.Diagnostics.Stopwatch.StartNew();

            AssetDatabase.StartAssetEditing();
            try
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var res = new Result { request = list[i] };
                    results.Add(res);
                    if (cancelled)
                    {
                        res.error = new OperationCanceledException();
                        continue;
                    }

                    s_progressPrefix = list.Count > 1 ? $"[{i + 1}/{list.Count}] " : "";
                    s_progressBase = i / (float)list.Count;
                    s_progressSpan = 1f / list.Count;
                    try
                    {
                        BuildOne(res, options);
                    }
                    catch (OperationCanceledException e)
                    {
                        res.error = e;
                        cancelled = true;
                    }
                    catch (Exception e)
                    {
                        res.error = e;
                        Debug.LogException(e);
                    }
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing(); // ここでまとめてインポートされる
                if (s_showProgress) EditorUtility.ClearProgressBar();
                s_showProgress = false;
            }

            foreach (var r in results)
                if (r.error == null && r.path != null)
                    r.set = AssetDatabase.LoadAssetAtPath<SpriteVariantSet>(r.path);

            if (options.logResult && list.Count > 1)
                Debug.Log($"[SpriteVariantCompressor] BuildMany: {results.Count(r => r.Succeeded && !r.skipped)} built, " +
                          $"{results.Count(r => r.skipped)} skipped, {results.Count(r => !r.Succeeded)} failed " +
                          $"({total.Elapsed.TotalSeconds:F1}s)");
            return results;
        }

        /// <summary>この内容でビルドしたときの入力ハッシュ (元画像のインポート結果 + 設定 + 版)。</summary>
        public static Hash128 ComputeInputHash(IList<string> sourcePaths, SpriteVariantBuildSettings settings,
            IList<string> variantNames)
        {
            var h = new Hash128();
            h.Append(BuilderVersion);
            // useGpu は速さだけの設定なので、切り替えても作り直さない
            // 自動調整がオンなら、自動で決める項目は結果なので含めない
            var hs = settings.autoTune ? SpriteVariantAutoTuner.Normalize(settings) : settings.Clone();
            hs.useGpu = true;
            h.Append(JsonUtility.ToJson(hs));
            h.Append(sourcePaths.Count);
            foreach (var p in sourcePaths)
            {
                h.Append(p);
                h.Append(AssetDatabase.GetAssetDependencyHash(p).ToString());
            }

            if (variantNames != null)
                foreach (var n in variantNames)
                    h.Append(n ?? "");
            return h;
        }

        /// <summary>色違い画像の名前の先頭から共通している部分 (区切り文字 _ - . 空白 は末尾から除く)。</summary>
        public static string CommonPrefix(IEnumerable<string> names)
        {
            string p = null;
            foreach (var n in names)
            {
                if (n == null) continue;
                if (p == null)
                {
                    p = n;
                    continue;
                }

                int i = 0;
                while (i < p.Length && i < n.Length && p[i] == n[i]) i++;
                p = p.Substring(0, i);
            }

            return (p ?? "").TrimEnd('_', '-', ' ', '.', '(', '[');
        }

        // ------------------------------------------------------------------ 1 件分
        static void BuildOne(Result res, BuildOptions options)
        {
            var req = res.request;
            var sw = System.Diagnostics.Stopwatch.StartNew();

            // ---- 入力の解決
            IList<Texture2D> sources = req.sources;
            IList<string> sourcePaths;
            if (sources != null && sources.Count > 0)
            {
                if (sources.Any(s => s == null)) throw new ArgumentException(SVCLoc.T("元画像に空の要素があります", "A source image is missing"));
                sourcePaths = sources.Select(AssetDatabase.GetAssetPath).ToList();
            }
            else if (req.sourcePaths != null && req.sourcePaths.Count > 0)
            {
                sourcePaths = req.sourcePaths;
                sources = sourcePaths.Select(p => AssetDatabase.LoadAssetAtPath<Texture2D>(p)
                    ?? throw new ArgumentException(SVCLoc.T("画像が見つかりません: ", "Image not found: ") + p)).ToList();
            }
            else throw new ArgumentException(SVCLoc.T("元画像がありません", "No source images"));

            if (string.IsNullOrEmpty(req.outputPath)) throw new ArgumentException(SVCLoc.T("出力先が空です", "Output path is empty"));
            string path = req.outputPath.Replace('\\', '/');
            if (!path.EndsWith("." + SvcSetFile.Extension, StringComparison.OrdinalIgnoreCase)) path += "." + SvcSetFile.Extension;
            string folder = Path.GetDirectoryName(path)?.Replace('\\', '/');
            if (string.IsNullOrEmpty(folder) || !AssetDatabase.IsValidFolder(folder))
                throw new ArgumentException(SVCLoc.T("出力フォルダが存在しません: ", "Output folder does not exist: ") + folder);
            res.path = path;

            var settings = (req.settings ?? new SpriteVariantBuildSettings()).Clone();
            var variantNames = Enumerable.Range(0, sources.Count)
                .Select(k => req.variantNames != null && k < req.variantNames.Count && !string.IsNullOrEmpty(req.variantNames[k])
                    ? req.variantNames[k]
                    : sources[k].name)
                .ToArray();

            // ---- 更新不要なら飛ばす
            var inputHash = ComputeInputHash(sourcePaths, settings, variantNames);
            if (settings.HasBase)
            {
                // ベースが作り直されたら、こちらも作り直す
                string basePath = AssetDatabase.GUIDToAssetPath(settings.baseSetGuid);
                if (!string.IsNullOrEmpty(basePath) && SvcSetFile.TryReadInputHash(basePath, out var baseHash))
                    HashUtilities.AppendHash(ref baseHash, ref inputHash);
            }

            if (options.skipIfUpToDate && SvcSetFile.TryReadInputHash(path, out var oldHash) && oldHash == inputHash)
            {
                res.skipped = true;
                res.log = "up to date";
                return;
            }

            SvcSetData data;
            string log;
            if (options.layoutOnly)
            {
                // ビルド前の予測: 並べ方だけ (自動調整はしない。ファイルも書かない)
                s_layoutOnly = true;
                try
                {
                    data = BuildData(sources, sourcePaths, settings, variantNames, out log);
                }
                finally
                {
                    s_layoutOnly = false;
                }

                res.data = data;
                res.log = log;
                res.skipped = true;
                return;
            }

            if (settings.autoTune)
            {
                // 自動調整: 何通りか試して一番良い設定のビルド結果を使う
                var tune = SpriteVariantAutoTuner.Tune(sources, sourcePaths, settings, variantNames);
                data = tune.bestData;
                settings = tune.best;
                data.settings = settings;
                data.report.autoTune = tune.Summary();
                log = SVCLoc.T("自動調整:\n", "Auto-tune:\n") + string.Join("\n", data.report.autoTune) + "\n" + tune.bestLog;
                if (MeasuredRefine.Enabled(settings))
                {
                    // 描き戻した誤差で拡大を選ぶときは 2 回作る (試すときは拡大なし)。選んだ設定で作り直す
                    var auto = data.report.autoTune;
                    var best = settings;
                    string lg = null;
                    data = MeasuredRefine.Build(best, () => BuildData(sources, sourcePaths, best, variantNames, out lg));
                    data.settings = best;
                    data.report.autoTune = auto;
                    log = SVCLoc.T("自動調整:\n", "Auto-tune:\n") + string.Join("\n", auto) + "\n" + lg;
                }
                else if (tune.fast)
                {
                    // 試行は速い設定 (判定精度 100 未満) なので、選んだ設定を通常の精度で作り直す
                    var auto = data.report.autoTune;
                    data = BuildData(sources, sourcePaths, settings, variantNames, out string lg);
                    data.settings = settings;
                    data.report.autoTune = auto;
                    log = SVCLoc.T("自動調整:\n", "Auto-tune:\n") + string.Join("\n", auto) + "\n" + lg;
                }
            }
            else
            {
                string lg = null;
                data = MeasuredRefine.Build(settings, () => BuildData(sources, sourcePaths, settings, variantNames, out lg));
                log = lg;
            }

            data.inputHash = inputHash.ToString();
            data.report.buildSeconds = (float)sw.Elapsed.TotalSeconds;
            data.buildTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

            Progress(SVCLoc.T("書き出し中", "Writing"), 0.97f);

            // 編集用の画像から取り込んだ Physics Shape・ピボットは、作り直しても残す
            KeepEdits(path, data);

            SvcSetFile.Write(path, data);

            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate); // StartAssetEditing 中は予約だけされる

            res.data = data;
            res.log = log + Describe(data);
            if (options.logResult)
                Debug.Log($"[SpriteVariantCompressor] {Path.GetFileName(path)} ({sw.Elapsed.TotalSeconds:F1}s)\n{res.log}");
        }

        [ThreadStatic] static bool s_layoutOnly;

        /// <summary>ダイシングのブロックの大きさの指定 → 実際の一辺 (圧縮のブロックの倍数からのりしろ 2 を引いたもの)。</summary>
        public static int DiceBlockActual(int requested, int formatBlock) => DiceLayout.CellSize(requested, formatBlock) - DiceLayout.Pad;

        /// <summary>のりしろを使うかを指定したときの、ダイシングのブロックの実際の一辺。</summary>
        public static int DiceBlockActual(int requested, int formatBlock, bool noPadding)
        {
            int pad = noPadding ? 0 : 2;
            int b = Math.Max(1, formatBlock);
            return Math.Max(b, (requested + pad + b - 1) / b * b) - pad;
        }

        /// <summary>診断用: null 以外なら、線対称の並びで対称な相手と比べた値を書く。</summary>
        public static System.Text.StringBuilder ShareDiagnostics { get => DiceLayout.ShareDiag; set => DiceLayout.ShareDiag = value; }

        /// <summary>画像を読み込んで .svcset の中身を作る (ファイルには書かない)。</summary>
        public static SvcSetData BuildData(IList<Texture2D> sources, IList<string> sourcePaths,
            SpriteVariantBuildSettings settings, IList<string> variantNames, out string logText)
        {
            int K = sources.Count;
            int D = 4 * K;
            // のりしろ: 追加の色違いはベースの区間をそのまま使うので関係しない
            DiceLayout.Pad = settings.noPadding ? 0 : 2;
            s_quadCostScale = settings.lz4AwareCost ? Lz4QuadRatio / Lz4IndexRatio : 1;
            var log = new System.Text.StringBuilder();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            double lastLap = 0;
            void Lap(string stage)
            {
                double now = sw.Elapsed.TotalSeconds;
                log.AppendLine($"  {stage}: {now - lastLap:F2}s");
                lastLap = now;
            }
            {
                // ---------------------------------------------------------- read
                Progress(SVCLoc.T("元画像を読み込み中", "Reading sources"), 0.02f);
                var src = new Color32[K][];
                int W = 0, H = 0;
                for (int k = 0; k < K; k++)
                {
                    src[k] = TextureUtil.ReadSourcePixels(sources[k], out int w, out int h);
                    if (k == 0)
                    {
                        W = w;
                        H = h;
                    }
                    else if (w != W || h != H)
                    {
                        throw new InvalidOperationException(SVCLoc.T("画像サイズが一致しません", "Image sizes differ") +
                            $": {sources[0].name} {W}x{H} / {sources[k].name} {w}x{h}");
                    }
                }

                // ---------------------------------------------------------- 縮小 (基本設定の「縮小率」。追加の色違いはベースと同じ)
                var srcHi = src;
                int Whi = W, Hhi = H;
                float ds = 1f;
                DetailSource detail = null;
                float[] downscalePsnr = null;
                {
                    var bs = settings.HasBase ? BaseSettings(settings.baseSetGuid) : settings;
                    ds = Mathf.Clamp(bs?.downscale ?? 1f, 0.1f, 1f);
                    if (ds < 0.999f)
                    {
                        Progress(SVCLoc.T("元画像を縮小中", "Downscaling sources"), 0.022f);
                        src = Downscaler.Apply(src, W, H, ds, bs.downscaleMethod, out int nw, out int nh);
                        // 縮小で失われた分 (縮小して描き戻した絵と元の差)。拡大記録で取り戻す所を選ぶのと、品質レポートに使う
                        detail = new DetailSource { hi = srcHi.Select(Downscaler.Premul).ToArray(), hw = W, hh = H };
                        downscalePsnr = detail.MeasureLoss(src, nw, nh);
                        log.AppendLine($"  downscale {ds:0.###} ({bs.downscaleMethod}): {W}x{H} -> {nw}x{nh}, PSNR vs original {string.Join(", ", downscalePsnr.Select(v => v.ToString("F2")))} dB");
                        W = nw;
                        H = nh;
                    }
                    else ds = 1f;
                }

                // ---------------------------------------------------------- 追加の色違い: ベースのインデックスを使う
                var bi = settings.HasBase ? LoadBase(settings.baseSetGuid, W, H) : null;

                // ---------------------------------------------------------- 位置ズレの確認・補正
                // 色違いの位置がずれていれば 1 枚目に合わせ、全部が入るように周りに透明な余白を足す。
                // 以後の「元画像」はこの合わせた画像 (目安の画質・大きさだけは元画像そのものと比べる)
                int Ws = W, Hs = H;
                var rawSrc = src;
                int[] alignOx = null, alignOy = null;
                string alignNote = null;
                if (bi != null && bi.data.report.alignOffsets != null && bi.data.report.alignOffsets.Length >= 2)
                {
                    // 追加の色違い: ベースの 1 枚目と同じ位置に置く
                    int bx = bi.data.report.alignOffsets[0], by = bi.data.report.alignOffsets[1];
                    var placed = new Color32[K][];
                    int nw = bi.data.report.sourceWidth, nh = bi.data.report.sourceHeight;
                    for (int k = 0; k < K; k++)
                    {
                        placed[k] = new Color32[nw * nh];
                        for (int y = 0; y < H && y + by < nh; y++)
                            Array.Copy(src[k], y * W, placed[k], (y + by) * nw + bx, Math.Min(W, nw - bx));
                    }

                    src = placed;
                    W = nw;
                    H = nh;
                    alignOx = Enumerable.Repeat(bx, K).ToArray();
                    alignOy = Enumerable.Repeat(by, K).ToArray();
                }
                else if (bi == null && settings.alignVariants && K >= 2)
                {
                    Progress(SVCLoc.T("位置ズレを確認中", "Checking alignment"), 0.025f);
                    VariantAligner.Detect(src, W, H, out var dx, out var dy);
                    if (dx.Any(v => v != 0) || dy.Any(v => v != 0))
                    {
                        src = VariantAligner.Apply(src, W, H, dx, dy, out int nw, out int nh, out alignOx, out alignOy);
                        var moved = Enumerable.Range(1, K - 1).Where(k => dx[k] != 0 || dy[k] != 0)
                            .Select(k => $"{(variantNames != null && k < variantNames.Count ? variantNames[k] : "#" + k)} ({dx[k]:+0;-0;0}, {dy[k]:+0;-0;0})").ToList();
                        alignNote = SVCLoc.T($"位置ズレを補正: {string.Join("、", moved)} → {nw} x {nh}", $"Alignment fixed: {string.Join(", ", moved)} -> {nw} x {nh}");
                        log.AppendLine("  " + alignNote);
                        W = nw;
                        H = nh;
                    }
                    else alignNote = SVCLoc.T("位置ズレなし", "No misalignment");
                }
                int G = bi != null ? bi.data.gridSize : Mathf.Clamp(settings.gridSize, 4, 128);

                int K0 = K, W0 = W, H0 = H;
                var orig = src;
                Vector2 alignShift0 = alignOx != null ? new Vector2(alignOx[0], alignOy[0]) : Vector2.zero; // 1 枚目の元画像の左下

                // パレットを使わずに素直に描く (色違いが 1 枚で、作る予定もないとき)
                bool plain = bi == null && settings.noVariants && K0 == 1;

                // ---------------------------------------------------------- crop (元画像の座標。画像の外にはみ出してもよい)
                RectInt crop = new RectInt(0, 0, W, H);
                if (bi != null) crop = bi.data.report.indexRect;
                else
                {
                    if (settings.cropToContent)
                    {
                        int minX = W, minY = H, maxX = -1, maxY = -1;
                        for (int y = 0; y < H; y++)
                            for (int x = 0; x < W; x++)
                            {
                                int i = y * W + x;
                                bool any = false;
                                for (int k = 0; k < K && !any; k++) any = src[k][i].a > 0;
                                if (!any) continue;
                                if (x < minX) minX = x;
                                if (x > maxX) maxX = x;
                                if (y < minY) minY = y;
                                if (y > maxY) maxY = y;
                            }

                        if (maxX < 0) throw new InvalidOperationException(SVCLoc.T("全画素が透明です", "All pixels are transparent"));
                        // バイリニア用に 1px 余白
                        minX = Math.Max(0, minX - 1);
                        minY = Math.Max(0, minY - 1);
                        maxX = Math.Min(W - 1, maxX + 1);
                        maxY = Math.Min(H - 1, maxY + 1);
                        crop = new RectInt(minX, minY, maxX - minX + 1, maxY - minY + 1);
                    }

                    // 幅・高さを 4 の倍数に広げる (PC 向けの BC7 などブロック圧縮のため)
                    crop = AlignTo4(crop, W, H);
                }

                RectInt indexRect = crop;

                // ---------------------------------------------------------- 作業用の画像 (切り取った範囲)
                // 以後は crop = (0, 0, W, H) の画像として扱う。元画像の座標との対応は o2w / wOrig で持つ
                int cwW = crop.width, chW = crop.height;
                {
                    var work = new Color32[K][];
                    for (int k = 0; k < K; k++)
                    {
                        work[k] = new Color32[cwW * chW];
                        for (int y = 0; y < chW; y++)
                        {
                            int sy = y + crop.y;
                            if (sy < 0 || sy >= H) continue;
                            for (int x = 0; x < cwW; x++)
                            {
                                int sx = x + crop.x;
                                if (sx < 0 || sx >= W) continue;
                                work[k][y * cwW + x] = src[k][sy * W + sx];
                            }
                        }
                    }

                    src = work;
                }

                // ---------------------------------------------------------- 縮小したときの元の解像度 (拡大記録のブロックで細かさを取り戻す)
                if (detail != null && (bi != null || !settings.magnifyComplexAreas)) detail = null; // 拡大記録をしないなら使わない
                if (detail != null)
                {
                    detail.sx = Whi / (double)Ws;
                    detail.sy = Hhi / (double)Hs;
                    detail.offX = Enumerable.Range(0, K).Select(k => crop.x - (alignOx?[k] ?? 0)).ToArray();
                    detail.offY = Enumerable.Range(0, K).Select(k => crop.y - (alignOy?[k] ?? 0)).ToArray();
                    if (MeasuredRefine.Current != null) MeasuredRefine.Current.detailLoss = detail.Loss(cwW, chW);
                }

                // ---------------------------------------------------------- 画像の最適加工 (ノイズ・ディザを均し、ほぼ同じ色をそろえる)
                byte[][] processedPng = null;
                void MakeProcessedPng()
                {
                    // 区画のマップで見比べる用: 元画像の大きさに戻したもの
                    processedPng = new byte[K][];
                    for (int k = 0; k < K; k++)
                    {
                        var full = ds < 1f ? new Color32[W * H] : (Color32[])TextureUtil.ReadSourcePixels(sources[k], out _, out _).Clone();
                        for (int y = 0; y < chW; y++)
                            for (int x = 0; x < cwW; x++)
                            {
                                int sx = x + crop.x, sy = y + crop.y;
                                if (sx >= 0 && sy >= 0 && sx < W && sy < H) full[sy * W + sx] = src[k][y * cwW + x];
                            }

                        processedPng[k] = TextureUtil.EncodePng(full, W, H);
                    }
                }

                if (settings.optimizeImage > 0 && bi == null)
                {
                    Progress(SVCLoc.T("画像を最適加工中", "Optimizing images"), 0.02f);
                    src = OptimizeImages(src, cwW, chW, Mathf.Clamp(settings.optimizeImage, 0, 100) / 100f, settings.reuseBlocks && settings.meshType != SVCMeshType.FullRect);
                    {
                        RemoveStrayPixels(src, cwW, chW, Mathf.Clamp(settings.optimizeImage, 0, 100) / 100f, out int strayMix, out int strayRare);
                        log.AppendLine(SVCLoc.T($"  最適加工: 3 色の混合点 {strayMix}・珍しい色の点 {strayRare} 画素を、まわりの色で塗った", $"  optimization: filled {strayMix} three-color mix points and {strayRare} rare-color dots with surrounding colors"));
                    }

                    int flatPx = SmoothFlatNoise(src, cwW, chW, Mathf.Clamp(settings.optimizeImage, 0, 100) / 100f);
                    log.AppendLine(SVCLoc.T($"  最適加工: わずかなノイズを均した画素 {flatPx}", $"  optimization: smoothed faint noise in {flatPx} pixels"));
                    MakeProcessedPng();
                    Lap("optimize images");
                }

                // 輪郭 (Physics Shape 用) は切り取った範囲の座標で作る
                byte[] outlineAlpha = bi != null ? null : UnionAlpha(src, new RectInt(0, 0, cwW, chW), cwW);

                // ---------------------------------------------------------- ダイシング
                // 作業用の画像をブロックに分け、どれかの色違いで不透明な画素があるブロックだけを、上下左右 1px の
                // のりしろ付きでアトラスに詰める。のりしろはバイリニアでとなりのブロックの色を拾わないため
                // 詰めないときも、透明な所をなるべく描かないよう、帯ごとの区間でメッシュを作る (画像はそのまま)
                DiceLayout dice;
                int[] meshRects;
                string mirrorNote = null, gridNote = null;
                if (bi != null)
                {
                    dice = DiceLayout.FromData(bi.data);
                    meshRects = bi.data.meshRects;
                }
                else
                {
                    // 線対称利用: 縦・横の対称線を探す。画素の境目にある対称線なら、ブロックの境目を対称線に合わせる
                    // (反対側のブロックを反転して共有しやすくなる)。見つからない向きは境目の位置を総当たりで決める
                    int fixX = -1, fixY = -1; // 対称線 (作業用の画像の画素 i の相手 = fix − i。-1 = なし)
                    // 共有するなら、対称線を自動で探す (縮小した画像での粗い比較から詰めるので速い)
                    if (settings.reuseBlocks && settings.diceBlockSize >= 0 && settings.meshType != SVCMeshType.FullRect)
                    {
                        Progress(SVCLoc.T("対称線を探しています", "Finding mirror lines"), 0.03f);
                        var notes = new List<string>();
                        foreach (bool vert in new[] { true, false })
                        {
                            var m = MirrorDetector.DetectAxis(src, cwW, chW, vert);

                            string where = vert ? SVCLoc.T($"縦 x = {m.Line + crop.x:0.#}", $"vertical x = {m.Line + crop.x:0.#}")
                                : SVCLoc.T($"横 y = {m.Line + crop.y:0.#}", $"horizontal y = {m.Line + crop.y:0.#}");
                            if (m.score < MinMirrorScore)
                            {
                                notes.Add(SVCLoc.T($"{where} は対称でない (一致度 {m.score:P1})", $"{where} not symmetric ({m.score:P1})"));
                                continue;
                            }

                            if (vert) fixX = m.sum;
                            else fixY = m.sum;
                            string center = m.sum % 2 == 0 ? SVCLoc.T(" (画素の中央)", " (through pixel centers)") : "";
                            notes.Add(SVCLoc.T($"{where}{center} で対称 (一致度 {m.score:P1})", $"symmetric about {where}{center} ({m.score:P1})"));
                        }

                        mirrorNote = string.Join(SVCLoc.T("、", ", "), notes);
                        log.AppendLine("  mirror: " + mirrorNote);

                        // 差分以外を完全に反転: 反対側と違う塊とそのまわり以外は、後の側を最初の側の反転そのものにする (共有しやすくなる)
                        if (settings.mirrorFlipExceptDiff && settings.mirrorDeltaE > 0 && (fixX >= 0 || fixY >= 0))
                        {
                            int flipped = 0;
                            if (fixX >= 0) flipped += FlipExceptDiff(src, cwW, chW, fixX, false, settings.mirrorDeltaE, settings.mirrorBlendWidth);
                            if (fixY >= 0) flipped += FlipExceptDiff(src, cwW, chW, fixY, true, settings.mirrorDeltaE, settings.mirrorBlendWidth);
                            log.AppendLine(SVCLoc.T($"  mirror: 差分以外を反転 ({flipped} 画素)", $"  mirror: flipped all but differences ({flipped} px)"));
                            if (flipped > 0) MakeProcessedPng();
                        }
                    }

                    // 色違いごとのブロック: 作業用の画像で「その色違いだけ絵が違う」画素を探す
                    bool[][] variantDiff = null;
                    float[][] variantResidual = null;
                    if (!plain && K >= 2 && K <= DiceLayout.MaxVariantBlocks &&
                        settings.meshType != SVCMeshType.FullRect && settings.diceBlockSize >= 0)
                    {
                        Progress(SVCLoc.T("色違いごとに違う所を検出中", "Detecting per-variant blocks"), 0.03f);
                        int wn = cwW * chW;
                        var wxf = new float[wn * K * 4];
                        var wop = new List<int>();
                        for (int p = 0; p < wn; p++)
                        {
                            bool any = false;
                            for (int k = 0; k < K; k++)
                            {
                                var c = src[k][p];
                                float a = c.a / 255f;
                                int o = (p * K + k) * 4;
                                wxf[o] = c.r / 255f * a;
                                wxf[o + 1] = c.g / 255f * a;
                                wxf[o + 2] = c.b / 255f * a;
                                wxf[o + 3] = a;
                                any |= c.a > 0;
                            }

                            if (any) wop.Add(p);
                        }

                        string vkey = BuildCache.Key("vdiff", BuildCache.Hash(wxf), cwW, chW, K, settings.differenceThreshold,
                            settings.differenceMinPixels, settings.differenceDilate, settings.seed, settings.useGpu);
                        if (!BuildCache.TryGet(vkey, out variantDiff) || !BuildCache.TryGet(vkey + "r", out variantResidual))
                        {
                            variantDiff = DifferenceDetector.Detect(wxf, cwW, chW, K, wop, settings.differenceThreshold,
                                settings.differenceMinPixels, settings.differenceDilate, settings.seed, out variantResidual, settings.useGpu);
                            BuildCache.Put(vkey, variantDiff, (long)K * wn);
                            BuildCache.Put(vkey + "r", variantResidual, (long)K * wn * 4);
                        }
                    }

                    ChooseLayout(src, cwW, chW, settings, log, out dice, out meshRects, fixX, fixY, variantDiff, variantResidual, out gridNote);
                    // 画像の最適加工 (仕上げ): ぎりぎり縮小記録・共有できなかったブロックを描き直して、並べ方を決め直す
                    if (settings.optimizeImage > 0 && bi == null && dice != null)
                    {
                        int fixedN = DiceLayout.TouchUp(src, cwW, chW, dice, fixX, fixY, Mathf.Clamp(settings.optimizeImage, 0, 100) / 100f,
                            settings.shrinkSimpleAreas ? settings.shrinkDeltaE : -1f, settings.reuseBlocks ? settings.ReuseTolRms : 0f,
                            SVCFormats.Block(settings.indexBlock), variantDiff, out int fixShrink, out int fixShare, out int fixSpot);
                        log.AppendLine(SVCLoc.T($"  layout: 最適加工の仕上げ (縮小記録 {fixShrink}・共有 {fixShare} ブロックを描き直し、共有の点 {fixSpot} 画素を中間色に)", $"  layout: optimization touch-up (redrew {fixShrink} blocks for shrinking, {fixShare} for sharing, softened {fixSpot} shared spot pixels)"));
                        if (fixedN > 0)
                        {
                            ChooseLayout(src, cwW, chW, settings, log, out dice, out meshRects, fixX, fixY, variantDiff, variantResidual, out gridNote);
                            MakeProcessedPng();
                        }
                    }
                    if (mirrorNote != null && gridNote != null) mirrorNote += SVCLoc.T("。", ". ") + gridNote;
                }

                if (s_layoutOnly)
                {
                    // ビルド前の予測: 区画のマップに要るものだけ
                    var pd = new SvcSetData
                    {
                        variantNames = variantNames.ToArray(),
                        sourcePaths = sourcePaths.ToArray(),
                        settings = settings,
                        report = new SpriteVariantReport { sourceWidth = W0, sourceHeight = H0, indexRect = indexRect },
                        builderVersion = BuilderVersion,
                        isPreview = true,
                    };
                    dice?.WriteTo(pd);
                    pd.meshRects = meshRects;
                    pd.processedPng = processedPng; // 区画のマップの「加工後」を作り直すときにも使う
                    logText = log.ToString();
                    return pd;
                }

                int canvasW = cwW, canvasH = chW;
                var wOrigX = new int[canvasW * canvasH];
                var wOrigY = new int[canvasW * canvasH];
                if (dice != null)
                {
                    if (settings.optimizeImage > 0 && bi == null && dice.Reused > 0)
                    {
                        // 画像の最適加工: 共有先の境目を、同じ面のとなりの画素へなじませる (つなぎ目をなじませる の代わり)
                        int seamPx = dice.HarmonizeShareSeams(src, cwW, chW, Mathf.Clamp(settings.optimizeImage, 0, 100) / 100f);
                        log.AppendLine(SVCLoc.T($"  layout: 最適加工 (共有先の境目 {seamPx} 画素をなじませた)", $"  layout: optimization (blended {seamPx} pixels at shared-block seams)"));
                        if (seamPx > 0) MakeProcessedPng();
                    }
                    else if (settings.mirrorBlendWidth > 0 && dice.Reused > 0)
                        // つなぎ目をなじませる (塊のまわりのなじませ幅で): 「面に沿ってなじませる」なら線・色の境目を越えない
                        src = settings.featherAlongSurfaces ? dice.FeatherShareSeamsAlongSurfaces(src, cwW, chW, settings.mirrorBlendWidth)
                            : dice.FeatherShareSeams(src, cwW, chW, settings.mirrorBlendWidth);
                    dice.PointMagnify = settings.filterMode == SVCFilter.Point;
                    dice.Detail = detail;
                    src = dice.ToAtlas(src, cwW, chW, settings.seamBlend);

                    canvasW = dice.atlasWidth;
                    canvasH = dice.atlasHeight;
                    wOrigX = new int[canvasW * canvasH];
                    wOrigY = new int[canvasW * canvasH];
                    for (int p = 0; p < canvasW * canvasH; p++)
                    {
                        dice.AtlasToWork(p % canvasW, p / canvasW, out int wx, out int wy);
                        wOrigX[p] = wx + crop.x;
                        wOrigY[p] = wy + crop.y;
                    }

                    log.AppendLine($"  dicing: {dice.Count} pieces, band {dice.block}px -> {canvasW}x{canvasH} (was {cwW}x{chW})");
                }
                else
                {
                    for (int p = 0; p < canvasW * canvasH; p++)
                    {
                        wOrigX[p] = p % canvasW + crop.x;
                        wOrigY[p] = p / canvasW + crop.y;
                    }
                }

                // 元画像の画素の中心 → インデックス画像の連続座標 (x, y の組。x < 0 = 描かれない)。
                // 縮小した区間ではテクセルの間に来るので、画質はシェーダーと同じバイリニアで測る
                var o2a = new float[W0 * H0 * 2];
                for (int i = 0; i < o2a.Length; i++) o2a[i] = -1;
                // 色違いごとのブロックがあれば、色違いごとに別の表
                float[][] o2aV = null;
                if (dice != null)
                {
                    void FillPos(float[] dst, int variant)
                    {
                        for (int oy = 0; oy < H0; oy++)
                            for (int ox = 0; ox < W0; ox++)
                            {
                                int wx = ox - crop.x, wy = oy - crop.y;
                                if (wx < 0 || wy < 0 || wx >= cwW || wy >= chW) continue;
                                if (dice.WorkToAtlasPos(wx, wy, out var ap, variant))
                                {
                                    dst[(oy * W0 + ox) * 2] = ap.x;
                                    dst[(oy * W0 + ox) * 2 + 1] = ap.y;
                                }
                            }
                    }

                    FillPos(o2a, 0);

                    if (dice.HasMasks)
                    {
                        o2aV = new float[K][];
                        for (int k = 0; k < K; k++)
                        {
                            o2aV[k] = Enumerable.Repeat(-1f, W0 * H0 * 2).ToArray();
                            FillPos(o2aV[k], k);
                        }
                    }
                }
                else
                {
                    for (int p = 0; p < canvasW * canvasH; p++)
                    {
                        int ox = wOrigX[p], oy = wOrigY[p];
                        if (ox < 0 || oy < 0 || ox >= W0 || oy >= H0) continue;
                        o2a[(oy * W0 + ox) * 2] = p % canvasW + 0.5f;
                        o2a[(oy * W0 + ox) * 2 + 1] = p / canvasW + 0.5f;
                    }
                }

                W = canvasW;
                H = canvasH;
                crop = new RectInt(0, 0, W, H);
                int cw = W, ch = H, N = cw * ch;

                // ダイシング: アトラスで隣り合っていても、別の区間 (や使わない場所) の画素は元の絵では隣ではない。
                // なめらかにする処理・境目の学習では、同じ区間の画素どうしだけを隣とみなす
                int[] piece = null;
                if (dice != null)
                {
                    piece = new int[N];
                    for (int p = 0; p < N; p++) piece[p] = dice.PieceAt(p % cw, p / cw);
                }

                bool Neighbors(int p, int q) => piece == null || (piece[p] >= 0 && piece[p] == piece[q]);

                // パレットの段の数 (= 色違いの数)
                int KR = src.Length, DR = 4 * KR;
                float[] care = null;
                if (dice != null && dice.HasMasks)
                {
                    // 色違いごとのブロック: その区間を描かない色違いの画素は気にしなくてよい
                    care = new float[N * KR];
                    for (int p = 0; p < N; p++)
                    {
                        int r = piece[p];
                        int m = r >= 0 ? dice.MaskOf(r) : 0;
                        for (int k = 0; k < KR; k++) care[p * KR + k] = DiceLayout.InMask(m, k) ? 1f : 0f;
                    }
                }

                // ---------------------------------------------------------- features
                var X = new float[N * DR];
                var opaque = new List<int>(N);
                bool anyTransparent = false;
                for (int y = 0; y < ch; y++)
                    for (int x = 0; x < cw; x++)
                    {
                        int p = y * cw + x;
                        int si = (y + crop.y) * W + (x + crop.x);
                        bool any = false;
                        for (int k = 0; k < KR; k++)
                        {
                            var c = src[k][si];
                            float a = c.a / 255f;
                            int o = p * DR + k * 4;
                            X[o] = c.r / 255f * a;
                            X[o + 1] = c.g / 255f * a;
                            X[o + 2] = c.b / 255f * a;
                            X[o + 3] = a;
                            any |= c.a > 0;
                        }

                        if (any) opaque.Add(p);
                        else anyTransparent = true;
                    }

                Lap("read + features");
                float[] gw = null;
                // 色違いごとのブロック: 描かない色違いは学習から除く
                if (care != null)
                {
                    gw ??= Enumerable.Repeat(1f, N * KR).ToArray();
                    for (int p = 0; p < N; p++)
                    {
                        float sum = 0;
                        for (int k = 0; k < KR; k++)
                        {
                            gw[p * KR + k] *= care[p * KR + k];
                            sum += gw[p * KR + k];
                        }

                        if (sum == 0)
                            for (int k = 0; k < KR; k++) gw[p * KR + k] = 1e-3f;
                    }
                }

                var ifmt = bi != null ? bi.data.indexBlock : settings.indexBlock;
                Color32[] CompressIdx(Color32[] px, out string e) => SVCFormats.CompressIndex(px, cw, ch, ifmt, settings.compressionQuality, out e, out _);

                Color32[] indexF, decodedF, paletteF;
                bool usedDecodedF;
                if (bi != null)
                {
                    // 追加の色違い: インデックスはベースのものをそのまま使い、パレットだけ作る
                    indexF = null;
                    decodedF = bi.decoded;
                    usedDecodedF = true;
                    paletteF = AddOnPalettes(bi, X, DR, KR, cw, ch, settings);
                    Lap("add-on palettes");
                }
                else if (plain)
                {
                    // パレットを使わない: 元画像の色をそのままインデックスとして圧縮する
                    indexF = (Color32[])src[0].Clone();
                    decodedF = CompressIdx(indexF, out _);
                    usedDecodedF = decodedF != null;
                    decodedF ??= indexF;
                    paletteF = null;
                    Lap("plain index");
                }
                else
                {
                // ---------------------------------------------------------- SOM
                var rng = new System.Random(settings.seed);
                int S = Math.Min(opaque.Count, Math.Max(1000, settings.somSamples));
                // 部分 Fisher-Yates で無作為抽出
                var pool = opaque.ToArray();
                for (int i = 0; i < S; i++)
                {
                    int j = rng.Next(i, pool.Length);
                    (pool[i], pool[j]) = (pool[j], pool[i]);
                }

                int Z = anyTransparent ? Math.Max(1, Math.Min(2000, S / 20)) : 0;
                // 境目の中間色 (隣り合う 2 画素の平均) も学習させると、ASTC で座標が中途半端になったときに
                // 無関係な色ではなく「混ざった色」が出やすくなる
                var blendPairs = new List<(int p, int q)>();
                if (settings.somBlendSamples > 0)
                {
                    for (int y = 0; y < ch; y++)
                        for (int x = 0; x < cw; x++)
                        {
                            int p = y * cw + x;
                            for (int dir = 0; dir < 2; dir++)
                            {
                                int qx = x + (dir == 0 ? 2 : 0), qy = y + (dir == 1 ? 2 : 0);
                                if (qx >= cw || qy >= ch) continue;
                                int q = qy * cw + qx;
                                if (!Neighbors(p, q)) continue;
                                float m = 0;
                                for (int c = 0; c < DR; c++) m = Math.Max(m, Math.Abs(X[p * DR + c] - X[q * DR + c]));
                                if (m > 0.3f) blendPairs.Add((p, q));
                            }
                        }

                    for (int i = blendPairs.Count - 1; i > 0; i--)
                    {
                        int j = rng.Next(i + 1);
                        (blendPairs[i], blendPairs[j]) = (blendPairs[j], blendPairs[i]);
                    }

                    int maxB = (int)(S * settings.somBlendSamples);
                    if (blendPairs.Count > maxB) blendPairs.RemoveRange(maxB, blendPairs.Count - maxB);
                }

                int Bn = blendPairs.Count;
                var train = new float[(S + Bn + Z) * DR];
                for (int i = 0; i < S; i++) Array.Copy(X, pool[i] * DR, train, i * DR, DR);
                for (int i = 0; i < Bn; i++)
                    for (int c = 0; c < DR; c++)
                        train[(S + i) * DR + c] = 0.5f * (X[blendPairs[i].p * DR + c] + X[blendPairs[i].q * DR + c]);
                float[] trainW = null;
                if (gw != null || settings.somContrastWeight > 0)
                {
                    trainW = new float[(S + Bn + Z) * KR];
                    for (int i = 0; i < trainW.Length; i++) trainW[i] = 1f;
                    if (gw != null)
                    {
                        for (int i = 0; i < S; i++) Array.Copy(gw, pool[i] * KR, trainW, i * KR, KR);
                        for (int i = 0; i < Bn; i++)
                            for (int k = 0; k < KR; k++)
                                trainW[(S + i) * KR + k] = Math.Min(gw[blendPairs[i].p * KR + k], gw[blendPairs[i].q * KR + k]);
                    }

                    if (settings.somContrastWeight > 0)
                    {
                        // 色違いで明暗が大きく違う境目の画素ほど重く学習する (パレット上で場所を広く取る)
                        for (int i = 0; i < S; i++)
                        {
                            int p = pool[i], x = p % cw, y = p / cw;
                            float lmin = 1, lmax = 0;
                            int KC = KR;
                            for (int k = 0; k < KC; k++)
                            {
                                float l = Luma(X, p * DR + k * 4);
                                lmin = Math.Min(lmin, l); lmax = Math.Max(lmax, l);
                            }

                            float edge = 0;
                            for (int dir = 0; dir < 4; dir++)
                            {
                                int qx = x + (dir == 0 ? 1 : dir == 1 ? -1 : 0), qy = y + (dir == 2 ? 1 : dir == 3 ? -1 : 0);
                                if (qx < 0 || qy < 0 || qx >= cw || qy >= ch) continue;
                                int q = qy * cw + qx;
                                if (!Neighbors(p, q)) continue;
                                for (int c = 0; c < KC * 4; c++) edge = Math.Max(edge, Math.Abs(X[p * DR + c] - X[q * DR + c]));
                            }

                            float wmul = 1 + settings.somContrastWeight * edge * (lmax - lmin);
                            for (int k = 0; k < KR; k++) trainW[i * KR + k] *= wmul;
                        }
                    }
                }

                string skey = BuildCache.Key("som", BuildCache.Hash(train), BuildCache.Hash(trainW), G, DR, KR,
                    settings.somIterations, settings.somFinalSigma, settings.useGpu);
                SomEmbedding som;
                if (BuildCache.TryGet(skey, out float[] cachedNodes))
                {
                    som = new SomEmbedding(G, DR) { Groups = KR };
                    Array.Copy(cachedNodes, som.Nodes, cachedNodes.Length);
                }
                else
                {
                    som = SomEmbedding.Train(train, S + Bn + Z, DR, G, settings.somIterations, settings.somFinalSigma,
                        t => Progress(SVCLoc.T("色の並べ方を学習中 (SOM)", "Training color layout (SOM)"), 0.05f + 0.25f * t), trainW, KR, settings.useGpu);
                    BuildCache.Put(skey, (float[])som.Nodes.Clone(), som.Nodes.Length * 4L);
                }
                Lap("SOM");

                // ---------------------------------------------------------- projection (重複画素はまとめる)
                Progress(SVCLoc.T("画素を配置中", "Projecting pixels"), 0.32f);
                // 画素の配置となめらかにする処理 (同じ入力なら前回の結果を使う)
                float[] ProjectAndSmooth(SomEmbedding e)
                {
                    string pkey = BuildCache.Key("proj", BuildCache.Hash(e.Nodes), BuildCache.Hash(X), BuildCache.Hash(gw), BuildCache.Hash(piece), cw, ch,
                        settings.smoothness, settings.smoothIterations, settings.useGpu);
                    if (BuildCache.TryGet(pkey, out float[] cachedUv)) return (float[])cachedUv.Clone();
                    var r = ProjectUnique(e, X, N, DR, src, crop, W, gw, settings.useGpu);
                    e.Smooth(X, cw, ch, r, settings.smoothness, settings.smoothIterations,
                        t => Progress(SVCLoc.T("マップならし中", "Smoothing index"), 0.45f + 0.2f * t), gw, piece);
                    BuildCache.Put(pkey, (float[])r.Clone(), r.Length * 4L);
                    return r;
                }

                var uv = ProjectAndSmooth(som);
                Lap("project + smooth");

                // ---------------------------------------------------------- index image -> compress -> decode
                // ASTC はブロックごとに独立して圧縮される。少しずつ違う入力 (丸め方・ずれの打ち消し・ディザ・
                // ブロック内の展開済み座標への寄せ) をいくつか圧縮し、ブロックごとに「展開後の色が元画像に
                // 一番近い」ものを選んで組み合わせる。通常の 1 回圧縮より悪くなることはない
                Progress(SVCLoc.T("インデックスを圧縮中", "Compressing index"), 0.68f);
                float toByte = 255f / (G - 1);
                float toGrid = (G - 1) / 255f;
                // パレットを読む位置を丸めるなら、誤差もシェーダーと同じく丸めた位置で測る
                bool snap = settings.snapPaletteCoords;
                float Gr(byte c) => Quality.ToGrid(c, G, snap);
                // 丸めるなら、狙う座標もマスの中心にする
                if (snap)
                    for (int i = 0; i < uv.Length; i++) uv[i] = Mathf.Round(uv[i]);
                // 圧縮のブロックの格子
                var blocks = new List<RectInt>();
                {
                    int bs = SVCFormats.Block(ifmt);
                    for (int by = 0; by < ch; by += bs)
                        for (int bx = 0; bx < cw; bx += bs)
                            blocks.Add(new RectInt(bx, by, Math.Min(bs, cw - bx), Math.Min(bs, ch - by)));
                }
                Color32[] index = null, decoded = null;
                float[] inBest = null;
                double[] bestE = null;
                string err = null;
                // 誤差を測る「パレット」。最初は SOM、パレットを計算したあとはそのパレット
                SomEmbedding evalSom = som;
                float[] target = uv;
                var wins = new List<int>();
                int mismatch = 0;

                Color32[] Quantize(float[] f)
                {
                    var idx = new Color32[N];
                    for (int p = 0; p < N; p++)
                    {
                        byte u8 = (byte)Mathf.Clamp(Mathf.RoundToInt(f[p * 2] * toByte), 0, 255);
                        byte v8 = (byte)Mathf.Clamp(Mathf.RoundToInt(f[p * 2 + 1] * toByte), 0, 255);
                        idx[p] = new Color32(u8, u8, u8, v8);
                    }

                    return idx;
                }

                double[] BlockErrors(Color32[] dec)
                {
                    var be = new double[blocks.Count];
                    System.Threading.Tasks.Parallel.For(0, blocks.Count, b =>
                    {
                        var r = blocks[b];
                        double e = 0;
                        for (int y = r.yMin; y < r.yMax; y++)
                            for (int x = r.xMin; x < r.xMax; x++)
                            {
                                int p = y * cw + x;
                                e += evalSom.Error(Gr(dec[p].r), Gr(dec[p].a), X, p * DR, gw, p);
                            }

                        be[b] = e;
                    });
                    return be;
                }

                // 入力を 1 つ試し、良くなったブロックだけ採用する
                int TryInput(float[] inF)
                {
                    for (int i = 0; i < N * 2; i++) inF[i] = Mathf.Clamp(inF[i], 0, G - 1);
                    var idx = Quantize(inF);
                    var dec = CompressIdx(idx, out _);
                    if (dec == null) return 0;
                    var be = BlockErrors(dec);
                    int won = 0;
                    for (int b = 0; b < be.Length; b++)
                    {
                        if (be[b] >= bestE[b] * 0.999) continue;
                        bestE[b] = be[b];
                        won++;
                        var r = blocks[b];
                        for (int y = r.yMin; y < r.yMax; y++)
                            for (int x = r.xMin; x < r.xMax; x++)
                            {
                                int p = y * cw + x;
                                index[p] = idx[p];
                                decoded[p] = dec[p];
                                inBest[p * 2] = inF[p * 2];
                                inBest[p * 2 + 1] = inF[p * 2 + 1];
                            }
                    }

                    wins.Add(won);
                    return won;
                }

                // ブロック内の展開済み座標 (= ASTC が表せる座標) のうち、色が一番近いものへ各画素を寄せる。
                // 色違いで明暗が大きく違う境目では、中途半端な座標が別の色を拾ってノイズになるのを防ぐ
                float[] Snap(Color32[] dec, float[] cur)
                {
                    var outF = (float[])cur.Clone();
                    System.Threading.Tasks.Parallel.For(0, blocks.Count, b =>
                    {
                        var r = blocks[b];
                        var cand = new List<(float u, float v)>();
                        var seen = new HashSet<int>();
                        for (int y = r.yMin; y < r.yMax; y++)
                            for (int x = r.xMin; x < r.xMax; x++)
                            {
                                var c = dec[y * cw + x];
                                if (seen.Add(c.r | (c.a << 8))) cand.Add((Gr(c.r), Gr(c.a)));
                            }

                        for (int y = r.yMin; y < r.yMax; y++)
                            for (int x = r.xMin; x < r.xMax; x++)
                            {
                                int p = y * cw + x;
                                float be = evalSom.Error(Gr(dec[p].r), Gr(dec[p].a), X, p * DR, gw, p);
                                foreach (var c in cand)
                                {
                                    float e = evalSom.Error(c.u, c.v, X, p * DR, gw, p);
                                    if (e < be * 0.98f)
                                    {
                                        be = e;
                                        outF[p * 2] = c.u;
                                        outF[p * 2 + 1] = c.v;
                                    }
                                }
                            }
                    });
                    return outF;
                }

                void Search(int rounds, bool fresh)
                {
                    if (fresh)
                    {
                        inBest = (float[])target.Clone();
                        index = Quantize(inBest);
                        decoded = CompressIdx(index, out err);
                        if (decoded == null) return;
                        bestE = BlockErrors(decoded);
                    }
                    else
                    {
                        bestE = BlockErrors(decoded);
                        TryInput((float[])target.Clone());
                    }

                    float h = 0.5f * toGrid; // 8bit の半段
                    var blur = new float[N * 2];
                    for (int y = 0; y < ch; y++)
                        for (int x = 0; x < cw; x++)
                            for (int c = 0; c < 2; c++)
                            {
                                float sum = 0; int n = 0;
                                for (int dy = -1; dy <= 1; dy++)
                                    for (int dx = -1; dx <= 1; dx++)
                                    {
                                        int qx = x + dx, qy = y + dy;
                                        if (qx < 0 || qy < 0 || qx >= cw || qy >= ch) continue;
                                        sum += target[(qy * cw + qx) * 2 + c]; n++;
                                    }
                                blur[(y * cw + x) * 2 + c] = sum / n;
                            }

                    float Dith(int p, int phase) => ((Bayer4[(((p / cw) + phase) & 3) * 4 + ((p % cw + phase * 3) & 3)] + 0.5f) / 16f - 0.5f) * 2 * toGrid;
                    for (int round = 0; round < rounds; round++)
                    {
                        var cur = (float[])inBest.Clone();
                        var curDec = (Color32[])decoded.Clone();
                        float Res(int i) => target[i] - ((i & 1) == 0 ? curDec[i >> 1].r : curDec[i >> 1].a) * toGrid;
                        var cands = new List<Func<int, float>>
                        {
                            i => cur[i] + 0.5f * Res(i),
                            i => cur[i] + Res(i),
                            i => cur[i] + 0.25f * Res(i),
                            i => cur[i] + ((i & 1) == 0 ? h : 0),
                            i => cur[i] - ((i & 1) == 0 ? h : 0),
                            i => cur[i] + ((i & 1) == 1 ? h : 0),
                            i => cur[i] - ((i & 1) == 1 ? h : 0),
                            i => cur[i] + Dith(i >> 1, (i & 1) * 2 + round),
                        };
                        if (round == 0 && fresh)
                        {
                            cands.Add(i => 0.5f * (target[i] + blur[i]));
                            cands.Add(i => blur[i]);
                        }

                        for (int ci = 0; ci < cands.Count; ci++)
                        {
                            var f = cands[ci];
                            var inF = new float[N * 2];
                            for (int i = 0; i < N * 2; i++) inF[i] = f(i);
                            TryInput(inF);
                        }

                        TryInput(Snap(curDec, cur));
                        Progress(SVCLoc.T("インデックスを圧縮中", "Compressing index"), 0.68f + 0.06f * (round + 1f) / rounds);
                    }
                }

                Color32[] SolvePalettes()
                {
                    string key = BuildCache.Key("pal", BuildCache.Hash(decoded), BuildCache.Hash(X), BuildCache.Hash(gw),
                        BuildCache.Hash(evalSom.Nodes), G, KR, settings.paletteSmoothness);
                    if (BuildCache.TryGet(key, out Color32[] cachedPal)) return (Color32[])cachedPal.Clone();
                    var result = SolvePalettesCore();
                    BuildCache.Put(key, (Color32[])result.Clone(), result.Length * 4L);
                    return result;
                }

                Color32[] SolvePalettesCore()
                {
                    var uvDec = new float[N * 2];
                    for (int p = 0; p < N; p++)
                    {
                        uvDec[p * 2] = Gr(decoded[p].r);
                        uvDec[p * 2 + 1] = Gr(decoded[p].a);
                    }

                    var px = new Color32[G * G * KR];
                    var xk = new float[N * 4];
                    var wk = new float[N];
                    var initK = new float[G * G * 4];
                    for (int k = 0; k < KR; k++)
                    {
                        for (int p = 0; p < N; p++)
                        {
                            Array.Copy(X, p * DR + k * 4, xk, p * 4, 4);
                            wk[p] = gw == null ? 1f : gw[p * KR + k] + 1e-6f;
                        }

                        for (int i = 0; i < G * G; i++) Array.Copy(evalSom.Nodes, i * DR + k * 4, initK, i * 4, 4);
                        var pal = PaletteSolver.Solve(xk, N, 4, uvDec, G, initK, settings.paletteSmoothness, wk);
                        for (int i = 0; i < G * G; i++)
                            px[k * G * G + i] = new Color32(ToByte(pal[i * 4]), ToByte(pal[i * 4 + 1]),
                                ToByte(pal[i * 4 + 2]), ToByte(pal[i * 4 + 3]));
                    }

                    return px;
                }

                SomEmbedding PaletteAsSom(Color32[] px)
                {
                    var e = new SomEmbedding(G, DR) { Groups = KR };
                    for (int k = 0; k < KR; k++)
                        for (int i = 0; i < G * G; i++)
                        {
                            var c = px[k * G * G + i];
                            int o = i * DR + k * 4;
                            e.Nodes[o] = c.r / 255f; e.Nodes[o + 1] = c.g / 255f; e.Nodes[o + 2] = c.b / 255f; e.Nodes[o + 3] = c.a / 255f;
                        }

                    return e;
                }

                Search(3, true);
                if (decoded == null)
                {
                    Debug.LogWarning("[SpriteVariantCompressor] ASTC の展開結果を取得できなかったため、圧縮前の座標でパレットを推定します: " + err);
                    decoded = index;
                }

                double e0 = BlockErrors(decoded).Sum();
                Lap("compress index");
                Progress(SVCLoc.T("パレットを計算中", "Solving palettes"), 0.75f);
                var palettePx = SolvePalettes();
                // パレット ⇔ インデックスを交互に見直す: できたパレットで画素を置き直し、そのパレットで
                // 誤差を測ってブロックを選び直し、パレットを計算し直す
                for (int pass = 0; pass < settings.paletteRefinePasses && decoded != index; pass++)
                {
                    evalSom = PaletteAsSom(palettePx);
                    double before = BlockErrors(decoded).Sum();
                    target = ProjectAndSmooth(evalSom);
                    if (snap)
                        for (int i = 0; i < target.Length; i++) target[i] = Mathf.Round(target[i]);
                    Search(2, false);
                    double after = BlockErrors(decoded).Sum();
                    palettePx = SolvePalettes();
                    log.AppendLine($"  refine pass {pass}: error {before:F1} -> {after:F1}");
                }

                // 組み合わせた画像を圧縮し直して、ブロックが独立に圧縮されていることを確かめる
                if (decoded != index)
                {
                    var check = CompressIdx(index, out _);
                    if (check != null)
                    {
                        for (int p = 0; p < N; p++)
                            if (check[p].r != decoded[p].r || check[p].a != decoded[p].a) mismatch++;
                        if (mismatch > 0)
                        {
                            decoded = check;
                            palettePx = SolvePalettes();
                        }
                    }

                    log.AppendLine($"  index block search: first error {e0:F1}, wins [{string.Join(",", wins)}], mismatch {mismatch}");
                }

                bool usedDecoded = decoded != index;
                Lap("palettes");
                    indexF = index;
                    decodedF = decoded;
                    paletteF = palettePx;
                    usedDecodedF = usedDecoded;
                }

                // ---------------------------------------------------------- RDO (LZ4 向け): ASTC のブロックを前の似たブロックのバイト列に置き換える
                byte[] rdoRaw = null;
                int rdoReplaced = 0;
                long lz4Before = 0, lz4After = 0;
                if (bi == null && usedDecodedF && indexF != null)
                {
                    SVCFormats.CompressIndex(indexF, cw, ch, ifmt, settings.compressionQuality, out _, out var raw0);
                    if (raw0 != null)
                    {
                        lz4Before = TextureUtil.Lz4Size(raw0);
                        if (settings.rdoLz4 > 0)
                        {
                            var dec2 = (Color32[])decodedF.Clone();
                            rdoRaw = RdoAstc(raw0, dec2, indexF, cw, ch, SVCFormats.Block(ifmt), settings.rdoLz4 / 100f * 0.03f * 255f, out rdoReplaced);
                            decodedF = dec2;
                            lz4After = TextureUtil.Lz4Size(rdoRaw);
                            log.AppendLine($"  rdo: replaced {rdoReplaced} blocks, lz4 {lz4Before} -> {lz4After}");
                            Lap("rdo");
                        }
                        else lz4After = lz4Before;
                    }
                }

                // 区画は色違いごとの元画像 (位置ズレを補正する前) の範囲を 6 × 6 に分ける (目安と同じ区画で比べる)
                Quality.Grid GridOf(int k) => new Quality.Grid(alignOx != null ? alignOx[k] : 0, alignOy != null ? alignOy[k] : 0, Ws, Hs);
                // 線対称の許容度で共有したブロックは、共有元の画質を流用する (元の画素と比べる代わりに、共有元の元の画素と比べる)
                Color32[] OrigFor(int k)
                {
                    if (dice == null || !dice.HasRegionShares) return orig[k];
                    var o = orig[k];
                    var res = (Color32[])o.Clone();
                    for (int oy = 0; oy < H0; oy++)
                        for (int ox = 0; ox < W0; ox++)
                        {
                            int wx = ox - crop.x, wy = oy - crop.y;
                            if (wx < 0 || wy < 0 || wx >= cwW || wy >= chW) continue;
                            if (!dice.RegionSourceOf(wx, wy, k, out int sx, out int sy)) continue;
                            int ix = sx + crop.x, iy = sy + crop.y;
                            if (ix >= 0 && iy >= 0 && ix < W0 && iy < H0) res[oy * W0 + ox] = o[iy * W0 + ix];
                        }

                    return res;
                }

                // ---------------------------------------------------------- パレットの圧縮。画質の計測・プレビュー・.svcset のパレットの色は、圧縮して展開した色にする
                byte[] paletteRaw = null;
                var palFmt = plain || paletteF == null ? SVCPaletteFormat.Uncompressed : settings.paletteFormat;
                if (!plain && paletteF != null && settings.autoTune && settings.measureQuality && settings.measureBaseline)
                {
                    // 自動調整: パレットの圧縮はインデックスが決まったあとの処理なので、作り直さずに画質だけ測って決める。
                    // 目標 (一番悪い色違いが目安を何 dB 上回るか) と、目立つ点の上限を満たす中で一番粗い形式にする。最初の値 (画像の複雑さから) の近くから調べる
                    Progress(SVCLoc.T("パレットの圧縮を調整中", "Tuning palette compression"), 0.78f);
                    float target = SpriteVariantAutoTuner.TargetMargin(settings.autoTuneBalance);
                    var baseFmt0 = SVCFormats.ToTextureFormat(settings.baselineBlock);
                    var basePs = new float[K0];
                    for (int k = 0; k < K0; k++) basePs[k] = BaselinePsnr(sourcePaths[k], rawSrc[k], Ws, Hs, baseFmt0, settings.compressionQuality, out _, out _);
                    var origs = new Color32[K0][];
                    for (int k = 0; k < K0; k++) origs[k] = OrigFor(k);
                    var evals = new Dictionary<SVCPaletteFormat, (Color32[] pal, byte[] raw, float worst, float spots)>();
                    var srcPal = paletteF;
                    (Color32[] pal, byte[] raw, float worst, float spots)? Eval(SVCPaletteFormat f)
                    {
                        if (evals.TryGetValue(f, out var e)) return e;
                        var pal = SVCFormats.CompressPalette(srcPal, G, KR, f, settings.compressionQuality, out byte[] raw, out _);
                        if (pal == null || (f != SVCPaletteFormat.Uncompressed && raw == null)) return null;
                        var c = new Quality.ReconSource(o2a, cw, ch, decodedF, pal, G) { posByVariant = o2aV, snap = settings.snapPaletteCoords, point = settings.filterMode == SVCFilter.Point };
                        var ps = new float[K0];
                        var sp = new float[K0];
                        System.Threading.Tasks.Parallel.For(0, K0, k => ps[k] = Quality.PsnrReconstruction(origs[k], W0, H0, c, k, GridOf(k), out _, out sp[k]));
                        float worst = float.MaxValue;
                        for (int k = 0; k < K0; k++)
                            if (!float.IsNaN(basePs[k])) worst = Math.Min(worst, ps[k] - basePs[k]);
                        e = (pal, raw, worst == float.MaxValue ? 0f : worst, sp.Max());
                        evals[f] = e;
                        log.AppendLine($"  palette {f}: worst {e.worst:+0.00;-0.00} dB, spots {e.spots:P3}");
                        return e;
                    }

                    var steps = SVCFormats.PaletteFormats; // 無圧縮 → 4x4 → … → 12x12 (粗くなる順)
                    var refE = Eval(SVCPaletteFormat.Uncompressed);
                    if (refE != null)
                    {
                        float spotLim = Math.Max(SpriteVariantAutoTuner.SpotLimit, refE.Value.spots * 1.2f);
                        bool Ok(SVCPaletteFormat f) => Eval(f) is var e && e != null && e.Value.worst >= target && e.Value.spots <= spotLim;
                        int i = Math.Max(0, Array.IndexOf(steps, settings.paletteFormat));
                        if (Ok(steps[i]))
                        {
                            while (i + 1 < steps.Length && Ok(steps[i + 1])) i++;
                        }
                        else
                        {
                            int j = i - 1;
                            while (j >= 1 && !Ok(steps[j])) j--;
                            if (j >= 1) i = j;
                            else if (Ok(steps[0])) i = 0;
                            else
                            {
                                // どれも目標に届かない (インデックスの方が足りない): パレットで払いすぎないよう、
                                // 無圧縮より 0.25 dB 以上は悪くならず、目立つ点も増えない中で一番粗い形式にする (無ければ無圧縮)
                                i = 0;
                                for (int c = steps.Length - 1; c >= 1; c--)
                                    if (Eval(steps[c]) is var ec && ec != null && ec.Value.worst >= refE.Value.worst - 0.25f && ec.Value.spots <= spotLim)
                                    {
                                        i = c;
                                        break;
                                    }
                            }
                        }

                        palFmt = steps[i];
                        var chosen = Eval(palFmt).Value;
                        paletteF = chosen.pal;
                        paletteRaw = palFmt == SVCPaletteFormat.Uncompressed ? null : chosen.raw;
                        settings.paletteFormat = palFmt; // .svcset の設定に、決めた形式を残す
                        log.AppendLine($"  palette compression (auto): {palFmt}");
                    }
                }
                else if (palFmt != SVCPaletteFormat.Uncompressed)
                {
                    var pdec = SVCFormats.CompressPalette(paletteF, G, KR, palFmt, settings.compressionQuality, out paletteRaw, out string perr);
                    if (pdec != null && paletteRaw != null) paletteF = pdec;
                    else
                    {
                        log.AppendLine("  palette compression failed: " + perr);
                        palFmt = SVCPaletteFormat.Uncompressed;
                        paletteRaw = null;
                    }
                }

                Lap("palette compression");

                // ---------------------------------------------------------- report (CPU で再構成して PSNR)
                var report = new SpriteVariantReport
                {
                    sourceWidth = W0,
                    sourceHeight = H0,
                    indexRect = indexRect,
                    indexFormat = bi != null ? SVCLoc.T("ベースと共通 ", "shared with base ") + bi.data.indexBlock : settings.indexBlock.ToString(),
                    indexBytes = bi != null ? 0 : SVCFormats.Bytes(settings.indexBlock, cw, ch),
                    paletteBytes = plain ? 0 : SVCFormats.PaletteBytes(G, KR, palFmt),
                    baselineFormat = settings.baselineBlock.ToString(),
                    // 目安は元画像 (縮小したら縮小する前の大きさ) をそのまま圧縮したもの
                    baselineBytesTotal = K0 * SVCFormats.Bytes(settings.baselineBlock, ds < 0.999f ? Whi : Ws, ds < 0.999f ? Hhi : Hs),
                    downscale = ds,
                    alignSourceWidth = alignOx != null ? Ws : 0,
                    alignSourceHeight = alignOx != null ? Hs : 0,
                    alignOffsets = alignOx?.SelectMany((x, i) => new[] { x, alignOy[i] }).ToArray(),
                    mirror = mirrorNote ?? gridNote ?? "",
                    alignment = alignNote ?? "",
                };

                // 描くときにパレットを 1 回だけ読む所 (2×2 のインデックスが同じ) の割合
                if (paletteF != null && decodedF != null && decodedF.Length >= cw * ch && cw > 1 && ch > 1)
                {
                    long same = 0, all = 0;
                    for (int y = 0; y + 1 < ch; y++)
                        for (int x = 0; x + 1 < cw; x++)
                        {
                            var c00 = decodedF[y * cw + x];
                            var c10 = decodedF[y * cw + x + 1];
                            var c01 = decodedF[(y + 1) * cw + x];
                            var c11 = decodedF[(y + 1) * cw + x + 1];
                            // シェーダーと同じ判定: 丸めるなら丸めた位置が同じか、丸めないなら値が同じか
                            bool snapQ = settings.snapPaletteCoords;
                            float U(byte c) => Quality.ToGrid(c, G, snapQ);
                            bool eq = snapQ
                                ? U(c00.r) == U(c10.r) && U(c00.r) == U(c01.r) && U(c00.r) == U(c11.r) && U(c00.a) == U(c10.a) && U(c00.a) == U(c01.a) && U(c00.a) == U(c11.a)
                                : c00.r == c10.r && c00.r == c01.r && c00.r == c11.r && c00.a == c10.a && c00.a == c01.a && c00.a == c11.a;
                            if (eq)
                            {
                                Quality.Recon(c00, paletteF, G, 0, out _, out _, out _, out float a0, settings.snapPaletteCoords);
                                if (a0 <= 0) continue; // 透明な所は数えない
                            }

                            all++;
                            if (eq) same++;
                        }

                    report.uniformQuads = all > 0 ? same / (float)all : -1;
                }

                float[][] ourCells = null;
                if (settings.measureQuality)
                {
                    Progress(SVCLoc.T("画質を計測中", "Measuring quality"), 0.8f);
                    report.measured = true;
                    report.psnr = new float[K0];
                    ourCells = new float[K0][];
                    var cellsOut = ourCells;
                    report.spotRatio = new float[K0];
                    var ctx = new Quality.ReconSource(o2a, cw, ch, decodedF, paletteF, G)
                    { posByVariant = o2aV, snap = settings.snapPaletteCoords, point = settings.filterMode == SVCFilter.Point };

                    System.Threading.Tasks.Parallel.For(0, K0, k =>
                        report.psnr[k] = Quality.PsnrReconstruction(OrigFor(k), W0, H0, ctx, k, GridOf(k), out cellsOut[k], out report.spotRatio[k]));
                    report.psnrCellMedian = cellsOut.Select(Quality.Median).ToArray();
                }

                Lap("quality");
                // 縮小したら、目安は書き出す内容ができてから元画像の大きさで測る (下の MeasureAgainstOriginal)
                if (settings.measureBaseline && ds < 0.999f && !settings.measureAtWorkScale) { }
                else if (settings.measureBaseline)
                {
                    report.baselineMeasured = true;
                    report.baselinePsnr = new float[K0];
                    report.diffCellMedian = new float[K0];
                    report.cellsBelowBaseline = new float[K0];
                    const int NC = Quality.Grid.N * Quality.Grid.N;
                    report.cellDiff = Enumerable.Repeat(float.NaN, K0 * NC).ToArray();
                    var baseFmt = SVCFormats.ToTextureFormat(settings.baselineBlock);
                    for (int k = 0; k < K0; k++)
                    {
                        report.baselinePsnr[k] = BaselinePsnr(sourcePaths[k], rawSrc[k], Ws, Hs, baseFmt, settings.compressionQuality, out long bd, out var baseCells);
                        report.baselineDistTextureBytes += bd;
                        // 区画ごとの差 (このセット − 目安) の中央値・最低
                        if (ourCells != null && ourCells[k] != null && baseCells != null)
                        {
                            var d = ourCells[k].Select((v, i) => i < baseCells.Length ? v - baseCells[i] : float.NaN).ToArray();
                            report.diffCellMedian[k] = Quality.Median(d);
                            for (int c = 0; c < NC && c < d.Length; c++) report.cellDiff[k * NC + c] = d[c];
                            var valid = d.Where(v => !float.IsNaN(v)).ToArray();
                            report.cellsBelowBaseline[k] = valid.Length > 0 ? valid.Count(v => v < 0) / (float)valid.Length : float.NaN;
                        }
                        else report.diffCellMedian[k] = report.cellsBelowBaseline[k] = float.NaN;

                        Progress(SVCLoc.T("目安の画質を計測中", "Measuring the reference"), 0.82f + 0.12f * (k + 1) / K0);
                    }
                }
                else report.baselineDistTextureBytes = report.baselineBytesTotal; // 圧縮していないので、圧縮されないものとみなす

                Lap("baseline");
                report.notes = usedDecodedF ? "" : SVCLoc.T("ASTC の展開結果を取得できず、圧縮前の座標で推定しました。",
                    "Could not decode ASTC; palettes were solved against uncompressed coordinates.");
                if (downscalePsnr != null)
                {
                    // 画質の計測は縮小した画像と比べる (縮小で失われた分は含まない)。その分は別に書く
                    report.downscalePsnr = downscalePsnr;
                    report.notes = (report.notes.Length > 0 ? report.notes + "\n" : "") + SVCLoc.T(
                        $"縮小率 {ds:0.##}: 画質は元画像の大きさで描いて元画像と比べています (縮小で失われた分を含む。目安も元画像をそのまま圧縮したもの)。縮小して描き戻しただけの絵は {string.Join(" / ", downscalePsnr.Select(v => v.ToString("F1")))} dB です。",
                        $"Downscale {ds:0.##}: quality is measured by drawing at the original size and comparing with the original (including what downscaling lost; the reference is the original compressed as is). The downscaled image drawn back alone scores {string.Join(" / ", downscalePsnr.Select(v => v.ToString("F1")))} dB.");
                }

                // ---------------------------------------------------------- 書き出す内容
                GetSpriteInfo(sources[0], Ws, Hs, out Vector2 pivotPx, out float ppu);
                // ウィンドウの設定で上書き (画像のインポート設定の Pixels Per Unit・Pivot に相当)
                if (settings.pixelsPerUnit > 0) ppu = settings.pixelsPerUnit * ds; // 縮小したら、表示の大きさが変わらないように
                if (settings.pivot != SVCPivot.Source) pivotPx = Vector2.Scale(PivotFraction(settings.pivot, settings.customPivot), new Vector2(Ws, Hs));
                pivotPx += alignShift0; // 位置ズレを補正したら、1 枚目の元画像の位置に合わせる
                var pivot = new Vector2((pivotPx.x - indexRect.x) / indexRect.width, (pivotPx.y - indexRect.y) / indexRect.height);
                if (bi != null)
                {
                    ppu = bi.data.pixelsPerUnit;
                    pivot = bi.data.pivot;
                }

                var data = new SvcSetData
                {
                    baseSetGuid = bi?.guid,
                    baseInputHash = bi?.data.inputHash,
                    gridSize = G,
                    variantNames = variantNames.ToArray(),
                    indexWidth = cw,
                    indexHeight = ch,
                    pixelsPerUnit = ppu,
                    pivot = pivot,
                    indexBlock = ifmt,
                    compressionQuality = settings.compressionQuality,
                    sourceGuids = sourcePaths.Select(AssetDatabase.AssetPathToGUID).ToArray(),
                    sourcePaths = sourcePaths.ToArray(),
                    settings = settings,
                    report = report,
                    builderVersion = BuilderVersion,
                    indexOutline = outlineAlpha != null ? TextureUtil.GenerateOutline(outlineAlpha, cwW, chW) : null,
                    palettePng = plain ? null : TextureUtil.EncodePng(paletteF, G, G * KR),
                    paletteAstc = plain ? null : paletteRaw,
                    paletteFormat = plain ? SVCPaletteFormat.Uncompressed : palFmt,
                    plain = plain,
                    processedPng = processedPng,
                };

                dice?.WriteTo(data);
                data.meshRects = meshRects;
                if (bi == null)
                {
                    // インデックスは .svcset の中に入れる: 圧縮前の画像と、品質を測ったのと同じ圧縮済みデータ
                    var indexTex = indexF;
                    data.indexPng = TextureUtil.EncodePng(indexTex, cw, ch);
                    if (rdoRaw != null) data.indexAstc = rdoRaw;
                    else SVCFormats.CompressIndex(indexTex, cw, ch, ifmt, settings.compressionQuality, out _, out data.indexAstc);

                    // Physics Shape: 先頭の元画像の Sprite のもの。無ければ全色違いのアルファから作った輪郭
                    var shape = settings.generatePhysicsShape ? GetSourcePhysicsShape(sources[0], Ws, Hs)?.Select(poly => poly.Select(v => v + alignShift0).ToArray()).ToList() : null;
                    if (!settings.generatePhysicsShape)
                    {
                        // 作らない
                    }
                    else if (shape != null && shape.Count > 0)
                    {
                        SetPhysicsShape(data, shape.Select(poly => poly.Select(v => v - new Vector2(indexRect.x, indexRect.y)).ToArray()).ToList(), "source");
                    }
                    else if (data.indexOutline != null)
                    {
                        var half = new Vector2(cwW * 0.5f, chW * 0.5f);
                        SetPhysicsShape(data, data.indexOutline.Select(poly => poly.Select(v => v + half).ToArray()).ToList(), "alpha");
                    }
                }

                // 描く画素数 (描画負荷の目安): Sprite の四角形の面積
                long drawnPx = DicedSprite.CoveredPixels(data);

                long opaqueCount = 0;
                for (int i = 0; i < W0 * H0; i++)
                    foreach (var ov in orig)
                        if (ov[i].a > 0)
                        {
                            opaqueCount++;
                            break;
                        }

                report.drawPixels = drawnPx;
                // インデックスの内訳 (区間の面積は作業用の画像の画素)
                {
                    var qr = data.QuadRects;
                    const int S7 = DiceLayout.Stride;
                    int nq = qr.Length / S7;
                    report.indexQuads = DicedSprite.QuadCount(data);
                    double baseArea = 0, shrunk = 0, reused = 0, alt = 0, magnified = 0;
                    for (int r = 0; r < nq; r++)
                    {
                        double a = (double)qr[r * S7 + 2] * qr[r * S7 + 3];
                        int t = qr[r * S7 + 6];
                        int m = data.diceMasks != null && r < data.diceMasks.Length ? data.diceMasks[r] : 0;
                        double ar = DiceLayout.AreaRatio(qr, r);
                        if (ar > 1) magnified += a;
                        if (m != 0 && (m & (m - 1)) == 0)
                        {
                            alt += a;
                            report.variantBlocks++;
                            continue;
                        }

                        baseArea += a;
                        if (ar < 1) shrunk += a;
                        if ((t & DiceLayout.ReuseFlag) != 0) reused += a;
                    }

                    report.shrunkAreaRatio = baseArea > 0 ? (float)(shrunk / baseArea) : 0;
                    report.magnifiedAreaRatio = baseArea > 0 ? (float)(magnified / baseArea) : 0;
                    report.reusedAreaRatio = baseArea > 0 ? (float)(reused / baseArea) : 0;
                    report.variantBlockAreaRatio = baseArea > 0 ? (float)(alt / baseArea) : 0;
                }

                // 配布時の大きさ (画像): 実際にゲームに入る生データを Deflate で圧縮した大きさ
                report.distTextureBytes = TextureUtil.DeflatedSize(data.indexAstc)
                                          + (plain ? 0 : paletteRaw != null ? TextureUtil.DeflatedSize(paletteRaw) : TextureUtil.DeflatedSize(paletteF));
                report.opaquePixels = opaqueCount;
                report.rdoBlocks = rdoReplaced;
                report.lz4BeforeRdo = lz4Before;
                report.lz4AfterRdo = lz4After;
                // 比べる相手: 元画像の Sprite を Unity が作ったメッシュ (Tight) で描いたときの画素数 (1 枚の平均)
                long meshPx = 0;
                int meshN = 0;
                foreach (var srcTex in sources)
                {
                    long a = SpriteMeshPixels(srcTex);
                    if (a <= 0) continue;
                    meshPx += a;
                    meshN++;
                }

                report.baselineDrawPixels = meshN > 0 ? meshPx / meshN : (long)(opaqueCount * 1.15);

                if (ds < 0.999f && !settings.measureAtWorkScale && (settings.measureQuality || settings.measureBaseline))
                {
                    Progress(SVCLoc.T("元画像の大きさで画質を計測中", "Measuring quality at the original size"), 0.96f);
                    MeasureAgainstOriginal(data, srcHi, Whi, Hhi, sourcePaths, settings, K0, log);
                    Lap("quality (original size)");
                }

                EstimateOtherBytes(data);
                Lap("encode png");
                log.AppendLine($"Total: {sw.Elapsed.TotalSeconds:F2}s");
                logText = log.ToString();
                return data;
            }
        }

        // ------------------------------------------------------------------ 追加の色違い (ベースのインデックスを共通で使う)
        /// <summary>ベースのセットから、インデックスを使うのに必要な情報。</summary>
        internal sealed class BaseIndex
        {
            public string guid;
            public string path;
            public SvcSetData data;
            public Color32[] decoded;      // インデックスを ASTC で圧縮・展開したもの (実際に描画で使われる値)
            public Color32[] palette;      // ベースのパレット (初期値に使う)
            public int baseVariants;
        }

        /// <summary>ベースのセットを読む。ベース自身が追加の色違いなら、さらにそのベースをたどる。</summary>
        /// <summary>追加の色違いのベース (をたどった一番元) のセットの設定。見つからなければ null。</summary>
        internal static SpriteVariantBuildSettings BaseSettings(string guid)
        {
            for (int depth = 0; depth < 8; depth++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                var d = SvcSetFile.Read(path);
                if (!d.IsAddOn) return d.settings;
                guid = d.baseSetGuid;
            }

            return null;
        }

        internal static BaseIndex LoadBase(string guid, int W, int H)
        {
            for (int depth = 0; depth < 8; depth++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    throw new InvalidOperationException(SVCLoc.T("ベースのセットが見つかりません (GUID ", "Base set not found (GUID ") + guid + ")");
                var d = SvcSetFile.Read(path);
                if (d.IsAddOn)
                {
                    guid = d.baseSetGuid;
                    continue;
                }

                if (d.plain)
                    throw new InvalidOperationException(SVCLoc.T("「色違いを作る予定がない」で作ったセットはベースにできません",
                        "A set built with \"No color variants planned\" cannot be a base"));
                if (d.diceMasks != null)
                    throw new InvalidOperationException(SVCLoc.T("「色違いごとのブロックを持つ」で作ったセットはベースにできません", "A set built with \"Per-variant blocks\" can't be used as a base"));
                // 位置ズレを補正したベースは、補正前の元画像の大きさと比べる
                int bw = d.report.alignSourceWidth > 0 ? d.report.alignSourceWidth : d.report.sourceWidth;
                int bh = d.report.alignSourceHeight > 0 ? d.report.alignSourceHeight : d.report.sourceHeight;
                if (bw != W || bh != H)
                    throw new InvalidOperationException(SVCLoc.T(
                        $"画像サイズがベースのセットと違います (ベース {bw}x{bh} / 追加 {W}x{H})",
                        $"Image size differs from the base set (base {bw}x{bh} / add-on {W}x{H})"));
                if (d.indexPng == null && d.indexAstc == null)
                    throw new InvalidOperationException(SVCLoc.T("ベースのセットにインデックスがありません。ベースを作り直してください: ",
                        "The base set has no index. Rebuild the base: ") + path);
                var px = d.IndexPixels(out int iw, out int ih);
                string err = null;
                // 圧縮前の PNG があれば圧縮して展開 (前の版)、無ければ ASTC を展開したもの (IndexPixels) がそのまま描かれる値
                var dec = d.indexPng != null ? SVCFormats.CompressIndex(px, iw, ih, d.indexBlock, d.compressionQuality, out err, out _) : px;
                if (dec == null) throw new InvalidOperationException(d.indexBlock + ": " + err);
                var pal = d.palettePng != null ? TextureUtil.DecodePng(d.palettePng, out _, out _) : null;
                return new BaseIndex { guid = guid, path = path, data = d, decoded = dec, palette = pal, baseVariants = pal != null ? pal.Length / Math.Max(1, d.gridSize * d.gridSize) : 0 };
            }

            throw new InvalidOperationException(SVCLoc.T("ベースのセットのたどりが深すぎます", "Base set chain is too deep"));
        }

        /// <summary>
        /// 追加の色違いのパレットを作る。インデックスは固定なので、色違いごとに最小二乗でパレットを解くだけ。
        /// </summary>
        static Color32[] AddOnPalettes(BaseIndex bi, float[] X, int D, int K, int cw, int ch, SpriteVariantBuildSettings settings)
        {
            int G = bi.data.gridSize, N = cw * ch;
            float toGrid = (G - 1) / 255f;
            var uvDec = new float[N * 2];
            for (int p = 0; p < N; p++)
            {
                uvDec[p * 2] = Quality.ToGrid(bi.decoded[p].r, G, settings.snapPaletteCoords);
                uvDec[p * 2 + 1] = Quality.ToGrid(bi.decoded[p].a, G, settings.snapPaletteCoords);
            }

            // パレットの初期値: ベースの色違いの平均 (使われないマスの色が自然になる)
            var init = new float[G * G * 4];
            if (bi.palette != null && bi.baseVariants > 0)
            {
                for (int k = 0; k < bi.baseVariants; k++)
                    for (int i = 0; i < G * G; i++)
                    {
                        var c = bi.palette[k * G * G + i];
                        init[i * 4] += c.r / 255f / bi.baseVariants;
                        init[i * 4 + 1] += c.g / 255f / bi.baseVariants;
                        init[i * 4 + 2] += c.b / 255f / bi.baseVariants;
                        init[i * 4 + 3] += c.a / 255f / bi.baseVariants;
                    }
            }

            Color32[] Solve(bool[][] exclude)
            {
                var px = new Color32[G * G * K];
                System.Threading.Tasks.Parallel.For(0, K, k =>
                {
                    var xk = new float[N * 4];
                    var wk = new float[N];
                    for (int p = 0; p < N; p++)
                    {
                        Array.Copy(X, p * D + k * 4, xk, p * 4, 4);
                        wk[p] = exclude != null && exclude[k][p] ? 1e-6f : 1f;
                    }

                    var pal = PaletteSolver.Solve(xk, N, 4, uvDec, G, init, settings.paletteSmoothness, wk);
                    for (int i = 0; i < G * G; i++)
                        px[k * G * G + i] = new Color32(ToByte(pal[i * 4]), ToByte(pal[i * 4 + 1]), ToByte(pal[i * 4 + 2]), ToByte(pal[i * 4 + 3]));
                });
                return px;
            }

            return Solve(null);
        }

        // ---- 画像以外でゲームに入るものの大きさ。Unity 6 で、同じ型のオブジェクトを 1 つ / 2 つバイナリでシリアライズした
        // 差 (= 1 つ増えたときの大きさ。型情報などの固定分を除く) を測った値 (InternalEditorUtility.SaveToSerializedFileAndForget)
        const int MaterialBytes = 560;          // マテリアル 1 つ (UI 用は約 690)
        const int SetBaseBytes = 400;           // SpriteVariantSet (ScriptableObject) の固定分 (+ 色違いの名前)
        const int SpriteBaseBytes = 850;        // Sprite 1 つの固定分 (メッシュ・Physics Shape を除く)
        const int SpriteQuadBytesRaw = 172;     // Sprite の四角形 1 つ (頂点 4 つ + 三角形 2 つ)
        /// <summary>
        /// LZ4 (AssetBundle の圧縮) で縮む割合の目安: Sprite の頂点・三角形のデータは約 55 %、インデックスの ASTC は約 85 % になる
        /// (検証用の衣装 3 つで測った値)。損得の判断で LZ4 を考えるときは、四角形 1 つの重みをこの比 (約 0.65 倍) にする。
        /// </summary>
        const double Lz4QuadRatio = 0.55, Lz4IndexRatio = 0.85;
        /// <summary>損得の判断での四角形 1 つの重み (LZ4 を考えるなら軽くする)。ビルドの最初に設定から決める。</summary>
        static double s_quadCostScale = 1;
        internal static double SpriteQuadBytes => SpriteQuadBytesRaw * s_quadCostScale;
        const int SpriteVertexBytes = 43;       // Sprite の頂点 1 つ (位置・UV・添字)
        const int PhysicsShapeBytes = 1500;     // 元画像の Sprite の Physics Shape (目安との比較用。ジャケットで約 1.1〜1.7 KB)
        const int PhysicsShapeBaseBytes = 0;    // このセットの Physics Shape: 固定分 + 形 1 つあたり + 点 1 つあたり 8 バイト
        const int PhysicsShapePerShapeBytes = 60;
        const int TextureHeaderBytes = 210;     // テクスチャ 1 枚の画素以外

        // ---- 実行時のメモリ (画像以外)。エディタで Profiler.GetRuntimeMemorySizeLong を測った値 (プレイヤーでは少し小さい)
        const int MaterialRuntimeBytes = 2300;
        const int SetRuntimeBytes = 500;
        const int SpriteRuntimeBytes = 1500;
        const int SpriteRuntimeQuadBytes = 100;
        const int PhysicsRuntimePointBytes = 8;
        const int TextureRuntimeBytes = 300;              // テクスチャ 1 枚の画素以外 (画素は GPU 上の大きさで数える)
        const int BaselineSpriteRuntimeMeshBytes = 3100;  // 目安: 元画像の Sprite (Tight メッシュ、ジャケットで 127 頂点) の頂点・三角形
        const int BaselinePhysicsPoints = 120;
        // 画像以外をビルドで圧縮したときの大きさの比 (マテリアル・Sprite を Deflate で測ると約 0.26〜0.33)
        const float OtherDeflateRatio = 0.3f;

        /// <summary>目安 (元画像をそのまま Sprite にしたもの) 1 枚あたりの画像以外の大きさ (Sprite + Physics Shape + テクスチャの画素以外)。</summary>
        public const int BaselineOtherBytesPerImage = SpriteBaseBytes + SpriteQuadBytesRaw + PhysicsShapeBytes + TextureHeaderBytes;

        /// <summary>
        /// 画像以外でゲームに入るもの (マテリアル・ScriptableObject・Sprite・Physics Shape・テクスチャの画素以外) を推定し、
        /// 内訳と合計を report に入れる。
        /// </summary>
        public static void EstimateOtherBytes(SvcSetData d)
        {
            var r = d.report;
            // マテリアル: SpriteRenderer 用 1 つ (色違いは Renderer Shader User Value) + UI 用
            bool ui = d.settings != null && d.settings.generateUiMaterial;
            int variantMats = VariantMaterialCount(d);
            r.materialBytes = (long)MaterialBytes * (1 + variantMats) + (ui ? MaterialBytes + 130 : 0);
            r.setBytes = SetBaseBytes;
            if (d.variantNames != null)
                foreach (var n in d.variantNames) r.setBytes += 8 + System.Text.Encoding.UTF8.GetByteCount(n ?? "");
            // Sprite (.svcset が作る。追加の色違いはベースのものを使う)
            r.spriteBytes = 0;
            r.physicsShapeBytes = 0;
            if (!d.IsAddOn)
            {
                // 頂点 1 つ約 43 B (四角形 1 つ = 4 頂点で約 172 B)。ボーンのウェイトは頂点 1 つ 32 B、ボーン 1 本約 120 B
                int bonesN = d.HasBones ? d.boneData.Length / 13 : 0;
                r.spriteBytes = SpriteBaseBytes + (long)SpriteVertexBytes * DicedSprite.VertexCount(d)
                                + (bonesN > 0 ? (long)32 * DicedSprite.VertexCount(d) + 120L * bonesN : 0);
                r.physicsShapeBytes = PhysicsShapeSize(d.physicsShapeCounts);
            }

            int textures = (d.IsAddOn ? 0 : 1) + (d.plain ? 0 : 1);
            r.textureHeaderBytes = (long)TextureHeaderBytes * textures;
            r.otherBytes = r.materialBytes + r.setBytes + r.spriteBytes + r.physicsShapeBytes + r.textureHeaderBytes;

            // 実行時のメモリ (画像以外)・配布時 (圧縮後) の目安
            // 実行時: マテリアル (+ Renderer Shader User Value が使えない版では、表示する段のマテリアルを実行時に作る)
            // 色違いごとのマテリアルを作っておくなら、全部読み込まれる
            int mats = 1 + (ui ? 1 : 0) + (variantMats > 0 ? variantMats : SpriteVariantSet.UserValueSupported ? 0 : 1);
            int quads = d.IsAddOn ? 0 : DicedSprite.VertexCount(d) / 4;
            int sprites = d.IsAddOn ? 0 : 1;
            int points = d.IsAddOn || d.physicsShapeCounts == null ? 0 : d.physicsShapeCounts.Sum();
            r.runtimeOtherBytes = (long)MaterialRuntimeBytes * mats + SetRuntimeBytes + (long)SpriteRuntimeBytes * sprites
                                  + (long)SpriteRuntimeQuadBytes * quads + (long)PhysicsRuntimePointBytes * points + (long)TextureRuntimeBytes * textures;
            r.distOtherBytes = (long)(r.otherBytes * OtherDeflateRatio);
            int K = Math.Max(1, d.VariantCount);
            r.baselineOtherBytes = (long)K * BaselineOtherBytesPerImage;
            r.baselineDistOtherBytes = (long)(r.baselineOtherBytes * OtherDeflateRatio);
            r.baselineRuntimeOtherBytes = (long)K * (SpriteRuntimeBytes + BaselineSpriteRuntimeMeshBytes + PhysicsRuntimePointBytes * BaselinePhysicsPoints + TextureRuntimeBytes);
        }

        /// <summary>「色違いごとのマテリアルを作っておく」で増えるマテリアルの数 (段 0 は共通のマテリアルを使う)。</summary>
        public static int VariantMaterialCount(SvcSetData d)
        {
            if (d.settings == null || !d.settings.variantMaterials) return 0;
            int views = Math.Max(1, d.VariantCount);
            return views - 1;
        }

        /// <summary>Physics Shape の大きさ (形の数・点の数から)。</summary>
        static long PhysicsShapeSize(int[] counts)
        {
            if (counts == null || counts.Length == 0) return 0;
            return PhysicsShapeBaseBytes + (long)PhysicsShapePerShapeBytes * counts.Length + 8L * counts.Sum();
        }

        /// <summary>レポートの要約文。</summary>
        public static string Describe(SvcSetData d)
        {
            var r = d.report;
            var sb = new System.Text.StringBuilder();
            sb.Append(SVCLoc.T("容量: ", "Size: ")).Append($"{r.TotalBytes:N0} B (index {r.indexBytes:N0} + palette {r.paletteBytes:N0} + other {r.otherBytes:N0} [materials {r.materialBytes:N0}, set {r.setBytes:N0}, sprites {r.spriteBytes:N0}, physics {r.physicsShapeBytes:N0}, texture headers {r.textureHeaderBytes:N0}])");
            if (r.baselineBytesTotal > 0) sb.Append($" / {r.baselineFormat}×{d.VariantCount} {r.BaselineTotal:N0} B = {r.SizeRatio * 100:F1}%");
            sb.AppendLine();
            if (!string.IsNullOrEmpty(r.mirror)) sb.AppendLine("  " + r.mirror);
            for (int k = 0; k < d.VariantCount; k++)
            {
                float a = r.measured && k < r.psnr.Length ? r.psnr[k] : float.NaN;
                float b = r.baselineMeasured && k < r.baselinePsnr.Length ? r.baselinePsnr[k] : float.NaN;
                sb.AppendLine($"  {d.variantNames[k]}: PSNR {a:F2} dB  ({r.baselineFormat}: {b:F2} dB, {a - b:+0.00;-0.00} dB)");
            }

            return sb.ToString();
        }

        // ------------------------------------------------------------------ ベースライン (元画像をそのまま ASTC) のキャッシュ
        // 同じ元画像で設定だけ変えて何度もビルドするとき、毎回元画像を圧縮し直さない
        static readonly Dictionary<string, (float psnr, long deflated, float[] cells)> s_baselineCache = new Dictionary<string, (float psnr, long deflated, float[] cells)>();

        /// <param name="deflated">圧縮後の生データを Deflate で圧縮した大きさ (配布時の目安)。</param>
        /// <summary>
        /// 縮小したとき: 書き出す内容を元画像の大きさで (シェーダーと同じ計算で) 描いて元画像と比べ、psnr を置き換える。
        /// 目安も元画像をそのまま圧縮したものにする。縮小しすぎると、縮小で失われた分だけ目安との差が悪くなる。
        /// </summary>
        static void MeasureAgainstOriginal(SvcSetData data, Color32[][] hi, int Whi, int Hhi, IList<string> sourcePaths,
            SpriteVariantBuildSettings settings, int K0, System.Text.StringBuilder log)
        {
            var r = data.report;
            var grid = new Quality.Grid(0, 0, Whi, Hhi);
            float[][] ours = new float[K0][];
            if (settings.measureQuality && r.psnr != null && r.psnr.Length == K0)
            {
                r.psnrDownscaled = r.psnr.ToArray();
                for (int k = 0; k < K0 && k < hi.Length; k++)
                {
                    var img = SVCInspectorGUI.RenderVariant(data, k, 1, out int w, out int h);
                    if (img == null || w != Whi || h != Hhi) continue;
                    r.psnr[k] = Quality.PsnrStraight(hi[k], img, grid, out ours[k]);
                    if (r.psnrCellMedian != null && k < r.psnrCellMedian.Length) r.psnrCellMedian[k] = Quality.Median(ours[k]);
                }

                log?.AppendLine($"  quality at the original size: {string.Join(", ", r.psnr.Select(v => v.ToString("F2")))} dB (downscaled {string.Join(", ", r.psnrDownscaled.Select(v => v.ToString("F2")))})");
            }

            if (!settings.measureBaseline) return;
            const int NC = Quality.Grid.N * Quality.Grid.N;
            r.baselineMeasured = true;
            r.baselinePsnr = new float[K0];
            r.diffCellMedian = new float[K0];
            r.cellsBelowBaseline = new float[K0];
            r.cellDiff = Enumerable.Repeat(float.NaN, K0 * NC).ToArray();
            r.baselineDistTextureBytes = 0;
            var baseFmt = SVCFormats.ToTextureFormat(settings.baselineBlock);
            for (int k = 0; k < K0 && k < hi.Length; k++)
            {
                r.baselinePsnr[k] = BaselinePsnr(sourcePaths[k], hi[k], Whi, Hhi, baseFmt, settings.compressionQuality, out long bd, out var baseCells);
                r.baselineDistTextureBytes += bd;
                if (ours[k] != null && baseCells != null)
                {
                    var d = ours[k].Select((v, i) => i < baseCells.Length ? v - baseCells[i] : float.NaN).ToArray();
                    r.diffCellMedian[k] = Quality.Median(d);
                    for (int c = 0; c < NC && c < d.Length; c++) r.cellDiff[k * NC + c] = d[c];
                    var valid = d.Where(v => !float.IsNaN(v)).ToArray();
                    r.cellsBelowBaseline[k] = valid.Length > 0 ? valid.Count(v => v < 0) / (float)valid.Length : float.NaN;
                }
                else r.diffCellMedian[k] = r.cellsBelowBaseline[k] = float.NaN;
            }
        }

        static float BaselinePsnr(string sourcePath, Color32[] px, int w, int h, TextureFormat fmt, int quality, out long deflated, out float[] cells)
        {
            string key = $"{AssetDatabase.GetAssetDependencyHash(sourcePath)}|{fmt}|{quality}|{w}x{h}";
            if (s_baselineCache.TryGetValue(key, out var hit))
            {
                deflated = hit.deflated;
                cells = hit.cells;
                return hit.psnr;
            }

            var b = TextureUtil.CompressAndDecode(px, w, h, fmt, quality, out string err, out byte[] raw);
            if (b == null)
            {
                Debug.LogWarning("[SpriteVariantCompressor] baseline: " + err);
                deflated = 0;
                cells = null;
                return float.NaN;
            }

            float v = Quality.PsnrStraight(px, b, new Quality.Grid(0, 0, w, h), out cells);
            deflated = TextureUtil.DeflatedSize(raw);
            if (s_baselineCache.Count > 4096) s_baselineCache.Clear();
            s_baselineCache[key] = (v, deflated, cells);
            return v;
        }

        // ------------------------------------------------------------------ 進捗 (間引いて表示)
        static bool s_showProgress;
        static string s_progressPrefix = "";
        static string s_progressLabel = "";

        /// <summary>進捗バーの文の前に付ける文字 (自動調整の何回目か など)。</summary>
        internal static void SetProgressLabel(string label) => s_progressLabel = label ?? "";
        static float s_progressBase, s_progressSpan = 1f;
        static double s_lastProgressTime;

        static void Progress(string msg, float t)
        {
            if (!s_showProgress) return;
            double now = EditorApplication.timeSinceStartup;
            if (now - s_lastProgressTime < 0.1 && t > 0.02f && t < 0.97f) return; // 頻繁な更新は重いので 0.1 秒おき
            s_lastProgressTime = now;
            if (EditorUtility.DisplayCancelableProgressBar("Sprite Variant Compressor", s_progressPrefix + s_progressLabel + msg, s_progressBase + s_progressSpan * t))
                throw new OperationCanceledException(SVCLoc.T("キャンセルされました", "Cancelled"));
        }

        static float Luma(float[] x, int o) => 0.2126f * x[o] + 0.7152f * x[o + 1] + 0.0722f * x[o + 2];

        /// <summary>タイルの優先度: 違う画素の割合を 5% 刻みで比べる (同じ刻みなら明るさの差で比べる)</summary>
        

        static readonly int[] Bayer4 = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };

        static float[] ProjectUnique(SomEmbedding som, float[] X, int N, int D, Color32[][] src, RectInt crop, int W,
            float[] gw, bool useGpu)
        {
            int K = src.Length;
            int cw = crop.width;

            int SrcIndex(int p) => (p / cw + crop.y) * W + (p % cw + crop.x);

            var dict = new Dictionary<ulong, int>(N / 2);
            var rep = new int[N];
            var uniques = new List<int>(N / 2);
            for (int p = 0; p < N; p++)
            {
                int si = SrcIndex(p);
                ulong h = 14695981039346656037UL;
                for (int k = 0; k < K; k++)
                {
                    var c = src[k][si];
                    // 完全透明は色に関係なく同一扱い
                    uint v = c.a == 0 ? 0u : (uint)(c.r | (c.g << 8) | (c.b << 16) | (c.a << 24));
                    h = (h ^ v) * 1099511628211UL;
                    if (gw != null && gw[p * K + k] < 1f) h = (h ^ (0x9E3779B97F4A7C15UL + (ulong)k)) * 1099511628211UL;
                }

                if (dict.TryGetValue(h, out int r) && SameTransparentAware(p, r))
                {
                    rep[p] = r;
                }
                else
                {
                    if (!dict.ContainsKey(h)) dict[h] = p;
                    rep[p] = p;
                    uniques.Add(p);
                }
            }

            bool SameTransparentAware(int p, int q)
            {
                int a = SrcIndex(p), b = SrcIndex(q);
                for (int k = 0; k < K; k++)
                {
                    var c1 = src[k][a];
                    var c2 = src[k][b];
                    if (gw != null && gw[p * K + k] != gw[q * K + k]) return false;
                    if (c1.a == 0 && c2.a == 0) continue;
                    if (c1.r != c2.r || c1.g != c2.g || c1.b != c2.b || c1.a != c2.a) return false;
                }

                return true;
            }

            int U = uniques.Count;
            var xu = new float[U * D];
            var wu = gw == null ? null : new float[U * K];
            var slot = new int[N];
            for (int i = 0; i < U; i++)
            {
                Array.Copy(X, uniques[i] * D, xu, i * D, D);
                if (wu != null) Array.Copy(gw, uniques[i] * K, wu, i * K, K);
                slot[uniques[i]] = i;
            }

            var uvu = new float[U * 2];
            som.Project(xu, U, uvu, null, wu, useGpu);

            var uv = new float[N * 2];
            for (int p = 0; p < N; p++)
            {
                int s = slot[rep[p]];
                uv[p * 2] = uvu[s * 2];
                uv[p * 2 + 1] = uvu[s * 2 + 1];
            }

            return uv;
        }

        static byte ToByte(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);

        static void GetSpriteInfo(Texture2D source, int W, int H, out Vector2 pivotPx, out float ppu)
        {
            pivotPx = new Vector2(W * 0.5f, H * 0.5f);
            ppu = 100f;
            string path = AssetDatabase.GetAssetPath(source);
            var sprite = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Sprite>().FirstOrDefault();
            if (sprite == null) return;
            var rect = sprite.rect;
            float scaleX = W / (float)Mathf.Max(1, source.width);
            float scaleY = H / (float)Mathf.Max(1, source.height);
            pivotPx = new Vector2((rect.x + sprite.pivot.x) * scaleX, (rect.y + sprite.pivot.y) * scaleY);
            ppu = sprite.pixelsPerUnit * scaleX;
        }

        // ------------------------------------------------------------------ Physics Shape
        /// <summary>元画像の Sprite の Physics Shape (元画像の画素座標、左下が原点)。無ければ null。</summary>
        static List<Vector2[]> GetSourcePhysicsShape(Texture2D source, int W, int H)
        {
            string path = AssetDatabase.GetAssetPath(source);
            var sprite = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Sprite>().FirstOrDefault();
            if (sprite == null || sprite.GetPhysicsShapeCount() == 0) return null;
            float scaleX = W / (float)Mathf.Max(1, source.width), scaleY = H / (float)Mathf.Max(1, source.height);
            var origin = sprite.rect.position + sprite.pivot;
            return SpritePhysicsShapes(sprite, v => new Vector2((v.x * sprite.pixelsPerUnit + origin.x) * scaleX, (v.y * sprite.pixelsPerUnit + origin.y) * scaleY));
        }

        /// <summary>Sprite の Physics Shape (3 点以上のもの) を、点ごとに map で変換して返す。</summary>
        internal static List<Vector2[]> SpritePhysicsShapes(Sprite sprite, Func<Vector2, Vector2> map)
        {
            var result = new List<Vector2[]>();
            var pts = new List<Vector2>();
            for (int i = 0; i < sprite.GetPhysicsShapeCount(); i++)
            {
                pts.Clear();
                sprite.GetPhysicsShape(i, pts);
                if (pts.Count >= 3) result.Add(pts.Select(map).ToArray());
            }

            return result;
        }

        /// <summary>元画像の Sprite のメッシュ (Unity が作った Tight メッシュなど) が覆う画素数。Sprite が無ければ 0。</summary>
        static long SpriteMeshPixels(Texture2D tex)
        {
            string path = AssetDatabase.GetAssetPath(tex);
            if (string.IsNullOrEmpty(path)) return 0;
            var sp = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Sprite>().OrderByDescending(x => x.rect.width * x.rect.height).FirstOrDefault();
            if (sp == null) return 0;
            var v = sp.vertices;
            var t = sp.triangles;
            double area = 0;
            for (int i = 0; i + 2 < t.Length; i += 3)
            {
                Vector2 a = v[t[i]], b = v[t[i + 1]], c = v[t[i + 2]];
                area += Math.Abs((b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y)) * 0.5;
            }

            // 単位 → 画素
            float ppu = sp.pixelsPerUnit;
            return (long)(area * ppu * ppu);
        }

        /// <summary>ピボットの位置 (元画像の範囲での 0〜1)。</summary>
        public static Vector2 PivotFraction(SVCPivot p, Vector2 custom)
        {
            switch (p)
            {
                case SVCPivot.TopLeft: return new Vector2(0, 1);
                case SVCPivot.Top: return new Vector2(0.5f, 1);
                case SVCPivot.TopRight: return new Vector2(1, 1);
                case SVCPivot.Left: return new Vector2(0, 0.5f);
                case SVCPivot.Right: return new Vector2(1, 0.5f);
                case SVCPivot.BottomLeft: return new Vector2(0, 0);
                case SVCPivot.Bottom: return new Vector2(0.5f, 0);
                case SVCPivot.BottomRight: return new Vector2(1, 0);
                case SVCPivot.Custom: return custom;
                default: return new Vector2(0.5f, 0.5f);
            }
        }

        /// <summary>Physics Shape (切り取った範囲の画素座標、左下が原点) を書き込む。</summary>
        public static void SetPhysicsShape(SvcSetData data, List<Vector2[]> shapes, string from)
        {
            data.physicsShapeCounts = shapes.Select(p => p.Length).ToArray();
            data.physicsShape = shapes.SelectMany(p => p.SelectMany(v => new[] { v.x, v.y })).ToArray();
            data.physicsShapeFrom = from;
            if (data.report != null) EstimateOtherBytes(data); // 容量の内訳 (Physics Shape) を合わせる
        }

        /// <summary>Physics Shape を読み出す (切り取った範囲の画素座標)。</summary>
        public static List<Vector2[]> GetPhysicsShape(SvcSetData data)
        {
            var r = new List<Vector2[]>();
            if (data.physicsShape == null || data.physicsShapeCounts == null) return r;
            int o = 0;
            foreach (int c in data.physicsShapeCounts)
            {
                var p = new Vector2[c];
                for (int j = 0; j < c && o * 2 + 1 < data.physicsShape.Length; j++, o++)
                    p[j] = new Vector2(data.physicsShape[o * 2], data.physicsShape[o * 2 + 1]);
                r.Add(p);
            }

            return r;
        }

        /// <summary>前のビルドで編集用の画像から取り込んだ Physics Shape・ピボットを引き継ぐ。</summary>
        static void KeepEdits(string path, SvcSetData data)
        {
            SvcSetData old;
            try
            {
                old = File.Exists(path) ? SvcSetFile.ReadHeaderOnly(path) : null;
            }
            catch
            {
                return;
            }

            if (old == null || data.IsAddOn) return;
            var oldRect = old.report.indexRect;
            var newRect = data.report.indexRect;
            // 位置ズレの補正で余白が変わったら、1 枚目の元画像の位置がそろうようにずらす
            Vector2Int Origin(SvcSetData d) => d.report.alignOffsets != null && d.report.alignOffsets.Length >= 2
                ? new Vector2Int(d.report.alignOffsets[0], d.report.alignOffsets[1]) : Vector2Int.zero;
            var delta = Origin(data) - Origin(old);
            oldRect.position += delta;
            var shift = new Vector2(oldRect.x - newRect.x, oldRect.y - newRect.y);
            if (old.physicsShapeFrom == "edit")
            {
                SetPhysicsShape(data, GetPhysicsShape(old).Select(p => p.Select(v => v + shift).ToArray()).ToList(), "edit");
            }

            if (old.pivotEdited)
            {
                var px = new Vector2(oldRect.x + old.pivot.x * oldRect.width, oldRect.y + old.pivot.y * oldRect.height);
                var pv = new Vector2((px.x - newRect.x) / Math.Max(1, newRect.width), (px.y - newRect.y) / Math.Max(1, newRect.height));
                // 線対称ではピボットの対称線方向は動かさない
                data.pivot = pv;
                data.pivotEdited = true;
            }

            // Custom Outline / Skinning のメッシュ・ボーン (元画像の座標なので、そのまま引き継ぐ)
            if (old.meshFrom != null)
            {
                CustomMesh.CopyTo(old, data);
                if (delta != Vector2Int.zero) CustomMesh.Shift(data, delta);
            }

            if (old.ppuEdited)
            {
                data.pixelsPerUnit = old.pixelsPerUnit;
                data.ppuEdited = true;
            }

            if (old.borderEdited && old.spriteBorder != null && old.spriteBorder.Length == 4)
            {
                // 枠は範囲の端からの距離なので、切り取り範囲が変わった分だけずらす
                var b = old.spriteBorder;
                data.spriteBorder = new[]
                {
                    Math.Max(0, b[0] + oldRect.xMin - newRect.xMin), Math.Max(0, b[1] + oldRect.yMin - newRect.yMin),
                    Math.Max(0, b[2] + newRect.xMax - oldRect.xMax), Math.Max(0, b[3] + newRect.yMax - oldRect.yMax),
                };
                data.borderEdited = true;
            }

            RefreshMeshStats(data);
        }

        /// <summary>メッシュが変わったとき (取り込み・引き継ぎ) に、描く画素数と容量の内訳を合わせる。</summary>
        public static void RefreshMeshStats(SvcSetData d)
        {
            if (d.report == null) return;
            d.report.drawPixels = DicedSprite.CoveredPixels(d);
            EstimateOtherBytes(d);
        }

        /// <summary>全色違いのアルファの最大値 (輪郭・Physics Shape 用)。</summary>
        static byte[] UnionAlpha(Color32[][] src, RectInt crop, int W)
        {
            var a = new byte[crop.width * crop.height];
            for (int y = 0; y < crop.height; y++)
                for (int x = 0; x < crop.width; x++)
                {
                    int si = (y + crop.y) * W + x + crop.x;
                    byte m = 0;
                    foreach (var s in src)
                        if (s[si].a > m) m = s[si].a;
                    a[y * crop.width + x] = m;
                }

            return a;
        }

        /// <summary>
        /// 範囲の幅・高さを 4 の倍数に広げる。なるべく画像の中で広げ、足りなければ画像の外 (透明) まで広げる。
        /// fixLow / fixHigh の辺 (線対称の対称線の側) は動かさない。
        /// </summary>
        static RectInt AlignTo4(RectInt r, int W, int H, bool fixLowX = false, bool fixHighX = false, bool fixLowY = false, bool fixHighY = false)
        {
            (int start, int size) Axis(int start, int size, int limit, bool fixLow, bool fixHigh)
            {
                int need = (size + 3) / 4 * 4 - size;
                int grow = fixHigh ? 0 : Math.Min(need, Math.Max(0, limit - (start + size)));
                size += grow;
                need -= grow;
                grow = fixLow ? 0 : Math.Min(need, Math.Max(0, start));
                start -= grow;
                size += grow;
                need -= grow;
                if (need > 0)
                {
                    // 画像の外へ (透明)
                    if (!fixHigh) size += need;
                    else if (!fixLow)
                    {
                        start -= need;
                        size += need;
                    }
                }

                return (start, size);
            }

            var (x, w) = Axis(r.x, r.width, W, fixLowX, fixHighX);
            var (y, h) = Axis(r.y, r.height, H, fixLowY, fixHighY);
            return new RectInt(x, y, w, h);
        }

        /// <summary>
        /// インデックスの並べ方を決める: 詰めない (画像はそのまま、メッシュだけ区間ごと) か、帯の高さいくつで詰めるか。
        /// 自動なら「インデックスの容量 + Sprite の容量 + 描く画素数 × 0.5 B」が一番小さいもの。
        /// </summary>
        /// <param name="fixX">縦の対称線 (画素 x の相手 = fixX − x。-1 = なし)。対称線の手前の格子と、それを反転した向こう側の格子でブロックを並べる候補を作る。</param>
        /// <param name="fixY">横の対称線。</param>
        /// <summary>線対称で象限ごとに反転して共有する並びを、ほかの並びより優先する容量の幅 (割合)。</summary>
        const double StrictMirrorBias = 0.01;

        /// <summary>描く画素 1 つを容量に換算した重み (並べ方を比べるとき。「描く画素数 × 0.5 B」)。</summary>
        const double DrawPxBytes = 0.5;

        /// <summary>
        /// 拡大記録の情報量に足す「劣化しやすさ」(画素ごと。情報量と同じ単位)。インデックスの ASTC で崩れやすい特徴があるほど、
        /// その所の情報量を何倍かに見積もる (8 px の升目ごと。色違いのうち一番大きいもの。最大 4 倍)。
        /// 倍率 = 10^(1.49 × 珍しい色の割合 + 0.61 × 2 次微分の大きさ + 2.07 × 1 本の直線に乗らない色の広がり) を、
        /// インデックスのブロックの大きさ (8x8 を 1) に比例させて強める。
        /// - 珍しい色: 限られたパレットで表しにくく、インデックスの値が飛ぶ (色違いごとに色を 8 段階 × 3 で数え、不透明な画素の 0.2 % 未満の色。
        ///   まわり 16 px の割合)
        /// - 2 次微分 (ラプラシアン): ノイズ・細い線・斜めの段など、ASTC の重みの格子 (ブロックより粗い) で表せない細かさ
        /// - 直線に乗らない色の広がり (色の主成分の 2 番目以降): ASTC は 1 区画の色を 2 色の間の直線で表すので、3 色以上が混ざる所は崩れやすい
        /// 係数は、拡大記録なしで作った出来上がりの誤差 (8 px の升目ごとの 2 乗平均の対数) を、情報量の対数とこれらで回帰して決めた
        /// (トップス 5 色・8x8。情報量だけで決定係数 0.874 → 0.912)。斜めのエッジの強さ (縦横の差がどちらも大きい所) は、情報量と
        /// 2 次微分で説明できる以上には誤差を説明しなかったので入れていない。
        /// 半透明な画素がある升目は、珍しい色だけで見積もる。
        /// </summary>
        static float[] DegradeBoost(float[][] pm, int w, int h, int fb)
        {
            int n = w * h;
            var res = new float[n];
            int K = pm.Length;
            // 珍しい色 (色違いごと) → まわり 16 px の割合
            var rareFrac = new float[K][];
            for (int k = 0; k < K; k++)
            {
                var f = pm[k];
                var cnt = new int[512];
                int opq = 0;
                var key = new int[n];
                for (int i = 0; i < n; i++)
                {
                    float a = f[i * 4 + 3];
                    if (a < 0.5f)
                    {
                        key[i] = -1;
                        continue;
                    }

                    int r = Math.Min(7, (int)(f[i * 4] / a * 8)), g = Math.Min(7, (int)(f[i * 4 + 1] / a * 8)), b = Math.Min(7, (int)(f[i * 4 + 2] / a * 8));
                    key[i] = r * 64 + g * 8 + b;
                    cnt[key[i]]++;
                    opq++;
                }

                int lim = (int)Math.Ceiling(opq * 0.002);
                int pw = w + 1;
                var pre = new int[pw * (h + 1)];
                for (int y = 0; y < h; y++)
                {
                    int row = 0;
                    for (int x = 0; x < w; x++)
                    {
                        row += key[y * w + x] >= 0 && cnt[key[y * w + x]] < lim ? 1 : 0;
                        pre[(y + 1) * pw + x + 1] = pre[y * pw + x + 1] + row;
                    }
                }

                rareFrac[k] = new float[n];
                const int R = 8;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int x0 = Math.Max(0, x - R), x1 = Math.Min(w, x + R), y0 = Math.Max(0, y - R), y1 = Math.Min(h, y + R);
                        int c = pre[y1 * pw + x1] - pre[y0 * pw + x1] - pre[y1 * pw + x0] + pre[y0 * pw + x0];
                        rareFrac[k][y * w + x] = (float)c / ((x1 - x0) * (y1 - y0));
                    }
            }

            float strength = Mathf.Clamp(fb / 8f, 0.75f, 1.5f);
            const int T = 8;
            int ntx = (w + T - 1) / T, nty = (h + T - 1) / T;
            System.Threading.Tasks.Parallel.For(0, ntx * nty, ti =>
            {
                int tx0 = ti % ntx * T, ty0 = ti / ntx * T, tx1 = Math.Min(w, tx0 + T), ty1 = Math.Min(h, ty0 + T);
                int cntPx = (tx1 - tx0) * (ty1 - ty0);
                // 升目の情報量 (拡大記録の判定と同じ: となりとの差の、全色違い・乗算済み RGBA のチャンネルの最大。横・縦の平均)
                double info = 0;
                bool translucent = false;
                for (int y = ty0; y < ty1; y++)
                    for (int x = tx0; x < tx1; x++)
                    {
                        int q = (y * w + x) * 4;
                        float mx = 0, my = 0;
                        foreach (var f in pm)
                        {
                            if (f[q + 3] < 0.95f) translucent = true;
                            for (int c = 0; c < 4; c++)
                            {
                                if (x + 1 < w) mx = Math.Max(mx, Math.Abs(f[q + c] - f[q + 4 + c]));
                                if (y + 1 < h) my = Math.Max(my, Math.Abs(f[q + c] - f[q + w * 4 + c]));
                            }
                        }

                        info += (mx + my) * 0.5;
                    }

                info /= cntPx;
                if (info <= 0) return;
                double best = 0;
                for (int k = 0; k < K; k++)
                {
                    var f = pm[k];
                    double rare = 0, lap = 0;
                    double s0 = 0, s1 = 0, s2 = 0, c00 = 0, c01 = 0, c02 = 0, c11 = 0, c12 = 0, c22 = 0;
                    for (int y = ty0; y < ty1; y++)
                        for (int x = tx0; x < tx1; x++)
                        {
                            int i = y * w + x, q = i * 4;
                            rare += rareFrac[k][i];
                            if (translucent) continue;
                            if (x > 0 && y > 0 && x + 1 < w && y + 1 < h)
                            {
                                float lm = 0;
                                for (int c = 0; c < 3; c++)
                                    lm = Math.Max(lm, Math.Abs(4 * f[q + c] - f[q - 4 + c] - f[q + 4 + c] - f[q - w * 4 + c] - f[q + w * 4 + c]));
                                lap += lm;
                            }

                            double r = f[q], g = f[q + 1], b = f[q + 2];
                            s0 += r; s1 += g; s2 += b;
                            c00 += r * r; c01 += r * g; c02 += r * b; c11 += g * g; c12 += g * b; c22 += b * b;
                        }

                    rare /= cntPx;
                    double expo = 1.494 * rare;
                    if (!translucent)
                    {
                        lap /= cntPx;
                        // 色の共分散の、一番大きい主成分以外の分散 (トレース − 最大固有値。最大固有値はべき乗法)
                        double m0 = s0 / cntPx, m1 = s1 / cntPx, m2 = s2 / cntPx;
                        double a00 = c00 / cntPx - m0 * m0, a01 = c01 / cntPx - m0 * m1, a02 = c02 / cntPx - m0 * m2;
                        double a11 = c11 / cntPx - m1 * m1, a12 = c12 / cntPx - m1 * m2, a22 = c22 / cntPx - m2 * m2;
                        double vx = 1, vy = 1, vz = 1, lam = 0;
                        for (int it = 0; it < 16; it++)
                        {
                            double nx = a00 * vx + a01 * vy + a02 * vz, ny = a01 * vx + a11 * vy + a12 * vz, nz = a02 * vx + a12 * vy + a22 * vz;
                            double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                            if (len < 1e-12) break;
                            lam = len / Math.Sqrt(vx * vx + vy * vy + vz * vz);
                            vx = nx / len; vy = ny / len; vz = nz / len;
                        }

                        double resid = Math.Sqrt(Math.Max(0, a00 + a11 + a22 - lam));
                        expo += 0.612 * lap + 2.07 * resid;
                    }

                    best = Math.Max(best, expo);
                }

                double mult = Math.Min(4.0, Math.Pow(10, best * strength));
                float add = (float)(info * (mult - 1));
                for (int y = ty0; y < ty1; y++)
                    for (int x = tx0; x < tx1; x++)
                        res[y * w + x] = add;
            });

            return res;
        }

        static void ChooseLayout(Color32[][] work, int w, int h, SpriteVariantBuildSettings settings, System.Text.StringBuilder log,
            out DiceLayout diceOut, out int[] meshRectsOut, int fixX, int fixY, bool[][] variantDiff, float[][] variantResidual, out string gridNoteOut)
        {
            // 中の関数 (TryBlock) から書けるように、結果は一度ローカルに持つ
            DiceLayout dice = null;
            int[] meshRects = null;
            string gridNote = null;
            diceOut = null;
            meshRectsOut = null;
            gridNoteOut = null;
            if (settings.meshType == SVCMeshType.FullRect)
            {
                log.AppendLine("  layout: full rect (not packed)");
                return;
            }

            // 描き戻した誤差で拡大・縮小を選び直す (2 回作る) ときの、1 回目の記録・2 回目の指定
            var mfb = MeasuredRefine.Current;
            bool pinned = mfb != null && !mfb.pass1 && mfb.block > 0;

            var fmt = settings.indexBlock;
            float bpp = SVCFormats.BitsPerPixel(fmt);
            const double PixelCost = 0.5; // 描く画素 1 つを何バイトとみなすか (四角形 1 つ 172 B ≈ 描く画素 約 340)
            double Cost(long indexBytes, int quads, long pixels) => indexBytes + (double)SpriteQuadBytes * quads + PixelCost * pixels;
            long Area(int[] r)
            {
                long a = 0;
                for (int i = 0; i < r.Length / DiceLayout.Stride; i++) a += (long)r[i * DiceLayout.Stride + 2] * r[i * DiceLayout.Stride + 3];
                return a;
            }

            // 単純な所を縮小して記録する (描くときに引き伸ばす。ポイントでは粗い画素のまま)
            bool shrink = settings.shrinkSimpleAreas && settings.AllowsScaledAreas;
            // 2 回目は、1 回目で縮小しない方が良かったなら縮小しない (縮小のありなしを決め直すと四角形が増えることがある)
            if (pinned && !mfb.shrink) shrink = false;
            bool mirror = fixX >= 0 || fixY >= 0;

            double best = double.MaxValue;
            var notes = new List<string>();
            // 色違いごとのブロックを持つなら、詰める (詰めないと色違いごとのブロックを作れない)
            bool needDice = (variantDiff != null && variantDiff.Any(m => m.Any(v => v))) ||
                            (settings.magnifyComplexAreas && settings.AllowsScaledAreas);
            if (settings.diceBlockSize < 0 || (settings.diceBlockSize == 0 && !needDice))
            {
                var m = DiceLayout.MeshRects(work, w, h);
                best = Cost(SVCFormats.Bytes(fmt, w, h), m.Length / DiceLayout.Stride, Area(m));
                meshRects = m;
                notes.Add($"none {best:F0}");
            }

            var blocks = settings.diceBlockSize > 0 ? new[] { settings.diceBlockSize }
                : settings.diceBlockSize == 0 ? SpriteVariantBuildSettings.DiceBlockChoices : Array.Empty<int>();
            if (blocks.Length == 0)
            {
                log.AppendLine($"  layout: not packed (cost {string.Join(", ", notes)})");
                meshRectsOut = meshRects;
                return;
            }

            var pm = DiceLayout.Premultiplied(work, w, h);
            var any = DiceLayout.Occupancy(work, w, h);
            var shareCache = new DiceLayout.ShareCache();
            int fb = SVCFormats.Block(fmt);
            bool usedMirror = false, usedStrict = false;
            var triedCells = new HashSet<int>();
            void TryBlock(int b)
            {
                if (b >= h && settings.diceBlockSize == 0) return;
                if (!triedCells.Add(DiceLayout.CellSize(b, fb))) return;
                int B = DiceLayout.CellSize(b, fb) - DiceLayout.Pad;
                // ブロックの境目の位置: だいたいの容量で総当たりし、一番良いもの (線対称なら対称線に合わせたものと、合わせないもの) を実際に作って比べる
                var offs = new List<(int gx, int gy, bool mir)>();
                int Bc = DiceLayout.CellSize(b, fb) - DiceLayout.Pad;
                // 見積もりは大まかなので、上位いくつか (探索品質に応じて 1〜3) と、探さないときの位置も実際に作って比べる
                int real = settings.GridSearchQ > 0 ? 1 + (int)Math.Round(settings.GridSearchQ * 4) : 1;
                void AddTop(List<(int gx, int gy, double cost)> rank, bool mir)
                {
                    foreach (var r in rank.Take(real))
                        if (!offs.Any(o => o.gx == r.gx && o.gy == r.gy && o.mir == mir))
                            offs.Add((r.gx, r.gy, mir));
                }

                if (pinned)
                {
                    // 2 回目: 1 回目と同じ境目 (描き戻した誤差はその境目のブロックごとに測った)
                    offs.Add((mfb.gridX, mfb.gridY, mfb.mirror));
                }
                else
                {
                    if (mirror && settings.reuseBlocks)
                    {
                        AddTop(DiceLayout.RankOffsets(pm, any, w, h, b, fb, bpp, true, settings.ReuseTolRms, fixX, fixY, settings.GridSearchQ, shrink), true);
                        if (settings.GridSearchQ > 0) AddTop(DiceLayout.RankOffsets(pm, any, w, h, b, fb, bpp, true, settings.ReuseTolRms, fixX, fixY, 0f, shrink), true);
                    }

                    AddTop(DiceLayout.RankOffsets(pm, any, w, h, b, fb, bpp, settings.reuseBlocks, settings.ReuseTolRms, -1, -1, settings.GridSearchQ, shrink), false);
                    if (settings.GridSearchQ > 0 && !offs.Any(o => o.gx == 0 && o.gy == 0 && !o.mir)) offs.Add((0, 0, false));
                }
                DiceLayout bestHere = null;
                double bestHereCost = double.MaxValue;
                bool bestHereMir = false, bestHereStrict = false;
                var p = new DiceLayout.Params
                {
                    requestedBlock = b, formatBlock = fb, bitsPerPixel = bpp, share = settings.reuseBlocks, tolerance = settings.ReuseTolRms,
                    noiseTolerance = settings.noiseTolerance, shiftShare = settings.shiftShare, mirrorDiffTolerance = settings.mirrorDeltaE, shareDeltaE = settings.shareDeltaE, shareCenterLoose = settings.shareCenterLooseness, shareByLines = settings.shareByLines, shareClumpTolerance = settings.shareClumpTolerance, shareLooseness = settings.shareLooseness, shrinkDeltaE = settings.shrinkDeltaE, shrinkIntoBlocks = false /* 並べ方が決まってから 1 回だけ (下) */, point = settings.filterMode == SVCFilter.Point, sameSpotTolerance = settings.sameSpotDeltaE, variantSpread = settings.variantSpread,
                    // 描き戻した誤差で選ぶなら、情報量では拡大しない (1 回目は拡大なし、2 回目は誤差で選んだブロックだけ)
                    magnifyThreshold = settings.magnifyComplexAreas && settings.AllowsScaledAreas && mfb == null ? settings.magnifyThreshold : -1f,
                    magnifySpread = settings.magnifySpread,
                    magnifyBoost = settings.magnifyComplexAreas && settings.AllowsScaledAreas && mfb == null
                        ? DegradeBoost(pm, w, h, SVCFormats.Block(fmt)) : null,
                    magnifyFactor = settings.EffectiveMagnifyFactor,
                    magnifyPick = pinned ? mfb.mag : null,
                    noShrink = pinned ? mfb.noShrink : null,
                    variantDiff = variantDiff, variantResidual = variantResidual, pm = pm, cache = shareCache,
                    edits = settings.blockEdits,
                };
                // 境目の位置の候補はそれぞれ別に作れるので、並列に作る (結果は候補の順に比べるので、並列でなくても同じ)。
                // 診断を取るときは順に作る
                // 縮小するときは、縮小しないものも同じ境目の候補で試す (縮小すると共有の列が分かれて、別の境目で縮小しない方が小さいことがある)
                var trials = offs.SelectMany(o => o.mir ? pinned ? new[] { (o.gx, o.gy, true, mfb.mirrorStrict) } : new[] { (o.gx, o.gy, true, true), (o.gx, o.gy, true, false) }
                        : new[] { (o.gx, o.gy, false, false) })
                    .SelectMany(tr => shrink && !pinned ? new[] { (tr.Item1, tr.Item2, tr.Item3, tr.Item4, true), (tr.Item1, tr.Item2, tr.Item3, tr.Item4, false) }
                        : new[] { (tr.Item1, tr.Item2, tr.Item3, tr.Item4, shrink) }).ToList();
                var made = new DiceLayout[trials.Count];
                void MakeTrial(int i)
                {
                    var (gx, gy, mir, strict, sh) = trials[i];
                    var q = p.Clone();
                    q.gridX = gx;
                    q.gridY = gy;
                    q.mirrorStrict = strict;
                    // 対称線に合わせた並びでは、対称な位置のブロックを先に共有の候補にする
                    q.mirrorX = mir ? fixX : -1;
                    q.mirrorY = mir ? fixY : -1;
                    q.shrinkTolerance = sh ? 0f : -1f;
                    made[i] = DiceLayout.Create(work, w, h, q);
                }

                if (DiceLayout.ShareDiag != null)
                    for (int i = 0; i < trials.Count; i++) MakeTrial(i);
                else
                    System.Threading.Tasks.Parallel.For(0, trials.Count, MakeTrial);
                for (int ti = 0; ti < trials.Count; ti++)
                {
                    var (gx, gy, mir, strict, _) = trials[ti];
                    var d = made[ti];
                    double c = Cost(SVCFormats.Bytes(fmt, d.atlasWidth, d.atlasHeight), d.Count, Area(d.rects));
                    notes.Add($"{d.block}@{gx},{gy}{(mir ? strict ? "M" : "m" : "")}{(d.Shrunk > 0 ? $"+{d.Shrunk}s" : "")}{(d.Magnified > 0 ? $"+{d.Magnified}x" : "")}{(d.Reused > 0 ? $"+{d.Reused}r" : "")} {c:F0}");
                    // 象限ごとに反転して共有する並び (線対称) は、容量が 1 % 以内なら優先する (構造が単純で、色違いを足しても崩れにくい)
                    double cmp = strict ? c * (1 - StrictMirrorBias) : c;
                    if (cmp < bestHereCost)
                    {
                        bestHereCost = cmp;
                        bestHere = d;
                        bestHereMir = mir;
                        bestHereStrict = strict;
                    }
                }

                // 縮小したものと、しないもの (棚の余りで得にならないことがある) を比べる。
                // 境目を選ぶときは候補ごとに両方作っているので、境目を決め打ちするとき (描き戻した誤差で選ぶ 2 回目) だけ
                if (shrink && pinned && bestHere.Shrunk > 0)
                {
                    p.gridX = bestHere.gridX;
                    p.gridY = bestHere.gridY;
                    p.mirrorX = bestHereMir ? fixX : -1;
                    p.mirrorY = bestHereMir ? fixY : -1;
                    p.mirrorStrict = bestHereStrict;
                    p.shrinkTolerance = -1f;
                    var d = DiceLayout.Create(work, w, h, p);
                    double c = Cost(SVCFormats.Bytes(fmt, d.atlasWidth, d.atlasHeight), d.Count, Area(d.rects));
                    notes.Add($"{d.block}@{d.gridX},{d.gridY} noshrink {c:F0}");
                    if (c < bestHereCost)
                    {
                        bestHereCost = c;
                        bestHere = d;
                    }
                }

                if (bestHereCost < best || (settings.diceBlockSize > 0 && dice == null))
                {
                    best = bestHereCost;
                    dice = bestHere;
                    meshRects = null;
                    usedMirror = bestHereMir;
                    usedStrict = bestHereStrict;
                }
            }

            if (pinned)
            {
                if (mfb.mag == null) MeasuredRefine.Plan(work, w, h, settings, mfb, fb, bpp, log);
                blocks = new[] { mfb.block };
            }

            foreach (int b in blocks) TryBlock(b);
            // 自動なら、一番良かった大きさのとなり (圧縮のブロック 1 つ分だけ大きい・小さい) も試す。決まった候補の間の大きさが良いことがある
            if (settings.diceBlockSize == 0 && dice != null && !pinned)
            {
                for (int step = 0; step < 3; step++)
                {
                    int before = dice.block;
                    foreach (int c in new[] { dice.block + DiceLayout.Pad - fb, dice.block + DiceLayout.Pad + fb })
                        if (c - DiceLayout.Pad >= 8) TryBlock(c - DiceLayout.Pad);
                    if (dice.block == before) break; // となりの方が良ければ、さらにその先も
                }
            }

            // 縮小記録は既存のブロックの中から探す: 決まった並べ方で 1 回だけ作り直す (試す並べ方ごとに探すと時間がかかるため)。
            // 拡大記録を描き戻した誤差で選ぶときの 1 回目は、2 回目で選び直すので探さない
            if (dice != null && dice.Shrunk > 0 && settings.shrinkIntoBlocks && dice.MadeWith != null && !(mfb != null && mfb.pass1))
            {
                var q = dice.MadeWith.Clone();
                q.shrinkIntoBlocks = true;
                var d2 = DiceLayout.Create(work, w, h, q);
                double c1 = Cost(SVCFormats.Bytes(fmt, dice.atlasWidth, dice.atlasHeight), dice.Count, Area(dice.rects));
                double c2 = Cost(SVCFormats.Bytes(fmt, d2.atlasWidth, d2.atlasHeight), d2.Count, Area(d2.rects));
                notes.Add($"shrinkinto {d2.ShrunkInto} {c2:F0}");
                if (d2.ShrunkInto > 0 && c2 <= c1) dice = d2;
            }

            if (dice != null)
            {
                gridNote = SVCLoc.T($"ブロックの境目 x ≡ {dice.gridX}, y ≡ {dice.gridY} (一辺 {dice.block} px)", $"block grid x ≡ {dice.gridX}, y ≡ {dice.gridY} ({dice.block} px)");
                if (mirror)
                    gridNote += usedMirror ? usedStrict ? SVCLoc.T("、対称線に合わせ、ほかの側は最初の側を反転して共有", ", aligned to the mirror line; the other sides share flipped blocks of the first side")
                        : SVCLoc.T("、対称線に合わせた", ", aligned to the mirror line")
                        : SVCLoc.T("、対称線に合わせても得にならないため総当たりの位置", ", the searched position (aligning to the mirror line didn't pay off)");
            }

            log.AppendLine($"  layout: {(dice != null ? $"diced {dice.block}px grid {dice.gridX},{dice.gridY}, {dice.Count} quads ({dice.Reused} shared, {dice.Shrunk} shrunk, {dice.Magnified} magnified, {dice.MagnifiedShared} magnified shared, {dice.ShiftedShared} shifted, {dice.RegionShared} region, {dice.ShrunkShared} shrunk shared, {dice.ShrunkInto} shrunk into blocks, {dice.VariantBlockCount} variant blocks) -> {dice.atlasWidth}x{dice.atlasHeight} fill {dice.PackFill:P0}" : "not packed")} (cost {string.Join(", ", notes)})");
            if (mfb != null && mfb.pass1)
            {
                // 1 回目の並べ方を覚える (2 回目は同じ境目で、描き戻した誤差から選び直す)
                mfb.block = dice?.block ?? -1;
                if (dice != null)
                {
                    mfb.gridX = dice.gridX;
                    mfb.gridY = dice.gridY;
                    mfb.mirror = usedMirror;
                    mfb.mirrorStrict = usedStrict;
                    mfb.shrink = dice.Shrunk > 0;
                    mfb.rects1 = (int[])dice.rects.Clone();
                }
            }

            diceOut = dice;
            meshRectsOut = meshRects;
            gridNoteOut = gridNote;
        }

        /// <summary>
        /// インデックスのダイシング: 作業用の画像を高さ block の帯に分け、帯ごとに不透明な列の範囲 (区間) を画素単位で取り出す
        /// (block 未満のすき間はつなげる)。区間を上下左右 1px ののりしろ付きで 1 枚のアトラスに棚詰めする。
        /// 描くときは区間ごとに 1 つの四角形で元の位置に置く (頂点は区間 1 つに 4 つ)。
        /// 帯の高さ + のりしろ 2 は圧縮のブロックの倍数にそろえる。
        /// 「類似ブロックを共有する」なら、区間の中の block × block のブロック (境目は全体で共通の格子) のうち、周り 1px も含めて
        /// 全色違いで同じ絵 (反転・90° 回転を含む) が前にあれば、アトラスに入れずにそのブロックを指す四角形にする
        /// (横に続く共有は、元も横に続いていれば 1 つの四角形にまとめる)。
        /// 区間の組は (x0, y0, w, h, ax, ay, t): 作業用の画像での位置と大きさ、アトラスでの位置 (区間の左下にあたる所)、
        /// 向き t (0 = そのまま。bit 2 = 左右反転してから、bit 0-1 = 90° 回転の回数。bit 3 = 共有、bit 4-9 = 縮小率)。
        /// </summary>
        internal sealed class DiceLayout
        {
            public const int Stride = 7;
            /// <summary>向き t に立てる「共有 (アトラスの場所を持たない)」の印。向きは t &amp; 7。</summary>
            public const int ReuseFlag = 8;
            /// <summary>t: 線対称の許容度 (差のマップ) で共有したブロック。画質は共有元の画質を流用する。</summary>
            public const int RegionFlag = 1 << 28;
            /// <summary>共有の作業中の向きに付ける、線対称の許容度で共有した印。</summary>
            const int RegionShare = 16;
            // 共有元を横に 1 画素ずらして指す (並べ方を決める間だけの印): 手描きの左右で、対称線が所々 1 画素ずれている所を共有する
            const int ShiftLeft = 1 << 24, ShiftRight = 1 << 25, ShiftMask = ShiftLeft | ShiftRight;
            static int ShiftOf(int t) => (t & ShiftLeft) != 0 ? -1 : (t & ShiftRight) != 0 ? 1 : 0;

            public int block, atlasWidth, atlasHeight, workWidth, workHeight;
            /// <summary>元がアトラスに無く、共有をやめた共有先のブロックの数 (ブロックの指定のぶつかりなど)。</summary>
            public int DroppedShares;
            /// <summary>拡大記録の区間のテクセルを、エッジを保つ補間 (DCCI) で作る (false: 最小二乗 FitTexels)。</summary>
            public bool EdgeDirectedMagnify = true;
            /// <summary>補間しない (ポイント) で描く: 拡大記録の区間のテクセルを EPX (Scale2x) 式で作る (等倍では元の色、拡大すると斜めの輪郭がなめらか)。</summary>
            public bool PointMagnify;
            /// <summary>縮小したときの元の解像度 (拡大した区間のテクセルをここから作る)。null なら作業用の画像を引き伸ばす。</summary>
            internal DetailSource Detail;
            public int[] rects;
            /// <summary>診断用 (null 以外なら、線対称の並びで対称な相手と比べた値を書く)。</summary>
            public static System.Text.StringBuilder ShareDiag;
            /// <summary>診断: 共有の判定で引っかかった画素 (x, y, 色違い, 種類 1 = 辺 2 = 目立ち度, 値, まわりとの差, 不透明度 (こちら), 不透明度 (元))。</summary>
            public static List<(int x, int y, int k, int kind, float v, float con, float a1, float a2)> DiagPixels;
            /// <summary>拡大した元を指す共有するブロック (四角形) の数。</summary>
            public int MagnifiedShared;
            /// <summary>共有元を 1 画素ずらして指す共有のブロックの数。</summary>
            public int ShiftedShared;
            /// <summary>領域ごとの左右の共有で共有したブロックの数 (候補にした数。得にならず外れたものも含む)。</summary>
            public int RegionShared, ShrunkShared, ShrunkInto;
            /// <summary>作ったときの設定 (縮小した区間を等倍の区間の中から探して作り直すため)。</summary>
            internal Params MadeWith;
            public bool HasRegionShares => Enumerable.Range(0, Count).Any(r => (rects[r * Stride + 6] & RegionFlag) != 0);
            /// <summary>
            /// 区間ごとの描く色違い (ビット。0 = 全部)。null なら全部の区間が全部の色違い。色違いごとのブロックを作ったときだけ。
            /// </summary>
            public int[] masks;
            public int variantCount;
            public const int MaxVariantBlocks = 20; // UV の整数部に色違いのビットを入れる (u・v に 10 ビットずつ)
            public bool HasMasks => masks != null;
            /// <summary>色違いごとのブロックの数。</summary>
            public int VariantBlockCount => masks == null ? 0 : masks.Count(m => m != 0 && (m & (m - 1)) == 0);
            public int MaskOf(int r) => masks == null || r < 0 || r >= masks.Length ? 0 : masks[r];
            public static bool InMask(int mask, int k) => mask == 0 || ((mask >> k) & 1) != 0;

            /// <summary>縮小して記録した区間の数。</summary>
            public int Shrunk { get; private set; }
            public int Magnified { get; private set; }
            /// <summary>詰めたときの、アトラスのうち区間 (のりしろ込み) が占める割合。</summary>
            public float PackFill { get; private set; }

            /// <summary>
            /// 区間のアトラスでの大きさ (テクセル)。t の bit 4-15 = 幅、bit 16-27 = 高さ (0 = 区間の画素の数と同じ)。
            /// t の bit 0-2 = 向き、bit 3 = 共有 (ReuseFlag)。大きさを変えた区間の向きは 0。
            /// </summary>
            public static int TexW(int t, int w) => ((t >> 4) & 0xFFF) is int a && a != 0 ? a : w;
            public static int TexH(int t, int h) => ((t >> 16) & 0xFFF) is int a && a != 0 ? a : h;
            public const int SizeMask = 0x0FFFFFF0;
            public static bool Resized(int t) => (t & SizeMask) != 0;
            public const int MaxTexels = 0xFFF;
            public static int SizeBits(int ax, int ay, int w, int h) => (ax == w ? 0 : ax << 4) | (ay == h ? 0 : ay << 16);
            /// <summary>区間 r のテクセルの数と画素の数の比 (面積)。1 より小さい = 縮小、大きい = 拡大。</summary>
            public static double AreaRatio(int[] rects, int r)
            {
                int o = r * Stride;
                return (double)TexW(rects[o + 6], rects[o + 2]) * TexH(rects[o + 6], rects[o + 3]) / Math.Max(1, rects[o + 2] * rects[o + 3]);
            }

            /// <summary>縮小するときの解像度 (テクセル / 画素) の候補 (小さい順)。</summary>
            static readonly double[] ShrinkDensities = { 1 / 16.0, 1 / 12.0, 1 / 8.0, 1 / 6.0, 1 / 4.0, 1 / 3.0, 3 / 8.0, 1 / 2.0, 5 / 8.0, 3 / 4.0, 7 / 8.0 };

            /// <summary>
            /// 画素 n を解像度 d で記録するときのテクセルの数。縮小は、のりしろ 2 を足して圧縮のブロックの倍数になるまでの空きも使う
            /// (使わなくても容量は同じ)。画素の数以上になるなら n (そのまま)。拡大は n × d (四捨五入)。
            /// 半端な倍率のテクセルは、ポイントでは真下の画素、バイリニアでは境目に沿って 2 倍にした絵から取って描き戻しで補正する (ToAtlas)。
            /// </summary>
            static int Texels(int n, double d, int fb)
            {
                if (Math.Abs(d - 1) < 1e-9) return n;
                int m = CellSize((int)Math.Ceiling(n * d - 1e-6), fb) - Pad;
                if (d < 1) return m < n ? Math.Max(1, m) : n;
                int mg = Math.Max(n + 1, (int)Math.Round(n * d));
                return mg <= MaxTexels ? mg : n;
            }

            public int Count => rects.Length / Stride;
            public int Reused { get; private set; }
            /// <summary>ブロックの境目の位置 (境目 ≡ gridX, gridY (mod block))。</summary>
            public int gridX, gridY;
            int[] _map; // 作業用の画像の画素 → アトラスの画素 (-1 = なし)
            int[] _rectOf; // 作業用の画像の画素 → 区間の番号 (-1 = なし)
            int[] _back; // アトラスの画素 → 区間番号 (-1 = なし)

            /// <summary>
            /// 向き t の四角形 (幅 W, 高さ H) の画素 (i, j) が、元の四角形のどの画素か。周り 1px (−1, W) も同じ式で扱える。
            /// 向き: bit 2 = 左右反転してから、bit 0-1 = 90° 回転の回数。90° 回転 (t が奇数) は正方形 (W = H) のときだけ。
            /// </summary>
            public static void Xf(int t, int W, int H, int i, int j, out int si, out int sj)
            {
                switch (t & 7)
                {
                    case 0: si = i; sj = j; return;
                    case 2: si = W - 1 - i; sj = H - 1 - j; return;          // 180°
                    case 4: si = W - 1 - i; sj = j; return;                  // 左右反転
                    case 6: si = i; sj = H - 1 - j; return;                  // 上下反転
                }

                if ((t & 4) != 0) i = W - 1 - i;
                for (int r = 0; r < (t & 3); r++)
                {
                    int ni = W - 1 - j;
                    j = i;
                    i = ni;
                }

                si = i;
                sj = j;
            }

            public static void Xf(int t, int B, int i, int j, out int si, out int sj) => Xf(t, B, B, i, j, out si, out sj);

            /// <summary>Xf の連続座標版 (四角形の角の UV 用)。</summary>
            public static Vector2 XfC(int t, float W, float H, float u, float v)
            {
                switch (t & 7)
                {
                    case 0: return new Vector2(u, v);
                    case 2: return new Vector2(W - u, H - v);
                    case 4: return new Vector2(W - u, v);
                    case 6: return new Vector2(u, H - v);
                }

                if ((t & 4) != 0) u = W - u;
                for (int r = 0; r < (t & 3); r++)
                {
                    float nu = W - v;
                    v = u;
                    u = nu;
                }

                return new Vector2(u, v);
            }

            /// <summary>向きの合成: 画素を向き first で写し、さらに向き then で写したものと同じ向き (Xf(t) = Xf(then) ∘ Xf(first))。</summary>
            public static int Compose(int first, int then)
            {
                for (int t = 0; t < 8; t++)
                {
                    bool same = true;
                    for (int j = 0; j < 3 && same; j++)
                        for (int i = 0; i < 3 && same; i++)
                        {
                            Xf(first, 3, i, j, out int a, out int b);
                            Xf(then, 3, a, b, out int c, out int d);
                            Xf(t, 3, i, j, out int e, out int f);
                            same = c == e && d == f;
                        }

                    if (same) return t;
                }

                return 0;
            }

            /// <summary>区間 r の中の点 (作業用の画像の連続座標) のアトラスでの位置。</summary>
            public static Vector2 AtlasPoint(int[] rects, int r, float x, float y)
            {
                int o = r * Stride;
                float u = x - rects[o], v = y - rects[o + 1];
                int tt = rects[o + 6];
                int t = tt & 7;
                // 向きを元の画素の位置にしてから、テクセルの倍率 (大きさを変えた区間・拡大した元を指す共有) を掛ける
                var p = t == 0 ? new Vector2(u, v) : XfC(t, rects[o + 2], rects[o + 3], u, v);
                if (Resized(tt))
                    p = new Vector2(p.x * TexW(tt, rects[o + 2]) / rects[o + 2], p.y * TexH(tt, rects[o + 3]) / rects[o + 3]);
                return p + new Vector2(rects[o + 4], rects[o + 5]);
            }

            /// <summary>どれかの色違いで不透明な画素。</summary>
            public static bool[] Occupancy(Color32[][] work, int w, int h)
            {
                var any = new bool[w * h];
                for (int i = 0; i < w * h; i++)
                    foreach (var s in work)
                        if (s[i].a > 0)
                        {
                            any[i] = true;
                            break;
                        }

                return any;
            }

            /// <summary>列ごとの、不透明な画素の数の累積 (列 x の行 0..y-1 = pre[x * (h + 1) + y])。</summary>
            public static int[] ColumnPrefix(bool[] any, int w, int h)
            {
                var pre = new int[w * (h + 1)];
                for (int x = 0; x < w; x++)
                {
                    int o = x * (h + 1);
                    for (int y = 0; y < h; y++) pre[o + y + 1] = pre[o + y] + (any[y * w + x] ? 1 : 0);
                }

                return pre;
            }

            /// <summary>対称線 (画素 i の相手 = A − i) の手前の終わりと、向こう側の始まり (画素の中央を通るなら、その 1 画素が間に残る)。</summary>
            public static void MirrorSides(int A, out int lowEnd, out int highStart)
            {
                lowEnd = (A + 1) >> 1;
                highStart = A + 1 - lowEnd;
            }

            /// <summary>
            /// 帯の境目 (y ≡ offset (mod band)) で分けた帯 (y0, 高さ) の一覧。mirrorSum が 0 以上なら、対称線の向こう側は
            /// 手前の格子を反転した格子にする (向こう側の帯が手前の帯をちょうど反転したものになる)。
            /// </summary>
            public static List<(int y0, int bh)> Bands(int h, int band, int offset, int mirrorSum = -1)
            {
                if (mirrorSum >= 0)
                {
                    MirrorSides(mirrorSum, out int lowEnd, out int highStart);
                    var bounds = new SortedSet<int> { 0, h };
                    int off = Mod(offset, band), offR = Mod(mirrorSum + 1 - offset, band);
                    for (int y = off; y < h; y += band)
                        if (y > 0 && y <= lowEnd) bounds.Add(y);
                    for (int y = offR; y < h; y += band)
                        if (y > 0 && y >= highStart) bounds.Add(y);
                    if (lowEnd > 0 && lowEnd < h) bounds.Add(lowEnd);
                    if (highStart > 0 && highStart < h) bounds.Add(highStart);
                    var list = new List<(int y0, int bh)>();
                    int prev = -1;
                    foreach (int y in bounds)
                    {
                        if (prev >= 0)
                            for (int y0 = prev; y0 < y; y0 += band)
                                list.Add((y0, Math.Min(band, y - y0)));
                        prev = y;
                    }

                    return list;
                }

                var bands = new List<(int y0, int bh)>();
                int start = ((offset % band) + band) % band;
                if (start > 0) bands.Add((0, Math.Min(start, h)));
                for (int y0 = start; y0 < h; y0 += band) bands.Add((y0, Math.Min(band, h - y0)));
                return bands;
            }

            /// <summary>帯 (y0, 高さ bh) の区間 (不透明な列の範囲を 1px 広げ、すき間が joinGap 未満ならつなげたもの)。</summary>
            public static void BandSpans(int[] colPre, int w, int h, int y0, int bh, int joinGap, List<(int x0, int y0, int w, int h)> pieces)
            {
                int ya = Math.Max(0, y0 - 1), yb = Math.Min(h, y0 + bh + 1);
                var occ = new bool[w];
                for (int x = 0; x < w; x++)
                {
                    if (colPre[x * (h + 1) + yb] - colPre[x * (h + 1) + ya] <= 0) continue;
                    occ[x] = true;
                    if (x > 0) occ[x - 1] = true;
                    if (x + 1 < w) occ[x + 1] = true;
                }

                int start = -1, lastEnd = -1;
                int first = pieces.Count;
                for (int x = 0; x <= w; x++)
                {
                    bool o = x < w && occ[x];
                    if (o && start < 0)
                    {
                        if (lastEnd >= 0 && x - lastEnd < joinGap && pieces.Count > first)
                        {
                            var p = pieces[pieces.Count - 1];
                            start = p.x0;
                            pieces.RemoveAt(pieces.Count - 1);
                        }
                        else start = x;
                    }
                    else if (!o && start >= 0)
                    {
                        pieces.Add((start, y0, x - start, bh));
                        lastEnd = x;
                        start = -1;
                    }
                }
            }

            /// <summary>
            /// 区間 (x0, 幅 sw) の中の、共有を調べるブロックの左端 (格子 x ≡ gx)。mirrorSum が 0 以上なら、対称線の手前は格子 gx、
            /// 向こう側は手前の格子を反転した格子 (対称線をまたぐブロックは作らない)。
            /// </summary>
            public static IEnumerable<int> BlockXs(int x0, int sw, int B, int gx, int mirrorSum = -1)
            {
                int end = x0 + sw;
                if (mirrorSum < 0)
                {
                    for (int bx = x0 + Mod(gx - x0, B); bx + B <= end; bx += B) yield return bx;
                    yield break;
                }

                MirrorSides(mirrorSum, out int lowEnd, out int highStart);
                for (int bx = x0 + Mod(gx - x0, B); bx + B <= Math.Min(end, lowEnd); bx += B) yield return bx;
                int s0 = Math.Max(x0, highStart);
                for (int bx = s0 + Mod(mirrorSum + 1 - gx - s0, B); bx + B <= end; bx += B) yield return bx;
            }

            /// <summary>
            /// 帯 (高さ band、境目 y ≡ bandOffset) ごとに、どれかの色違いで不透明な画素がある横の区間を求める。区間は上下左右 1px 広げる
            /// (バイリニアで透明な外側へ溶けていく半画素ぶんを描くため。ぴったりで切ると縁がギザギザになる)。
            /// すき間が joinGap 未満なら前の区間につなげる (四角形を増やさない)。
            /// </summary>
            public static List<(int x0, int y0, int w, int h)> Spans(Color32[][] work, int w, int h, int band, int joinGap, int bandOffset = 0, int mirrorSumY = -1)
            {
                var pre = ColumnPrefix(Occupancy(work, w, h), w, h);
                var pieces = new List<(int x0, int y0, int w, int h)>();
                foreach (var (y0, bh) in Bands(h, band, bandOffset, mirrorSumY)) BandSpans(pre, w, h, y0, bh, joinGap, pieces);
                return pieces;
            }

            /// <summary>
            /// 詰めないときのメッシュ: 帯ごとの区間を、そのまま (UV = 位置) 四角形にする。
            /// 帯の高さは「描く画素数 + 四角形 1 つあたりの手間」が一番小さくなるものを選ぶ (1 枚の四角形も候補)。
            /// </summary>
            public static int[] MeshRects(Color32[][] work, int w, int h)
            {
                // 四角形 1 つのコスト (頂点 4 つの処理と、容量 約 172 B) を、描く画素数に換算した目安。
                // 小さくすると四角形が増えて容量が増える
                const int quadCost = 320;
                const int maxQuads = 64;
                long bestCost = (long)w * h + quadCost;
                List<(int x0, int y0, int w, int h)> best = null;
                foreach (int band in new[] { 8, 12, 16, 24, 32, 48, 64, 96, 128, 192, 256 })
                {
                    if (band >= h) break;
                    var sp = Spans(work, w, h, band, Math.Max(2, quadCost / band));
                    if (sp.Count == 0 || sp.Count > maxQuads) continue;
                    long cost = sp.Sum(p => (long)p.w * p.h) + (long)quadCost * sp.Count;
                    if (cost < bestCost)
                    {
                        bestCost = cost;
                        best = sp;
                    }
                }

                if (best == null) return FullRect(w, h);
                var r = new int[best.Count * Stride];
                for (int i = 0; i < best.Count; i++)
                {
                    int o = i * Stride;
                    r[o] = r[o + 4] = best[i].x0;
                    r[o + 1] = r[o + 5] = best[i].y0;
                    r[o + 2] = best[i].w;
                    r[o + 3] = best[i].h;
                }

                return r;
            }

            public static int[] FullRect(int w, int h) => new[] { 0, 0, w, h, 0, 0, 0 };

            /// <summary>
            /// 区間の上下左右ののりしろの合計 (2 = 1px ずつ、0 = のりしろなし)。ビルドの最初に設定から決める
            /// (エディターのビルドは 1 つずつ動くので静的に持つ。ビルドの中の並列の処理は同じ値を読む)。
            /// のりしろはバイリニアでとなりの区間の色を拾わないためのもの。補間しない (Point) なら要らない。
            /// </summary>
            public static int Pad = 2;
            /// <summary>区間の内側の左上の、のりしろの分のずれ (0 か 1)。</summary>
            public static int PadHalf => Pad / 2;

            /// <summary>のりしろを足して圧縮のブロックの倍数にそろえた、アトラスの棚の高さ。帯の高さはこれ − のりしろ。</summary>
            public static int CellSize(int requestedBlock, int formatBlock)
            {
                int b = Math.Max(1, formatBlock);
                return Math.Max(b, (requestedBlock + Pad + b - 1) / b * b);
            }

            /// <summary>区間の番号 (のりしろ込み)。使わない場所は -1。</summary>
            public int PieceAt(int ax, int ay) => _back[ay * atlasWidth + ax];

            /// <summary>レイアウトを作る設定。</summary>
            public sealed class Params
            {
                public int requestedBlock, formatBlock;
                /// <summary>インデックスの形式の 1 画素あたりのビット数 (共有・縮小が得かの判断に使う)。</summary>
                public float bitsPerPixel = 8;
                /// <summary>類似ブロックを共有する。</summary>
                public bool share;
                /// <summary>共有の許容誤差 (0〜0.15。色違いごと、周り 1px も含めた乗算済み RGBA。不透明の割合 × 不透明の RMS)。</summary>
                public float tolerance;
                /// <summary>共有: 色の差が激しい画素の許容割合。</summary>
                /// <summary>ノイズ許容度 (0〜1): 孤立した 1 画素の誤差を差し引く割合。</summary>
                public float noiseTolerance = 0.5f;
                /// <summary>対称な相手と比べるとき、共有元を横に 1 画素ずらしたものも試す。</summary>
                public bool shiftShare = true;
                /// <summary>線対称の許容度 (0〜0.5): 差のマップ (反転して重ねた差をぼかしたもの) がこれ未満の所を対称な位置で共有する (左右・上下)。0 で使わない。</summary>
                public float mirrorDiffTolerance = 20f; // 線対称の許容度 (目立ち度の上限 ΔE)
                public float shareDeltaE = 15f; // 共有の許容誤差 (目立ち度の上限 ΔE)
                /// <summary>共有の中心の緩さ (0〜3): ブロックの中心ほど判定を緩める度合い (中心で 1 + この値 倍)。辺 (つなぎ目) は少し厳しくする。</summary>
                public float shareCenterLoose = 1f;
                /// <summary>共有の判定を「線の途切れ・まとまった差」で行う (細かな差は見ない)。false = 画素ごとの見た目の差で。</summary>
                public bool shareByLines;
                /// <summary>まとまった差の許容度 (0〜1)・ずれと陰影の緩さ (0〜1)。</summary>
                public float shareClumpTolerance, shareLooseness;
                /// <summary>単純な所を縮小して記録するときの許容誤差 (引き伸ばしたときの RMS)。負なら縮小しない。</summary>
                public float shrinkTolerance = -1f;
                /// <summary>縮小: 色の差が激しい画素の許容割合。</summary>
                /// <summary>縮小: となりの画素との色の差 (ΔE) がこれを超える所は縮小しない (単色・なめらかなグラデーションだけ)。引き伸ばしたときの差もこれまで。</summary>
                public float shrinkDeltaE = 10f;
                /// <summary>縮小した区間を、アトラスに入る等倍の区間の中の似た所 (テクセルの窓) を指すようにして、アトラスに入れない。</summary>
                public bool shrinkIntoBlocks;
                /// <summary>補間しない (ポイント): 引き伸ばした所は一番近いテクセルで描かれる。</summary>
                public bool point;
                /// <summary>拡大記録: 情報量 (となりとの色の差の平均) がこれ以上の所を 2 倍に拡大する。負なら拡大しない。</summary>
                public float magnifyThreshold = -1f;
                public float[] magnifyBoost; // 劣化しやすい所で情報量に足す値 (画素ごと。DegradeBoost)
                /// <summary>拡大記録の倍率 (1.1〜2。テクセルの数 = 画素の数 × これ)。</summary>
                public double magnifyFactor = 2;
                /// <summary>描き戻した誤差で選んだ拡大 (画素ごと。bit 1 = 横、bit 2 = 縦)。null でなければ、情報量の代わりにこれで決める。</summary>
                public byte[] magnifyPick;
                /// <summary>描き戻すと許容誤差を超えた縮小の所 (画素ごと)。ここにかかる区間は縮小しない。</summary>
                public bool[] noShrink;
                public float magnifySpread;
                public float sameSpotTolerance = 15f, variantSpread; // 同一箇所の許容誤差 (目立ち度の上限 ΔE)
                public float[][] variantResidual; // 色違いごとの、ほかの色違いから予測した色との差 (画素ごと、0〜1)
                public List<SVCBlockEdit> edits; // ブロックのブロックの指定 (後の指定ほど優先)

                /// <summary>範囲にかかるブロックの指定の状態: 1 = する、−1 = しない、0 = 指定なし (後の指定ほど優先)。</summary>
                public int EditState(SVCEditKind kind, int x, int y, int cw, int ch, int variant = -1)
                {
                    if (edits == null) return 0;
                    for (int i = edits.Count - 1; i >= 0; i--)
                    {
                        var e = edits[i];
                        if (e == null || e.kind != kind || (variant >= 0 && e.variant != variant) || !e.Hits(x, y, cw, ch)) continue;
                        return e.on ? 1 : -1;
                    }

                    return 0;
                }

                public bool AnyEdit(SVCEditKind kind, bool on) => edits != null && edits.Any(e => e != null && e.kind == kind && e.on == on);
                /// <summary>ブロックの境目の位置 (境目 ≡ gridX, gridY (mod ブロックの一辺))。</summary>
                public int gridX, gridY;
                /// <summary>
                /// 対称線 (縦・横。画素 i の相手 = A − i。-1 = なし)。帯・ブロックの格子は、向こう側では手前を反転したものにする。あれば、対称な位置のブロックを
                /// 反転したもの (左右・上下・180°) を最初に共有の候補にする (4 つの象限で同じブロックを使える)。
                /// </summary>
                public int mirrorX = -1, mirrorY = -1;
                /// <summary>
                /// 対称線があるとき、最初の象限 (対称線の手前) のブロックどうしは共有しない。最初の象限がそのままアトラスに入るので、
                /// ほかの象限は象限ごと反転した続きの共有 (帯ごとに 1 つの四角形) になる。
                /// </summary>
                public bool mirrorStrict;
                /// <summary>色違いごとの「絵が違う」画素 (作業用の画像の大きさ)。null なら色違いごとのブロックを作らない。</summary>
                public bool[][] variantDiff;
                /// <summary>Premultiplied(work) (無ければ作る)。</summary>
                public float[][] pm;
                /// <summary>並べ方の候補をいくつも作るときに使い回すもの (同じ pm・同じ設定のあいだ)。null なら使い回さない。</summary>
                public ShareCache cache;

                public Params Clone() => (Params)MemberwiseClone();
            }

            /// <summary>
            /// 並べ方の候補 (ブロックの大きさ・境目の位置・線対称に合わせるか) をいくつも作るとき、候補によらないものを使い回す:
            /// 比べるための絵 (透明な所を埋めたもの・ぼかしたもの)、差のマップの白い所、ブロックどうしの判定 (位置・向きが同じなら同じ結果)。
            /// </summary>
            public sealed class ShareCache
            {
                public float[][] cmp, cmpB, lab, con;
                public bool[] opqMask;
                public readonly Dictionary<(bool vertical, int A, int shift), bool[]> white = new Dictionary<(bool, int, int), bool[]>();
                public readonly Dictionary<(bool vertical, int A, int shift), float[]> mirrorVis = new Dictionary<(bool, int, int), float[]>(); // 反転して重ねた差の目立ち度
                public readonly Dictionary<(bool vertical, int A, int shift), float[]> mirrorRaw = new Dictionary<(bool, int, int), float[]>(); // 同じく割り引かない ΔE
                public readonly System.Collections.Concurrent.ConcurrentDictionary<(int B, int dx, int dy, int sx, int sy, int t), bool> close =
                    new System.Collections.Concurrent.ConcurrentDictionary<(int, int, int, int, int, int), bool>();
                public readonly Dictionary<(int B, int x, int y), (float[] mean, float[] thumb, int opq, int part)> desc =
                    new Dictionary<(int, int, int), (float[], float[], int, int)>();
                public readonly Dictionary<(int B, int x, int y), List<(int i, int j)>> order = new Dictionary<(int, int, int), List<(int i, int j)>>();
                // 粗い候補選び (平均・縮小した絵) を通る向きと、周り 1px のつながり
                public readonly Dictionary<(int B, int dx, int dy, int sx, int sy), (int t, double ring)[]> coarse =
                    new Dictionary<(int, int, int, int, int), (int, double)[]>();
            }

            static int Mod(int a, int m) => ((a % m) + m) % m;

            /// <summary>
            /// ブロックの境目の位置 (gridX, gridY) の候補を、だいたいの容量 (インデックス + 四角形) で順位付けする。
            /// 帯ごとの区間と、共有できそうなブロック (全色違いをまとめた明るさ・アルファ・色みの縮小した絵が同じもの) から見積もる。
            /// fixX / fixY が 0 以上なら、その向きは線対称 (画素 i の相手 = fix − i): 境目は対称線に合わせ、向こう側は反転した格子。
            /// </summary>
            /// <param name="searchFraction">探索品質 (0 = 探さない、1 = 丁寧に)。</param>
            /// <param name="shrink">縮小記録する (ベタ塗りのブロックは共有の見積もりから外す)。</param>
            public static List<(int gx, int gy, double cost)> RankOffsets(float[][] pm, bool[] any, int w, int h, int requestedBlock, int formatBlock,
                float bitsPerPixel, bool share, float tolerance, int fixX, int fixY, float searchFraction = 1f, bool shrink = false)
            {
                int fb = Math.Max(1, formatBlock);
                int cell = CellSize(requestedBlock, fb), B = cell - Pad, E = B + 2;
                double bytesPx = bitsPerPixel / 8.0;
                var colPre = ColumnPrefix(any, w, h);
                int K = pm.Length;
                // 全色違いをまとめた特徴 3 つ (明るさ・アルファ・赤 − 青) の累積和
                int sw = w + 1;
                var sat = new double[3][];
                for (int c = 0; c < 3; c++) sat[c] = new double[sw * (h + 1)];
                for (int y = 0; y < h; y++)
                {
                    double r0 = 0, r1 = 0, r2 = 0;
                    for (int x = 0; x < w; x++)
                    {
                        double f0 = 0, f1 = 0, f2 = 0;
                        int q = (y * w + x) * 4;
                        for (int k = 0; k < K; k++)
                        {
                            var f = pm[k];
                            f0 += 0.2126 * f[q] + 0.7152 * f[q + 1] + 0.0722 * f[q + 2];
                            f1 += f[q + 3];
                            f2 += f[q] - f[q + 2];
                        }

                        r0 += f0 / K;
                        r1 += f1 / K;
                        r2 += f2 / K;
                        int o = (y + 1) * sw + x + 1;
                        sat[0][o] = sat[0][o - sw] + r0;
                        sat[1][o] = sat[1][o - sw] + r1;
                        sat[2][o] = sat[2][o - sw] + r2;
                    }
                }

                double RectSum(int c, int x0, int y0, int x1, int y1)
                {
                    x0 = Math.Max(0, x0); y0 = Math.Max(0, y0); x1 = Math.Min(w, x1); y1 = Math.Min(h, y1);
                    if (x1 <= x0 || y1 <= y0) return 0;
                    var s = sat[c];
                    return s[y1 * sw + x1] - s[y0 * sw + x1] - s[y1 * sw + x0] + s[y0 * sw + x0];
                }

                int NT = B % 2 == 0 ? 4 : 3;
                var cuts = NT == 4 ? new[] { -1, B / 4, B / 2, B - B / 4, B + 1 } : new[] { -1, (B + 1) / 3, B - (B + 1) / 3, B + 1 };
                double q8 = Math.Max(2 * tolerance, 2 / 255.0);
                // ブロック (x0, y0) の縮小した絵を量子化したもの (区画 × 3)
                int[] Thumb(int x0, int y0)
                {
                    var t = new int[NT * NT * 3];
                    for (int cy = 0; cy < NT; cy++)
                        for (int cx = 0; cx < NT; cx++)
                        {
                            int ax = x0 + cuts[cx], bx = x0 + cuts[cx + 1], ay = y0 + cuts[cy], by = y0 + cuts[cy + 1];
                            double area = (double)(bx - ax) * (by - ay);
                            for (int c = 0; c < 3; c++) t[(cy * NT + cx) * 3 + c] = (int)Math.Round(RectSum(c, ax, ay, bx, by) / area / q8);
                        }

                    return t;
                }

                bool IsFlat(int[] th)
                {
                    for (int i = 3; i < th.Length; i++)
                        if (th[i] != th[i % 3])
                            return false;
                    return true;
                }

                ulong Key(int[] th, int t)
                {
                    // 向き t で共有するとき: こちらの区画 c = 元の区画 Xf(t, c)。元の向きでの並びに直してからハッシュする
                    var a = new int[th.Length];
                    for (int cy = 0; cy < NT; cy++)
                        for (int cx = 0; cx < NT; cx++)
                        {
                            Xf(t, NT, cx, cy, out int scx, out int scy);
                            for (int c = 0; c < 3; c++) a[(scy * NT + scx) * 3 + c] = th[(cy * NT + cx) * 3 + c];
                        }

                    ulong hsh = 1469598103934665603UL;
                    foreach (int v in a) hsh = (hsh ^ (uint)v) * 1099511628211UL;
                    return hsh;
                }

                // 帯の境目 (y) ごとの区間と、区間だけの容量 (速い)
                int FixOff(int A) { MirrorSides(A, out int le, out _); return Mod(le, B); }
                var allOy = fixY >= 0 ? new[] { FixOff(fixY) } : Enumerable.Range(0, B).ToArray();
                var spansOf = new List<(int x0, int y0, int w, int h)>[allOy.Length];
                var baseOf = new double[allOy.Length];
                System.Threading.Tasks.Parallel.For(0, allOy.Length, i =>
                {
                    var spans = new List<(int x0, int y0, int w, int h)>();
                    foreach (var (y0, bh) in Bands(h, B, allOy[i], fixY)) BandSpans(colPre, w, h, y0, bh, B, spans);
                    double c = 0;
                    foreach (var sp in spans) c += (sp.w + Pad) * CellSize(sp.h, fb) * bytesPx + SpriteQuadBytes;
                    spansOf[i] = spans;
                    baseOf[i] = c;
                });

                // 1 つの位置 (ox, 帯の並び yi) のだいたいの容量: 区間の容量 − 共有できそうなブロックの得 − 縮小できそうなブロックの得。
                // ブロックの縮小した絵 (累積和で 1 ブロックあたり定数時間) を量子化してハッシュで同じものを探す
                var thumbCache = new System.Collections.Concurrent.ConcurrentDictionary<(int x, int y), int[]>();
                bool useThumbs = share || shrink;
                bool IsSmooth(int[] th)
                {
                    // となりの区画との差が量子化の 1 段以内 (なめらかなグラデーション)
                    for (int cy = 0; cy < NT; cy++)
                        for (int cx = 0; cx < NT; cx++)
                            for (int c = 0; c < 3; c++)
                            {
                                int v = th[(cy * NT + cx) * 3 + c];
                                if (cx + 1 < NT && Math.Abs(v - th[(cy * NT + cx + 1) * 3 + c]) > 1) return false;
                                if (cy + 1 < NT && Math.Abs(v - th[((cy + 1) * NT + cx) * 3 + c]) > 1) return false;
                            }

                    return true;
                }

                double blockBytes = B * cell * bytesPx;
                double Evaluate(int ox, int yi)
                {
                    var spans = spansOf[yi];
                    double save = 0;
                    if (!useThumbs) return baseOf[yi];
                    var uniqKey = new Dictionary<ulong, (int x, int y)>();
                    var keyAt = new Dictionary<(int x, int y), ulong>();
                    foreach (var sp in spans)
                    {
                        if (sp.h != B) continue;
                        var blocks = new List<(int x, bool dup, int sx, int sy, int t)>();
                        var flats = new List<(int x0, int x1)>();
                        (int sx, int sy, int t)? prev = null;
                        foreach (int bx in BlockXs(sp.x0, sp.w, B, ox, fixX))
                        {
                            var th = thumbCache.GetOrAdd((bx, sp.y0), k => Thumb(k.x, k.y));
                            // 縮小記録するなら、ベタ塗り・なめらかなブロックは縮小に任せる (共有しない・元にもしない)
                            if (shrink && (IsFlat(th) || IsSmooth(th)))
                            {
                                save += blockBytes * (IsFlat(th) ? 0.9 : 0.6);
                                blocks.Add((bx, false, 0, 0, 0));
                                flats.Add((bx, bx + B));
                                prev = null;
                                continue;
                            }

                            if (!share) continue;
                            bool found = false;
                            int fsx = 0, fsy = 0, ft = 0;
                            // 続けて共有できるか (元も横に続いている)
                            if (prev.HasValue && blocks.Count > 0 && blocks[blocks.Count - 1].dup && blocks[blocks.Count - 1].x == bx - B && (prev.Value.t & 1) == 0)
                            {
                                var (px, py, pt) = prev.Value;
                                int nx = px + (pt == 0 || pt == 6 ? B : -B);
                                if (keyAt.TryGetValue((nx, py), out ulong k0) && Key(th, pt) == k0)
                                {
                                    found = true;
                                    fsx = nx; fsy = py; ft = pt;
                                }
                            }

                            for (int t = 0; t < 8 && !found; t++)
                                if (uniqKey.TryGetValue(Key(th, t), out var u))
                                {
                                    found = true;
                                    fsx = u.x; fsy = u.y; ft = t;
                                }

                            if (found)
                            {
                                blocks.Add((bx, true, fsx, fsy, ft));
                                prev = (fsx, fsy, ft);
                            }
                            else
                            {
                                ulong k0 = Key(th, 0);
                                if (!uniqKey.ContainsKey(k0)) uniqKey[k0] = (bx, sp.y0);
                                keyAt[(bx, sp.y0)] = k0;
                                blocks.Add((bx, false, 0, 0, 0));
                                prev = null;
                            }
                        }

                        if (!share) continue;
                        // 続いた共有をまとめ、得なものだけ数える
                        var runs = new List<(int x0, int m)>();
                        for (int i = 0; i < blocks.Count; i++)
                        {
                            if (!blocks[i].dup) continue;
                            bool cont = runs.Count > 0 && i > 0 && blocks[i - 1].dup && blocks[i - 1].x == blocks[i].x - B && blocks[i - 1].t == blocks[i].t &&
                                        (blocks[i].t & 1) == 0 && blocks[i].sy == blocks[i - 1].sy &&
                                        blocks[i].sx == blocks[i - 1].sx + (blocks[i].t == 0 || blocks[i].t == 6 ? B : -B);
                            if (cont) runs[runs.Count - 1] = (runs[runs.Count - 1].x0, runs[runs.Count - 1].m + 1);
                            else runs.Add((blocks[i].x, 1));
                        }

                        save += AcceptRuns(runs, sp.x0, sp.w, B, cell, bytesPx, null, flats);
                    }

                    return baseOf[yi] - save;
                }

                // 横の位置の見込み: 帯の高さちょうどの区間に、ブロックがたくさん収まる順
                int[] OxOrder(int yi)
                {
                    if (fixX >= 0) return new[] { FixOff(fixX) };
                    if (!useThumbs) return new[] { 0 };
                    var fit = new int[B];
                    foreach (var sp in spansOf[yi])
                    {
                        if (sp.h != B) continue;
                        for (int ox = 0; ox < B; ox++)
                        {
                            int first = sp.x0 + Mod(ox - sp.x0, B);
                            if (first + B <= sp.x0 + sp.w) fit[ox] += (sp.x0 + sp.w - first) / B;
                        }
                    }

                    return Enumerable.Range(0, B).OrderByDescending(ox => fit[ox]).ThenBy(ox => ox).ToArray();
                }

                // 探索品質 q: 0 = 探さない (境目 0、対称線があればそこ)。それ以外は、見込みの高い位置から縦・横を交互に詰める
                // (全部は調べない)。q が大きいほど出発点・1 回に比べる候補・調べる数の上限が増える
                float quality = Mathf.Clamp01(searchFraction);
                var memo = new System.Collections.Concurrent.ConcurrentDictionary<(int ox, int yi), double>();
                double Eval(int ox, int yi) => memo.GetOrAdd((ox, yi), k => Evaluate(k.ox, k.yi));
                var yOrder = Enumerable.Range(0, allOy.Length).OrderBy(i => baseOf[i]).ThenBy(i => allOy[i]).ToArray();
                if (quality <= 0)
                {
                    int yi0 = Array.IndexOf(allOy, fixY >= 0 ? FixOff(fixY) : 0);
                    int ox0 = fixX >= 0 ? FixOff(fixX) : 0;
                    return new List<(int gx, int gy, double cost)> { (ox0, allOy[yi0], Eval(ox0, yi0)) };
                }

                if (!useThumbs)
                    // 区間の容量だけ: 縦の位置は全部調べても速い
                    return yOrder.Select(i => (0, allOy[i], baseOf[i])).OrderBy(r => r.Item3).ToList();
                int budget = Math.Max(4, (int)Math.Ceiling(quality * 4 * B));
                int kx = fixX >= 0 ? 1 : Math.Max(2, (int)Math.Ceiling(quality * B));
                int ky = Math.Max(1, Math.Min(allOy.Length, (int)Math.Ceiling(quality * allOy.Length)));
                int starts = Math.Min(yOrder.Length, 1 + (int)Math.Floor(quality * 3));
                for (int st = 0; st < starts && memo.Count < budget; st++)
                {
                    int yi = yOrder[st];
                    int ox = OxOrder(yi)[0];
                    double cur = Eval(ox, yi);
                    for (int round = 0; round < 4 && memo.Count < budget; round++)
                    {
                        bool moved = false;
                        // 横: この帯の並びで見込みの高い横の位置を比べる
                        var xs = OxOrder(yi).Take(kx).Where(x => !memo.ContainsKey((x, yi))).Take(Math.Max(1, budget - memo.Count)).ToArray();
                        System.Threading.Tasks.Parallel.ForEach(xs, x => Eval(x, yi));
                        foreach (int x in OxOrder(yi).Take(kx))
                            if (memo.TryGetValue((x, yi), out double c) && c < cur - 1e-9)
                            {
                                cur = c;
                                ox = x;
                                moved = true;
                            }

                        // 縦: この横の位置で、区間の容量が小さい順に比べる
                        if (fixY < 0 && memo.Count < budget)
                        {
                            var ys = yOrder.Take(ky).Where(y => !memo.ContainsKey((ox, y))).Take(Math.Max(1, budget - memo.Count)).ToArray();
                            System.Threading.Tasks.Parallel.ForEach(ys, y => Eval(ox, y));
                            foreach (int y in yOrder.Take(ky))
                                if (memo.TryGetValue((ox, y), out double c) && c < cur - 1e-9)
                                {
                                    cur = c;
                                    yi = y;
                                    moved = true;
                                }
                        }

                        if (!moved) break;
                    }
                }

                return memo.Select(kv => (kv.Key.ox, allOy[kv.Key.yi], kv.Value)).OrderBy(r => r.Item3).ToList();
            }

            /// <summary>
            /// 区間 (x0, 幅 spanW) の中の共有の列 runs (x0, ブロック数) のうち、どれを共有にすると区間全体が一番小さくなるかを決める
            /// (accepted に印)。共有の列 1 つ = 四角形 1 つ。共有しない所は、間の区間 (四角形 1 つ + 画素 + のりしろ 2 列) になる。
            /// 動的計画法で全体の一番良い組み合わせを選ぶ (となり合う共有どうしが互いを得に見せ合うことがない)。得の合計を返す。
            /// </summary>
            /// <param name="flats">縮小に任せるブロックの範囲 (x0, x1)。そこは共有しなくても別の区間になるので、間の区間の容量から除く。</param>
            /// <param name="forced">必ず共有にする列 (色違いを除いた共有: どのみち区間が分かれる所)。となりの列は、それが共有になる前提で得を測る。</param>
            static double AcceptRuns(List<(int x0, int m)> runs, int spanX0, int spanW, int B, int cell, double bytesPx, bool[] accepted,
                List<(int x0, int x1)> flats = null, bool[] forced = null)
            {
                bool Forced(int i) => forced != null && i >= 0 && i < forced.Length && forced[i];
                // 列 a と b の間 (a < i < b) に必ず共有にする列があれば、その間を飛ばせない
                bool Skips(int a, int b)
                {
                    for (int i = a + 1; i < b; i++)
                        if (Forced(i)) return true;
                    return false;
                }

                double Part(int width) => width <= 0 ? 0 : (width + (double)Pad) * cell * bytesPx + SpriteQuadBytes;
                // 間の区間 [l, r) の容量: 縮小に任せる所で分かれた残りの区間の合計
                double Piece(int l, int r)
                {
                    if (flats == null || flats.Count == 0) return Part(r - l);
                    double c = 0;
                    int x = l;
                    foreach (var (f0, f1) in flats)
                    {
                        if (f1 <= x || f0 >= r) continue;
                        c += Part(Math.Max(0, f0 - x));
                        x = Math.Max(x, f1);
                    }

                    return c + Part(r - x);
                }
                int n = runs.Count;
                var f = new double[n];
                var from = new int[n];
                for (int i = 0; i < n; i++)
                {
                    f[i] = Skips(-1, i) ? double.MaxValue : Piece(spanX0, runs[i].x0) + SpriteQuadBytes;
                    from[i] = -1;
                    for (int j = 0; j < i; j++)
                    {
                        if (f[j] == double.MaxValue || Skips(j, i)) continue;
                        double c = f[j] + Piece(runs[j].x0 + runs[j].m * B, runs[i].x0) + SpriteQuadBytes;
                        if (c < f[i])
                        {
                            f[i] = c;
                            from[i] = j;
                        }
                    }
                }

                double none = Piece(spanX0, spanX0 + spanW), best = Skips(-1, n) ? double.MaxValue : none;
                int last = -1;
                for (int i = 0; i < n; i++)
                {
                    if (f[i] == double.MaxValue || Skips(i, n)) continue;
                    double c = f[i] + Piece(runs[i].x0 + runs[i].m * B, spanX0 + spanW);
                    if (c < best - 1e-9)
                    {
                        best = c;
                        last = i;
                    }
                }

                if (accepted != null)
                {
                    Array.Clear(accepted, 0, accepted.Length);
                    for (int i = last; i >= 0; i = from[i]) accepted[i] = true;
                }

                return best == double.MaxValue ? 0 : none - best;
            }

            /// <summary>
            /// 四角形 (大きさ sizes) を幅 binW に MaxRects で詰め、左下の位置を px, py に入れて高さを返す (入らなければ −1)。
            /// 一番下 (同じなら左) に置ける所に、order 0 = 高さ順・1 = 面積順に置いていく。
            /// </summary>
            internal static int PackMaxRects(IReadOnlyList<(int w, int h)> sizes, int binW, int order, int[] px, int[] py)
            {
                const int Inf = int.MaxValue / 4;
                var free = new List<(int x, int y, int w, int h)> { (0, 0, binW, Inf) };
                var idx = Enumerable.Range(0, sizes.Count);
                var ord = (order == 0 ? idx.OrderByDescending(i => sizes[i].h).ThenByDescending(i => sizes[i].w)
                    : idx.OrderByDescending(i => (long)sizes[i].w * sizes[i].h).ThenByDescending(i => sizes[i].h)).ToList();
                int used = 0;
                var add = new List<(int x, int y, int w, int h)>();
                foreach (int i in ord)
                {
                    var (sw, sh) = sizes[i];
                    int bx = -1, by = 0;
                    long bestTop = long.MaxValue;
                    foreach (var f in free)
                        if (f.w >= sw && f.h >= sh && ((long)f.y + sh < bestTop || ((long)f.y + sh == bestTop && f.x < bx)))
                        {
                            bestTop = (long)f.y + sh;
                            bx = f.x;
                            by = f.y;
                        }

                    if (bx < 0) return -1;
                    px[i] = bx;
                    py[i] = by;
                    used = Math.Max(used, by + sh);
                    // 置いた四角形と重なる空きを分ける
                    add.Clear();
                    for (int k = free.Count - 1; k >= 0; k--)
                    {
                        var f = free[k];
                        if (bx >= f.x + f.w || bx + sw <= f.x || by >= f.y + f.h || by + sh <= f.y) continue;
                        free.RemoveAt(k);
                        if (bx > f.x) add.Add((f.x, f.y, bx - f.x, f.h));
                        if (bx + sw < f.x + f.w) add.Add((bx + sw, f.y, f.x + f.w - bx - sw, f.h));
                        if (by > f.y) add.Add((f.x, f.y, f.w, by - f.y));
                        if (by + sh < f.y + f.h) add.Add((f.x, by + sh, f.w, f.y + f.h - by - sh));
                    }

                    // ほかの空きに含まれる空きは捨てる
                    bool In((int x, int y, int w, int h) a, (int x, int y, int w, int h) b) => a.x >= b.x && a.y >= b.y && a.x + a.w <= b.x + b.w && a.y + a.h <= b.y + b.h;
                    for (int k = 0; k < add.Count; k++)
                    {
                        var a = add[k];
                        bool inside = false;
                        foreach (var f in free)
                            if (In(a, f))
                            {
                                inside = true;
                                break;
                            }

                        for (int l = 0; l < add.Count && !inside; l++)
                            if (l != k && In(a, add[l]) && (!In(add[l], a) || l < k))
                                inside = true;
                        if (inside)
                        {
                            add.RemoveAt(k);
                            k--;
                        }
                    }

                    free.RemoveAll(f => add.Any(a => In(f, a)));
                    free.AddRange(add);
                }

                return used;
            }

            /// <summary>
            /// レイアウトを作る。帯 (境目 y ≡ gridY) ごとの区間を求め、共有・縮小・色違いごとのブロックを決めてアトラスに棚詰めする。
            /// </summary>
            public static DiceLayout Create(Color32[][] work, int w, int h, Params p)
            {

                int fb = Math.Max(1, p.formatBlock);
                int cell = CellSize(p.requestedBlock, fb);
                int block = cell - Pad;
                int B = block, E = B + 2;
                int gx = Mod(p.gridX, B), gy = Mod(p.gridY, B);
                var spans = Spans(work, w, h, block, block, gy, p.mirrorY);
                if (spans.Count == 0) throw new InvalidOperationException(SVCLoc.T("全画素が透明です", "All pixels are transparent"));
                var pm = p.pm ?? Premultiplied(work, w, h);
                double bytesPx = p.bitsPerPixel / 8.0;
                int KK = work.Length;

                // となりの画素 (横 = 右、縦 = 上) との色の差 (全色違い・乗算済み RGBA のどれかのチャンネルの最大) と、その累積和
                // (縮小はその向きの差が「許容色変化量」以下の所だけ、拡大は差の平均 = 情報量が多い所。横・縦それぞれ)
                int pw = w + 1;
                // 縮小の判定で「急な色の変わり目」とみなす、となりとの ΔE (許容色変化量の何倍か)。許容色変化量ちょうどでは、手描きの陰影の
                // 細かなむらでも縮小できなかった (変わり目が大きすぎる所は、引き伸ばしたときの誤差の判定で外れる)
                const float SteepFactor = 2f;
                int[] steepXPre = null, steepYPre = null, opaquePre = null;
                double[] stepXPre = null, stepYPre = null;
                if (p.shrinkTolerance >= 0 || p.magnifyThreshold >= 0 || p.AnyEdit(SVCEditKind.Shrink, true) || p.AnyEdit(SVCEditKind.Magnify, true))
                {
                    var stepX = new float[w * h];
                    var stepY = new float[w * h];
                    // 縮小の判定用: となりとの ΔE (全色違いの最大)
                    var deX = new float[w * h];
                    var deY = new float[w * h];
                    var labs = pm.Select(LabPremulImage).ToArray();
                    System.Threading.Tasks.Parallel.For(0, h, y =>
                    {
                        for (int x = 0; x < w; x++)
                        {
                            float mx = 0, my = 0;
                            int q = (y * w + x) * 4;
                            float ex = 0, ey = 0;
                            foreach (var lb in labs)
                            {
                                if (x + 1 < w) ex = Math.Max(ex, LabDE(lb, q, lb, q + 4));
                                if (y + 1 < h) ey = Math.Max(ey, LabDE(lb, q, lb, q + w * 4));
                            }

                            deX[y * w + x] = ex;
                            deY[y * w + x] = ey;
                            foreach (var f in pm)
                                for (int c = 0; c < 4; c++)
                                {
                                    if (x + 1 < w) mx = Math.Max(mx, Math.Abs(f[q + c] - f[q + 4 + c]));
                                    if (y + 1 < h) my = Math.Max(my, Math.Abs(f[q + c] - f[q + w * 4 + c]));
                                }

                            stepX[y * w + x] = mx;
                            stepY[y * w + x] = my;
                        }
                    });
                    float steepDE = SteepFactor * p.shrinkDeltaE;
                    steepXPre = new int[pw * (h + 1)];
                    steepYPre = new int[pw * (h + 1)];
                    opaquePre = new int[pw * (h + 1)];
                    stepXPre = new double[pw * (h + 1)];
                    stepYPre = new double[pw * (h + 1)];
                    for (int y = 0; y < h; y++)
                    {
                        int rsx = 0, rsy = 0, ro = 0;
                        double rvx = 0, rvy = 0;
                        for (int x = 0; x < w; x++)
                        {
                            int i = y * w + x;
                            bool op = false;
                            foreach (var f in pm) op |= f[i * 4 + 3] > 0;
                            if (deX[i] > steepDE) rsx++;
                            if (deY[i] > steepDE) rsy++;
                            if (op)
                            {
                                ro++;
                                rvx += stepX[i];
                                rvy += stepY[i];
                            }

                            int o = (y + 1) * pw + x + 1;
                            steepXPre[o] = steepXPre[o - pw] + rsx;
                            steepYPre[o] = steepYPre[o - pw] + rsy;
                            opaquePre[o] = opaquePre[o - pw] + ro;
                            stepXPre[o] = stepXPre[o - pw] + rvx;
                            stepYPre[o] = stepYPre[o - pw] + rvy;
                        }
                    }
                }

                // 色違いごとの、となりとの差 (乗算済み RGBA のチャンネルの最大) の累積和。拡大記録で、ブロック自身の情報量を
                // そのブロックを描く色違いだけで測るのに使う
                double[][] stepXkPre = null, stepYkPre = null;
                if (p.magnifyThreshold >= 0 || p.AnyEdit(SVCEditKind.Magnify, true))
                {
                    int KV = pm.Length;
                    stepXkPre = new double[KV][];
                    stepYkPre = new double[KV][];
                    System.Threading.Tasks.Parallel.For(0, KV, k =>
                    {
                        var f = pm[k];
                        var px = new double[pw * (h + 1)];
                        var py = new double[pw * (h + 1)];
                        for (int y = 0; y < h; y++)
                        {
                            double rx = 0, ry = 0;
                            for (int x = 0; x < w; x++)
                            {
                                int q = (y * w + x) * 4;
                                float mx = 0, my = 0;
                                for (int c = 0; c < 4; c++)
                                {
                                    if (x + 1 < w) mx = Math.Max(mx, Math.Abs(f[q + c] - f[q + 4 + c]));
                                    if (y + 1 < h) my = Math.Max(my, Math.Abs(f[q + c] - f[q + w * 4 + c]));
                                }

                                rx += mx;
                                ry += my;
                                int o = (y + 1) * pw + x + 1;
                                px[o] = px[o - pw] + rx;
                                py[o] = py[o - pw] + ry;
                            }
                        }

                        stepXkPre[k] = px;
                        stepYkPre[k] = py;
                    });
                }

                (int x0, int y0, int x1, int y1) Clip(int x, int y, int cw, int ch) =>
                    (Math.Max(0, x), Math.Max(0, y), Math.Min(w, x + cw), Math.Min(h, y + ch));
                double Sum(double[] pre, int a0, int b0, int a1, int b1) => pre[b1 * pw + a1] - pre[b0 * pw + a1] - pre[b1 * pw + a0] + pre[b0 * pw + a0];
                int SumI(int[] pre, int a0, int b0, int a1, int b1) => pre[b1 * pw + a1] - pre[b0 * pw + a1] - pre[b1 * pw + a0] + pre[b0 * pw + a0];
                // 範囲にその向きの急な色の変わり目が無い (単色・なめらかなグラデーション)
                bool SmoothIn(int[] pre, int x, int y, int cw, int ch)
                {
                    if (pre == null) return true;
                    var (a0, b0, a1, b1) = Clip(x, y, cw, ch);
                    return a1 <= a0 || b1 <= b0 || SumI(pre, a0, b0, a1, b1) == 0;
                }

                bool SmoothX(int x, int y, int cw, int ch) => SmoothIn(steepXPre, x, y, cw, ch);
                bool SmoothY(int x, int y, int cw, int ch) => SmoothIn(steepYPre, x, y, cw, ch);


                // ---- 情報量 (拡大記録の判定): ブロックの大きさによらないよう、16 px の升目で求めて均す
                //  1) 升目の情報量 = 升目の全画素 (透明な画素は 0) の、となりとの色の差の平均。白黒の市松模様 (色のノイズ) で 100 %。
                //     透明な所は 0 なので、3 割が透明なら 70 % が上限
                //  2) 均す: 自分の情報量のうち (1 − まわりも複雑とみなす度合い²) を、まわり 8 マスへ配る (距離 1 : √2 の逆数の重み)。
                //     受け取るマスが自分より透明なら、その割合だけ減らす (画像の外は透明)。細かい所が 1 マスだけあっても拡大しにくい
                //  3) 均した値が基準以上のマスを拡大の候補にする
                //  4) 候補のまわり 8 マスへ「8 × 基準 × まわりも複雑とみなす度合い」を同じ重みで配って足す。基準を超えたマスも候補 (連鎖はしない)
                //  5) ブロック (区間) の情報量 = 重なるマスの値の、重なる面積での平均 (16 px でそろっていればそのマスの値)
                int ox16 = Mod(gx, 16), oy16 = Mod(gy, 16);
                if (ox16 > 0) ox16 -= 16;
                if (oy16 > 0) oy16 -= 16;
                int ncx = (w - ox16 + 15) / 16, ncy = (h - oy16 + 15) / 16;
                double[] Info16(double[] pre, double thr)
                {
                    int nc = ncx * ncy;
                    var raw = new double[nc];
                    var op = new double[nc];
                    for (int cy = 0; cy < ncy; cy++)
                        for (int cx = 0; cx < ncx; cx++)
                        {
                            var (a0, b0, a1, b1) = Clip(ox16 + cx * 16, oy16 + cy * 16, 16, 16);
                            if (a1 <= a0 || b1 <= b0) continue;
                            raw[cy * ncx + cx] = Sum(pre, a0, b0, a1, b1) / 256.0;
                            op[cy * ncx + cx] = SumI(opaquePre, a0, b0, a1, b1) / 256.0;
                        }

                    double s = Mathf.Clamp01(p.magnifySpread), give = 1 - s * s;
                    const double Diag = 0.70710678;
                    const double W8 = 4 + 4 * Diag;
                    double Op(int cx, int cy) => cx < 0 || cy < 0 || cx >= ncx || cy >= ncy ? 0 : op[cy * ncx + cx];
                    // c から m へ配る割合 (重み × 透明さの比)
                    double Share(int c, int mx, int my, int dx, int dy)
                    {
                        double oc = op[c];
                        if (oc <= 0) return 0;
                        return (dx != 0 && dy != 0 ? Diag : 1) / W8 * Math.Min(1, Op(mx, my) / oc);
                    }

                    var val = new double[nc];
                    for (int cy = 0; cy < ncy; cy++)
                        for (int cx = 0; cx < ncx; cx++)
                        {
                            int c = cy * ncx + cx;
                            if (raw[c] <= 0) continue;
                            val[c] += (1 - give) * raw[c];
                            for (int dy = -1; dy <= 1; dy++)
                                for (int dx = -1; dx <= 1; dx++)
                                {
                                    if (dx == 0 && dy == 0) continue;
                                    int mx = cx + dx, my = cy + dy;
                                    if (mx < 0 || my < 0 || mx >= ncx || my >= ncy) continue;
                                    val[my * ncx + mx] += give * raw[c] * Share(c, mx, my, dx, dy);
                                }
                        }

                    if (s > 0)
                    {
                        var add = new double[nc];
                        double amount = 8 * thr * s;
                        foreach (int c in Enumerable.Range(0, nc).Where(c => val[c] >= thr).OrderByDescending(c => val[c]))
                        {
                            int cx = c % ncx, cy = c / ncx;
                            for (int dy = -1; dy <= 1; dy++)
                                for (int dx = -1; dx <= 1; dx++)
                                {
                                    if (dx == 0 && dy == 0) continue;
                                    int mx = cx + dx, my = cy + dy;
                                    if (mx < 0 || my < 0 || mx >= ncx || my >= ncy) continue;
                                    add[my * ncx + mx] += amount * Share(c, mx, my, dx, dy);
                                }
                        }

                        for (int c = 0; c < nc; c++)
                            if (val[c] < thr && val[c] + add[c] >= thr) val[c] = Math.Max(val[c] + add[c], thr); // 連鎖させない (候補の判定は足す前の値)
                    }

                    return val;
                }

                // 範囲の情報量: 重なる 16 px のマスの値を、重なる面積で平均
                double InfoOfArea(double[] val, int x, int y, int cw, int ch)
                {
                    double sum = 0, area = 0;
                    int cx0 = Math.Max(0, (x - ox16) / 16), cx1 = Math.Min(ncx - 1, (x + cw - 1 - ox16) / 16);
                    int cy0 = Math.Max(0, (y - oy16) / 16), cy1 = Math.Min(ncy - 1, (y + ch - 1 - oy16) / 16);
                    for (int cy = cy0; cy <= cy1; cy++)
                        for (int cx = cx0; cx <= cx1; cx++)
                        {
                            int ax0 = Math.Max(x, ox16 + cx * 16), ax1 = Math.Min(x + cw, ox16 + cx * 16 + 16);
                            int ay0 = Math.Max(y, oy16 + cy * 16), ay1 = Math.Min(y + ch, oy16 + cy * 16 + 16);
                            if (ax1 <= ax0 || ay1 <= ay0) continue;
                            double a = (ax1 - ax0) * (ay1 - ay0);
                            sum += val[cy * ncx + cx] * a;
                            area += a;
                        }

                    return area > 0 ? sum / area : 0;
                }

                // 劣化しそうな所で足す情報量: 範囲の平均
                double[] boostPre = null;
                if (p.magnifyBoost != null)
                {
                    boostPre = new double[pw * (h + 1)];
                    for (int y = 0; y < h; y++)
                    {
                        double row = 0;
                        for (int x = 0; x < w; x++)
                        {
                            row += p.magnifyBoost[y * w + x];
                            boostPre[(y + 1) * pw + x + 1] = boostPre[y * pw + x + 1] + row;
                        }
                    }
                }

                double BoostOfArea(int x, int y, int cw, int ch)
                {
                    if (boostPre == null) return 0;
                    var (a0, b0, a1, b1) = Clip(x, y, cw, ch);
                    return a1 <= a0 || b1 <= b0 ? 0 : Sum(boostPre, a0, b0, a1, b1) / ((double)cw * ch);
                }

                // ---- 共有するブロックを探す
                // 共有の列 (x0, y0, ブロック数, 元の列の左端 (sx, sy), 向き)。元はアトラスに入るブロックが横に続いたもの
                var shares = new List<(int x0, int y0, int m, int sx, int sy, int t, int exc)>(); // exc = 共有しない色違い (ビット。その色違いは共有先に専用のブロックを置く)
                int shiftedShares = 0;
                var isDup = new HashSet<(int, int)>();
                var guard = new List<(int y0, int x0)>(); // 共有の元のブロック (縮小・色違いごとのブロックで分けない)
                if (p.share)
                {
                    // 似ているかを粗い順に調べる (許容誤差 = 全色違い・周り 1px も含めた乗算済み RGBA の 2 乗平均の平方根):
                    //  1) ブロックの平均の差、2) 縮小した絵の差 (向きごと。ここで反転・回転の候補が決まる)、
                    //  3) 全画素の差を、ブロックの平均から遠い画素から足していき、許容誤差を超えたら打ち切る。
                    //  1) 2) は 3) の下限 (平均の差の 2 乗 ≤ 2 乗の平均) なので、そこで外れたものは 3) でも必ず外れる。
                    // 候補が複数あれば、周り 1px がこちらの周りと一番つながる (地続きになる) ものを選ぶ。
                    // 1 つ前のブロックを共有していて、その元の続き (横のとなり) も合うなら、それを選ぶ (1 つの四角形にまとまる)
                    float tol = Mathf.Clamp(p.tolerance, 0f, 0.15f);
                    int NT = B % 2 == 0 ? 4 : 3;
                    var cuts = NT == 4 ? new[] { -1, B / 4, B / 2, B - B / 4, B + 1 } : new[] { -1, (B + 1) / 3, B - (B + 1) / 3, B + 1 };
                    int CutOf(int v)
                    {
                        int c = 0;
                        while (c < NT - 1 && v >= cuts[c + 1]) c++;
                        return c;
                    }

                    float Pm(int k, int x, int y, int c) => x < 0 || y < 0 || x >= w || y >= h ? 0f : pm[k][(y * w + x) * 4 + c];

                    (float[] mean, float[] thumb, int opq, int part) Describe(int x0, int y0)
                    {
                        if (p.cache == null) return DescribeCore(x0, y0);
                        lock (p.cache.desc)
                            if (p.cache.desc.TryGetValue((B, x0, y0), out var hit)) return hit;
                        var r = DescribeCore(x0, y0);
                        lock (p.cache.desc) p.cache.desc[(B, x0, y0)] = r;
                        return r;
                    }

                    (float[] mean, float[] thumb, int opq, int part) DescribeCore(int x0, int y0)
                    {
                        var mean = new float[KK * 4];
                        var thumb = new float[NT * NT * KK * 4];
                        for (int k = 0; k < KK; k++)
                            for (int j = -1; j <= B; j++)
                            {
                                int cy = CutOf(j);
                                for (int i = -1; i <= B; i++)
                                {
                                    int cx = CutOf(i);
                                    for (int c = 0; c < 4; c++)
                                    {
                                        float v = Pm(k, x0 + i, y0 + j, c);
                                        mean[k * 4 + c] += v;
                                        thumb[((cy * NT + cx) * KK + k) * 4 + c] += v;
                                    }
                                }
                            }

                        for (int q = 0; q < mean.Length; q++) mean[q] /= E * E;
                        for (int cy = 0; cy < NT; cy++)
                            for (int cx = 0; cx < NT; cx++)
                            {
                                float area = (cuts[cx + 1] - cuts[cx]) * (cuts[cy + 1] - cuts[cy]);
                                for (int q = 0; q < KK * 4; q++) thumb[(cy * NT + cx) * KK * 4 + q] /= area;
                            }

                        return (mean, thumb, OpqCount(x0, y0), PartCount(x0, y0));
                    }

                    float CellArea(int cx, int cy) => (cuts[cx + 1] - cuts[cx]) * (cuts[cy + 1] - cuts[cy]);

                    List<(int i, int j)> FarFirst(int dx, int dy, float[] mean)
                    {
                        if (p.cache == null) return FarFirstCore(dx, dy, mean);
                        lock (p.cache.order)
                            if (p.cache.order.TryGetValue((B, dx, dy), out var hit)) return hit;
                        var r = FarFirstCore(dx, dy, mean);
                        lock (p.cache.order) p.cache.order[(B, dx, dy)] = r;
                        return r;
                    }

                    List<(int i, int j)> FarFirstCore(int dx, int dy, float[] mean)
                    {
                        var list = new List<(int i, int j, float d)>(E * E);
                        for (int j = -1; j <= B; j++)
                            for (int i = -1; i <= B; i++)
                            {
                                float d = 0;
                                for (int k = 0; k < KK; k++)
                                    for (int c = 0; c < 4; c++)
                                    {
                                        float v = Pm(k, dx + i, dy + j, c) - mean[k * 4 + c];
                                        d += v * v;
                                    }

                                list.Add((i, j, d));
                            }

                        return list.OrderByDescending(q => q.d).Select(q => (q.i, q.j)).ToList();
                    }

                    // 目に見える境目を作らないための追加の条件 (全体の RMS が許容誤差以内でも):
                    //  ・ずれの平均 (ブロック全体が少し明るい・暗いなど、なだらかな所で四角く浮いて見える) が許容誤差の 1/3 以内
                    //  ・ふち (周り 1px と、その内側 1px) の RMS も許容誤差以内 (となりのブロックとの段差になる所)
                    //  どちらも色違い・チャンネルごと
                    const double BiasRatio = 1 / 3.0, EdgeRatio = 1.0;
                    // 1 画素ずれの判定: ずらした方の差の 2 乗和がずらさない方のこの割合未満なら、ずれているとみなす。
                    // ずらさない方の差が 1 画素あたりこれ以下 (平らな所など) なら見ない
                    const double MisalignRatio = 0.6, MisalignFloor = 0.0005;
                    // ずれの平均は 16 px 前後の範囲で見る (小さなブロックでは、ブロックの中だけの平均は細かな絵の違いで大きく揺れ、
                    // なだらかな所で四角く浮いて見える違いかどうかを表さない)。ブロックの周りを、元の周りと比べる
                    int biasR = B < 16 ? (16 - B + 1) / 2 : 0;
                    int edgeCount = E * E - Math.Max(0, B - 2) * Math.Max(0, B - 2);
                    double biasLimit = tol * BiasRatio * E * E + 1e-9;
                    // 透明な所も割合に含める: 誤差 = (不透明な画素の割合) × (不透明な画素の RMS)。
                    // 9 割が透明で残り 1 割に 30 % の誤差なら 3 %。2 乗の和で書くと、和 ≤ tol² × 4 × (全画素)² / (不透明な画素)
                    double LimitK(int opq) => (double)tol * tol * 4 * E * E * ((double)E * E / Math.Max(1, opq)) + 1e-9;
                    double EdgeLimitK(int opq) => (double)tol * tol * EdgeRatio * EdgeRatio * 4 * edgeCount * ((double)E * E / Math.Max(1, opq)) + 1e-9;
                    // 全色違いの和の上限 (粗い候補選び用): 不透明な画素の数は max(こちら, 元) 以上なので、それで上限を見積もる
                    double LimitAll(int opq) => LimitK(opq) * KK;
                    bool Opq(int x, int y)
                    {
                        for (int k = 0; k < KK; k++)
                            if (Pm(k, x, y, 3) > 0) return true;
                        return false;
                    }

                    // 不透明度が 1 未満の画素 (どれかの色違いで。周り 1px も) の数: 比べる差と乗算済みの差が食い違いうる画素
                    int PartCount(int x0, int y0)
                    {
                        int n = 0;
                        for (int j = -1; j <= B; j++)
                            for (int i = -1; i <= B; i++)
                                for (int k = 0; k < KK; k++)
                                    if (Pm(k, x0 + i, y0 + j, 3) < 1f)
                                    {
                                        n++;
                                        break;
                                    }

                        return n;
                    }

                    int OpqCount(int x0, int y0)
                    {
                        int n = 0;
                        for (int j = -1; j <= B; j++)
                            for (int i = -1; i <= B; i++)
                                if (Opq(x0 + i, y0 + j)) n++;
                        return n;
                    }

                    // ノイズ許容度: 拡縮した絵などで、色の変わり目に 1 画素だけ極端な誤差がぽつぽつ出るのを無視する。
                    // まわり 8 画素の誤差の最大より大きい分 (孤立した点の誤差) を、この割合だけ差し引く
                    float noise = Mathf.Clamp01(p.noiseTolerance);
                    // 1 画素の位置ずれを許す度合い (ノイズ許容度 50 % で全部): 手描きの左右や拡縮した絵では、線や色の変わり目が所々 1 画素ずれていて、
                    // 見た目は同じでも画素ごとの差が大きくなる。3x3 でぼかした絵どうしの差に寄せる
                    // (画素ごとにまわりで一番近い色を選ぶと、細かい模様ならどこでも合ってしまうので、ぼかして比べる)
                    float shiftT = Math.Min(1f, noise * 2);
                    // 比べるための絵 (色違いごと): RGB は乗算しない色、A は不透明度。完全に透明な画素の RGB は、まわりの不透明な色を
                    // 混ぜたもの (5x5、なければ 9x9 の不透明度で重みを付けた平均。それもなければ黒) で埋める。
                    // 片方だけ透明な画素どうしで、透明な側の色を「黒」として比べると、ふち (透明との境) が実際より大きく違って見えるため
                    float[] MakeCmp(float[] src0)
                    {
                        var near2 = BoxBlur(src0, w, h, 2);
                        var near4 = BoxBlur(src0, w, h, 4);
                        var dst = new float[src0.Length];
                        for (int q = 0; q < w * h; q++)
                        {
                            int o = q * 4;
                            float a = src0[o + 3];
                            float[] fr = a > 0 ? src0 : near2[o + 3] > 1e-5f ? near2 : near4[o + 3] > 1e-5f ? near4 : null;
                            float fa = fr != null ? fr[o + 3] : 1;
                            for (int c = 0; c < 3; c++) dst[o + c] = fr != null ? Math.Min(1f, fr[o + c] / fa) : 0f;
                            dst[o + 3] = a;
                        }

                        return dst;
                    }

                    // 並べ方の候補を並列に作るとき、最初の 1 つだけが作る (ほかは待って使う)
                    float[][] cmp, cmpB = null;
                    lock (p.cache ?? new object())
                    {
                        cmp = p.cache?.cmp;
                        if (cmp == null)
                        {
                            var c0 = new float[KK][];
                            System.Threading.Tasks.Parallel.For(0, KK, k => c0[k] = MakeCmp(pm[k]));
                            cmp = c0;
                            if (p.cache != null) p.cache.cmp = cmp;
                        }

                        // 3x3 の平均でぼかした絵 (同じ形)
                        if (shiftT > 0)
                        {
                            cmpB = p.cache?.cmpB;
                            if (cmpB == null)
                            {
                                var c1 = new float[KK][];
                                System.Threading.Tasks.Parallel.For(0, KK, k => c1[k] = MakeCmp(BoxBlur(pm[k], w, h, 1)));
                                cmpB = c1;
                                if (p.cache != null) p.cache.cmpB = cmpB;
                            }
                        }
                    }

                    // 比べるための絵の CIE L*a*b* (色違いごと。L, a, b, 不透明度)
                    float[][] lab;
                    lock (p.cache ?? new object())
                    {
                        lab = p.cache?.lab;
                        if (lab == null)
                        {
                            var l0 = new float[KK][];
                            System.Threading.Tasks.Parallel.For(0, KK, k => l0[k] = LabImage(cmp[k]));
                            lab = l0;
                            if (p.cache != null) p.cache.lab = lab;
                        }
                    }

                    // 色の差 ΔE (不透明度で重み付け) の 2 乗。画像の外は透明
                    float De2(int k, int q1, int q2)
                    {
                        var f = lab[k];
                        float a1 = q1 >= 0 ? f[q1 * 4 + 3] : 0, a2 = q2 >= 0 ? f[q2 * 4 + 3] : 0;
                        if (a1 <= 0 && a2 <= 0) return 0;
                        return LabDiff2(q1 >= 0 ? f : null, q1 * 4, a1, q2 >= 0 ? f : null, q2 * 4, a2);
                    }

                    float diffDe2 = DiffColorDeltaE * DiffColorDeltaE, oppDe2 = OppositeColorDeltaE * OppositeColorDeltaE;
                    // 目立つ差: 共有して描かれる絵 (元) と本当の絵 (こちら) の目立ち度が、どの色違いのどの画素でも上限以下であること
                    float visT = Math.Max(0f, p.shareDeltaE), visT2 = visT * visT;
                    float[][] con;
                    lock (p.cache ?? new object())
                    {
                        con = p.cache?.con;
                        if (con == null)
                        {
                            var c0 = new float[KK][];
                            System.Threading.Tasks.Parallel.For(0, KK, k => c0[k] = ContrastMap(lab[k], w, h));
                            con = c0;
                            if (p.cache != null) p.cache.con = con;
                        }
                    }

                    // 違う色 (ΔE が DiffColorDeltaE を超える) と数えてよい画素の数: 16 x 16 の画素の 共有の許容誤差 %
                    // (面積の割合は 16 x 16 を基準にする。32 x 32 のブロックでも数は同じ = 割合は 4 倍厳しい)
                    int diffAllow = (int)Math.Floor(tol * AreaRef);

                    // 辺からの距離による重み (許容する差の倍率): ブロックの辺 (つなぎ目になる一番外の 1 列) は少し厳しく (EdgeStrictness 倍)、
                    // 中心ほど緩く (中心で 1 + 共有の中心の緩さ 倍)。つなぎ目の段差は目立つが、中心の少しのずれ (線画・輪郭の 1〜2 画素のぶれなど) は目立ちにくい。
                    // 周り 1px (バイリニアののりしろ) は 1 倍
                    float centerLoose = Mathf.Clamp(p.shareCenterLoose, 0f, 3f);
                    var wTab = new float[E * E];
                    var invW2 = new float[E * E];
                    var nearR = new int[E * E];
                    var edgeTab = new bool[E * E]; // ブロックの辺 (一番外の 1 列): 割り引かない色の差でも調べる
                    {
                        float rm0 = Math.Max(1f, (B - 1) * 0.5f);
                        for (int jj = -1; jj <= B; jj++)
                            for (int ii = -1; ii <= B; ii++)
                            {
                                int qq = (jj + 1) * E + ii + 1;
                                bool rg = ii < 0 || jj < 0 || ii >= B || jj >= B;
                                int dd = rg ? -1 : Math.Min(Math.Min(ii, jj), Math.Min(B - 1 - ii, B - 1 - jj));
                                float uu = dd <= 0 ? 0f : Math.Min(1f, dd / rm0);
                                float ww0 = rg ? 1f : dd == 0 ? EdgeStrictness : 1f + centerLoose * uu;
                                wTab[qq] = ww0;
                                edgeTab[qq] = dd == 0;
                                invW2[qq] = 1f / (ww0 * ww0);
                                // 全く違う色の画素で、元のまわりに似た色を探す半径 (中心ほど広く: 緩さ 1 ごとに中心で 1 画素広く)
                                nearR[qq] = 1 + (int)Math.Floor(centerLoose * uu + 0.5f);
                            }
                    }
                    var diffCnt = new int[KK];
                    // 自然な見た目: まとまった差 (目立ち度が許容誤差の NaturalObjectFactor 倍を超える画素) の数と、つなぎ目で線が途切れる画素の数
                    var objCnt = new int[KK];
                    var seamCnt = new int[KK];
                    bool natural = p.shareByLines;
                    float clumpT = Mathf.Clamp01(p.shareClumpTolerance), looseT = Mathf.Clamp01(p.shareLooseness);
                    float objFactor = 1f + (NaturalObjectFactor - 1f) * clumpT, looseN = 1f + (NaturalLooseness - 1f) * looseT;
                    int objAllow = Math.Max(1, (int)Math.Round(NaturalObjectArea * clumpT * AreaRef));

                    // どれかの色違いで不透明な画素
                    var opqMask = p.cache?.opqMask;
                    if (opqMask == null)
                    {
                        opqMask = new bool[w * h];
                        for (int q = 0; q < w * h; q++)
                            for (int k = 0; k < KK; k++)
                                if (pm[k][q * 4 + 3] > 0)
                                {
                                    opqMask[q] = true;
                                    break;
                                }

                        if (p.cache != null) p.cache.opqMask = opqMask;
                    }

                    // 画素どうしの差 (チャンネルごと): RGB = 色の差 × 2 つの不透明度の平均、A = 不透明度の差。両方透明なら 0
                    void CDiff(float[][] img, int k, int x1, int y1, int x2, int y2, out float d0, out float d1, out float d2, out float d3)
                    {
                        bool in1 = x1 >= 0 && y1 >= 0 && x1 < w && y1 < h, in2 = x2 >= 0 && y2 >= 0 && x2 < w && y2 < h;
                        var f = img[k];
                        int o1 = (y1 * w + x1) * 4, o2 = (y2 * w + x2) * 4;
                        float a1 = in1 ? f[o1 + 3] : 0, a2 = in2 ? f[o2 + 3] : 0;
                        if (a1 <= 0 && a2 <= 0)
                        {
                            d0 = d1 = d2 = d3 = 0;
                            return;
                        }

                        float am = (a1 + a2) * 0.5f;
                        d0 = ((in1 ? f[o1] : 0) - (in2 ? f[o2] : 0)) * am;
                        d1 = ((in1 ? f[o1 + 1] : 0) - (in2 ? f[o2 + 1] : 0)) * am;
                        d2 = ((in1 ? f[o1 + 2] : 0) - (in2 ? f[o2 + 2] : 0)) * am;
                        d3 = a1 - a2;
                    }
                    var errBuf = new float[E * E * KK];
                    var opqBuf = new bool[E * E];
                    // ブロックの大きさによらないよう、16 px より大きいブロックは 16 px 前後の升目ごとにも許容誤差以内か調べる
                    // (大きなブロックの平均で、一部の大きな違いが薄まらないように)。升目はまわりと少し均す
                    int nSub = (B + 15) / 16;
                    int SubOf(int v) => Math.Min(nSub - 1, Math.Max(0, v) * nSub / B);
                    var subSum = new double[nSub * nSub];
                    var subCnt = new int[nSub * nSub];
                    var subOpq = new int[nSub * nSub];
                    var sumK = new double[KK];
                    // dg != null なら診断: 打ち切らずに、各条件の値 (許容誤差と同じ単位: 全体・ふち・ずれの平均・升目) を dg に入れる
                    // 判定で見ない色違い (ビット。共有先でその色違いだけ絵が違い、専用のブロックを置くとき)
                    int closeSkip = 0;
                    bool Close(int dx, int dy, List<(int i, int j)> order, int sx, int sy, int t, double[] dg = null)
                    {
                        // 同じ位置・同じ向きの判定は、並べ方の候補によらず同じ結果 (診断のときは毎回計算する)
                        var key = (B, dx, dy, sx, sy, (t & 7) | (closeSkip << 3));
                        if (dg == null && p.cache != null && p.cache.close.TryGetValue(key, out bool hit)) return hit;
                        bool r = CloseCore(dx, dy, order, sx, sy, t, dg);
                        // 誤差は許容誤差以内でも、元を 1 画素ずらした方がずっと合うなら、共有すると線が 1 画素ずれて見えるので共有しない
                        if (r && dg == null && !natural && Misaligned(dx, dy, sx, sy, t)) r = false;
                        if (dg == null && p.cache != null) p.cache.close[key] = r;
                        return r;
                    }

                    // ブロック (周り 1px は含めない) の、元を (ox, oy) ずらしたときのぼかさない差の 2 乗和 (全色違い)
                    double RawSse(int dx, int dy, int sx, int sy, int t, int ox, int oy)
                    {
                        double sum = 0;
                        for (int j = 0; j < B; j++)
                            for (int i = 0; i < B; i++)
                            {
                                Xf(t, B, i, j, out int si, out int sj);
                                for (int k = 0; k < KK; k++)
                                {
                                    if ((closeSkip >> k & 1) != 0) continue;
                                    CDiff(cmp, k, dx + i, dy + j, sx + si + ox, sy + sj + oy, out float d0, out float d1, out float d2, out float d3);
                                    sum += (d0 * d0 + d1 * d1 + d2 * d2 + d3 * d3) * invW2[(j + 1) * E + i + 1];
                                }
                            }

                        return sum;
                    }

                    // 元を上下左右に 1 画素ずらした方が、ずらさないより大きく合う (線・輪郭が 1 画素ずれている)
                    bool Misaligned(int dx, int dy, int sx, int sy, int t)
                    {
                        double e0 = RawSse(dx, dy, sx, sy, t, 0, 0);
                        if (e0 <= MisalignFloor * B * B * KK) return false;
                        foreach (var (ox, oy) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) })
                            if (RawSse(dx, dy, sx, sy, t, ox, oy) < e0 * MisalignRatio) return true;
                        return false;
                    }

                    bool CloseCore(int dx, int dy, List<(int i, int j)> order, int sx, int sy, int t, double[] dg)
                    {
                        order ??= FarFirst(dx, dy, Describe(dx, dy).mean);
                        // 早く打ち切るための上限 (不透明な画素の数の下限 max(こちら, 元) から)
                        int opqLow = Math.Max(Describe(dx, dy).opq, Describe(sx, sy).opq);
                        double boundK = dg != null ? double.MaxValue : LimitK(opqLow) / Math.Max(1e-3, 1 - noise); // 差し引いても (1 − noise) 倍は残る
                        bool fail = false;
                        if (dg != null) Array.Clear(dg, 0, dg.Length);
                        Array.Clear(sumK, 0, KK);
                        Array.Clear(diffCnt, 0, KK);
                        Array.Clear(objCnt, 0, KK);
                        Array.Clear(seamCnt, 0, KK);
                        int opq = 0;
                        var bias = new double[KK * 4];
                        foreach (var (i, j) in order)
                        {
                            Xf(t, B, i, j, out int si, out int sj);
                            int x1 = dx + i, y1 = dy + j, x2 = sx + si, y2 = sy + sj;
                            bool in1 = x1 >= 0 && y1 >= 0 && x1 < w && y1 < h, in2 = x2 >= 0 && y2 >= 0 && x2 < w && y2 < h;
                            int p1 = in1 ? y1 * w + x1 : -1, p2 = in2 ? y2 * w + x2 : -1;
                            bool o = (in1 && opqMask[p1]) || (in2 && opqMask[p2]);
                            opqBuf[(j + 1) * E + i + 1] = o;
                            if (o) opq++;
                            int q = ((j + 1) * E + i + 1) * KK;
                            for (int k = 0; k < KK; k++)
                            {
                                if ((closeSkip >> k & 1) != 0)
                                {
                                    errBuf[q + k] = 0;
                                    continue;
                                }

                                // 比べる差 (CDiff と同じ。範囲の判定を色違いごとにしないよう展開)
                                float v0 = 0, v1 = 0, v2 = 0, v3 = 0, e = 0;
                                var f = cmp[k];
                                float a1 = in1 ? f[p1 * 4 + 3] : 0, a2 = in2 ? f[p2 * 4 + 3] : 0;
                                if (a1 > 0 || a2 > 0)
                                {
                                    float am = (a1 + a2) * 0.5f;
                                    int o1 = p1 * 4, o2 = p2 * 4;
                                    v0 = ((in1 ? f[o1] : 0) - (in2 ? f[o2] : 0)) * am;
                                    v1 = ((in1 ? f[o1 + 1] : 0) - (in2 ? f[o2 + 1] : 0)) * am;
                                    v2 = ((in1 ? f[o1 + 2] : 0) - (in2 ? f[o2 + 2] : 0)) * am;
                                    v3 = a1 - a2;
                                    e = v0 * v0 + v1 * v1 + v2 * v2 + v3 * v3;
                                }

                                if (shiftT > 0)
                                {
                                    // 3x3 でぼかした絵どうしの差に寄せる (1 画素のずれ・点のノイズは小さくなり、陰影などの本当の違いは残る)
                                    var g = cmpB[k];
                                    float c1 = in1 ? g[p1 * 4 + 3] : 0, c2 = in2 ? g[p2 * 4 + 3] : 0;
                                    float eb = 0;
                                    if (c1 > 0 || c2 > 0)
                                    {
                                        float am = (c1 + c2) * 0.5f;
                                        int o1 = p1 * 4, o2 = p2 * 4;
                                        float b0 = ((in1 ? g[o1] : 0) - (in2 ? g[o2] : 0)) * am;
                                        float b1 = ((in1 ? g[o1 + 1] : 0) - (in2 ? g[o2 + 1] : 0)) * am;
                                        float b2 = ((in1 ? g[o1 + 2] : 0) - (in2 ? g[o2 + 2] : 0)) * am;
                                        float b3 = c1 - c2;
                                        eb = b0 * b0 + b1 * b1 + b2 * b2 + b3 * b3;
                                    }

                                    e += (eb - e) * shiftT;
                                }

                                bias[k * 4] += v0;
                                bias[k * 4 + 1] += v1;
                                bias[k * 4 + 2] += v2;
                                bias[k * 4 + 3] += v3;

                                errBuf[q + k] = e;
                                sumK[k] += e * invW2[q / KK];
                                if (sumK[k] > boundK) return false;

                                // 見た目の色の差 (ブロックの中だけ): 違う色 (ΔE > DiffColorDeltaE) の画素が許容誤差 % を超える、
                                // または全く違う色 (ΔE > OppositeColorDeltaE) で、元のまわり 8 画素にも似た色 (ΔE ≤ DiffColorDeltaE) が無い画素があれば共有しない
                                if (i < 0 || j < 0 || i >= B || j >= B) continue;
                                float d2 = De2(k, p1, p2);
                                float wq = wTab[q / KK];
                                if (natural)
                                {
                                    // 自然な見た目: 細かな差・陰影や色味のわずかな違いは無視する (つなぎ目の色のずれは、面に沿ってなじませる)。
                                    // 共有しないのは、(1) つなぎ目で線・輪郭が途切れる (辺の画素で、輪郭や模様の所なのに色が大きく違う)、
                                    // (2) まとまった差 (目立ち度が許容誤差の 2 倍を超える画素が、16 x 16 の面積で NaturalObjectArea 以上) があるとき
                                    if (p1 >= 0 && d2 > visT2 * wq * wq)
                                    {
                                        if (edgeTab[q / KK] && (con[k][p1] > NaturalLineContrast || (p2 >= 0 && con[k][p2] > NaturalLineContrast)))
                                        {
                                            seamCnt[k]++;
                                            if (seamCnt[k] > NaturalSeamAllow)
                                            {
                                                if (dg == null) return false;
                                                fail = true;
                                            }
                                        }

                                        float vn = Visibility(lab[k], p1, lab[k], w, h, x2, y2, con[k][p1]);
                                        if (vn > visT * objFactor * wq)
                                        {
                                            objCnt[k]++;
                                            if (objCnt[k] > objAllow)
                                            {
                                                if (dg == null) return false;
                                                fail = true;
                                            }
                                        }
                                    }

                                    continue;
                                }

                                // つなぎ目 (辺) は、割り引かない色の差で見る: 線画・輪郭が境目で途切れる・ずれるのは、輪郭の所でもよく目立つ
                                if (p1 >= 0 && EdgeRawCheck && edgeTab[q / KK] && d2 > visT2 * wq * wq)
                                {
                                    float sv = SeamVisibility(lab[k], p1, lab[k], w, h, x2, y2, con[k][p1]);
                                    if (sv > visT * wq)
                                    {
                                        if (dg == null) return false;
                                        if (dg.Length > 8) { dg[6]++; dg[8] = Math.Max(dg[8], sv / (visT * wq)); if (DiagPixels != null) DiagPixels.Add((x1, y1, k, 1, sv, con[k][p1], in1 ? lab[k][p1 * 4 + 3] : 0, in2 ? lab[k][p2 * 4 + 3] : 0)); }
                                        fail = true;
                                    }
                                }

                                if (p1 >= 0 && d2 > visT2 * wq * wq)
                                {
                                    // 位置のずれは、中心ほど広く許す (共有の中心の緩さ: 緩さ 1 ごとに中心で 1 画素広く。線・輪郭の 1〜2 画素のぶれ)
                                    float v = Visibility(lab[k], p1, lab[k], w, h, x2, y2, con[k][p1], nearR[q / KK]);
                                    if (v > visT * wq)
                                    {
                                        if (dg == null) return false;
                                        if (dg.Length > 8) { dg[7]++; dg[8] = Math.Max(dg[8], v / (visT * wq)); if (DiagPixels != null) DiagPixels.Add((x1, y1, k, 2, v, con[k][p1], in1 ? lab[k][p1 * 4 + 3] : 0, in2 ? lab[k][p2 * 4 + 3] : 0)); }
                                        fail = true;
                                    }
                                }

                                if (d2 <= diffDe2 * wq * wq) continue;
                                bool near = false;
                                int nr = nearR[q / KK];
                                if (d2 > oppDe2)
                                    for (int oy = -nr; oy <= nr && !near; oy++)
                                        for (int ox = -nr; ox <= nr && !near; ox++)
                                        {
                                            if (ox == 0 && oy == 0) continue;
                                            int nx = x2 + ox, ny = y2 + oy;
                                            int pn = nx >= 0 && ny >= 0 && nx < w && ny < h ? ny * w + nx : -1;
                                            near = De2(k, p1, pn) <= diffDe2;
                                        }

                                if (d2 > oppDe2 && !near)
                                {
                                    if (dg == null) return false;
                                    dg[5] = 1;
                                    fail = true;
                                }

                                diffCnt[k]++;
                                if (dg != null) dg[4] = Math.Max(dg[4], (double)diffCnt[k] / AreaRef);
                                if (diffCnt[k] > diffAllow)
                                {
                                    if (dg == null) return false;
                                    fail = true;
                                }
                            }
                        }

                        double biasLim = biasLimit;
                        if (biasR > 0)
                        {
                            Array.Clear(bias, 0, bias.Length);
                            int nWin = B + 2 * (biasR + 1);
                            for (int j = -1 - biasR; j <= B + biasR; j++)
                                for (int i = -1 - biasR; i <= B + biasR; i++)
                                {
                                    Xf(t, B, i, j, out int si, out int sj);
                                    for (int k = 0; k < KK; k++)
                                    {
                                        if ((closeSkip >> k & 1) != 0) continue;
                                        CDiff(cmp, k, dx + i, dy + j, sx + si, sy + sj, out float v0, out float v1, out float v2, out float v3);
                                        bias[k * 4] += v0;
                                        bias[k * 4 + 1] += v1;
                                        bias[k * 4 + 2] += v2;
                                        bias[k * 4 + 3] += v3;
                                    }
                                }

                            biasLim = tol * BiasRatio * nWin * nWin + 1e-9;
                        }

                        biasLim *= looseN; // 面のずれ・陰影の違いは、なじませで消える
                        foreach (double b in bias)
                        {
                            if (dg != null) dg[2] = Math.Max(dg[2], Math.Abs(b) / (biasLim / (tol * BiasRatio + 1e-12)) / BiasRatio);
                            if (Math.Abs(b) > biasLim)
                            {
                                if (dg == null) return false;
                                fail = true;
                            }
                        }

                        double limK = LimitK(opq), edgeLimK = EdgeLimitK(opq);
                        {
                            double l2 = looseN * looseN; // 2 乗和なので 2 乗
                            limK *= l2;
                            edgeLimK *= l2;
                        }
                        for (int k = 0; k < KK; k++)
                        {
                            if ((closeSkip >> k & 1) != 0) continue;
                            double sum = 0, edge = 0;
                            if (nSub > 1)
                            {
                                Array.Clear(subSum, 0, subSum.Length);
                                Array.Clear(subCnt, 0, subCnt.Length);
                                Array.Clear(subOpq, 0, subOpq.Length);
                            }

                            for (int j = 0; j < E; j++)
                                for (int i = 0; i < E; i++)
                                {
                                    float e = errBuf[(j * E + i) * KK + k];
                                    if (noise > 0 && e > 0)
                                    {
                                        float nmax = 0;
                                        for (int yy = Math.Max(0, j - 1); yy <= Math.Min(E - 1, j + 1); yy++)
                                            for (int xx = Math.Max(0, i - 1); xx <= Math.Min(E - 1, i + 1); xx++)
                                                if (xx != i || yy != j) nmax = Math.Max(nmax, errBuf[(yy * E + xx) * KK + k]);
                                        if (e > nmax) e -= noise * (e - nmax);
                                    }

                                    float ew = e * invW2[j * E + i];
                                    sum += ew;
                                    int bi2 = i - 1, bj2 = j - 1;
                                    if (bi2 <= 0 || bj2 <= 0 || bi2 >= B - 1 || bj2 >= B - 1) edge += e;
                                    if (nSub > 1)
                                    {
                                        int sc = SubOf(bj2) * nSub + SubOf(bi2);
                                        subSum[sc] += ew;
                                        subCnt[sc]++;
                                        if (opqBuf[j * E + i]) subOpq[sc]++;
                                    }
                                }

                            if (dg != null)
                            {
                                dg[0] = Math.Max(dg[0], Math.Sqrt(sum * opq) / (2.0 * E * E));
                                dg[1] = Math.Max(dg[1], Math.Sqrt(edge * opq / (4.0 * edgeCount * E * E)) / EdgeRatio);
                            }

                            if (sum > limK || edge > edgeLimK)
                            {
                                if (dg == null) return false;
                                fail = true;
                            }

                            if (nSub > 1)
                            {
                                // 升目の誤差² = 和 × 不透明の数 / (4 × 画素数²)。まわり (重み 辺 0.5・角 0.35) と均して、どれも許容誤差² 以内
                                double tol2 = (double)tol * tol * looseN * looseN + 1e-12;
                                for (int cy = 0; cy < nSub; cy++)
                                    for (int cx = 0; cx < nSub; cx++)
                                    {
                                        double acc = 0, wsum = 0;
                                        for (int yy = Math.Max(0, cy - 1); yy <= Math.Min(nSub - 1, cy + 1); yy++)
                                            for (int xx = Math.Max(0, cx - 1); xx <= Math.Min(nSub - 1, cx + 1); xx++)
                                            {
                                                int sc = yy * nSub + xx;
                                                if (subCnt[sc] == 0) continue;
                                                double wgt = xx == cx && yy == cy ? 1 : xx == cx || yy == cy ? 0.5 : 0.35;
                                                acc += wgt * subSum[sc] * subOpq[sc] / (4.0 * subCnt[sc] * subCnt[sc]);
                                                wsum += wgt;
                                            }

                                        if (dg != null && wsum > 0) dg[3] = Math.Max(dg[3], Math.Sqrt(acc / wsum));
                                        if (wsum > 0 && acc / wsum > tol2)
                                        {
                                            if (dg == null) return false;
                                            fail = true;
                                        }
                                    }
                            }
                        }

                        return !fail;
                    }

                    // 周り 1px のつながり: こちらの周り 1px と、元の周り 1px (向き t) の差の 2 乗和
                    double Ring(int dx, int dy, int sx, int sy, int t)
                    {
                        double sum = 0;
                        for (int j = -1; j <= B; j++)
                            for (int i = -1; i <= B; i++)
                            {
                                if (i >= 0 && i < B && j >= 0 && j < B) continue;
                                Xf(t, B, i, j, out int si, out int sj);
                                for (int k = 0; k < KK; k++)
                                    for (int c = 0; c < 4; c++)
                                    {
                                        float v = Pm(k, dx + i, dy + j, c) - Pm(k, sx + si, sy + sj, c);
                                        sum += v * v;
                                    }
                            }

                        return sum;
                    }

                    // 共有先のブロックで、その色違いだけ絵が大きく違う色違い (ビット): 色違いごとのブロックにするのと同じ目安
                    // (違う画素が不透明な画素の 15 % 以上かつ 16 画素以上で、予測との差が同一箇所の許容誤差を超える。となりに寄せた緩い方)。
                    // その色違いは共有先に専用のブロックを置き、残りの色違いだけで共有を判定する
                    // (専用のブロックはどのみち要るので、残りの色違いの共通のブロックを、共有で代用して減らす)
                    int allVariants = (1 << KK) - 1;
                    var destAltCache = new Dictionary<(int, int), int>();
                    bool[][] destBlobs = null;
                    int DestAlt(int x0, int y0)
                    {
                        var vd = p.variantDiff;
                        if (vd == null || vd.Length != KK || KK < 2 || KK > MaxVariantBlocks) return 0;
                        if (destAltCache.TryGetValue((x0, y0), out int hit)) return hit;
                        int opqN = 0;
                        var cnt = new int[KK];
                        var sq = new double[KK];
                        for (int y = Math.Max(0, y0); y < Math.Min(h, y0 + B); y++)
                            for (int x = Math.Max(0, x0); x < Math.Min(w, x0 + B); x++)
                            {
                                int q = y * w + x;
                                if (!opqMask[q]) continue;
                                opqN++;
                                for (int k = 0; k < KK; k++)
                                {
                                    if (vd[k][q]) cnt[k]++;
                                    if (p.variantResidual != null) sq[k] = Math.Max(sq[k], p.variantResidual[k][q]);
                                }
                            }

                        int alt = 0;
                        for (int k = 0; k < KK; k++)
                            if (cnt[k] >= 16 && cnt[k] >= opqN * 0.15f * AreaRef / (B * B) && (p.variantResidual == null || sq[k] > p.sameSpotTolerance * (1 - p.variantSpread)))
                                alt |= 1 << k;
                        // 明らかにものが違う塊が 1 画素でもかかる色違いも
                        destBlobs ??= ConfirmedVariantBlobs(vd, p.variantResidual, w, h, p.sameSpotTolerance);
                        for (int k = 0; k < KK; k++)
                        {
                            if ((alt >> k & 1) != 0) continue;
                            for (int y = Math.Max(0, y0); y < Math.Min(h, y0 + B) && (alt >> k & 1) == 0; y++)
                                for (int x = Math.Max(0, x0); x < Math.Min(w, x0 + B); x++)
                                    if (opqMask[y * w + x] && destBlobs[k][y * w + x])
                                    {
                                        alt |= 1 << k;
                                        break;
                                    }
                        }
                        for (int k = 0; k < KK; k++)
                        {
                            int st = p.EditState(SVCEditKind.VariantOwn, x0, y0, B, B, k);
                            if (st > 0) alt |= 1 << k;
                            else if (st < 0) alt &= ~(1 << k);
                        }

                        if (alt == allVariants) alt = 0;
                        destAltCache[(x0, y0)] = alt;
                        return alt;
                    }

                    // 共有できるか。全部の色違いで合わなければ、共有先で絵が違う色違いを除いて試す (exc = 除いた色違い)
                    bool CloseE(int dx, int dy, List<(int i, int j)> order, int sx, int sy, int t, out int exc)
                    {
                        exc = 0;
                        if (Close(dx, dy, order, sx, sy, t)) return true;
                        int alt = DestAlt(dx, dy);
                        if (alt == 0) return false;
                        closeSkip = alt;
                        bool r = Close(dx, dy, order, sx, sy, t);
                        closeSkip = 0;
                        if (r) exc = alt;
                        return r;
                    }

                    var excAt = new Dictionary<(int, int), int>();
                    var uniq = new List<(int x0, int y0)>();
                    var uniqDesc = new List<(float[] mean, float[] thumb, int opq, int part)>();
                    var uniqAt = new Dictionary<(int, int), int>();
                    var placed = new Dictionary<(int, int), (int ci, int t)>(); // ブロックの位置 → 元 (アトラスに入るものは自分、向き 0)
                    // 縮小記録するなら、一番強い縮小でも許容誤差に収まるブロック (ベタ塗りなど) は縮小に任せる
                    // (共有すると四角形がブロックの数だけ要るが、縮小なら帯をまたいで 1 つにまとまる)。共有の元にもしない
                    int minTex = Texels(B, ShrinkDensities[0], fb);
                    var shrinkableCache = new Dictionary<(int, int, int, int), bool>();
                    bool ShrinkableAt(int x, int y, int tx, int ty)
                    {
                        if (x < 0 || y < 0 || x + B > w || y + B > h) return false;
                        lock (shrinkableCache)
                            if (shrinkableCache.TryGetValue((x, y, tx, ty), out bool hit)) return hit;
                        bool r = (tx >= B || SmoothX(x, y, B, B)) && (ty >= B || SmoothY(x, y, B, B)) &&
                                 CrossFitMax(pm, w, h, x, y, x, y, B, B, tx, ty, 0, p.shrinkDeltaE) <= p.shrinkDeltaE;
                        lock (shrinkableCache) shrinkableCache[(x, y, tx, ty)] = r;
                        return r;
                    }

                    // 面積半分以下に縮められるか (縦横どちらか、または両方を半分に)
                    bool HalfShrinkable(int x, int y, int halfTex) =>
                        ShrinkableAt(x, y, halfTex, B) || ShrinkableAt(x, y, B, halfTex);

                    // 共有せずに縮小に任せるブロック:
                    // ・一番強い縮小でも許容誤差に収まる (ベタ塗りなど)
                    // ・面積半分以下に縮められて、線対称の相手 (左右・上下) も同じく縮められる: 両方縮めても共有 (元の 1 つ分) より大きくならず、
                    //   縮小した区間どうしでまた共有できればさらに小さい (前は共有を先に決めていたので、共有の元になったなだらかな所が縮小されなかった)
                    bool LeaveToShrink(int x, int y)
                    {
                        if (p.shrinkTolerance < 0 || minTex >= B) return false;
                        if (ShrinkableAt(x, y, minTex, minTex)) return true;
                        int halfTex = Texels(B, 0.5, fb);
                        if (halfTex >= B || !HalfShrinkable(x, y, halfTex)) return false;
                        bool any = false;
                        if (p.mirrorX >= 0)
                        {
                            int px = p.mirrorX - x - B + 1;
                            if (px != x)
                            {
                                any = true;
                                if (!HalfShrinkable(px, y, halfTex)) return false;
                            }
                        }

                        if (p.mirrorY >= 0)
                        {
                            int py = p.mirrorY - y - B + 1;
                            if (py != y)
                            {
                                any = true;
                                if (!HalfShrinkable(x, py, halfTex)) return false;
                            }
                        }

                        return any;
                    }
                    // ---- 差のマップによる線対称の共有 (線対称の許容度。線対称に合わせた並びのとき。左右・上下)
                    // 絵を反転して元と重ね、差の絶対値 (一番大きいチャンネル。透明な画素の色はまわりの色で埋めて比べる) をぼかして 2 値化すると、
                    // 反対側と本当に違う所 (模様・ボタン・非対称な飾りなど) だけが白く残る。白い所にかからないブロックは、反対側を反転して
                    // 共有しても自然に見える (細かなノイズ・わずかな陰影の違いは、ぼかしで消える)。色違いは全部で見る (どれかで白なら白)。
                    // 左右は、共有元を横に 1 画素ずらした重ね方も試す (対称線が所々 1 画素ずれている絵のため)
                    var regionX = new Dictionary<(int x, int y), int>(); // ブロックの位置 → 白い所にかからないずらし方の印 (ビット 0/1/2 = −1/0/+1 画素)
                    var regionY = new Dictionary<(int x, int y), int>();
                    if (p.mirrorStrict && p.mirrorDiffTolerance > 0)
                    {
                        if (p.mirrorX >= 0) regionX = RegionMirrorShares(false);
                        if (p.mirrorY >= 0) regionY = RegionMirrorShares(true);
                    }

                    // 輪郭・模様の所 (どれかの色違いで、まわりとの差が NaturalLineContrast を超える)
                    bool LineAt(int q)
                    {
                        for (int k = 0; k < KK; k++)
                            if (con[k][q] > NaturalLineContrast) return true;
                        return false;
                    }

                    Dictionary<(int x, int y), int> RegionMirrorShares(bool vertical)
                    {
                        var res = new Dictionary<(int x, int y), int>();
                        int A = vertical ? p.mirrorY : p.mirrorX;
                        int half = (A + 1) / 2;
                        float thr = p.mirrorDiffTolerance;
                        var shifts = p.shiftShare && !vertical ? new[] { 0, -1, 1 } : new[] { 0 };
                        // ずらし方ごとの「白い」画素 (全色違いの最大)
                        var white = new bool[shifts.Length][];
                        var visM = new float[shifts.Length][]; // 反転して重ねた差の目立ち度 (全色違いの最大)
                        var rawM = new float[shifts.Length][]; // 同じく、割り引かない色の差 ΔE (つなぎ目の判定用)
                        for (int si = 0; si < shifts.Length; si++)
                        {
                            int ox = shifts[si];
                            // 並列に作る候補どうしで同じマップを何度も作らないよう、作り終わるまで待たせる
                            if (p.cache != null) System.Threading.Monitor.Enter(p.cache.white);
                            try
                            {
                            if (p.cache != null && p.cache.white.TryGetValue((vertical, A, ox), out var cached) &&
                                p.cache.mirrorVis.TryGetValue((vertical, A, ox), out var cachedVis) &&
                                p.cache.mirrorRaw.TryGetValue((vertical, A, ox), out var cachedRaw))
                            {
                                white[si] = cached;
                                visM[si] = cachedVis;
                                rawM[si] = cachedRaw;
                                continue;
                            }

                            // 反転して重ねた差の目立ち度 (全色違いの最大)
                            var mx = new float[w * h];
                            var mr = new float[w * h];
                            for (int k = 0; k < KK; k++)
                            {
                                int kk = k;
                                System.Threading.Tasks.Parallel.For(0, h, y =>
                                {
                                    var f = lab[kk];
                                    for (int x = 0; x < w; x++)
                                    {
                                        int sx = vertical ? x : A - x + ox, sy = vertical ? A - y : y;
                                        int q = y * w + x;
                                        float v = Visibility(lab[kk], q, lab[kk], w, h, sx, sy, con[kk][q], MirrorShiftR);
                                        if (v > mx[q]) mx[q] = v;
                                        bool sin = sx >= 0 && sy >= 0 && sx < w && sy < h;
                                        int qs = sin ? sy * w + sx : -1;
                                        float a1 = f[q * 4 + 3], a2 = sin ? f[qs * 4 + 3] : 0;
                                        if (a1 <= 0 && a2 <= 0) continue;
                                        float r = SeamVisibility(lab[kk], q, lab[kk], w, h, sx, sy, con[kk][q]);
                                        if (r > mr[q]) mr[q] = r;
                                    }
                                });
                            }

                            // 白い所 = 違う塊の全体: 目立ち度が許容度を超える画素を種に、許容度の半分以上の画素をつながる限り広げ
                            // (塊の縁・細い先までの全体)、さらに 1 画素広げる。塊が 1 画素でもかかるブロックは共有しない
                            var wh = white[si] = BlobExtent(mx, mx, w, h, thr, thr * 0.5f);
                            visM[si] = mx;
                            rawM[si] = mr;
                            if (p.cache != null)
                            {
                                p.cache.white[(vertical, A, ox)] = wh;
                                p.cache.mirrorVis[(vertical, A, ox)] = mx;
                                p.cache.mirrorRaw[(vertical, A, ox)] = mr;
                            }
                            }
                            finally
                            {
                                if (p.cache != null) System.Threading.Monitor.Exit(p.cache.white);
                            }
                        }

                        foreach (var sp in spans)
                        {
                            if (sp.h != B) continue;
                            foreach (int bx in BlockXs(sp.x0, sp.w, B, gx, p.mirrorX))
                            {
                                int px = bx, py = sp.y0;
                                if (vertical)
                                {
                                    if (sp.y0 < half) continue; // 共有先になる側だけ
                                    py = A - sp.y0 - B + 1;
                                    if (py < 0 || py + B > h) continue;
                                }
                                else
                                {
                                    if (bx < half) continue;
                                    px = A - bx - B + 1;
                                    if (px < 0 || px + B > w) continue;
                                }

                                if (LeaveToShrink(bx, sp.y0) || LeaveToShrink(px, py)) continue;
                                int okMask = 0;
                                for (int si = 0; si < shifts.Length; si++)
                                {
                                    // ブロックと周り 1px に白い所がない
                                    bool okB = true;
                                    for (int y = Math.Max(0, sp.y0 - 1); y < Math.Min(h, sp.y0 + B + 1) && okB; y++)
                                        for (int x = Math.Max(0, bx - 1); x < Math.Min(w, bx + B + 1); x++)
                                            if (white[si][y * w + x])
                                            {
                                                okB = false;
                                                break;
                                            }

                                    // つなぎ目: ブロックの中の画素の目立ち度が、辺からの距離で決まる上限以下 (共有の許容誤差 × 重み。
                                    // 辺は 0.8 倍で厳しく、中心ほど緩く。塊にかからなくても、つなぎ目の目立つ段差は作らない)
                                    float seamLim = Math.Max(0f, RegionSeamBase == 0 ? p.shareDeltaE : RegionSeamBase == 1 ? p.mirrorDiffTolerance : (p.shareDeltaE + p.mirrorDiffTolerance) * 0.5f);
                                    for (int jj = 0; jj < B && okB && RegionSeamCheck; jj++)
                                    {
                                        int y = sp.y0 + jj;
                                        if (y < 0 || y >= h) continue;
                                        for (int ii = 0; ii < B; ii++)
                                        {
                                            int x = bx + ii;
                                            if (x < 0 || x >= w) continue;
                                            int qw = (jj + 1) * E + ii + 1;
                                            float lim = seamLim * wTab[qw];
                                            // 辺 (つなぎ目) は割り引かない色の差、それ以外は目立ち度で
                                            bool bad = natural
                                                // 自然な見た目: 違う塊は白い所で避けているので、つなぎ目で線・輪郭が途切れる所だけ
                                                ? edgeTab[qw] && rawM[si][y * w + x] > lim && LineAt(y * w + x)
                                                : visM[si][y * w + x] > lim || (EdgeRawCheck && edgeTab[qw] && rawM[si][y * w + x] > lim);
                                            if (bad)
                                            {
                                                okB = false;
                                                break;
                                            }
                                        }
                                    }

                                    if (okB) okMask |= 1 << (shifts[si] + 1);
                                }

                                if (okMask != 0) res[(bx, sp.y0)] = okMask;

                                ShareDiag?.AppendLine($"    region{(vertical ? "Y" : "X")} {bx},{sp.y0} cand {res.ContainsKey((bx, sp.y0))}");
                            }
                        }

                        return res;
                    }

                    foreach (var sp in spans)
                    {
                        if (sp.h != B) continue;
                        // 区間ごとに: 共有の候補を探す → 得な共有だけ残す。得にならなかったブロックはアトラスに入るので、
                        // 共有の元にできる。そうして探し直すと、続いた共有 (1 つの四角形) になりやすい (数回まで)
                        var forced = new HashSet<int>();
                        var spanPromoted = new List<(int, int)>(); // 縮小に任せたが元にしたブロック (この区間の探し直しで戻す)
                        int u0 = uniq.Count;
                        List<(int x, int src, int t)> blocks;
                        List<(int x0, int m)> runs;
                        List<(int first, int last, int t)> runSrc;
                        bool[] ok;
                        for (int iter = 0; ; iter++)
                        {
                        // 前回の結果を戻す
                        if (uniq.Count > u0)
                        {
                            uniq.RemoveRange(u0, uniq.Count - u0);
                            uniqDesc.RemoveRange(u0, uniqDesc.Count - u0);
                        }

                        foreach (var key in placed.Keys.Where(k => k.Item2 == sp.y0 && k.Item1 >= sp.x0 && k.Item1 < sp.x0 + sp.w).Concat(spanPromoted).ToList())
                        {
                            placed.Remove(key);
                            uniqAt.Remove(key);
                        }

                        spanPromoted.Clear();

                        blocks = new List<(int x, int src, int t)>(); // src = -1: アトラスに入る (元になれる)、-2: 縮小に任せる
                        foreach (int bx in BlockXs(sp.x0, sp.w, B, gx, p.mirrorX))
                        {
                            if (LeaveToShrink(bx, sp.y0))
                            {
                                if (ShareDiag != null && p.mirrorStrict && iter == 0) ShareDiag.AppendLine($"    blk {bx},{sp.y0} shrink");
                                blocks.Add((bx, -2, 0)); // 共有しない・元にもしない
                                continue;
                            }

                            var desc = Describe(bx, sp.y0);
                            List<(int i, int j)> order = null;
                            int found = -1, ft = 0, fexc = 0;
                            bool force = forced.Contains(bx); // アトラスに入れる (共有しない)
                            if (p.mirrorStrict && (p.mirrorX >= 0 || p.mirrorY >= 0) &&
                                (p.mirrorX < 0 || bx + B <= (p.mirrorX + 1) / 2) && (p.mirrorY < 0 || sp.y0 + B <= (p.mirrorY + 1) / 2))
                                force = true; // 最初の象限
                            // 1 つ前の続き
                            if (!force && blocks.Count > 0 && blocks[blocks.Count - 1].src >= 0 && blocks[blocks.Count - 1].x == bx - B && (blocks[blocks.Count - 1].t & 1) == 0)
                            {
                                var pv = blocks[blocks.Count - 1];
                                var u = uniq[pv.src];
                                int nx = u.x0 + ((pv.t & 7) == 0 || (pv.t & 7) == 6 ? B : -B);
                                int sh = ShiftOf(pv.t);
                                if (uniqAt.TryGetValue((nx, u.y0), out int ci) && (sh == 0 || uniqAt.ContainsKey((nx + sh * B, u.y0))))
                                {
                                    if (CloseE(bx, sp.y0, order, nx + sh, u.y0, pv.t & 7, out int ex0))
                                    {
                                        found = ci;
                                        ft = pv.t & ~RegionShare;
                                        fexc = ex0;
                                    }
                                }
                            }

                            // 対称線に合わせた並びなら、対称な位置のブロック (左右反転・上下反転・180° 回転) を先に試す
                            if (!force && found < 0 && (p.mirrorX >= 0 || p.mirrorY >= 0))
                            {
                                var partners = new List<(int x, int y, int t)>();
                                var promotedNow = new List<(int x, int y)>();
                                // 画素 i の相手は A − i なので、ブロック [b, b + B) の相手は [A − b − B + 1, A − b + 1)
                                int mx = p.mirrorX >= 0 ? p.mirrorX - bx - B + 1 : int.MinValue, my = p.mirrorY >= 0 ? p.mirrorY - sp.y0 - B + 1 : int.MinValue;
                                if (p.mirrorX >= 0) partners.Add((mx, sp.y0, 4));
                                if (p.mirrorY >= 0) partners.Add((bx, my, 6));
                                if (p.mirrorX >= 0 && p.mirrorY >= 0) partners.Add((mx, my, 2));
                                foreach (var (px, py, pt) in partners)
                                {
                                    // 対称な位置のブロックが縮小に任せたブロックでも、こちらが色違いごとのブロックを持つ (共通のブロックは縮小できない) なら、
                                    // 対称な位置のブロックを元にしてみる (共有できたら元は縮小しない。縮小で減る分より、共通のブロックが減る分が大きい)
                                    if (!placed.ContainsKey((px, py)) && DestAlt(bx, sp.y0) != 0 && LeaveToShrink(px, py) &&
                                        spans.Any(s2 => s2.h == B && s2.y0 == py && px >= s2.x0 && px + B <= s2.x0 + s2.w))
                                    {
                                        placed[(px, py)] = (uniq.Count, 0);
                                        uniqAt[(px, py)] = uniq.Count;
                                        uniq.Add((px, py));
                                        uniqDesc.Add(Describe(px, py));
                                        promotedNow.Add((px, py));
                                    }

                                    // 対称な位置のブロックが共有なら、その元を向きを重ねて指す
                                    if (!placed.TryGetValue((px, py), out var pl) || (pl.t & ShiftMask) != 0) continue;
                                    // 縮小に任せたブロックを元にするのは、色違いを除いた共有だけ (全部の色違いで合うなら、こちらも縮小に任せられる所)
                                    bool viaPromoted = promotedNow.Contains((px, py));
                                    int tc = Compose(pt, pl.t & 7);
                                    var u = uniq[pl.ci];
                                    if (ShareDiag != null && p.mirrorStrict && pt == 4)
                                    {
                                        var dg = new double[9];
                                        closeSkip = DestAlt(bx, sp.y0);
                                        Close(bx, sp.y0, order, u.x0, u.y0, tc, dg);
                                        closeSkip = 0;
                                        ShareDiag.AppendLine($"    pair {bx},{sp.y0} <- {u.x0},{u.y0} t{tc} opq {desc.opq}: all {dg[0] * 100:F1} edge {dg[1] * 100:F1} bias {dg[2] * 100:F1} sub {dg[3] * 100:F1} diffColor {dg[4] * 100:F1} opposite {dg[5]} edgeRaw {dg[6]} vis {dg[7]} worst {dg[8]:F2} misal {Misaligned(bx, sp.y0, u.x0, u.y0, tc)}");
                                    }

                                    // 線対称の許容度 (差のマップ) の候補なら、ブロックごとの厳しい判定をせずに共有する。
                                    // 白い所にかからないずらし方のうち、画素の差が一番小さいものを使い、1 画素ずれて見えるなら使わない
                                    if (!viaPromoted && pl.t == 0 && ((pt == 4 && regionX.TryGetValue((bx, sp.y0), out int rmask)) || (pt == 6 && regionY.TryGetValue((bx, sp.y0), out rmask))))
                                    {
                                        // 左のブロックと同じずらし方を先に試す (同じなら 1 つの四角形にまとめられる)。
                                        // そのあとは差の小さい順。1 画素ずれて見えないものを使う
                                        var opts = new List<(int so, double e)>();
                                        for (int so = -1; so <= 1; so++)
                                        {
                                            if ((rmask & (1 << (so + 1))) == 0 || (so != 0 && !uniqAt.ContainsKey((u.x0 + so * B, u.y0)))) continue;
                                            opts.Add((so, RawSse(bx, sp.y0, u.x0 + so, u.y0, tc, 0, 0)));
                                        }

                                        int prevShift = blocks.Count > 0 && blocks[blocks.Count - 1].src >= 0 && blocks[blocks.Count - 1].x == bx - B &&
                                                        (blocks[blocks.Count - 1].t & 7) == tc ? ShiftOf(blocks[blocks.Count - 1].t) : int.MinValue;
                                        int rox = int.MinValue;
                                        foreach (var o in opts.OrderBy(o => o.so == prevShift ? 0 : 1).ThenBy(o => o.e))
                                            if (!Misaligned(bx, sp.y0, u.x0 + o.so, u.y0, tc))
                                            {
                                                rox = o.so;
                                                break;
                                            }

                                        if (rox != int.MinValue)
                                        {
                                            found = pl.ci;
                                            ft = tc | RegionShare | (rox < 0 ? ShiftLeft : rox > 0 ? ShiftRight : 0);
                                            break;
                                        }
                                    }

                                    if (!CloseE(bx, sp.y0, order, u.x0, u.y0, tc, out int ex1))
                                    {
                                        // 共有元を横に 1 画素ずらして試す (手描きの左右で対称線が所々 1 画素ずれている所)。
                                        // ずらした分の列は、となりのアトラスに入るブロックにあること (区間の中なので、のりしろも本物の画素)
                                        int shifted = 0;
                                        if (p.shiftShare && (tc & 1) == 0 && !viaPromoted)
                                            foreach (int ox in new[] { -1, 1 })
                                                if (uniqAt.ContainsKey((u.x0 + ox * B, u.y0)) && CloseE(bx, sp.y0, order, u.x0 + ox, u.y0, tc, out int ex2))
                                                {
                                                    shifted = ox;
                                                    fexc = ex2;
                                                    break;
                                                }

                                        if (shifted != 0)
                                        {
                                            found = pl.ci;
                                            ft = tc | (shifted < 0 ? ShiftLeft : ShiftRight);
                                            break;
                                        }

                                        continue;
                                    }

                                    if (viaPromoted && ex1 == 0) continue;
                                    found = pl.ci;
                                    ft = tc;
                                    fexc = ex1;
                                    break;
                                }

                                // 元にしなかった縮小に任せたブロックは戻す (後から足したものから)
                                for (int q = promotedNow.Count - 1; q >= 0; q--)
                                {
                                    var key = promotedNow[q];
                                    int ci = uniqAt[key];
                                    if (ci == found && found >= 0)
                                    {
                                        spanPromoted.Add(key);
                                        continue;
                                    }

                                    if (ci != uniq.Count - 1) continue;
                                    uniq.RemoveAt(ci);
                                    uniqDesc.RemoveAt(ci);
                                    uniqAt.Remove(key);
                                    placed.Remove(key);
                                }
                            }

                            if (!force && found < 0)
                            {
                                var cands = new List<(int ci, int t, double ring)>();
                                for (int ci = 0; ci < uniq.Count; ci++)
                                {
                                    // 同じ位置どうしの粗い候補選びは、並べ方の候補によらず同じ結果
                                    var ckey = (B, bx, sp.y0, uniq[ci].x0, uniq[ci].y0);
                                    (int t, double ring)[] coarseHit = null;
                                    if (p.cache != null)
                                        lock (p.cache.coarse)
                                            p.cache.coarse.TryGetValue(ckey, out coarseHit);
                                    if (coarseHit != null)
                                    {
                                        foreach (var hc in coarseHit) cands.Add((ci, hc.t, hc.ring));
                                        continue;
                                    }

                                    int cBefore = cands.Count;
                                    CoarseCands(ci);
                                    if (p.cache != null)
                                    {
                                        var arr = cands.Skip(cBefore).Select(c => (c.t, c.ring)).ToArray();
                                        lock (p.cache.coarse) p.cache.coarse[ckey] = arr;
                                    }
                                }

                                void CoarseCands(int ci)
                                {
                                    var ud = uniqDesc[ci];
                                    double lb = 0, maxBias = 0;
                                    for (int q = 0; q < ud.mean.Length; q++)
                                    {
                                        double v = desc.mean[q] - ud.mean[q];
                                        lb += v * v;
                                        maxBias = Math.Max(maxBias, Math.Abs(v));
                                    }

                                    // 平均の差 = ずれの平均 (向きによらない) なので、ここで外れたものは Close でも外れる。
                                    // Close は透明な所を埋めた差で比べる。乗算済みの差と食い違うのは不透明度が違う画素だけで、
                                    // 1 画素あたり (乗算済みの差)² ≤ (比べる差)² + 9 (色違いごと)、チャンネルごとの差の和は 1 画素あたり 1 まで。
                                    // 不透明度が 1 未満の画素の数 M で上限を広げる (どれも不透明なブロックどうしなら乗算済みの差そのもの。
                                    // 上限は 7 倍: 乗算済みの差² ≤ 7 × 比べる差²)
                                    int M = desc.part + ud.part;
                                    double baseLimit = LimitAll(Math.Max(desc.opq, ud.opq));
                                    double limitPair = Math.Min(baseLimit * 7, baseLimit + 9.0 * M * KK);
                                    if (lb * E * E > limitPair || (biasR == 0 && maxBias * E * E > biasLimit + M)) return;
                                    for (int t = 0; t < 8; t++)
                                    {
                                        double lt = 0;
                                        for (int cy = 0; cy < NT && lt <= limitPair; cy++)
                                            for (int cx = 0; cx < NT; cx++)
                                            {
                                                Xf(t, NT, cx, cy, out int scx, out int scy);
                                                int a0 = (cy * NT + cx) * KK * 4, s0 = (scy * NT + scx) * KK * 4;
                                                double e = 0;
                                                for (int q = 0; q < KK * 4; q++)
                                                {
                                                    double v = desc.thumb[a0 + q] - ud.thumb[s0 + q];
                                                    e += v * v;
                                                }

                                                lt += e * CellArea(cx, cy);
                                            }

                                        if (lt <= limitPair) cands.Add((ci, t, Ring(bx, sp.y0, uniq[ci].x0, uniq[ci].y0, t)));
                                    }
                                }

                                foreach (var c in cands.OrderBy(c => c.ring))
                                {
                                    if (!CloseE(bx, sp.y0, order, uniq[c.ci].x0, uniq[c.ci].y0, c.t, out int ex3)) continue;
                                    found = c.ci;
                                    ft = c.t;
                                    fexc = ex3;
                                    break;
                                }
                            }

                            if (ShareDiag != null && p.mirrorStrict && iter == 0)
                                ShareDiag.AppendLine($"    blk {bx},{sp.y0} {(found >= 0 ? "share" : force ? "forced" : "atlas")} opq {desc.opq} alt {DestAlt(bx, sp.y0)} exc {fexc}");
                            if (found >= 0)
                            {
                                blocks.Add((bx, found, ft));
                                placed[(bx, sp.y0)] = (found, ft);
                                excAt[(bx, sp.y0)] = fexc;
                            }
                            else
                            {
                                placed[(bx, sp.y0)] = (uniq.Count, 0);
                                uniqAt[(bx, sp.y0)] = uniq.Count;
                                uniq.Add((bx, sp.y0));
                                uniqDesc.Add(desc);
                                blocks.Add((bx, -1, 0));
                            }
                        }

                        // 続いた共有をまとめる (向きが同じで、元が横に続いているもの。90° 回転はまとめない)
                        runs = new List<(int x0, int m)>();
                        runSrc = new List<(int first, int last, int t)>();
                        for (int i = 0; i < blocks.Count; i++)
                        {
                            var b = blocks[i];
                            if (b.src < 0) continue;
                            bool cont = false;
                            // 線対称の許容度で共有した印は、まとめるかどうかに関係しない (向き・ずらし方が同じならまとめる)
                            if (runs.Count > 0 && i > 0 && blocks[i - 1].src >= 0 && blocks[i - 1].x == b.x - B && ((blocks[i - 1].t ^ b.t) & ~RegionShare) == 0 && (b.t & 1) == 0 &&
                                excAt.GetValueOrDefault((b.x - B, sp.y0)) == excAt.GetValueOrDefault((b.x, sp.y0)))
                            {
                                var a = uniq[blocks[i - 1].src];
                                var c = uniq[b.src];
                                cont = c.y0 == a.y0 && c.x0 == a.x0 + ((b.t & 7) == 0 || (b.t & 7) == 6 ? B : -B) && runs[runs.Count - 1].x0 + runs[runs.Count - 1].m * B == b.x;
                            }

                            if (cont)
                            {
                                runs[runs.Count - 1] = (runs[runs.Count - 1].x0, runs[runs.Count - 1].m + 1);
                                runSrc[runSrc.Count - 1] = (runSrc[runSrc.Count - 1].first, b.src, runSrc[runSrc.Count - 1].t | b.t);
                            }
                            else
                            {
                                runs.Add((b.x, 1));
                                runSrc.Add((b.src, b.src, b.t));
                            }
                        }

                        ok = new bool[runs.Count];
                        var flats = blocks.Where(q => q.src == -2).Select(q => (q.x, q.x + B)).ToList();
                        // 色違いを除いた共有は、どのみち色違いごとのブロックで区間が分かれる所なので、四角形は増えずに共通のブロックが減る。
                        // 必ず共有にし、となりの列の得もそれを前提に測る (共有の列が続けば、区間を分けずに済む)
                        var forcedRuns = runs.Select(rn => excAt.GetValueOrDefault((rn.x0, sp.y0)) != 0).ToArray();
                        AcceptRuns(runs, sp.x0, sp.w, B, cell, bytesPx, ok, flats, forcedRuns);
                        for (int r = 0; r < runs.Count; r++)
                            if (forcedRuns[r]) ok[r] = true;
                        if (ShareDiag != null && p.mirrorStrict)
                            ShareDiag.AppendLine($"    runs {sp.y0} it{iter} span {sp.x0}+{sp.w}: " + string.Join(" ", Enumerable.Range(0, runs.Count).Select(r => $"{runs[r].x0}x{runs[r].m}/{runSrc[r].t & 0xFFFF:X}{(ok[r] ? "" : "!")}")));
                        int added = 0;
                        for (int r = 0; r < runs.Count; r++)
                            if (!ok[r])
                                for (int k = 0; k < runs[r].m; k++)
                                    if (forced.Add(runs[r].x0 + k * B))
                                        added++;
                        if (added == 0 || iter >= 3) break;
                        }

                        for (int r = 0; r < runs.Count; r++)
                        {
                            if (!ok[r]) continue;
                            var (first, last, t) = runSrc[r];
                            // 元の列の左端: そのままの並び (0, 6) なら最初のブロックの元、逆の並び (4, 2) なら最後のブロックの元
                            var o = (t & 7) == 0 || (t & 7) == 6 || (t & 1) != 0 ? uniq[first] : uniq[last];
                            int shx = ShiftOf(t);
                            if (shx != 0) shiftedShares += runs[r].m;
                            shares.Add((runs[r].x0, sp.y0, runs[r].m, o.x0 + shx, o.y0, t & ~ShiftMask, excAt.GetValueOrDefault((runs[r].x0, sp.y0))));
                            for (int k = 0; k < runs[r].m; k++)
                            {
                                isDup.Add((runs[r].x0 + k * B, sp.y0));
                                // ずらしたときは、ずらした範囲を元として守る (となりのブロックの 1 列も同じ区間・同じ倍率にする)
                                guard.Add((o.y0, o.x0 + shx + k * B));
                            }
                        }
                    }

                    // 最初の側 (線対称の元の側) で色違いごとのブロックを持つブロックは、対称な位置のブロックがアトラスに入っていれば、
                    // 絵が違う色違いを除いて、それを反転して共有する (共通のブロックが減る。除いた色違いは専用のブロックを置く)。
                    // ほかの共有の元になっているブロックは変えない
                    if (p.mirrorX >= 0 || p.mirrorY >= 0)
                    {
                        var firstSide = uniq.Where(u => !isDup.Contains(u) && DestAlt(u.x0, u.y0) != 0).OrderBy(u => u.y0).ThenBy(u => u.x0).ToList();
                        foreach (var (bx, by) in firstSide)
                        {
                            if (guard.Any(g => g.y0 == by && g.x0 < bx + B && g.x0 + B > bx)) continue;
                            var partners = new List<(int x, int y, int t)>();
                            if (p.mirrorX >= 0) partners.Add((p.mirrorX - bx - B + 1, by, 4));
                            if (p.mirrorY >= 0) partners.Add((bx, p.mirrorY - by - B + 1, 6));
                            foreach (var (px, py, pt) in partners)
                            {
                                if ((px, py) == (bx, by) || !uniqAt.ContainsKey((px, py)) || isDup.Contains((px, py))) continue;
                                if (!CloseE(bx, by, null, px, py, pt, out int ex) || ex == 0) continue;
                                // となりの共有に続けられるなら 1 つの列にする (反転の向きでは元は左へ続く)
                                int last = shares.Count - 1;
                                if (last >= 0 && shares[last].y0 == by && shares[last].x0 + shares[last].m * B == bx && shares[last].t == pt &&
                                    shares[last].exc == ex && shares[last].sy == py && (pt == 4 ? shares[last].sx == px + B : shares[last].sx + shares[last].m * B == px))
                                {
                                    var sl = shares[last];
                                    shares[last] = (sl.x0, sl.y0, sl.m + 1, pt == 4 ? px : sl.sx, sl.sy, sl.t, sl.exc);
                                }
                                else shares.Add((bx, by, 1, px, py, pt, ex));
                                isDup.Add((bx, by));
                                guard.Add((py, px));
                                ShareDiag?.AppendLine($"    firstside {bx},{by} <- {px},{py} t {pt} exc {ex}");
                                break;
                            }
                        }
                    }
                }

                // ---- ブロックの指定の共有 (エージェント用 API)。自動の共有のあとに直す
                if (p.edits != null && p.edits.Any(e => e != null && (e.kind == SVCEditKind.ShareSource || e.kind == SVCEditKind.ShareDest || e.kind == SVCEditKind.MirrorShare ||
                                                                     ((e.kind == SVCEditKind.VariantOwn || e.kind == SVCEditKind.Shrink) && e.on))))
                    ApplyShareEdits();

                void ApplyShareEdits()
                {
                    // ブロックの一覧 (高さ B の帯の区間にある、境目の格子のブロック。線対称なら向こう側は反転した格子)
                    var blocks = new List<(int x, int y)>();
                    foreach (var sp in spans)
                        if (sp.h == B)
                            foreach (int bx in BlockXs(sp.x0, sp.w, B, gx, p.mirrorX))
                                if (bx >= 0 && bx + B <= w) blocks.Add((bx, sp.y0));
                    var blockSet = new HashSet<(int, int)>(blocks);
                    (int x, int y)? BlockAt(int px, int py)
                    {
                        foreach (var b in blocks)
                            if (px >= b.x && px < b.x + B && py >= b.y && py < b.y + B) return b;
                        return null;
                    }

                    IEnumerable<(int x, int y)> BlocksIn(SVCBlockEdit e) => blocks.Where(b => e.Hits(b.x, b.y, B, B));

                    // 手動の共有 (共有先 → 元, 向き)
                    var manual = new Dictionary<(int x, int y), ((int x, int y) src, int t)>();
                    var noDest = new HashSet<(int, int)>();    // 共有先にしない
                    var noSource = new HashSet<(int, int)>();  // 共有の元にしない
                    var mustAtlas = new HashSet<(int, int)>(); // 共有の元にする (アトラスに入れる)
                    var noMirror = new HashSet<(int, int)>();  // 線対称の反転共有をしない
                    // 向き (0〜7。90° 回転は正方形のブロックなので全部使える) のうち、元を置いたときの差が一番小さいもの
                    int BestT((int x, int y) src, (int x, int y) dst)
                    {
                        int bt = 0;
                        double be = double.MaxValue;
                        for (int t = 0; t < 8; t++)
                        {
                            double e = 0;
                            foreach (var f in pm)
                                for (int j = 0; j < B && e < be; j++)
                                    for (int i = 0; i < B; i++)
                                    {
                                        Xf(t, B, B, i, j, out int si, out int sj);
                                        int q = ((dst.y + j) * w + dst.x + i) * 4, qs = ((src.y + sj) * w + src.x + si) * 4;
                                        for (int c = 0; c < 4; c++)
                                        {
                                            double d = f[q + c] - f[qs + c];
                                            e += d * d;
                                        }
                                    }

                            if (e < be)
                            {
                                be = e;
                                bt = t;
                            }
                        }

                        return bt;
                    }

                    foreach (var e in p.edits)
                    {
                        if (e == null) continue;
                        switch (e.kind)
                        {
                            case SVCEditKind.VariantOwn:
                                // 色違い特有にするブロックは共有の元にしない (共有先がその色違いの元を失うため)
                                if (e.on)
                                    foreach (var b in BlocksIn(e))
                                        noSource.Add(b);
                                break;
                            case SVCEditKind.Shrink:
                                // 縮小を指定したブロックは共有に使わない (共有の元・先は縮小できないため、指定を優先する)
                                if (e.on)
                                    foreach (var b in BlocksIn(e))
                                    {
                                        noSource.Add(b);
                                        noDest.Add(b);
                                    }

                                break;
                            case SVCEditKind.ShareSource:
                                foreach (var b in BlocksIn(e))
                                {
                                    if (e.on)
                                    {
                                        mustAtlas.Add(b);
                                        noSource.Remove(b);
                                    }
                                    else
                                    {
                                        noSource.Add(b);
                                        mustAtlas.Remove(b);
                                    }
                                }

                                break;
                            case SVCEditKind.ShareDest:
                                if (!e.on)
                                {
                                    foreach (var b in BlocksIn(e))
                                    {
                                        noDest.Add(b);
                                        manual.Remove(b);
                                    }

                                    break;
                                }

                                {
                                    var d = BlockAt(e.x + e.w / 2, e.y + e.h / 2);
                                    var sb = BlockAt(e.sx, e.sy);
                                    if (d == null || sb == null || d.Value == sb.Value) break;
                                    manual[d.Value] = (sb.Value, BestT(sb.Value, d.Value));
                                    noDest.Remove(d.Value);
                                }

                                break;
                            case SVCEditKind.MirrorShare:
                                foreach (var b in BlocksIn(e))
                                {
                                    // 元 = 最初の側 (対称線の手前) のブロック。相手 = 左右・上下・両方の対称な位置
                                    int sx0 = b.x, sy0 = b.y;
                                    if (p.mirrorX >= 0 && b.x * 2 + B - 1 > p.mirrorX) sx0 = p.mirrorX - b.x - B + 1;
                                    if (p.mirrorY >= 0 && b.y * 2 + B - 1 > p.mirrorY) sy0 = p.mirrorY - b.y - B + 1;
                                    var src = (sx0, sy0);
                                    if (!blockSet.Contains(src)) continue;
                                    var partners = new List<((int, int) pos, int t)>();
                                    if (p.mirrorX >= 0) partners.Add(((p.mirrorX - sx0 - B + 1, sy0), 4));
                                    if (p.mirrorY >= 0) partners.Add(((sx0, p.mirrorY - sy0 - B + 1), 6));
                                    if (p.mirrorX >= 0 && p.mirrorY >= 0) partners.Add(((p.mirrorX - sx0 - B + 1, p.mirrorY - sy0 - B + 1), 2));
                                    foreach (var (pos, t) in partners)
                                    {
                                        if (pos == src || !blockSet.Contains(pos)) continue;
                                        if (e.on)
                                        {
                                            manual[pos] = (src, t);
                                            noDest.Remove(pos);
                                            noMirror.Remove(pos);
                                        }
                                        else
                                        {
                                            if (manual.TryGetValue(pos, out var m) && m.src == src) manual.Remove(pos);
                                            noMirror.Add(pos);
                                        }
                                    }

                                    if (!e.on) noMirror.Add(src);
                                }

                                break;
                        }
                    }

                    // 共有の元は、アトラスに入るブロックであること
                    foreach (var m in manual.Values) mustAtlas.Add(m.src);
                    // 自動の共有の列のうち、指定とぶつかるものはやめる (列ごと)
                    bool Conflicts((int x0, int y0, int m, int sx, int sy, int t, int exc) sh)
                    {
                        bool mirrorT = (sh.t & 7) == 4 || (sh.t & 7) == 6 || (sh.t & 7) == 2;
                        for (int k = 0; k < sh.m; k++)
                        {
                            var d = (sh.x0 + k * B, sh.y0);
                            if (noDest.Contains(d) || manual.ContainsKey(d) || mustAtlas.Contains(d)) return true;
                            if (mirrorT && noMirror.Contains(d)) return true;
                        }

                        var sr = new RectInt(sh.sx, sh.sy, sh.m * B, B);
                        foreach (var b in noSource)
                            if (sr.Overlaps(new RectInt(b.Item1, b.Item2, B, B))) return true;
                        if (mirrorT)
                            foreach (var b in noMirror)
                                if (sr.Overlaps(new RectInt(b.Item1, b.Item2, B, B))) return true;
                        return false;
                    }

                    for (int i = shares.Count - 1; i >= 0; i--)
                    {
                        if (!Conflicts(shares[i])) continue;
                        for (int k = 0; k < shares[i].m; k++) isDup.Remove((shares[i].x0 + k * B, shares[i].y0));
                        shares.RemoveAt(i);
                    }

                    // 手動の共有を足す (元が別の共有の共有先なら、元をアトラスに戻す)
                    foreach (var kv in manual)
                    {
                        var (dst, (src, t)) = (kv.Key, kv.Value);
                        if (manual.ContainsKey(src) || noDest.Contains(dst)) continue;
                        for (int i = shares.Count - 1; i >= 0; i--)
                        {
                            var sh = shares[i];
                            bool hit = false;
                            for (int k = 0; k < sh.m; k++)
                                if ((sh.x0 + k * B, sh.y0) == src || (sh.x0 + k * B, sh.y0) == dst) hit = true;
                            if (!hit) continue;
                            for (int k = 0; k < sh.m; k++) isDup.Remove((sh.x0 + k * B, sh.y0));
                            shares.RemoveAt(i);
                        }

                        shares.Add((dst.x, dst.y, 1, src.x, src.y, t, 0));
                        isDup.Add(dst);
                    }

                    // 共有の元の印を、残った共有から作り直す (やめた共有の元は、縮小・色違い特有にしてよい)
                    guard.Clear();
                    foreach (var sh in shares)
                        for (int k = 0; k < sh.m; k++)
                            guard.Add((sh.sy, sh.sx + k * B));
                }

                // ---- アトラスに入れる区間 (共有するブロックで区間を分ける)
                var pieces = new List<(int x0, int y0, int w, int h)>();

                foreach (var sp in spans)
                {
                    int start = sp.x0, x = sp.x0;
                    while (x < sp.x0 + sp.w)
                    {
                        if (sp.h == B && isDup.Contains((x, sp.y0)))
                        {
                            if (x > start) pieces.Add((start, sp.y0, x - start, sp.h));
                            x += B;
                            start = x;
                        }
                        else x++;
                    }

                    if (sp.x0 + sp.w > start) pieces.Add((start, sp.y0, sp.x0 + sp.w - start, sp.h));
                }

                // ---- 解像度を変えて記録 (描くときはバイリニアで引き伸ばす・縮める)。区間ごとのアトラスでの大きさ (テクセル) を tex に。
                // 単純な所 (単色・なめらかなグラデーション) は横・縦それぞれ、引き伸ばしても誤差 (全色違いの乗算済み RGBA の RMS) が
                // 許容誤差以内に収まる一番低い解像度に、複雑な所は情報量に応じて高い解像度 (2 倍まで) にする。大きさは 1 テクセル単位
                // (のりしろ込みで圧縮のブロックの倍数になるまでの空きは使う)。テクセルは、画素の中心が元に近くなる最小二乗で求める。
                // 区間を幅 chunkW ごとに調べ、となりと解像度をそろえて 1 つにすると得 (四角形・のりしろが減る) ならまとめる。
                // 共有の元のブロックは変えない
                var tex = new List<(int ax, int ay)>();
                bool ResizedP(int i) => tex[i].ax != pieces[i].w || tex[i].ay != pieces[i].h;
                double CostOf(int ax, int ay) => (double)CellSize(ax, fb) * CellSize(ay, fb) * bytesPx + SpriteQuadBytes;
                bool Guarded(int y0, int x, int cw)
                {
                    foreach (var g in guard)
                        if (g.y0 == y0 && g.x0 < x + cw && g.x0 + B > x)
                            return true;
                    return false;
                }

                int chunkW = (B + 3) / 4 * 4;
                List<(int x, int w)> Chunks(int x0, int wd)
                {
                    var res = new List<(int x, int w)>();
                    for (int x = x0; x < x0 + wd;)
                    {
                        int next = x + chunkW - Mod(x - gx, chunkW);
                        int cw2 = Math.Min(next, x0 + wd) - x;
                        res.Add((x, cw2));
                        x += cw2;
                    }

                    return res;
                }

                bool Fits(int x, int y, int cw, int ch, int ax, int ay)
                {
                    if (ax < cw && !SmoothX(x, y, cw, ch)) return false;
                    if (ay < ch && !SmoothY(x, y, cw, ch)) return false;
                    // 引き伸ばしたときに、どの画素もどのチャンネルも「許容色変化量」以上変わらない
                    return CrossFitMax(pm, w, h, x, y, x, y, cw, ch, ax, ay, 0, p.shrinkDeltaE) <= p.shrinkDeltaE;
                }

                // 縮小のテクセル数と解像度の候補 (小さい順、解像度 lb 以上)。最後はそのまま (n, 1)
                List<(int m, double d)> ShrinkCounts(int n, double lb, bool can)
                {
                    var res = new List<(int m, double d)>();
                    if (can)
                        foreach (double d in ShrinkDensities)
                        {
                            if (d < lb - 1e-9) continue;
                            int m = Texels(n, d, fb);
                            if (m < n && (res.Count == 0 || res[res.Count - 1].m < m)) res.Add((m, d));
                        }

                    res.Add((n, 1));
                    return res;
                }

                // 許容誤差に収まる一番小さい大きさと、その解像度 (候補の値。解像度は lbx, lby 以上)。誤差は解像度にほぼ単調なので、
                // 横・縦それぞれもう一方を縮めないときの境目を二分探索し、両方縮めて収まらなければ、大きさが増えにくい方を 1 段ずつ上げる
                (int ax, int ay, double dx, double dy) BestShrink(int x, int y, int cw, int ch, double lbx, double lby)
                {

                    var cx = ShrinkCounts(cw, lbx, SmoothX(x, y, cw, ch));
                    var cy = ShrinkCounts(ch, lby, SmoothY(x, y, cw, ch));
                    int Search(List<(int m, double d)> c, Func<int, bool> ok)
                    {
                        int lo = 0, hi = c.Count - 1;
                        while (lo < hi)
                        {
                            int mid = (lo + hi) / 2;
                            if (ok(c[mid].m)) hi = mid;
                            else lo = mid + 1;
                        }

                        return lo;
                    }

                    int ix = Search(cx, m => Fits(x, y, cw, ch, m, ch));
                    int iy = Search(cy, m => Fits(x, y, cw, ch, cw, m));
                    var best = CostOf(cx[ix].m, ch) <= CostOf(cw, cy[iy].m) ? (cx[ix].m, ch, cx[ix].d, 1.0) : (cw, cy[iy].m, 1.0, cy[iy].d);
                    while (ix < cx.Count - 1 && iy < cy.Count - 1)
                    {
                        if (CostOf(cx[ix].m, cy[iy].m) >= CostOf(best.Item1, best.Item2)) break;
                        if (Fits(x, y, cw, ch, cx[ix].m, cy[iy].m))
                        {
                            best = (cx[ix].m, cy[iy].m, cx[ix].d, cy[iy].d);
                            break;
                        }

                        if (CostOf(cx[ix + 1].m, cy[iy].m) <= CostOf(cx[ix].m, cy[iy + 1].m)) ix++;
                        else iy++;
                    }

                    return best;
                }

                // 区間の中の並び (左から): 範囲、大きさ、目標の解像度、変えてはいけない (共有の元)
                // となりどうしをまとめると得なら、得が大きい順にまとめる (解像度は横・縦それぞれ高い方。縮小は収まるか確かめる)
                List<(int x0, int w, int ax, int ay, double dx, double dy, bool lk)> Optimize(List<(int x0, int w, int ax, int ay, double dx, double dy, bool lk)> runs,
                    int y0, int ch, bool shrink, Func<int, bool> keep = null, Func<int, int, bool> paired = null)
                {
                    // 上下の帯にも縮小できる所が同じ幅で並ぶ区間は、あとで上下 1 つの四角形にまとまる見込みなので、四角形の分を半分に見積もる
                    // (前は帯ごとに四角形 1 つ分で見積もったので、細い縮小の区間がとなりの等倍の区間に吸われて縮小されなかった)
                    double C(int x0, int wd, int ax, int ay) =>
                        CostOf(ax, ay) - (paired != null && (ax < wd || ay < ch) && paired(x0, wd) ? SpriteQuadBytes * 0.5 : 0);
                    var tried = new HashSet<(int, int, int, int)>();
                    while (runs.Count > 1)
                    {
                        // 2 つ・3 つ並んだものをまとめる候補 (3 つは、間の区間をやめると両側の四角形が 1 つになる場合)
                        int bi = -1, bn = 0;
                        double bg = 0;
                        (int ax, int ay, double dx, double dy) bm = default;
                        for (int n = 2; n <= 3; n++)
                            for (int i = 0; i + n <= runs.Count; i++)
                            {
                                int W = 0;
                                double dx = 0, dy = 0, before = 0;
                                bool lk = false;
                                bool kept = false;
                                for (int k = i; k < i + n; k++)
                                {
                                    if (keep != null && keep(runs[k].x0)) kept = true;
                                    W += runs[k].w;
                                    dx = Math.Max(dx, runs[k].dx);
                                    dy = Math.Max(dy, runs[k].dy);
                                    lk |= runs[k].lk;
                                    before += C(runs[k].x0, runs[k].w, runs[k].ax, runs[k].ay);
                                }

                                if (kept) continue; // 手動で決めた区間はまとめない
                                int mx = Texels(W, dx, fb), my = Texels(ch, dy, fb);
                                if ((mx != W || my != ch) && lk) continue;
                                if (tried.Contains((runs[i].x0, W, mx, my))) continue;
                                double g = before - C(runs[i].x0, W, mx, my);
                                if (g > bg)
                                {
                                    bg = g;
                                    bi = i;
                                    bn = n;
                                    bm = (mx, my, dx, dy);
                                }
                            }

                        if (bi < 0) break;
                        int WW = 0;
                        double cost0 = 0;
                        bool lk2 = false;
                        for (int k = bi; k < bi + bn; k++)
                        {
                            WW += runs[k].w;
                            cost0 += C(runs[k].x0, runs[k].w, runs[k].ax, runs[k].ay);
                            lk2 |= runs[k].lk;
                        }

                        int X0 = runs[bi].x0;
                        if (shrink && (bm.ax < WW || bm.ay < ch) && !Fits(X0, y0, WW, ch, bm.ax, bm.ay))
                        {
                            tried.Add((X0, WW, bm.ax, bm.ay));
                            // 収まらなければ、まとめた範囲で収まる一番小さいもの
                            var alt = BestShrink(X0, y0, WW, ch, bm.dx, bm.dy);
                            if (cost0 - C(X0, WW, alt.ax, alt.ay) <= 0) continue;
                            bm = alt;
                        }

                        runs[bi] = (X0, WW, bm.ax, bm.ay, bm.dx, bm.dy, lk2);
                        runs.RemoveRange(bi + 1, bn - 1);
                    }

                    return runs;
                }

                // 縮小の区間の分け方を、帯の中の全部の分け方から一番小さくなるものに (動的計画法)。となりと 1 つにまとめるときの大きさは
                // 横・縦それぞれ高い方の解像度で、収まらなければ片方だけ縮める・等倍。前の貪欲法 (得が大きい順にまとめる) は、細い縮小の区間を
                // となりの等倍の区間に吸わせてしまうことがあった
                List<(int x0, int w, int ax, int ay, double dx, double dy, bool lk)> OptimizeDP(List<(int x0, int w, int ax, int ay, double dx, double dy, bool lk)> runs,
                    int y0, int ch, Func<int, bool> keep, Func<int, int, bool> paired)
                {
                    int n = runs.Count;
                    if (n <= 1) return runs;
                    double C(int x0, int wd, int ax, int ay) =>
                        CostOf(ax, ay) - (paired != null && (ax < wd || ay < ch) && paired(x0, wd) ? SpriteQuadBytes * 0.5 : 0);
                    var best = new double[n + 1];
                    var from = new int[n + 1];
                    var pick = new (int ax, int ay, double dx, double dy, bool lk)[n + 1];
                    for (int j = 1; j <= n; j++)
                    {
                        best[j] = double.MaxValue;
                        int W = 0;
                        double dx = 0, dy = 0;
                        bool lk = false, kept = false;
                        for (int i = j - 1; i >= 0; i--)
                        {
                            var r = runs[i];
                            W += r.w;
                            dx = Math.Max(dx, r.dx);
                            dy = Math.Max(dy, r.dy);
                            lk |= r.lk;
                            kept |= keep != null && keep(r.x0);
                            if (kept && j - i > 1) break; // 手動で決めた区間はまとめない
                            int x0 = r.x0, mx, my;
                            double ddx = dx, ddy = dy;
                            if (j - i == 1)
                            {
                                mx = r.ax;
                                my = r.ay;
                            }
                            else
                            {
                                mx = Texels(W, dx, fb);
                                my = Texels(ch, dy, fb);
                                if ((mx != W || my != ch) && lk)
                                {
                                    mx = W;
                                    my = ch;
                                    ddx = ddy = 1;
                                }
                                else if ((mx < W || my < ch) && !Fits(x0, y0, W, ch, mx, my))
                                {
                                    // 両方縮めて収まらなければ、片方だけ縮める・等倍のうち収まる一番小さいもの
                                    var opts = new List<(int ax, int ay, double dx, double dy)>();
                                    if (mx < W && Fits(x0, y0, W, ch, mx, ch)) opts.Add((mx, ch, dx, 1));
                                    if (my < ch && Fits(x0, y0, W, ch, W, my)) opts.Add((W, my, 1, dy));
                                    opts.Add((W, ch, 1, 1));
                                    var o = opts.OrderBy(q => C(x0, W, q.ax, q.ay)).First();
                                    mx = o.ax;
                                    my = o.ay;
                                    ddx = o.dx;
                                    ddy = o.dy;
                                }
                            }

                            double c = best[i] + C(x0, W, mx, my);
                            if (c < best[j])
                            {
                                best[j] = c;
                                from[j] = i;
                                pick[j] = (mx, my, ddx, ddy, lk);
                            }
                        }
                    }

                    var res = new List<(int x0, int w, int ax, int ay, double dx, double dy, bool lk)>();
                    for (int j = n; j > 0; j = from[j])
                    {
                        int i = from[j];
                        int W = 0;
                        for (int k = i; k < j; k++) W += runs[k].w;
                        res.Add((runs[i].x0, W, pick[j].ax, pick[j].ay, pick[j].dx, pick[j].dy, pick[j].lk));
                    }

                    res.Reverse();
                    return res;
                }

                bool AnyNoShrink(int x, int y, int cw, int ch)
                {
                    var (a0, b0, a1, b1) = Clip(x, y, cw, ch);
                    for (int yy = b0; yy < b1; yy++)
                        for (int xx = a0; xx < a1; xx++)
                            if (p.noShrink[yy * w + xx]) return true;
                    return false;
                }

                if (p.shrinkTolerance >= 0 || p.AnyEdit(SVCEditKind.Shrink, true))
                {
                    var perPiece = new List<(int x0, int w, int ax, int ay, double dx, double dy, bool lk)>[pieces.Count];
                    var firstRuns = new List<(int x0, int w, int ax, int ay, double dx, double dy, bool lk)>[pieces.Count];
                    var forcedPer = new HashSet<int>[pieces.Count];
                    System.Threading.Tasks.Parallel.For(0, pieces.Count, pi =>
                    {
                        var pc = pieces[pi];
                        var runs = new List<(int x0, int w, int ax, int ay, double dx, double dy, bool lk)>();
                        var forcedX = new HashSet<int>();
                        foreach (var (x, cwid) in Chunks(pc.x0, pc.w))
                        {
                            bool lk = Guarded(pc.y0, x, cwid);
                            // ブロックの指定: しない → そのまま (変えない印)、する → 許容色変化量を超えても縮小 (収まらなければ 1/2)
                            int st = p.EditState(SVCEditKind.Shrink, x, pc.y0, cwid, pc.h);
                            if (st < 0) lk = true;
                            // 1 回目を描き戻すと許容誤差を超えた縮小の所は、通常の記録にする (手で「する」と決めた所は除く)
                            if (st == 0 && p.noShrink != null && AnyNoShrink(x, pc.y0, cwid, pc.h)) lk = true;
                            var b = lk || (st == 0 && p.shrinkTolerance < 0) ? (cwid, pc.h, 1.0, 1.0) : BestShrink(x, pc.y0, cwid, pc.h, 0, 0);
                            if (st > 0 && !lk && b.Item1 == cwid && b.Item2 == pc.h)
                                b = (Texels(cwid, 0.5, fb), Texels(pc.h, 0.5, fb), 0.5, 0.5);
                            if (st != 0) forcedX.Add(x);
                            runs.Add((x, cwid, b.Item1, b.Item2, b.Item3, b.Item4, lk));
                        }

                        firstRuns[pi] = runs;
                        forcedPer[pi] = forcedX;
                    });

                    // 縮小できる幅ごとの区間 (帯の上端・下端で引く)
                    var shrStart = new HashSet<(int x, int y, int w)>();
                    var shrEnd = new HashSet<(int x, int y, int w)>();
                    for (int pi = 0; pi < pieces.Count; pi++)
                        foreach (var r in firstRuns[pi])
                            if (!r.lk && (r.ax < r.w || r.ay < pieces[pi].h))
                            {
                                shrStart.Add((r.x0, pieces[pi].y0, r.w));
                                shrEnd.Add((r.x0, pieces[pi].y0 + pieces[pi].h, r.w));
                            }

                    System.Threading.Tasks.Parallel.For(0, pieces.Count, pi =>
                    {
                        var pc = pieces[pi];
                        var runs = firstRuns[pi];
                        var forcedX = forcedPer[pi];
                        var chunks0 = runs.Select(r => (r.x0, r.w)).ToList();
                        bool Paired(int x0, int wd)
                        {
                            bool any = false;
                            foreach (var c in chunks0)
                            {
                                if (c.x0 < x0 || c.x0 + c.w > x0 + wd) continue;
                                any = true;
                                if (!shrStart.Contains((c.x0, pc.y0 + pc.h, c.w)) && !shrEnd.Contains((c.x0, pc.y0, c.w))) return false;
                            }

                            return any;
                        }

                        perPiece[pi] = OptimizeDP(runs, pc.y0, pc.h, forcedX.Count > 0 ? forcedX.Contains : null, Paired);
                    });

                    var outPieces = new List<(int x0, int y0, int w, int h)>();
                    for (int pi = 0; pi < pieces.Count; pi++)
                        foreach (var r in perPiece[pi])
                        {
                            outPieces.Add((r.x0, pieces[pi].y0, r.w, pieces[pi].h));
                            tex.Add((r.ax, r.ay));
                        }

                    pieces = outPieces;
                }
                else tex.AddRange(pieces.Select(q => (q.w, q.h)));

                // ---- 色違いごとのブロック: ある色違いだけ絵が大きく違うブロック (表情差分など) は、その色違い専用のブロックを足す。
                // 共通のブロックはその色違いを除いた色違いで使う (mask = 描く色違いのビット。0 = 全部)
                var masks = new List<int>();
                for (int i = 0; i < pieces.Count; i++) masks.Add(0);
                var variantDiff = p.variantDiff;
                if (variantDiff != null && variantDiff.Length >= 2 && variantDiff.Length <= MaxVariantBlocks)
                {
                    int KV = variantDiff.Length;
                    int all = (1 << KV) - 1;
                    var outP = new List<(int x0, int y0, int w, int h)>();
                    var outT = new List<(int ax, int ay)>();
                    var outM = new List<int>();
                    // 先に幅 B ごとの候補を調べる: 違う画素 (ほかの色違いから予測できない) が多く、さらに予測との差 (RMS) が
                    // 「同一箇所の許容誤差」を超える色違い。超えたブロックのとなり (左右・上下) は、許容誤差を「まわりも固有とみなす度合い」
                    // だけ厳しくする (同じ箇所が僅かに違うだけのブロックを色違いごとにしない・本当に違う所はまわりも拾う)
                    var chunkAlt = new Dictionary<(int, int), int>();
                    var blobs = ConfirmedVariantBlobs(variantDiff, p.variantResidual, w, h, p.sameSpotTolerance);
                    var chunkInfo = new List<(int pi, int x0, int y0, int w, int h, int cand, float[] rms)>();
                    for (int pi = 0; pi < pieces.Count; pi++)
                    {
                        var pc = pieces[pi];
                        if (ResizedP(pi)) continue;
                        for (int x = pc.x0; x < pc.x0 + pc.w; x += B)
                        {
                            int cwid = Math.Min(B, pc.x0 + pc.w - x);
                            var rms = new float[KV];
                            int alt = 0;
                            bool guarded = false;
                            foreach (var g in guard)
                                if (g.y0 == pc.y0 && g.x0 < x + cwid && g.x0 + B > x) guarded = true;
                            for (int k = 0; k < KV; k++) rms[k] = float.MaxValue;
                            if (!guarded)
                            {
                                // 不透明な画素のうち、色違いごとに違う画素の数と、予測した色との差の 2 乗和
                                int opaque = 0;
                                var cnt = new int[KV];
                                var sq = new double[KV];
                                for (int y = pc.y0; y < pc.y0 + pc.h; y++)
                                    for (int xx = x; xx < x + cwid; xx++)
                                    {
                                        int q = y * w + xx;
                                        bool any = false;
                                        for (int k = 0; k < work.Length && !any; k++) any = work[k][q].a > 0;
                                        if (!any) continue;
                                        opaque++;
                                        for (int k = 0; k < KV; k++)
                                        {
                                            if (variantDiff[k][q]) cnt[k]++;
                                            if (p.variantResidual != null) sq[k] = Math.Max(sq[k], p.variantResidual[k][q]);
                                        }
                                    }

                                for (int k = 0; k < KV; k++)
                                    if (cnt[k] >= 16 && cnt[k] >= opaque * 0.15f * AreaRef / (B * B)) alt |= 1 << k; // 面積の割合は 16 x 16 基準
                                if (alt != 0 && p.variantResidual != null)
                                    for (int k = 0; k < KV; k++) rms[k] = (float)sq[k]; // 目立ち度の最大
                            }

                            chunkInfo.Add((pi, x, pc.y0, cwid, pc.h, alt, rms));
                        }
                    }

                    var exceed = chunkInfo.Select(c =>
                    {
                        int e = 0;
                        for (int k = 0; k < KV; k++)
                            if ((c.cand >> k & 1) != 0 && c.rms[k] > p.sameSpotTolerance) e |= 1 << k;
                        return e;
                    }).ToArray();
                    for (int i = 0; i < chunkInfo.Count; i++)
                    {
                        var c = chunkInfo[i];
                        int alt = exceed[i];
                        int near = 0;
                        for (int j = 0; j < chunkInfo.Count; j++)
                        {
                            if (j == i || exceed[j] == 0) continue;
                            var d = chunkInfo[j];
                            bool touchX = (d.x0 + d.w == c.x0 || c.x0 + c.w == d.x0) && d.y0 < c.y0 + c.h && c.y0 < d.y0 + d.h;
                            bool touchY = (d.y0 + d.h == c.y0 || c.y0 + c.h == d.y0) && d.x0 < c.x0 + c.w && c.x0 < d.x0 + d.w;
                            if (touchX || touchY) near |= exceed[j];
                        }

                        for (int k = 0; k < KV; k++)
                            if ((near >> k & 1) != 0 && (c.cand >> k & 1) != 0 && c.rms[k] > p.sameSpotTolerance * (1 - p.variantSpread)) alt |= 1 << k;
                        // 明らかにものが違う塊 (バッジなど) が 1 画素でもかかる色違いも、そのブロックを専用にする
                        bool guardedC = guard.Any(g => g.y0 == c.y0 && g.x0 < c.x0 + c.w && g.x0 + B > c.x0);
                        // ブロックの指定 (色違い特有)
                        for (int k = 0; k < KV; k++)
                        {
                            int st = p.EditState(SVCEditKind.VariantOwn, c.x0, c.y0, c.w, c.h, k);
                            if (st > 0 && !guardedC) alt |= 1 << k;
                            else if (st < 0) alt &= ~(1 << k);
                        }

                        // (共有の元のブロックは変えない: 共有先が指す元が専用になると、共有の元がアトラスから消える)
                        if (blobs != null && !guardedC)
                            for (int k = 0; k < KV; k++)
                            {
                                if ((alt >> k & 1) != 0 || p.EditState(SVCEditKind.VariantOwn, c.x0, c.y0, c.w, c.h, k) < 0) continue;
                                for (int y = c.y0; y < c.y0 + c.h && (alt >> k & 1) == 0; y++)
                                    for (int xx = c.x0; xx < c.x0 + c.w; xx++)
                                        if (blobs[k][y * w + xx])
                                        {
                                            alt |= 1 << k;
                                            break;
                                        }
                            }

                        chunkAlt[(c.pi, c.x0)] = alt;
                    }

                    for (int pi = 0; pi < pieces.Count; pi++)
                    {
                        var pc = pieces[pi];
                        if (ResizedP(pi))
                        {
                            outP.Add(pc);
                            outT.Add(tex[pi]);
                            outM.Add(0);
                            continue;
                        }

                        // 幅 B ごとに、絵が大きく違う色違い (違う画素が不透明な画素の 15 % 以上かつ 16 画素以上)
                        var runs = new List<(int x0, int w, int alt)>();
                        for (int x = pc.x0; x < pc.x0 + pc.w; x += B)
                        {
                            int cwid = Math.Min(B, pc.x0 + pc.w - x);
                            int alt = chunkAlt[(pi, x)];

                            if (runs.Count > 0 && runs[runs.Count - 1].alt == alt) runs[runs.Count - 1] = (runs[runs.Count - 1].x0, runs[runs.Count - 1].w + cwid, alt);
                            else runs.Add((x, cwid, alt));
                        }

                        foreach (var r in runs)
                        {
                            if (r.alt != all)
                            {
                                outP.Add((r.x0, pc.y0, r.w, pc.h));
                                outT.Add((r.w, pc.h));
                                outM.Add(r.alt == 0 ? 0 : all & ~r.alt);
                            }

                            for (int k = 0; k < KV; k++)
                                if ((r.alt >> k & 1) != 0)
                                {
                                    outP.Add((r.x0, pc.y0, r.w, pc.h));
                                    outT.Add((r.w, pc.h));
                                    outM.Add(1 << k);
                                }
                        }
                    }

                    pieces = outP;
                    tex = outT;
                    masks = outM;
                }

                // 色違いを除いて共有したブロック: 除いた色違いの専用のブロックを、共有先の位置に置く
                foreach (var sh in shares)
                    for (int k = 0; k < 31; k++)
                        if ((sh.exc >> k & 1) != 0)
                        {
                            pieces.Add((sh.x0, sh.y0, sh.m * B, B));
                            tex.Add((sh.m * B, B));
                            masks.Add(1 << k);
                        }

                // ---- 複雑な箇所を拡大記録: 情報量 (横・縦それぞれ、となりとの色の差の平均) が多い向きを 2 倍の解像度にして入れる
                // (縦横・横だけ・縦だけ。描くときは複数のテクセルの平均になり、インデックスの圧縮のノイズが目立たなくなる)。
                // まわり (左右・上下) に複雑な所があれば、そちらに寄せて複雑とみなす (magnifySpread。解像度の差の境目を目立たなくする)。
                // 共有の元は拡大しない
                if (p.magnifyThreshold >= 0 || p.magnifyPick != null || p.AnyEdit(SVCEditKind.Magnify, true))
                {
                    double thr = p.magnifyThreshold >= 0 ? Math.Max(1e-6, p.magnifyThreshold) : double.MaxValue;
                    double mf = Math.Max(1.01, p.magnifyFactor);
                    bool measured = p.magnifyPick != null;
                    var infoX = measured || stepXPre == null ? null : Info16(stepXPre, thr);
                    var infoY = measured || stepYPre == null ? null : Info16(stepYPre, thr);
                    double MagDensity(double info) => info >= thr ? mf : 1;
                    // 描き戻した誤差で選んだ向き (範囲の画素の半分以上に印があれば)
                    bool Picked(int x, int y, int cw, int ch, int bit)
                    {
                        var (a0, b0, a1, b1) = Clip(x, y, cw, ch);
                        int c = 0, n = 0;
                        for (int yy = b0; yy < b1; yy++)
                            for (int xx = a0; xx < a1; xx++)
                            {
                                n++;
                                if ((p.magnifyPick[yy * w + xx] & bit) != 0) c++;
                            }

                        return n > 0 && c * 2 >= n;
                    }
                    // ブロック自身の情報量 (16 px の升目ではなく、その範囲の画素だけ。描く色違いだけの最大): 升目の値はまわりの線・
                    // 細かい所を含み、均す・まわりへ配る処理でも上がるので、ほぼ平らなブロックまで拡大されることがある。
                    // 自身の情報量 (+ 劣化しやすさ) が基準の半分に届かないブロックは拡大しない。
                    // 共通のブロックは、その場所に専用のブロックを持つ色違い (バッジなど) を除いて測る
                    double OwnInfo(double[][] pre, int x, int y, int cw, int ch, int mask)
                    {
                        var (a0, b0, a1, b1) = Clip(x, y, cw, ch);
                        if (a1 <= a0 || b1 <= b0) return 0;
                        double best = 0;
                        for (int k = 0; k < pre.Length; k++)
                        {
                            if (mask != 0 && ((mask >> k) & 1) == 0) continue;
                            if (mask == 0)
                            {
                                bool own = false;
                                for (int j = 0; j < pieces.Count && !own; j++)
                                    own = masks[j] == 1 << k && pieces[j].x0 < a1 && pieces[j].x0 + pieces[j].w > a0 && pieces[j].y0 < b1 && pieces[j].y0 + pieces[j].h > b0;
                                if (own) continue;
                            }

                            best = Math.Max(best, Sum(pre[k], a0, b0, a1, b1) / ((double)(a1 - a0) * (b1 - b0)));
                        }

                        return best;
                    }

                    var outP = new List<(int x0, int y0, int w, int h)>();
                    var outT = new List<(int ax, int ay)>();
                    var outM = new List<int>();
                    for (int pi = 0; pi < pieces.Count; pi++)
                    {
                        var pc = pieces[pi];
                        if (ResizedP(pi))
                        {
                            outP.Add(pc);
                            outT.Add(tex[pi]);
                            outM.Add(masks[pi]);
                            continue;
                        }

                        var runs = new List<(int x0, int w, int ax, int ay, double dx, double dy, bool lk)>();
                        var forcedM = new HashSet<int>();
                        // 共有の元のブロックは 1 つの単位にする (単位の境目を元のブロックの境目に合わせ、元のブロックの中の境目は消す)
                        var cuts = new SortedSet<int>(Chunks(pc.x0, pc.w).Select(c => c.x)) { pc.x0 + pc.w };
                        foreach (var g in guard)
                            if (g.y0 == pc.y0 && g.x0 < pc.x0 + pc.w && g.x0 + B > pc.x0)
                            {
                                cuts.RemoveWhere(c => c > g.x0 && c < g.x0 + B);
                                if (g.x0 > pc.x0) cuts.Add(g.x0);
                                if (g.x0 + B < pc.x0 + pc.w) cuts.Add(g.x0 + B);
                            }

                        // 区間の両端は必ず残す (元のブロックが区間の端をはみ出すと、端の切れ目まで消えて区間の一部が落ちていた)
                        cuts.RemoveWhere(c => c < pc.x0 || c > pc.x0 + pc.w);
                        cuts.Add(pc.x0);
                        cuts.Add(pc.x0 + pc.w);
                        var cutList = cuts.ToList();
                        var units = new List<(int x, int w)>();
                        for (int ci = 0; ci + 1 < cutList.Count; ci++) units.Add((cutList[ci], cutList[ci + 1] - cutList[ci]));
                        foreach (var (x, cwid) in units)
                        {
                            // 共有の元も拡大してよい (共有するブロックも同じ拡大したテクセルを指す)。ただし拡大の単位 (chunkW) が
                            // ブロックの位置とずれていて、元のブロックが単位をまたぐと倍率の違う区間に分かれるので、そのときは拡大しない
                            bool lk = guard.Any(g => g.y0 == pc.y0 && g.x0 < x + cwid && g.x0 + B > x && (g.x0 < x || g.x0 + B > x + cwid));
                            double dx, dy;
                            if (measured)
                            {
                                dx = !lk && Picked(x, pc.y0, cwid, pc.h, 1) ? mf : 1;
                                dy = !lk && Picked(x, pc.y0, cwid, pc.h, 2) ? mf : 1;
                            }
                            else if (infoX != null)
                            {
                                double bst = BoostOfArea(x, pc.y0, cwid, pc.h);
                                dx = lk || OwnInfo(stepXkPre, x, pc.y0, cwid, pc.h, masks[pi]) + bst < thr * 0.5 ? 1 : MagDensity(InfoOfArea(infoX, x, pc.y0, cwid, pc.h) + bst);
                                dy = lk || OwnInfo(stepYkPre, x, pc.y0, cwid, pc.h, masks[pi]) + bst < thr * 0.5 ? 1 : MagDensity(InfoOfArea(infoY, x, pc.y0, cwid, pc.h) + bst);
                            }
                            else dx = dy = 1;

                            // ブロックの指定: する → 縦横とも拡大、しない → そのまま
                            int mst = p.EditState(SVCEditKind.Magnify, x, pc.y0, cwid, pc.h);
                            if (mst > 0 && !lk) dx = dy = mf;
                            else if (mst < 0) dx = dy = 1;
                            if (mst != 0) forcedM.Add(x);
                            runs.Add((x, cwid, Texels(cwid, dx, fb), Texels(pc.h, dy, fb), dx, dy, lk));
                        }

                        foreach (var r in Optimize(runs, pc.y0, pc.h, false, forcedM.Count > 0 ? forcedM.Contains : null))
                        {
                            outP.Add((r.x0, pc.y0, r.w, pc.h));
                            outT.Add((r.ax, r.ay));
                            outM.Add(masks[pi]);
                        }
                    }

                    pieces = outP;
                    tex = outT;
                    masks = outM;
                }

                // ---- 縦にまとめる: すぐ上の帯に同じ範囲・同じ向き (縮小どうし・拡大どうし) の大きさを変えた区間があり、
                // まとめると得なら 1 つにする (縮小は、まとめた範囲で収まる一番小さい大きさ)
                {
                    // 共有の元を含む区間はまとめない (共有するブロックが元の帯の区間を指すため)
                    bool HasSource(int i) => guard.Any(g => g.y0 == pieces[i].y0 && g.x0 < pieces[i].x0 + pieces[i].w && g.x0 + B > pieces[i].x0);
                    int Kind(int i) => !ResizedP(i) || HasSource(i) ? 0 : tex[i].ax <= pieces[i].w && tex[i].ay <= pieces[i].h ? 1 : tex[i].ax >= pieces[i].w && tex[i].ay >= pieces[i].h ? 2 : 0;
                    bool merged = true;
                    while (merged)
                    {
                        merged = false;
                        var at = new Dictionary<(int x0, int w, int y0, int m), int>();
                        for (int i = 0; i < pieces.Count; i++)
                            if (Kind(i) != 0)
                                at[(pieces[i].x0, pieces[i].w, pieces[i].y0, masks[i])] = i;
                        var drop = new HashSet<int>();
                        foreach (var i in at.Values.OrderBy(i => pieces[i].y0).ToList())
                        {
                            if (drop.Contains(i)) continue;
                            var a = pieces[i];
                            if (!at.TryGetValue((a.x0, a.w, a.y0 + a.h, masks[i]), out int j) || drop.Contains(j) || j == i || Kind(j) != Kind(i)) continue;
                            var b = pieces[j];
                            int H = a.h + b.h;
                            double dx = Math.Max(tex[i].ax / (double)a.w, tex[j].ax / (double)b.w);
                            (int ax, int ay) m;
                            if (Kind(i) == 1)
                            {
                                // 横はそのまま (大きい方)、縦はまとめた高さで収まる一番小さいもの
                                int ax = Math.Max(tex[i].ax, tex[j].ax);
                                var cy = ShrinkCounts(H, 0, SmoothY(a.x0, a.y0, a.w, H));
                                int lo = 0, hi = cy.Count - 1;
                                while (lo < hi)
                                {
                                    int mid = (lo + hi) / 2;
                                    if (Fits(a.x0, a.y0, a.w, H, ax, cy[mid].m)) hi = mid;
                                    else lo = mid + 1;
                                }

                                m = (ax, cy[lo].m);
                                if (lo == cy.Count - 1 && !Fits(a.x0, a.y0, a.w, H, ax, H)) continue;
                            }
                            else m = (Texels(a.w, dx, fb), Texels(H, Math.Max(tex[i].ay / (double)a.h, tex[j].ay / (double)b.h), fb));
                            if ((m.ax == a.w && m.ay == H) || m.ax > MaxTexels || m.ay > MaxTexels) continue;
                            if (CostOf(m.ax, m.ay) >= CostOf(tex[i].ax, tex[i].ay) + CostOf(tex[j].ax, tex[j].ay)) continue;
                            pieces[i] = (a.x0, a.y0, a.w, H);
                            tex[i] = m;
                            drop.Add(j);
                            merged = true;
                        }

                        DropPieces(drop);
                    }
                }

                // 区間 (と、そのテクセル数・色違いの印) を取り除く
                void DropPieces(HashSet<int> remove)
                {
                    if (remove.Count == 0) return;
                    var keep = Enumerable.Range(0, pieces.Count).Where(i => !remove.Contains(i)).ToList();
                    pieces = keep.Select(i => pieces[i]).ToList();
                    tex = keep.Select(i => tex[i]).ToList();
                    masks = keep.Select(i => masks[i]).ToList();
                }

                // ---- 区間の端の共有 (左右の線対称に合わせた並びのとき): 帯の区間の端 (ブロック 1 つに満たない幅で、ブロックの共有では
                // 調べない所。袖の外側など) は、対称な位置の範囲がアトラスに入る区間の中にあり、共有の許容誤差以内なら、その区間を反転して指す
                var edgeDups = new List<(int x0, int y0, int w, int h, int sx)>(); // sx = 対称な位置の範囲の左端 (同じ高さ)
                if (p.share && p.mirrorStrict && p.mirrorX >= 0 && p.cache?.cmp != null)
                {
                    var cmpE = p.cache.cmp;
                    var cmpEB = p.cache.cmpB;
                    float tolE = Mathf.Clamp(p.tolerance, 0f, 0.15f);
                    float tE = Math.Min(1f, Mathf.Clamp01(p.noiseTolerance) * 2);
                    int A = p.mirrorX, half = (A + 1) / 2, KE = cmpE.Length;
                    bool HasSourceE(int i) => guard.Any(g => g.y0 == pieces[i].y0 && g.x0 < pieces[i].x0 + pieces[i].w && g.x0 + B > pieces[i].x0);
                    bool Plain(int i) => !ResizedP(i) && masks[i] == 0;
                    float Err(float[] f, int x1, int y1, int x2, int y2, float[] d)
                    {
                        bool in1 = x1 >= 0 && y1 >= 0 && x1 < w && y1 < h, in2 = x2 >= 0 && y2 >= 0 && x2 < w && y2 < h;
                        int o1 = (y1 * w + x1) * 4, o2 = (y2 * w + x2) * 4;
                        float a1 = in1 ? f[o1 + 3] : 0, a2 = in2 ? f[o2 + 3] : 0;
                        if (a1 <= 0 && a2 <= 0)
                        {
                            d[0] = d[1] = d[2] = d[3] = 0;
                            return 0;
                        }

                        float am = (a1 + a2) * 0.5f, e = 0;
                        for (int c = 0; c < 3; c++)
                        {
                            d[c] = ((in1 ? f[o1 + c] : 0) - (in2 ? f[o2 + c] : 0)) * am;
                            e += d[c] * d[c];
                        }

                        d[3] = a1 - a2;
                        return e + d[3] * d[3];
                    }

                    // 共有の判定 (Close と同じ考え): 周り 1px も含めて、色違いごとに 不透明の割合 × RMS と、ずれの平均が許容誤差以内
                    bool CloseMirror(int x0, int y0, int cw, int ch)
                    {
                        int N = (cw + 2) * (ch + 2);
                        var d = new float[4];
                        var db = new float[4];
                        for (int k = 0; k < KE; k++)
                        {
                            double sum = 0;
                            int opq = 0;
                            var bias = new double[4];
                            for (int j = -1; j <= ch; j++)
                                for (int i = -1; i <= cw; i++)
                                {
                                    int x = x0 + i, y = y0 + j, mxp = A - x;
                                    float e = Err(cmpE[k], x, y, mxp, y, d);
                                    if (tE > 0 && cmpEB != null) e += (Err(cmpEB[k], x, y, mxp, y, db) - e) * tE;
                                    sum += e;
                                    for (int c = 0; c < 4; c++) bias[c] += d[c];
                                    bool o1 = x >= 0 && y >= 0 && x < w && y < h && cmpE[k][(y * w + x) * 4 + 3] > 0;
                                    bool o2 = mxp >= 0 && y >= 0 && mxp < w && y < h && cmpE[k][(y * w + mxp) * 4 + 3] > 0;
                                    if (o1 || o2) opq++;
                                }

                            if (sum > (double)tolE * tolE * 4 * N * ((double)N / Math.Max(1, opq)) + 1e-9) return false;
                            foreach (double b in bias)
                                if (Math.Abs(b) > tolE / 3.0 * N + 1e-9) return false;
                        }

                        return true;
                    }

                    var dropE = new HashSet<int>();
                    for (int di = 0; di < pieces.Count; di++)
                    {
                        var dp = pieces[di];
                        if (dp.w >= B || dp.x0 < half || !Plain(di) || HasSourceE(di)) continue;
                        int sx0 = A - (dp.x0 + dp.w - 1), sx1 = A - dp.x0; // 対称な位置の範囲 [sx0, sx1]
                        int si = -1;
                        for (int q = 0; q < pieces.Count; q++)
                        {
                            var sp = pieces[q];
                            if (q != di && sp.y0 == dp.y0 && sp.h == dp.h && sp.x0 <= sx0 && sx1 < sp.x0 + sp.w && Plain(q) && !dropE.Contains(q))
                            {
                                si = q;
                                break;
                            }
                        }

                        if (si < 0) continue;
                        bool ok = CloseMirror(dp.x0, dp.y0, dp.w, dp.h);
                        ShareDiag?.AppendLine($"    edgeshare {dp.x0},{dp.y0} {dp.w}x{dp.h} <- {pieces[si].x0},{pieces[si].y0} {ok}");
                        if (!ok) continue;
                        dropE.Add(di);
                        edgeDups.Add((dp.x0, dp.y0, dp.w, dp.h, sx0));
                    }

                    DropPieces(dropE);
                }

                // ---- 縮小した区間の共有: 縮小した区間どうしで大きさが同じものを候補にし、片方 (元) のテクセルをそのまま・左右反転・
                // 上下反転・180° 回転して描いても、もう片方のどの画素・チャンネルも「許容色変化量」以上違わなければ、共有先の区間は
                // アトラスに入れず、元の区間を指す (拡大した区間の共有と同じ)。線対称な絵なら対称な位置の区間どうしが共有になる
                var shrinkDups = new List<(int x0, int y0, int w, int h, (int x0, int y0) src, int t)>();
                if (p.share)
                {
                    bool Shrunk(int i) => ResizedP(i) && tex[i].ax <= pieces[i].w && tex[i].ay <= pieces[i].h && masks[i] == 0;
                    bool HasSourceS(int i) => guard.Any(g => g.y0 == pieces[i].y0 && g.x0 < pieces[i].x0 + pieces[i].w && g.x0 + B > pieces[i].x0);
                    var cand = Enumerable.Range(0, pieces.Count).Where(Shrunk).ToList();
                    var drop = new HashSet<int>();
                    var srcUsed = new HashSet<int>();
                    // 対称な位置にあるものから試す (線対称の絵でつながって見えやすい)。そのあとは近い順
                    int[] Orients(int di, int si)
                    {
                        var dp = pieces[di];
                        var sp = pieces[si];
                        var list = new List<int>();
                        if (p.mirrorX >= 0 && sp.x0 == p.mirrorX - dp.x0 - dp.w + 1 && sp.y0 == dp.y0) list.Add(4);
                        if (p.mirrorY >= 0 && sp.y0 == p.mirrorY - dp.y0 - dp.h + 1 && sp.x0 == dp.x0) list.Add(6);
                        foreach (int t in new[] { 0, 4, 6, 2 })
                            if (!list.Contains(t)) list.Add(t);
                        return list.ToArray();
                    }

                    foreach (int di in cand)
                    {
                        if (srcUsed.Contains(di) || HasSourceS(di)) continue;
                        var dp = pieces[di];
                        foreach (int si in cand.Where(q => q != di && !drop.Contains(q) && pieces[q].w == dp.w && pieces[q].h == dp.h)
                                     .OrderBy(q => Math.Abs(pieces[q].y0 - dp.y0) + Math.Abs(pieces[q].x0 - dp.x0)))
                        {
                            var sp = pieces[si];
                            int found = -1;
                            float best = float.MaxValue;
                            foreach (int t in Orients(di, si))
                            {
                                float mx = CrossFitMax(pm, w, h, sp.x0, sp.y0, dp.x0, dp.y0, dp.w, dp.h, tex[si].ax, tex[si].ay, t, p.shrinkDeltaE);
                                if (mx < best) best = mx;
                                if (mx <= p.shrinkDeltaE)
                                {
                                    found = t;
                                    break;
                                }
                            }

                            ShareDiag?.AppendLine($"    shrinkshare {dp.x0},{dp.y0} {dp.w}x{dp.h} <- {sp.x0},{sp.y0} t {found} max dE {best:F2}");
                            if (found < 0) continue;
                            drop.Add(di);
                            srcUsed.Add(si);
                            shrinkDups.Add((dp.x0, dp.y0, dp.w, dp.h, (sp.x0, sp.y0), found));
                            break;
                        }
                    }

                    DropPieces(drop);
                }

                // ---- 縮小した区間を、等倍の区間の中から探す: 縮小した区間 (テクセル ax × ay) を、アトラスに入る等倍の区間の中の
                // ax × ay の窓 (まわり 1 テクセルも同じ区間の中) を引き伸ばして描いても、どの画素・チャンネルも「許容色変化量」以上
                // 違わなければ、その窓を指してアトラスに入れない。見つからなければ今までどおり自分のテクセルを入れる
                var winDups = new List<(int x0, int y0, int w, int h, int sx, int sy, int ax, int ay)>();
                if (p.share && p.shrinkIntoBlocks && pm.Length > 0)
                {
                    bool HasSourceW(int i) => guard.Any(g => g.y0 == pieces[i].y0 && g.x0 < pieces[i].x0 + pieces[i].w && g.x0 + B > pieces[i].x0);
                    var srcPieces = Enumerable.Range(0, pieces.Count).Where(i => !ResizedP(i) && masks[i] == 0 && pieces[i].w >= 3 && pieces[i].h >= 3).ToList();
                    var used = new HashSet<(int, int)>(shrinkDups.Select(sd => sd.src));
                    var cand = Enumerable.Range(0, pieces.Count).Where(i => ResizedP(i) && tex[i].ax <= pieces[i].w && tex[i].ay <= pieces[i].h && masks[i] == 0 &&
                                                                          !used.Contains((pieces[i].x0, pieces[i].y0)) && !HasSourceW(i)).ToArray();
                    if (cand.Length > 0 && srcPieces.Count > 0)
                    {
                        // 平均の色の下調べ用: 1 枚目と最後の色違いの、乗算済みの色の累積和
                        var vs = pm.Length > 1 ? new[] { pm[0], pm[pm.Length - 1] } : new[] { pm[0] };
                        var sat = vs.Select(f => Sat(f, w, h)).ToArray();
                        var found = new (int sx, int sy)[cand.Length];
                        var size = new (int ax, int ay)[cand.Length];
                        System.Threading.Tasks.Parallel.For(0, cand.Length, k =>
                        {
                            found[k] = (-1, -1);
                            int di = cand[k];
                            var dp = pieces[di];
                            // 窓の大きさ: 縮小した大きさのほか、1 × 1 も (単色なら 1 テクセルでよく、バイリニアならまわりのテクセルとでグラデーションも描ける)
                            var sizes = new List<(int, int)> { (1, 1) };
                            if (tex[di].ax > 1 || tex[di].ay > 1) sizes.Add((tex[di].ax, tex[di].ay));
                            float best = float.MaxValue;
                            foreach (var (ax, ay) in sizes)
                            {
                            var mean = new float[vs.Length * 4];
                            for (int v = 0; v < vs.Length; v++)
                                for (int c = 0; c < 4; c++)
                                    mean[v * 4 + c] = SatMean(sat[v], w, c, dp.x0, dp.y0, dp.w, dp.h);
                            foreach (int si in srcPieces)
                            {
                                var sp = pieces[si];
                                for (int sy = sp.y0 + 1; sy + ay + 1 <= sp.y0 + sp.h; sy++)
                                    for (int sx = sp.x0 + 1; sx + ax + 1 <= sp.x0 + sp.w; sx++)
                                    {
                                        bool near = true;
                                        for (int v = 0; v < vs.Length && near; v++)
                                            for (int c = 0; c < 4 && near; c++)
                                                near = Math.Abs(SatMean(sat[v], w, c, sx, sy, ax, ay) - mean[v * 4 + c]) <= 0.03f;
                                        if (!near) continue;
                                        float mx = WindowFitMax(pm, w, sx, sy, ax, ay, dp.x0, dp.y0, dp.w, dp.h, Math.Min(best, p.shrinkDeltaE), p.point);
                                        if (mx <= p.shrinkDeltaE && mx < best)
                                        {
                                            best = mx;
                                            found[k] = (sx, sy);
                                            size[k] = (ax, ay);
                                            if (mx < p.shrinkDeltaE * 0.5f) goto Done;
                                        }
                                    }
                            }
                            }

                            Done: ;
                        });
                        var drop = new HashSet<int>();
                        for (int k = 0; k < cand.Length; k++)
                        {
                            if (found[k].sx < 0) continue;
                            int di = cand[k];
                            var dp = pieces[di];
                            drop.Add(di);
                            winDups.Add((dp.x0, dp.y0, dp.w, dp.h, found[k].sx, found[k].sy, size[k].ax, size[k].ay));
                            ShareDiag?.AppendLine($"    shrinkinto {dp.x0},{dp.y0} {dp.w}x{dp.h} <- {found[k].sx},{found[k].sy} {size[k].ax}x{size[k].ay}");
                        }

                        DropPieces(drop);
                    }
                }

                // ---- 共有の列を、元がアトラスで 1 つの区間に収まる単位に分ける (ふつうは列のまま)
                // ---- 帯をまたいでアトラスの区間を縦にまとめる: 上下に接する等倍の区間 (色違いの印が同じ) を、横の範囲を合わせた 1 つの
                // 四角形にすると得なら (四角形 1 つ・のりしろ 2 行が減る分が、広がる透明な所の容量と描く画素数の分より大きい) まとめる。
                // 広がった所はどの区間・共有にも入っていない (= 帯の区間の外なので透明) こと。ブロックを小さくしても四角形が増えにくくなる
                {
                    var others = new List<RectInt>();
                    foreach (var sh in shares) others.Add(new RectInt(sh.x0, sh.y0, sh.m * B, B));
                    foreach (var sd in shrinkDups) others.Add(new RectInt(sd.x0, sd.y0, sd.w, sd.h));
                    foreach (var ed in edgeDups) others.Add(new RectInt(ed.x0, ed.y0, ed.w, ed.h));
                    foreach (var wd in winDups) others.Add(new RectInt(wd.x0, wd.y0, wd.w, wd.h));
                    bool Free(RectInt u, int a, int b)
                    {
                        foreach (var r in others)
                            if (r.Overlaps(u)) return false;
                        for (int q = 0; q < pieces.Count; q++)
                            if (q != a && q != b && new RectInt(pieces[q].x0, pieces[q].y0, pieces[q].w, pieces[q].h).Overlaps(u)) return false;
                        return true;
                    }

                    while (true)
                    {
                        int ba = -1, bb = -1;
                        double bestGain = 0;
                        RectInt bestU = default;
                        for (int a = 0; a < pieces.Count; a++)
                        {
                            if (ResizedP(a)) continue;
                            var pa = pieces[a];
                            for (int b = 0; b < pieces.Count; b++)
                            {
                                var pb = pieces[b];
                                if (b == a || pb.y0 != pa.y0 + pa.h || ResizedP(b) || masks[b] != masks[a]) continue;
                                int x0 = Math.Min(pa.x0, pb.x0), x1 = Math.Max(pa.x0 + pa.w, pb.x0 + pb.w);
                                if (Math.Min(pa.x0 + pa.w, pb.x0 + pb.w) <= Math.Max(pa.x0, pb.x0)) continue; // 横に重ならない
                                var u = new RectInt(x0, pa.y0, x1 - x0, pa.h + pb.h);
                                double gain = CostOf(pa.w, pa.h) + CostOf(pb.w, pb.h) - CostOf(u.width, u.height)
                                              - DrawPxBytes * ((double)u.width * u.height - (double)pa.w * pa.h - (double)pb.w * pb.h);
                                if (gain <= bestGain || !Free(u, a, b)) continue;
                                bestGain = gain;
                                ba = a;
                                bb = b;
                                bestU = u;
                            }
                        }

                        if (ba < 0) break;
                        pieces[ba] = (bestU.x, bestU.y, bestU.width, bestU.height);
                        tex[ba] = (bestU.width, bestU.height);
                        DropPieces(new HashSet<int> { bb });
                    }
                }

                int droppedShares = 0;
                var dupRects = new List<(int x0, int y0, int w, int pi, int ox, int oy, int t, int exc)>(); // ox, oy = 区間の中での元の左下
                // 元の区間は、そのままか拡大したもの。拡大した元を指すときは、テクセルの位置・数も同じ倍率にする
                // (半端な倍率でも、共有の位置と大きさがちょうどテクセルの境目になるなら指せる。1.5 倍で一辺 22 px → 33 テクセルなど)
                bool ScaleOk(int i, int ox, int oy, int width) =>
                    (long)ox * tex[i].ax % pieces[i].w == 0 && (long)width * tex[i].ax % pieces[i].w == 0 &&
                    (long)oy * tex[i].ay % pieces[i].h == 0 && (long)B * tex[i].ay % pieces[i].h == 0;
                int FindPiece(int sx, int sy, int width) =>
                    pieces.FindIndex(q => sy >= q.y0 && sy + B <= q.y0 + q.h && sx >= q.x0 && sx + width <= q.x0 + q.w) is int i && i >= 0 &&
                    masks[i] == 0 && ScaleOk(i, sx - pieces[i].x0, sy - pieces[i].y0, width) ? i : -1;
                foreach (var sh in shares)
                {
                    int pi = FindPiece(sh.sx, sh.sy, sh.m * B);
                    if (pi >= 0)
                    {
                        dupRects.Add((sh.x0, sh.y0, sh.m * B, pi, sh.sx - pieces[pi].x0, sh.sy - pieces[pi].y0, sh.t, sh.exc));
                        continue;
                    }

                    // 元がアトラスで分かれた (元の列の途中を拡大・縮小したなど): 1 つの区間に収まる一番長い続きごとに分ける
                    // (ブロックごとに分けると、列の長さだけ四角形が増える)
                    bool forward = (sh.t & 7) == 0 || (sh.t & 7) == 6 || (sh.t & 1) != 0;
                    int SrcX(int k0, int len) => forward ? sh.sx + k0 * B : sh.sx + (sh.m - k0 - len) * B;
                    for (int k = 0; k < sh.m;)
                    {
                        int len = 1;
                        int pr = -1;
                        for (int L = sh.m - k; L >= 2 && pr < 0; L--)
                        {
                            pr = FindPiece(SrcX(k, L), sh.sy, L * B);
                            if (pr >= 0) len = L;
                        }

                        if (pr >= 0)
                        {
                            int sxr = SrcX(k, len);
                            dupRects.Add((sh.x0 + k * B, sh.y0, len * B, pr, sxr - pieces[pr].x0, sh.sy - pieces[pr].y0, sh.t, sh.exc));
                            k += len;
                            continue;
                        }

                        int sx = SrcX(k, 1);
                        int pk = FindPiece(sx, sh.sy, B);
                        int kb = k++;
                        if (pk < 0)
                        {
                            // 元がアトラスにそのまま無い (ブロックの指定で元が縮小・色違い特有になったなど): 共有をやめて、共有先をアトラスに入れる
                            int allV = (1 << Math.Max(1, p.pm.Length)) - 1;
                            pieces.Add((sh.x0 + kb * B, sh.y0, B, B));
                            tex.Add((B, B));
                            masks.Add(sh.exc == 0 ? 0 : allV & ~sh.exc);
                            droppedShares++;
                            continue;
                        }

                        dupRects.Add((sh.x0 + kb * B, sh.y0, B, pk, sx - pieces[pk].x0, sh.sy - pieces[pk].y0, sh.t, sh.exc));
                    }
                }

                // ---- 詰める: 区間のアトラスでの大きさ + のりしろ 2 を圧縮のブロックの倍数にした四角形を、MaxRects (一番下・左に置く) で
                // 詰める。幅は全体の面積から正方形に近いものをいくつか試し、一番小さくなるもの
                var cells = Enumerable.Range(0, pieces.Count).Select(i => (w: CellSize(tex[i].ax, fb), h: CellSize(tex[i].ay, fb))).ToList();
                long area = cells.Sum(c => (long)c.w * c.h);
                int maxW = cells.Count > 0 ? cells.Max(c => c.w) : fb;
                int aw = fb, atlasH = 0;
                var posX = new int[pieces.Count];
                var posY = new int[pieces.Count];
                {
                    long bestArea = long.MaxValue;
                    var tx = new int[pieces.Count];
                    var ty = new int[pieces.Count];
                    var widths = new[] { 1.0, 1.1, 1.25, 1.45, 1.75 }
                        .Select(f => Math.Max(maxW, (int)Math.Ceiling(Math.Sqrt(Math.Max(1, area)) * f / fb) * fb)).Distinct().ToList();
                    foreach (int bw in widths)
                        for (int order = 0; order < 2; order++)
                        {
                            int bh = PackMaxRects(cells, bw, order, tx, ty);
                            if (bh < 0) continue;
                            long ar = (long)bw * bh;
                            if (ar < bestArea || (ar == bestArea && bw + bh < aw + atlasH))
                            {
                                bestArea = ar;
                                aw = bw;
                                atlasH = bh;
                                Array.Copy(tx, posX, tx.Length);
                                Array.Copy(ty, posY, ty.Length);
                            }
                        }
                }

                var rects = new int[(pieces.Count + dupRects.Count + shrinkDups.Count + edgeDups.Count + winDups.Count) * Stride];
                var rectMasks = new int[pieces.Count + dupRects.Count + shrinkDups.Count + edgeDups.Count + winDups.Count];
                for (int i = 0; i < pieces.Count; i++)
                {
                    var pc = pieces[i];
                    int o = i * Stride;
                    rects[o] = pc.x0;
                    rects[o + 1] = pc.y0;
                    rects[o + 2] = pc.w;
                    rects[o + 3] = pc.h;
                    rects[o + 4] = posX[i] + PadHalf;
                    rects[o + 5] = posY[i] + PadHalf;
                    rects[o + 6] = SizeBits(tex[i].ax, tex[i].ay, pc.w, pc.h);
                    rectMasks[i] = masks[i];
                }

                // 共有するブロック: 元のアトラスでの位置を指す
                for (int d = 0; d < dupRects.Count; d++)
                {
                    var dr = dupRects[d];
                    int o = (pieces.Count + d) * Stride;
                    rects[o] = dr.x0;
                    rects[o + 1] = dr.y0;
                    rects[o + 2] = dr.w;
                    rects[o + 3] = B;
                    int sax = tex[dr.pi].ax, spw = pieces[dr.pi].w, say = tex[dr.pi].ay, sph = pieces[dr.pi].h;
                    rects[o + 4] = rects[dr.pi * Stride + 4] + (int)((long)dr.ox * sax / spw);
                    rects[o + 5] = rects[dr.pi * Stride + 5] + (int)((long)dr.oy * say / sph);
                    // 元が拡大した区間なら、共有するブロックも同じ倍率のテクセルを指す (元の向きでの大きさ)
                    rects[o + 6] = (dr.t & 7) | ReuseFlag | ((dr.t & RegionShare) != 0 ? RegionFlag : 0) |
                                   SizeBits((int)((long)dr.w * sax / spw), (int)((long)B * say / sph), dr.w, B);
                    rectMasks[pieces.Count + d] = dr.exc == 0 ? 0 : ((1 << KK) - 1) & ~dr.exc;
                }

                // 縮小した区間の共有: 元の区間 (縮小したテクセル) を反転して指す
                for (int d = 0; d < shrinkDups.Count; d++)
                {
                    var sd = shrinkDups[d];
                    int pi = pieces.FindIndex(q => q.x0 == sd.src.x0 && q.y0 == sd.src.y0 && q.w == sd.w && q.h == sd.h);
                    if (pi < 0) throw new InvalidOperationException("shrunk share source is missing from the atlas");
                    int o = (pieces.Count + dupRects.Count + d) * Stride;
                    rects[o] = sd.x0;
                    rects[o + 1] = sd.y0;
                    rects[o + 2] = sd.w;
                    rects[o + 3] = sd.h;
                    rects[o + 4] = rects[pi * Stride + 4];
                    rects[o + 5] = rects[pi * Stride + 5];
                    rects[o + 6] = sd.t | ReuseFlag | SizeBits(tex[pi].ax, tex[pi].ay, sd.w, sd.h);
                }

                // 区間の端の共有: 対称な位置の区間 (等倍) の中を反転して指す
                for (int d = 0; d < edgeDups.Count; d++)
                {
                    var ed = edgeDups[d];
                    int pi = -1;
                    for (int q = 0; q < pieces.Count && pi < 0; q++)
                        if (!ResizedP(q) && masks[q] == 0 && ed.y0 >= pieces[q].y0 && ed.y0 + ed.h <= pieces[q].y0 + pieces[q].h &&
                            ed.sx >= pieces[q].x0 && ed.sx + ed.w <= pieces[q].x0 + pieces[q].w)
                            pi = q;
                    if (pi < 0) throw new InvalidOperationException("edge share source is missing from the atlas");
                    int o = (pieces.Count + dupRects.Count + shrinkDups.Count + d) * Stride;
                    rects[o] = ed.x0;
                    rects[o + 1] = ed.y0;
                    rects[o + 2] = ed.w;
                    rects[o + 3] = ed.h;
                    rects[o + 4] = rects[pi * Stride + 4] + ed.sx - pieces[pi].x0;
                    rects[o + 5] = rects[pi * Stride + 5] + ed.y0 - pieces[pi].y0;
                    rects[o + 6] = 4 | ReuseFlag | SizeBits(ed.w, ed.h, ed.w, ed.h);
                }

                // 縮小した区間を等倍の区間の中の窓で: 窓を含む等倍の区間の、アトラスでの位置から
                for (int d = 0; d < winDups.Count; d++)
                {
                    var wd = winDups[d];
                    int pi = -1;
                    for (int q = 0; q < pieces.Count && pi < 0; q++)
                        if (!ResizedP(q) && masks[q] == 0 && wd.sx - 1 >= pieces[q].x0 && wd.sx + wd.ax + 1 <= pieces[q].x0 + pieces[q].w &&
                            wd.sy - 1 >= pieces[q].y0 && wd.sy + wd.ay + 1 <= pieces[q].y0 + pieces[q].h)
                            pi = q;
                    if (pi < 0) throw new InvalidOperationException("shrink-into source is missing from the atlas");
                    int o = (pieces.Count + dupRects.Count + shrinkDups.Count + edgeDups.Count + d) * Stride;
                    rects[o] = wd.x0;
                    rects[o + 1] = wd.y0;
                    rects[o + 2] = wd.w;
                    rects[o + 3] = wd.h;
                    rects[o + 4] = rects[pi * Stride + 4] + wd.sx - pieces[pi].x0;
                    rects[o + 5] = rects[pi * Stride + 5] + wd.sy - pieces[pi].y0;
                    rects[o + 6] = ReuseFlag | SizeBits(wd.ax, wd.ay, wd.w, wd.h);
                }

                var lay = new DiceLayout
                {
                    block = block, atlasWidth = aw, atlasHeight = Math.Max(1, atlasH), workWidth = w, workHeight = h, rects = rects, Reused = dupRects.Count + shrinkDups.Count + edgeDups.Count + winDups.Count,
                    ShrunkShared = shrinkDups.Count, ShrunkInto = winDups.Count,
                    MagnifiedShared = dupRects.Count(dr => tex[dr.pi].ax > pieces[dr.pi].w || tex[dr.pi].ay > pieces[dr.pi].h),
                    ShiftedShared = shiftedShares,
                    RegionShared = dupRects.Where(dr => (dr.t & RegionShare) != 0).Sum(dr => dr.w / B),
                    DroppedShares = droppedShares,
                    Shrunk = Enumerable.Range(0, pieces.Count).Count(i => (long)tex[i].ax * tex[i].ay < (long)pieces[i].w * pieces[i].h),
                    Magnified = Enumerable.Range(0, pieces.Count).Count(i => (long)tex[i].ax * tex[i].ay > (long)pieces[i].w * pieces[i].h),
                    masks = rectMasks.Any(m => m != 0) ? rectMasks : null,
                    variantCount = work.Length,
                    gridX = gx, gridY = gy,
                    PackFill = (float)(area / Math.Max(1.0, (double)aw * Math.Max(1, atlasH))),
                };
                lay.MadeWith = p;
                lay.Init();
                return lay;
            }

            /// <summary>区間の並び (rects。Stride ごと) から作る (外部の並べ方用)。</summary>
            public static DiceLayout FromRects(int block, int atlasWidth, int atlasHeight, int workWidth, int workHeight, int[] rects, int[] masks, int variantCount,
                int gridX = 0, int gridY = 0)
            {
                var d = new DiceLayout
                {
                    block = block, atlasWidth = atlasWidth, atlasHeight = atlasHeight, workWidth = workWidth, workHeight = workHeight, rects = rects,
                    masks = masks, variantCount = variantCount, gridX = gridX, gridY = gridY,
                };
                d.Reused = Enumerable.Range(0, d.Count).Count(r => (d.rects[r * Stride + 6] & ReuseFlag) != 0);
                d.Shrunk = Enumerable.Range(0, d.Count).Count(r => (d.rects[r * Stride + 6] & ReuseFlag) == 0 && AreaRatio(d.rects, r) < 1);
                d.Magnified = Enumerable.Range(0, d.Count).Count(r => (d.rects[r * Stride + 6] & ReuseFlag) == 0 && AreaRatio(d.rects, r) > 1);
                long used = 0;
                for (int r = 0; r < d.Count; r++)
                    if ((d.rects[r * Stride + 6] & ReuseFlag) == 0)
                        used += (long)CellSize(TexW(d.rects[r * Stride + 6], d.rects[r * Stride + 2]), 1) * CellSize(TexH(d.rects[r * Stride + 6], d.rects[r * Stride + 3]), 1);
                d.PackFill = (float)(used / Math.Max(1.0, (double)atlasWidth * atlasHeight));
                d.Init();
                return d;
            }

            public static DiceLayout FromData(SvcSetData data)
            {
                if (data == null || !data.IsDiced) return null;
                var d = new DiceLayout
                {
                    block = data.diceBlock, atlasWidth = data.indexWidth, atlasHeight = data.indexHeight,
                    workWidth = data.report.indexRect.width, workHeight = data.report.indexRect.height, rects = data.diceRects,
                    masks = data.diceMasks, variantCount = data.VariantCount,
                };
                d.Reused = Enumerable.Range(0, d.Count).Count(r => (d.rects[r * Stride + 6] & ReuseFlag) != 0);
                d.Shrunk = Enumerable.Range(0, d.Count).Count(r => AreaRatio(d.rects, r) < 1);
                d.Magnified = Enumerable.Range(0, d.Count).Count(r => AreaRatio(d.rects, r) > 1);
                d.Init();
                return d;
            }

            void Init()
            {
                _map = new int[workWidth * workHeight];
                _rectOf = new int[workWidth * workHeight];
                for (int i = 0; i < _rectOf.Length; i++) _rectOf[i] = -1;
                _back = new int[atlasWidth * atlasHeight];
                for (int i = 0; i < _map.Length; i++) _map[i] = -1;
                for (int i = 0; i < _back.Length; i++) _back[i] = -1;
                for (int r = 0; r < Count; r++)
                {
                    int o = r * Stride;
                    int x0 = rects[o], y0 = rects[o + 1], w = rects[o + 2], h = rects[o + 3];
                    int ax = rects[o + 4], ay = rects[o + 5], t = rects[o + 6] & 7;
                    int tw = TexW(rects[o + 6], w), th = TexH(rects[o + 6], h);
                    int mask = MaskOf(r);
                    // 1 つの色違い専用のブロックは、その色違いの表に入れる (共通の表はその色違い以外が使う)
                    int only = mask != 0 && (mask & (mask - 1)) == 0 ? (int)Math.Round(Math.Log(mask, 2)) : -1;
                    int[] map = _map, rof = _rectOf;
                    if (only >= 0)
                    {
                        _altMap ??= new int[Math.Max(variantCount, only + 1)][];
                        _altRect ??= new int[_altMap.Length][];
                        if (_altMap[only] == null)
                        {
                            _altMap[only] = Enumerable.Repeat(-1, workWidth * workHeight).ToArray();
                            _altRect[only] = Enumerable.Repeat(-1, workWidth * workHeight).ToArray();
                        }

                        map = _altMap[only];
                        rof = _altRect[only];
                    }

                    for (int y = 0; y < h; y++)
                        for (int x = 0; x < w; x++)
                        {
                            // 画素の中心が入るテクセル
                            int px0 = x, py0 = y;
                            if (t != 0) Xf(t, w, h, x, y, out px0, out py0);
                            int sx = tw == w ? px0 : (int)((px0 + 0.5) * tw / w), sy = th == h ? py0 : (int)((py0 + 0.5) * th / h);
                            map[(y0 + y) * workWidth + x0 + x] = (ay + sy) * atlasWidth + ax + sx;
                            rof[(y0 + y) * workWidth + x0 + x] = r;
                        }

                    if ((rects[o + 6] & ReuseFlag) != 0) continue; // 共有: アトラスの場所は元のブロックのもの
                    // のりしろも含めて、どの区間のものか
                    int ph = PadHalf;
                    for (int y = -ph; y < th + ph; y++)
                        for (int x = -ph; x < tw + ph; x++)
                        {
                            int px = ax + x, py = ay + y;
                            if (px < 0 || py < 0 || px >= atlasWidth || py >= atlasHeight) continue;
                            _back[py * atlasWidth + px] = r;
                        }
                }
            }

            int[][] _altMap, _altRect; // 色違いごとのブロック: 色違い k 専用の表 (null = なし)

            /// <summary>作業用の画像の画素を描く区間 (-1 = 描かない)。variant を指定すると、その色違い専用のブロックがあればそちら。</summary>
            public int RectOf(int x, int y, int variant = 0)
            {
                int i = y * workWidth + x;
                return _altRect != null && variant >= 0 && variant < _altRect.Length && _altRect[variant] != null && _altRect[variant][i] >= 0
                    ? _altRect[variant][i] : _rectOf[i];
            }

            /// <summary>作業用の画像の画素 → アトラスの画素 (-1 = 描かない)。variant を指定すると、その色違い専用のブロックがあればそちら。</summary>
            public int WorkToAtlas(int x, int y, int variant = 0)
            {
                int i = y * workWidth + x;
                if (_altMap != null && variant >= 0 && variant < _altMap.Length && _altMap[variant] != null && _altMap[variant][i] >= 0) return _altMap[variant][i];
                return _map[i];
            }

            /// <summary>作業用の画像の画素の中心が、色違い variant ではアトラスのどこ (連続座標) に来るか。描かないなら false。</summary>
            public bool WorkToAtlasPos(int x, int y, out Vector2 pos, int variant = 0)
            {
                int i = y * workWidth + x;
                int r = _altRect != null && variant >= 0 && variant < _altRect.Length && _altRect[variant] != null && _altRect[variant][i] >= 0
                    ? _altRect[variant][i] : _rectOf[i];
                pos = r < 0 ? default : AtlasPoint(rects, r, x + 0.5f, y + 0.5f);
                return r >= 0;
            }

            /// <summary>
            /// 線対称の許容度で共有したブロックの画素なら、共有元 (描かれる色を持つ画素) の作業用の画像の座標。そうでなければ false。
            /// 画質はこの画素の代わりに共有元の画素で測る (共有元の画質を流用する)。
            /// </summary>
            public bool RegionSourceOf(int x, int y, int variant, out int sx, out int sy)
            {
                sx = sy = -1;
                int r = RectOf(x, y, variant);
                if (r < 0 || (rects[r * Stride + 6] & RegionFlag) == 0) return false;
                int t = WorkToAtlas(x, y, variant);
                if (t < 0) return false;
                AtlasToWork(t % atlasWidth, t / atlasWidth, out sx, out sy);
                return sx >= 0 && sy >= 0 && sx < workWidth && sy < workHeight;
            }

            /// <summary>アトラスの画素 → 作業用の画像の座標 (のりしろはとなりの画素。使わない場所は遠くの座標)。</summary>
            public void AtlasToWork(int ax, int ay, out int x, out int y)
            {
                int r = _back[ay * atlasWidth + ax];
                if (r < 0)
                {
                    x = y = -1000000;
                    return;
                }

                // のりしろが作業用の画像の外に出るときは端の画素にする (詰めないときのテクスチャの Clamp と同じ。
                // 線対称の対称線の側では、これがちょうど反転側の画素になる)
                int o = r * Stride;
                int dx = ax - rects[o + 4], dy = ay - rects[o + 5];
                int rw = rects[o + 2], rh = rects[o + 3], tw = TexW(rects[o + 6], rw), th = TexH(rects[o + 6], rh);
                // 大きさを変えた区間は、テクセルの中心にある画素 (のりしろはとなりの画素)
                if (tw != rw) dx = dx < 0 ? -1 : dx >= tw ? rw : (int)((dx + 0.5) * rw / tw);
                if (th != rh) dy = dy < 0 ? -1 : dy >= th ? rh : (int)((dy + 0.5) * rh / th);

                x = Math.Min(Math.Max(rects[o] + dx, 0), workWidth - 1);
                y = Math.Min(Math.Max(rects[o + 1] + dy, 0), workHeight - 1);
            }

            /// <summary>
            /// 作業用の画像 (色違いごと) をアトラスに並べる。大きさを変えた区間は、シェーダーと同じバイリニアで描いたときに
            /// 画素の中心が元に近くなるテクセル (最小二乗) にする。seamBlend &gt; 0 なら、解像度が違う区間の境目で高い解像度の側を
            /// となりの解像度に合わせてなめらかにぼかす (0〜1。ぼかす幅 = seamBlend × ブロックの大きさ)。
            /// </summary>
            /// <summary>
            /// 共有したブロックとのつなぎ目をなじませる: 共有したブロックは元の絵の代わりに共有元の絵で描かれるので、
            /// となりの共有しないブロックとの境で色がずれることがある。共有したブロックの「描かれる色 − 元の色」を
            /// ぼかして (幅 約 8 画素)、共有しないブロックの色に足す (境で約半分、離れるほど 0)。不透明度は変えない。
            /// </summary>
            /// <summary>
            /// 共有したブロックとのつなぎ目を、面に沿ってなじませる (共有の目的「自然な見た目」): 共有したブロックの「描かれる色 − 元の色」を、
            /// 共有しないとなりのブロックへ 1 画素ずつ伝えて足す。伝えるのは色の近い画素どうしの間だけ (となりとの差が大きいほど弱く)
            /// なので、線・色の境目を越えて滲まない。radius 画素で 0 になるよう弱める。不透明度は変えない。
            /// </summary>
            public Color32[][] FeatherShareSeamsAlongSurfaces(Color32[][] work, int w, int h, int radius)
            {
                var res = new Color32[work.Length][];
                for (int k = 0; k < work.Length; k++)
                {
                    var src = work[k];
                    var delta = new float[w * h * 3];
                    var step = new int[w * h]; // 0 = 共有したブロック (伝える元)、1〜radius = 伝わった距離、-1 = まだ
                    bool any = false;
                    for (int q = 0; q < w * h; q++) step[q] = -1;
                    for (int y = 0; y < h; y++)
                        for (int x = 0; x < w; x++)
                        {
                            int r = RectOf(x, y, k);
                            if (r < 0 || (rects[r * Stride + 6] & ReuseFlag) == 0) continue;
                            int q = y * w + x;
                            step[q] = 0;
                            int t = WorkToAtlas(x, y, k);
                            if (t < 0) continue;
                            AtlasToWork(t % atlasWidth, t / atlasWidth, out int sx, out int sy);
                            if (sx < 0 || sy < 0 || sx >= w || sy >= h) continue;
                            var o = src[q];
                            var d = src[sy * w + sx];
                            if (o.a == 0 || d.a == 0) continue;
                            delta[q * 3] = d.r - o.r;
                            delta[q * 3 + 1] = d.g - o.g;
                            delta[q * 3 + 2] = d.b - o.b;
                            any = true;
                        }

                    if (!any)
                    {
                        res[k] = src;
                        continue;
                    }

                    // 色の近さ (0〜1): チャンネルの差の最大が 6 以下で 1、30 以上で 0
                    float Sim(Color32 a, Color32 b)
                    {
                        int m = Math.Max(Math.Abs(a.r - b.r), Math.Max(Math.Abs(a.g - b.g), Math.Abs(a.b - b.b)));
                        return Mathf.Clamp01((30f - m) / 24f);
                    }

                    var outK = (Color32[])src.Clone();
                    var frontier = new List<int>();
                    for (int q = 0; q < w * h; q++)
                        if (step[q] == 0) frontier.Add(q);
                    int[] nx4 = { 1, -1, 0, 0 }, ny4 = { 0, 0, 1, -1 };
                    for (int s = 1; s <= radius && frontier.Count > 0; s++)
                    {
                        var next = new HashSet<int>();
                        foreach (int q in frontier)
                        {
                            int x = q % w, y = q / w;
                            for (int n = 0; n < 4; n++)
                            {
                                int xx = x + nx4[n], yy = y + ny4[n];
                                if (xx < 0 || yy < 0 || xx >= w || yy >= h) continue;
                                int qq = yy * w + xx;
                                if (step[qq] < 0 && src[qq].a > 0) next.Add(qq);
                            }
                        }

                        var vals = new List<(int q, float r, float g, float b)>();
                        foreach (int qq in next)
                        {
                            int x = qq % w, y = qq / w;
                            float sw = 0, r = 0, g = 0, b = 0;
                            for (int n = 0; n < 4; n++)
                            {
                                int xx = x + nx4[n], yy = y + ny4[n];
                                if (xx < 0 || yy < 0 || xx >= w || yy >= h) continue;
                                int qn = yy * w + xx;
                                if (step[qn] < 0 || step[qn] >= s) continue;
                                float sim = Sim(src[qq], src[qn]);
                                sw += 1;
                                r += delta[qn * 3] * sim;
                                g += delta[qn * 3 + 1] * sim;
                                b += delta[qn * 3 + 2] * sim;
                            }

                            if (sw <= 0) continue;
                            vals.Add((qq, r / sw, g / sw, b / sw));
                        }

                        frontier.Clear();
                        float fall = 1f - s / (float)(radius + 1);
                        foreach (var (qq, r, g, b) in vals)
                        {
                            step[qq] = s;
                            delta[qq * 3] = r;
                            delta[qq * 3 + 1] = g;
                            delta[qq * 3 + 2] = b;
                            frontier.Add(qq);
                            float ar = r * fall, ag = g * fall, ab = b * fall;
                            if (Math.Abs(ar) + Math.Abs(ag) + Math.Abs(ab) < 0.5f) continue;
                            var c = outK[qq];
                            outK[qq] = new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(c.r + ar), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(c.g + ag), 0, 255),
                                (byte)Mathf.Clamp(Mathf.RoundToInt(c.b + ab), 0, 255), c.a);
                        }
                    }

                    res[k] = outK;
                }

                return res;
            }

            public Color32[][] FeatherShareSeams(Color32[][] work, int w, int h, int width = 8)
            {
                var res = new Color32[work.Length][];
                for (int k = 0; k < work.Length; k++)
                {
                    var src = work[k];
                    var delta = new float[w * h * 4];
                    var isDup = new bool[w * h];
                    bool any = false;
                    for (int y = 0; y < h; y++)
                        for (int x = 0; x < w; x++)
                        {
                            int r = RectOf(x, y, k);
                            if (r < 0 || (rects[r * Stride + 6] & ReuseFlag) == 0) continue;
                            int q = y * w + x;
                            isDup[q] = true;
                            int t = WorkToAtlas(x, y, k);
                            if (t < 0) continue;
                            AtlasToWork(t % atlasWidth, t / atlasWidth, out int sx, out int sy);
                            if (sx < 0 || sy < 0 || sx >= w || sy >= h) continue;
                            var o = src[q];
                            var d = src[sy * w + sx];
                            if (o.a == 0 || d.a == 0) continue;
                            delta[q * 4] = d.r - o.r;
                            delta[q * 4 + 1] = d.g - o.g;
                            delta[q * 4 + 2] = d.b - o.b;
                            any = true;
                        }

                    if (!any)
                    {
                        res[k] = src;
                        continue;
                    }

                    int br = Math.Max(1, (width + 1) / 2); // 2 回の箱ぼかしで、だいたい幅 width 画素
                    var blur = BoxBlur(BoxBlur(delta, w, h, br), w, h, br);
                    var outK = (Color32[])src.Clone();
                    for (int q = 0; q < w * h; q++)
                    {
                        if (isDup[q] || outK[q].a == 0) continue;
                        float dr = blur[q * 4], dg = blur[q * 4 + 1], db = blur[q * 4 + 2];
                        if (Math.Abs(dr) + Math.Abs(dg) + Math.Abs(db) < 0.5f) continue;
                        var c = outK[q];
                        outK[q] = new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(c.r + dr), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(c.g + dg), 0, 255),
                            (byte)Mathf.Clamp(Mathf.RoundToInt(c.b + db), 0, 255), c.a);
                    }

                    res[k] = outK;
                }

                return res;
            }

            public Color32[][] ToAtlas(Color32[][] work, int w, int h, float seamBlend = 0)
            {
                float[][] pm = null;
                bool anyResized = false;
                for (int r = 0; r < Count && !anyResized; r++) anyResized = Resized(rects[r * Stride + 6]) && (rects[r * Stride + 6] & ReuseFlag) == 0;
                if (anyResized) pm = Premultiplied(work, w, h);
                var src = work;
                if (anyResized && seamBlend > 0)
                {
                    var blended = BlendSeams(pm, w, h, seamBlend);
                    if (blended != null)
                    {
                        // 変わった画素だけ色にもどす (変わらない所は元の値のまま)
                        src = new Color32[work.Length][];
                        for (int k = 0; k < work.Length; k++)
                        {
                            src[k] = (Color32[])work[k].Clone();
                            var a = pm[k];
                            var b = blended[k];
                            for (int i = 0; i < w * h; i++)
                            {
                                int q = i * 4;
                                if (a[q] == b[q] && a[q + 1] == b[q + 1] && a[q + 2] == b[q + 2] && a[q + 3] == b[q + 3]) continue;
                                src[k][i] = FromPremultiplied(b, q);
                            }
                        }

                        pm = blended;
                    }
                }

                var res = new Color32[work.Length][];
                for (int k = 0; k < work.Length; k++)
                {
                    res[k] = new Color32[atlasWidth * atlasHeight];
                    for (int ay = 0; ay < atlasHeight; ay++)
                        for (int ax = 0; ax < atlasWidth; ax++)
                        {
                            AtlasToWork(ax, ay, out int x, out int y);
                            if (x < 0 || y < 0 || x >= w || y >= h) continue;
                            res[k][ay * atlasWidth + ax] = src[k][y * w + x];
                        }
                }

                // 大きさを変えた区間: 最小二乗のテクセル (のりしろも。CrossFitMax と同じ計算)
                if (!anyResized) return res;

                System.Threading.Tasks.Parallel.For(0, Count, r =>
                {
                    int o = r * Stride;
                    int tt = rects[o + 6];
                    if (!Resized(tt) || (tt & ReuseFlag) != 0) return;
                    int rw = rects[o + 2], rh = rects[o + 3];
                    int nx = TexW(tt, rw), ny = TexH(tt, rh);
                    var axX = FitAxis.Get(rw, nx);
                    var axY = FitAxis.Get(rh, ny);
                    int tw = nx + 2;
                    int mask = MaskOf(r);
                    float[][] texs;
                    // 拡大した区間 (縦・横とも 1 倍か 2 倍) は、エッジを保つ補間で作る
                    bool mag = nx >= rw && ny >= rh && (nx > rw || ny > rh);
                    bool mag2 = mag && (nx == 2 * rw || nx == rw) && (ny == 2 * rh || ny == rh);
                    if (mag && Detail != null)
                        texs = Detail.Texels(mask, InMask, rects[o], rects[o + 1], rw, rh, nx, ny, PointMagnify);
                    else if (mag2 && PointMagnify)
                        texs = EpxMagnifyTexels(pm, mask, w, h, rects[o], rects[o + 1], rw, rh, nx, ny);
                    else if (mag && PointMagnify)
                        texs = NearestMagnifyTexels(pm, mask, w, h, rects[o], rects[o + 1], rw, rh, nx, ny);
                    else if (mag && EdgeDirectedMagnify && rects[o] >= 0 && rects[o + 1] >= 0 && rects[o] + rw <= w && rects[o + 1] + rh <= h)
                        texs = EdgeMagnifyTexels(pm, mask, w, h, rects[o], rects[o + 1], rw, rh, nx, ny);
                    else
                    {
                        texs = new float[work.Length][];
                        for (int k = 0; k < work.Length; k++)
                            if (InMask(mask, k))
                                texs[k] = FitTexels(pm[k], w, h, rects[o], rects[o + 1], axX, axY);
                    }
                    for (int k = 0; k < work.Length; k++)
                    {
                        if (!InMask(mask, k)) continue;
                        var tex = texs[k];
                        for (int j = -1; j <= ny; j++)
                            for (int i = -1; i <= nx; i++)
                            {
                                int px = rects[o + 4] + i, py = rects[o + 5] + j;
                                if (px < 0 || py < 0 || px >= atlasWidth || py >= atlasHeight || _back[py * atlasWidth + px] != r) continue;
                                res[k][py * atlasWidth + px] = FromPremultiplied(tex, ((j + 1) * tw + i + 1) * 4);
                            }
                    }
                });

                return res;
            }

            /// <summary>縦横 (2r+1) の平均でぼかす (乗算済み RGBA。画像の外は透明 = 0)。</summary>
            internal static float[] BoxBlur(float[] src, int w, int h, int r)
            {
                var res = new float[src.Length];
                var tmp = new float[src.Length];
                float inv = 1f / (2 * r + 1);
                System.Threading.Tasks.Parallel.For(0, h, y =>
                {
                    for (int c = 0; c < 4; c++)
                    {
                        float acc = 0;
                        for (int x = -r; x <= r; x++)
                            if (x >= 0 && x < w) acc += src[(y * w + x) * 4 + c];
                        for (int x = 0; x < w; x++)
                        {
                            tmp[(y * w + x) * 4 + c] = acc * inv;
                            int xo = x - r, xi = x + r + 1;
                            if (xo >= 0) acc -= src[(y * w + xo) * 4 + c];
                            if (xi < w) acc += src[(y * w + xi) * 4 + c];
                        }
                    }
                });
                System.Threading.Tasks.Parallel.For(0, w, x =>
                {
                    for (int c = 0; c < 4; c++)
                    {
                        float acc = 0;
                        for (int y = -r; y <= r; y++)
                            if (y >= 0 && y < h) acc += tmp[(y * w + x) * 4 + c];
                        for (int y = 0; y < h; y++)
                        {
                            res[(y * w + x) * 4 + c] = acc * inv;
                            int yo = y - r, yi = y + r + 1;
                            if (yo >= 0) acc -= tmp[(yo * w + x) * 4 + c];
                            if (yi < h) acc += tmp[(yi * w + x) * 4 + c];
                        }
                    }
                });
                return res;
            }

            static Color32 FromPremultiplied(float[] f, int q)
            {
                float a = f[q + 3];
                if (a <= 0) return default;
                return new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(f[q] / a * 255f), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(f[q + 1] / a * 255f), 0, 255),
                    (byte)Mathf.Clamp(Mathf.RoundToInt(f[q + 2] / a * 255f), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(a * 255f), 0, 255));
            }

            /// <summary>区間 r の解像度 (横, 縦。テクセル / 画素。共有は元の区間と同じ 1)。</summary>
            (double x, double y) DensityOf(int r)
            {
                int o = r * Stride;
                return ((double)TexW(rects[o + 6], rects[o + 2]) / rects[o + 2], (double)TexH(rects[o + 6], rects[o + 3]) / rects[o + 3]);
            }

            /// <summary>
            /// 解像度が違う区間の境目をなめらかにつなぐ: 境目から strength × ブロックの大きさ (ただし、となりのテクセル 1 つ分の幅まで) の所までの、
            /// 解像度が高い側の画素の色を、となりの区間のテクセルの幅 (境目からの距離の 2 倍 + 1 まで) の平均 (ぼかし) に近づける
            /// (境目で 1、離れるほど 0 へ。不透明度は変えない)。
            /// 共有の元・共有するブロックは変えない (同じ絵を別の場所でも使うため)。変える所が無ければ null。
            /// </summary>
            float[][] BlendSeams(float[][] pm, int w, int h, float strength)
            {
                int L = Math.Max(1, (int)Math.Round(strength * block));
                // 共有の元 (共有するブロックがアトラスで指す区間)
                var source = new bool[Count];
                for (int r = 0; r < Count; r++)
                {
                    int o = r * Stride;
                    if ((rects[o + 6] & ReuseFlag) == 0) continue;
                    int s = _back[rects[o + 5] * atlasWidth + rects[o + 4]];
                    if (s >= 0) source[s] = true;
                }

                // 画素ごと: ぼかしの大きさ (横, 縦の画素数) と重み。重みが大きい境目を使う
                var weight = new float[w * h];
                var kx = new int[w * h];
                var ky = new int[w * h];
                bool any = false;
                for (int r = 0; r < Count; r++)
                {
                    int o = r * Stride;
                    if ((rects[o + 6] & ReuseFlag) != 0 || source[r] || MaskOf(r) != 0) continue;
                    int x0 = rects[o], y0 = rects[o + 1], rw = rects[o + 2], rh = rects[o + 3];
                    var (dx, dy) = DensityOf(r);
                    // となりの画素 (区間の外側) の区間の解像度が自分より低ければ、そのテクセルの幅でぼかす
                    void Side(int nxp, int nyp, int dist, int x, int y)
                    {
                        if (nxp < 0 || nyp < 0 || nxp >= w || nyp >= h || dist >= L) return;
                        int nr = _rectOf[nyp * workWidth + nxp];
                        if (nr < 0) return;
                        var (ex, ey) = (rects[nr * Stride + 6] & ReuseFlag) != 0 ? (1.0, 1.0) : DensityOf(nr);
                        int bx = ex < Math.Min(1, dx) - 1e-6 ? (int)Math.Round(1 / ex) : 1;
                        int by = ey < Math.Min(1, dy) - 1e-6 ? (int)Math.Round(1 / ey) : 1;
                        if (bx <= 1 && by <= 1) return;
                        // なじませるのは、となりのテクセル 1 つ分の幅まで (強く縮小した区間のとなりで、ブロック全体を大きくぼかして、
                        // 拡大記録した細部まで滲ませていた)。ぼかしの幅も、境目からの距離の 2 倍 + 1 まで
                        int lr = Math.Min(L, Math.Max(bx, by));
                        if (dist >= lr) return;
                        int cap = 2 * (lr - dist) + 1;
                        bx = Math.Min(bx, cap);
                        by = Math.Min(by, cap);
                        if (bx <= 1 && by <= 1) return;
                        float wt = 1f - dist / (float)lr;
                        int i = y * w + x;
                        if (wt <= weight[i]) return;
                        weight[i] = wt;
                        kx[i] = bx;
                        ky[i] = by;
                        any = true;
                    }

                    for (int y = y0; y < y0 + rh; y++)
                        for (int x = x0; x < x0 + rw; x++)
                        {
                            if (_rectOf[y * workWidth + x] != r) continue;
                            int dl = x - x0, dr = x0 + rw - 1 - x, db = y - y0, dt = y0 + rh - 1 - y;
                            if (Math.Min(Math.Min(dl, dr), Math.Min(db, dt)) >= L) continue;
                            Side(x0 - 1, y, dl, x, y);
                            Side(x0 + rw, y, dr, x, y);
                            Side(x, y0 - 1, db, x, y);
                            Side(x, y0 + rh, dt, x, y);
                        }
                }

                if (!any) return null;
                // ぼかしの大きさごとに、全体をぼかした画像 (端は端の画素) を作って混ぜる
                var res = pm.Select(f => (float[])f.Clone()).ToArray();
                var kinds = new HashSet<(int, int)>();
                for (int i = 0; i < w * h; i++)
                    if (weight[i] > 0)
                        kinds.Add((kx[i], ky[i]));
                foreach (var (bx, by) in kinds)
                {
                    System.Threading.Tasks.Parallel.For(0, pm.Length, k =>
                    {
                        var blur = BoxBlur(pm[k], w, h, bx, by);
                        var dst = res[k];
                        for (int i = 0; i < w * h; i++)
                        {
                            if (weight[i] <= 0 || kx[i] != bx || ky[i] != by) continue;
                            // 不透明度は変えず (輪郭をぼかさない・透明な所に色を出さない)、色だけをぼかした色に近づける
                            float a = pm[k][i * 4 + 3], ba = blur[i * 4 + 3];
                            if (a <= 0 || ba <= 0) continue;
                            float wt = weight[i];
                            for (int c = 0; c < 3; c++)
                            {
                                float col = pm[k][i * 4 + c] / a, bc = Mathf.Clamp01(blur[i * 4 + c] / ba);
                                dst[i * 4 + c] = (col + (bc - col) * wt) * a;
                            }
                        }
                    });
                }

                return res;
            }

            /// <summary>乗算済み RGBA を、横 bx・縦 by 画素の範囲の平均にする (偶数なら両端は半分の重み。画像の外は端の画素)。</summary>
            static float[] BoxBlur(float[] f, int w, int h, int bx, int by)
            {
                float[] Pass(float[] src, int n, int count, int stride, int lineStride, int size)
                {
                    var dst = new float[src.Length];
                    if (size <= 1)
                    {
                        Array.Copy(src, dst, src.Length);
                        return dst;
                    }

                    int rad = size / 2;
                    bool even = size % 2 == 0;
                    var pre = new double[n + 2 * rad + 2];
                    for (int line = 0; line < count; line++)
                        for (int c = 0; c < 4; c++)
                        {
                            float V(int j) => src[(line * lineStride + Math.Min(Math.Max(j, 0), n - 1) * stride) * 4 + c];
                            // pre[t] = 値 (j = t − rad − 1 まで) の和
                            pre[0] = 0;
                            for (int t2 = 1; t2 < pre.Length; t2++) pre[t2] = pre[t2 - 1] + V(t2 - rad - 1);
                            for (int i = 0; i < n; i++)
                            {
                                double sum = pre[i + 2 * rad + 1] - pre[i];
                                if (even) sum -= 0.5 * (V(i - rad) + V(i + rad));
                                dst[(line * lineStride + i * stride) * 4 + c] = (float)(sum / size);
                            }
                        }

                    return dst;
                }

                var t = Pass(f, w, h, 1, w, bx);
                return Pass(t, h, w, w, 1, by);
            }

            /// <summary>色違いごとの乗算済み RGBA (0〜1、画素 × 4)。</summary>
            public static float[][] Premultiplied(Color32[][] work, int w, int h)
            {
                var res = new float[work.Length][];
                for (int k = 0; k < work.Length; k++)
                {
                    var f = res[k] = new float[w * h * 4];
                    var px = work[k];
                    for (int i = 0; i < w * h; i++)
                    {
                        float a = px[i].a / 255f;
                        f[i * 4] = px[i].r / 255f * a;
                        f[i * 4 + 1] = px[i].g / 255f * a;
                        f[i * 4 + 2] = px[i].b / 255f * a;
                        f[i * 4 + 3] = a;
                    }
                }

                return res;
            }

            /// <summary>最小二乗の正則化の強さ (テクセルを受け持つ画素の平均に寄せる。のりしろなど画素の中心に効かないテクセルが決まる)。</summary>
            const double FitLambda = 0.02;

            /// <summary>
            /// 1 軸: 画素 n をテクセル m (と両側ののりしろ 1 つずつ。添え字 = テクセル + 1) で表すときの、画素 p の中心の
            /// バイリニアの重み (テクセル j0[p] に 1 − f[p]、j0[p] + 1 に f[p]) と、(WᵀW + λI) の三重対角の解き方 (Thomas)。
            /// </summary>
            sealed class FitAxis
            {
                public int n, m;
                public int[] j0;
                public float[] f;
                public int[] lo, hi; // テクセル j (添え字 j + 1) が受け持つ画素の範囲 [lo, hi) (区間の左端から。外は画像の端まで伸ばす)
                double[] sub, cp, den;

                static readonly System.Collections.Concurrent.ConcurrentDictionary<(int, int), FitAxis> Cache = new System.Collections.Concurrent.ConcurrentDictionary<(int, int), FitAxis>();
                public static FitAxis Get(int n, int m) => Cache.Count > 4096 ? new FitAxis(n, m) : Cache.GetOrAdd((n, m), key => new FitAxis(key.Item1, key.Item2));

                FitAxis(int n, int m)
                {
                    this.n = n;
                    this.m = m;
                    int N = m + 2;
                    j0 = new int[n];
                    f = new float[n];
                    var diag = new double[N];
                    var off = new double[N];
                    double r = (double)m / n;
                    for (int p = 0; p < n; p++)
                    {
                        double a = (p + 0.5) * r - 0.5;
                        int j = (int)Math.Floor(a + 1e-9);
                        double fr = Math.Max(0, a - j);
                        j0[p] = j;
                        f[p] = (float)fr;
                        diag[j + 1] += (1 - fr) * (1 - fr);
                        diag[j + 2] += fr * fr;
                        off[j + 1] += (1 - fr) * fr;
                    }

                    sub = new double[N];
                    cp = new double[N];
                    den = new double[N];
                    for (int k = 0; k < N; k++)
                    {
                        double b = diag[k] + FitLambda;
                        sub[k] = k > 0 ? off[k - 1] : 0;
                        den[k] = k > 0 ? b - sub[k] * cp[k - 1] : b;
                        cp[k] = k < N - 1 ? off[k] / den[k] : 0;
                    }

                    lo = new int[N];
                    hi = new int[N];
                    double s = (double)n / m;
                    for (int k = 0; k < N; k++)
                    {
                        int j = k - 1;
                        lo[k] = (int)Math.Floor(j * s + 1e-6);
                        hi[k] = Math.Max(lo[k] + 1, (int)Math.Ceiling((j + 1) * s - 1e-6));
                    }
                }

                /// <summary>rhs (長さ m + 2) を解く (上書き)。</summary>
                public void Solve(double[] d)
                {
                    int N = m + 2;
                    d[0] /= den[0];
                    for (int k = 1; k < N; k++) d[k] = (d[k] - sub[k] * d[k - 1]) / den[k];
                    for (int k = N - 2; k >= 0; k--) d[k] -= cp[k] * d[k + 1];
                }
            }

            /// <summary>
            /// 範囲 (x0, y0) の画素 ax.n × ay.n を、テクセル ax.m × ay.m と周り 1 つ (乗算済み RGBA。テクセル (i, j) =
            /// [((j + 1) * (m + 2) + i + 1) * 4]) で表す。横、縦の順に、バイリニアで画素の中心が元に近くなる最小二乗で求める。
            /// </summary>
            static float[] FitTexels(float[] f, int w, int h, int x0, int y0, FitAxis axX, FitAxis axY)
            {
                int cw = axX.n, ch = axY.n, NX = axX.m + 2, NY = axY.m + 2;
                int Cx(int x) => Math.Min(Math.Max(x0 + x, 0), w - 1);
                int Cy(int y) => Math.Min(Math.Max(y0 + y, 0), h - 1);
                // 横: 行ごと
                var rowT = new double[ch * NX * 4];
                var d = new double[NX];
                for (int y = 0; y < ch; y++)
                {
                    int row = Cy(y) * w;
                    for (int c = 0; c < 4; c++)
                    {
                        for (int k = 0; k < NX; k++)
                        {
                            double sum = 0;
                            for (int x = axX.lo[k]; x < axX.hi[k]; x++) sum += f[(row + Cx(x)) * 4 + c];
                            d[k] = FitLambda * sum / (axX.hi[k] - axX.lo[k]);
                        }

                        for (int x = 0; x < cw; x++)
                        {
                            double v = f[(row + x0 + x) * 4 + c];
                            int k = axX.j0[x] + 1;
                            d[k] += (1 - axX.f[x]) * v;
                            d[k + 1] += axX.f[x] * v;
                        }

                        axX.Solve(d);
                        for (int k = 0; k < NX; k++) rowT[(y * NX + k) * 4 + c] = d[k];
                    }
                }

                // 縦: テクセルの列ごと (前提はテクセルが受け持つ範囲の画素の平均)
                var tex = new float[NX * NY * 4];
                var e = new double[NY];
                for (int k = 0; k < NX; k++)
                    for (int c = 0; c < 4; c++)
                    {
                        for (int l = 0; l < NY; l++)
                        {
                            double sum = 0;
                            int cnt = 0;
                            for (int y = axY.lo[l]; y < axY.hi[l]; y++)
                            {
                                int row = Cy(y) * w;
                                for (int x = axX.lo[k]; x < axX.hi[k]; x++)
                                {
                                    sum += f[(row + Cx(x)) * 4 + c];
                                    cnt++;
                                }
                            }

                            e[l] = FitLambda * sum / cnt;
                        }

                        for (int y = 0; y < ch; y++)
                        {
                            double v = rowT[(y * NX + k) * 4 + c];
                            int l = axY.j0[y] + 1;
                            e[l] += (1 - axY.f[y]) * v;
                            e[l + 1] += axY.f[y] * v;
                        }

                        axY.Solve(e);
                        for (int l = 0; l < NY; l++) tex[(l * NX + k) * 4 + c] = (float)e[l];
                    }

                // 乗算済みとして正しい値に (0 ≤ RGB ≤ A ≤ 1)
                for (int q = 0; q < tex.Length; q += 4)
                {
                    float a = Mathf.Clamp01(tex[q + 3]);
                    tex[q + 3] = a;
                    for (int c = 0; c < 3; c++) tex[q + c] = Mathf.Clamp(tex[q + c], 0, a);
                }

                return tex;
            }

            /// <summary>
            /// 拡大記録の区間のテクセルを、エッジを保つ補間 (DCCI: Directional Cubic Convolution Interpolation、Zhou ほか 2012) で作る。
            /// 1. 元の画素の間 (斜めの中点) を、45°・135° の向きの差の和を比べ、なめらかな向き (差が小さい向き) に沿った 3 次補間で埋める
            ///    (はっきりしない所は両方の向きを差の 5 乗の逆数で重み付け)
            /// 2. 残り (縦・横の中点) を、同じように縦・横で埋める
            /// 3. テクセル (画素の ±1/4 の位置) を、この 2 倍の絵の中点の平均で作る
            /// 4. 戻し補正: 画素の中心 (テクセル 2 × 2 の角) にバイリニアで描いた色が元の画素とちょうど同じになるよう、画素ごとの差を
            ///    そのテクセルに足す (等倍の見た目は今までと同じで、拡大して見たときに輪郭が階段にならずなめらかになる)
            /// 向きの判定は全部の色違いのまとめ (どのチャンネルの差も足す) で 1 つに決め、全部の色違いで同じ重みを使う
            /// (色違いどうしで同じインデックスに合うように)。補間の行き過ぎは、まわりの元の画素の範囲に収める。
            /// 片方の向きだけ拡大する区間は、その向きだけ 2 倍の絵の値を使う。戻り値は FitTexels と同じ並び (周り 1 つ込み)。
            /// </summary>
            /// <summary>
            /// 拡大記録の区間のテクセルを EPX (Scale2x) 式で作る (補間しない「ポイント」で描くとき)。各画素を 2 × 2 のテクセルに複製し、
            /// 斜めの輪郭の所だけ、角のテクセルをとなりの色にする (角をはさむ 2 つのとなりが同じ色で、その反対側のとなりとは違うとき)。
            /// 等倍で描くとほぼ元の色のまま、拡大して描くと斜めの輪郭の階段が半分の細かさになる。色が同じかは全部の色違いで見る
            /// (色違いどうしで同じインデックスに合うように)。片方の向きだけ拡大する区間は複製だけ。戻り値は FitTexels と同じ並び (周り 1 つ込み)。
            /// </summary>
            static float[][] EpxMagnifyTexels(float[][] pm, int mask, int w, int h, int x0, int y0, int rw, int rh, int nx, int ny)
            {
                int K = pm.Length, TW = nx + 2, TH = ny + 2;
                bool magX = nx == 2 * rw, magY = ny == 2 * rh;
                var ks = Enumerable.Range(0, K).Where(k => InMask(mask, k)).ToArray();
                int Q(int x, int y) => (Math.Min(Math.Max(y, 0), h - 1) * w + Math.Min(Math.Max(x, 0), w - 1)) * 4;
                const float EqTol = 6f / 255f;
                bool Eq(int qa, int qb)
                {
                    foreach (int k in ks)
                        for (int c = 0; c < 4; c++)
                            if (Math.Abs(pm[k][qa + c] - pm[k][qb + c]) > EqTol) return false;
                    return true;
                }

                var res = new float[K][];
                foreach (int k in ks) res[k] = new float[TW * TH * 4];
                for (int v = -1; v <= ny; v++)
                    for (int u = -1; u <= nx; u++)
                    {
                        int px = magX ? (int)Math.Floor(u / 2.0) : u, py = magY ? (int)Math.Floor(v / 2.0) : v;
                        int x = x0 + px, y = y0 + py;
                        int src = Q(x, y);
                        if (magX && magY)
                        {
                            int sx = u - 2 * px, sy = v - 2 * py; // 0 / 1: 角の向き
                            int hN = Q(sx == 0 ? x - 1 : x + 1, y), vN = Q(x, sy == 0 ? y - 1 : y + 1);
                            int hO = Q(sx == 0 ? x + 1 : x - 1, y), vO = Q(x, sy == 0 ? y + 1 : y - 1);
                            if (Eq(hN, vN) && !Eq(hN, vO) && !Eq(vN, hO)) src = vN;
                        }

                        int o = ((v + 1) * TW + u + 1) * 4;
                        foreach (int k in ks)
                            for (int c = 0; c < 4; c++) res[k][o + c] = pm[k][src + c];
                    }

                return res;
            }

            /// <summary>1 倍・2 倍でない拡大の戻し補正の回数。</summary>
            internal static int FracMagnifyCorrect = 4;

            /// <summary>
            /// 最近傍で描く (Point) ときの、1 倍・2 倍でない拡大: テクセルの中心が乗る画素の色 (周り 1 つ込み)。
            /// 最近傍では画素の中心に一番近いテクセルが描かれ、それはその画素の上にあるので、元の絵がそのまま描かれる。
            /// </summary>
            static float[][] NearestMagnifyTexels(float[][] pm, int mask, int w, int h, int x0, int y0, int rw, int rh, int nx, int ny)
            {
                int TW = nx + 2, TH = ny + 2;
                var res = new float[pm.Length][];
                for (int k = 0; k < pm.Length; k++)
                {
                    if (!InMask(mask, k)) continue;
                    var f = pm[k];
                    var tex = res[k] = new float[TW * TH * 4];
                    for (int v = -1; v <= ny; v++)
                    {
                        int py = (int)Math.Floor((v + 0.5) * rh / ny);
                        int sy = Math.Min(Math.Max(y0 + py, 0), h - 1);
                        for (int u = -1; u <= nx; u++)
                        {
                            int px = (int)Math.Floor((u + 0.5) * rw / nx);
                            int sx = Math.Min(Math.Max(x0 + px, 0), w - 1);
                            Array.Copy(f, (sy * w + sx) * 4, tex, ((v + 1) * TW + u + 1) * 4, 4);
                        }
                    }
                }

                return res;
            }

            static float[][] EdgeMagnifyTexels(float[][] pm, int mask, int w, int h, int x0, int y0, int rw, int rh, int nx, int ny)
            {
                const int M = 4;
                int K = pm.Length, RW = rw + 2 * M, RH = rh + 2 * M, W2 = 2 * RW - 1, H2 = 2 * RH - 1;
                var ks = Enumerable.Range(0, K).Where(k => InMask(mask, k)).ToArray();
                // 2 倍の絵 (色違いごと、乗算済み RGBA)。[(Y * W2 + X) * 4]
                var I2 = new float[K][];
                foreach (int k in ks)
                {
                    var f = pm[k];
                    var g = I2[k] = new float[W2 * H2 * 4];
                    for (int j = 0; j < RH; j++)
                        for (int i = 0; i < RW; i++)
                        {
                            int sx = Math.Min(Math.Max(x0 - M + i, 0), w - 1), sy = Math.Min(Math.Max(y0 - M + j, 0), h - 1);
                            Array.Copy(f, (sy * w + sx) * 4, g, ((2 * j) * W2 + 2 * i) * 4, 4);
                        }
                }

                float Diff(int a, int b)
                {
                    float s0 = 0;
                    foreach (int k in ks)
                    {
                        var g = I2[k];
                        for (int c = 0; c < 4; c++) s0 += Math.Abs(g[a * 4 + c] - g[b * 4 + c]);
                    }

                    return s0;
                }

                int At(int X, int Y) => Y * W2 + X;
                // 2 つの向きの 3 次補間 (重み −1, 9, 9, −1 / 16) を、差の和で選ぶ・混ぜる。clamp は 4 つの近い元の画素の範囲
                void Fill(int X, int Y, (int, int)[] da, (int, int)[] db, double ga, double gb, (int, int)[] near)
                {
                    double wa, wb;
                    if ((1 + ga) * 1.15 < 1 + gb) { wa = 1; wb = 0; }
                    else if ((1 + gb) * 1.15 < 1 + ga) { wa = 0; wb = 1; }
                    else
                    {
                        wa = 1 / (1 + Math.Pow(ga, 5));
                        wb = 1 / (1 + Math.Pow(gb, 5));
                    }

                    double sw = wa + wb;
                    foreach (int k in ks)
                    {
                        var g = I2[k];
                        for (int c = 0; c < 4; c++)
                        {
                            double va = (-g[At(da[0].Item1, da[0].Item2) * 4 + c] + 9 * g[At(da[1].Item1, da[1].Item2) * 4 + c] + 9 * g[At(da[2].Item1, da[2].Item2) * 4 + c] - g[At(da[3].Item1, da[3].Item2) * 4 + c]) / 16;
                            double vb = (-g[At(db[0].Item1, db[0].Item2) * 4 + c] + 9 * g[At(db[1].Item1, db[1].Item2) * 4 + c] + 9 * g[At(db[2].Item1, db[2].Item2) * 4 + c] - g[At(db[3].Item1, db[3].Item2) * 4 + c]) / 16;
                            double v = (wa * va + wb * vb) / sw;
                            float lo = float.MaxValue, hi = float.MinValue;
                            foreach (var (nxp, nyp) in near)
                            {
                                float e = g[At(nxp, nyp) * 4 + c];
                                lo = Math.Min(lo, e);
                                hi = Math.Max(hi, e);
                            }

                            g[At(X, Y) * 4 + c] = (float)Math.Min(Math.Max(v, lo), hi);
                        }
                    }
                }

                // 1. 斜めの中点 (X, Y とも奇数)
                for (int Y = 1; Y < H2; Y += 2)
                    for (int X = 1; X < W2; X += 2)
                    {
                        var near = new[] { (X - 1, Y - 1), (X + 1, Y - 1), (X - 1, Y + 1), (X + 1, Y + 1) };
                        if (X < 3 || Y < 3 || X > W2 - 4 || Y > H2 - 4)
                        {
                            // 端は 4 つの平均
                            foreach (int k in ks)
                                for (int c = 0; c < 4; c++)
                                    I2[k][At(X, Y) * 4 + c] = near.Sum(t => I2[k][At(t.Item1, t.Item2) * 4 + c]) / 4;
                            continue;
                        }

                        double g1 = 0, g2 = 0; // g1: 右上がり (1, 1) の向きの差、g2: 右下がり (1, −1)
                        for (int b = -1; b <= 1; b++)
                            for (int a = -1; a <= 1; a++)
                            {
                                int px = X - 1 + 2 * a, py = Y - 1 + 2 * b;
                                g1 += Diff(At(px, py), At(px + 2, py + 2));
                                g2 += Diff(At(px + 2, py), At(px, py + 2));
                            }

                        Fill(X, Y,
                            new[] { (X - 3, Y - 3), (X - 1, Y - 1), (X + 1, Y + 1), (X + 3, Y + 3) },
                            new[] { (X + 3, Y - 3), (X + 1, Y - 1), (X - 1, Y + 1), (X - 3, Y + 3) }, g1, g2, near);
                    }

                // 2. 縦・横の中点 (X + Y が奇数)
                for (int Y = 0; Y < H2; Y++)
                    for (int X = (Y + 1) % 2; X < W2; X += 2)
                    {
                        var near = new[] { (X - 1, Y), (X + 1, Y), (X, Y - 1), (X, Y + 1) }
                            .Where(t => t.Item1 >= 0 && t.Item2 >= 0 && t.Item1 < W2 && t.Item2 < H2).ToArray();
                        if (X < 3 || Y < 3 || X > W2 - 4 || Y > H2 - 4)
                        {
                            foreach (int k in ks)
                                for (int c = 0; c < 4; c++)
                                    I2[k][At(X, Y) * 4 + c] = near.Sum(t => I2[k][At(t.Item1, t.Item2) * 4 + c]) / near.Length;
                            continue;
                        }

                        double gh = Diff(At(X - 3, Y), At(X - 1, Y)) + Diff(At(X - 1, Y), At(X + 1, Y)) + Diff(At(X + 1, Y), At(X + 3, Y)) +
                                    Diff(At(X - 2, Y - 1), At(X, Y - 1)) + Diff(At(X, Y - 1), At(X + 2, Y - 1)) +
                                    Diff(At(X - 2, Y + 1), At(X, Y + 1)) + Diff(At(X, Y + 1), At(X + 2, Y + 1));
                        double gv = Diff(At(X, Y - 3), At(X, Y - 1)) + Diff(At(X, Y - 1), At(X, Y + 1)) + Diff(At(X, Y + 1), At(X, Y + 3)) +
                                    Diff(At(X - 1, Y - 2), At(X - 1, Y)) + Diff(At(X - 1, Y), At(X - 1, Y + 2)) +
                                    Diff(At(X + 1, Y - 2), At(X + 1, Y)) + Diff(At(X + 1, Y), At(X + 1, Y + 2));
                        Fill(X, Y,
                            new[] { (X - 3, Y), (X - 1, Y), (X + 1, Y), (X + 3, Y) },
                            new[] { (X, Y - 3), (X, Y - 1), (X, Y + 1), (X, Y + 3) }, gh, gv, near);
                    }

                // 3. テクセル (周り 1 つ込み) = テクセルの中心の位置の 2 倍の絵 (バイリニア。2 倍なら 2 つの中点の平均、1 倍なら元の画素)。
                // 4. 戻し補正: シェーダーと同じバイリニアで描いた画素が元に合うよう、差をその画素が使うテクセルに分ける
                int TW = nx + 2, TH = ny + 2;
                double rx = (double)rw / nx, ry = (double)rh / ny;
                var res = new float[K][];
                foreach (int k in ks)
                {
                    var g = I2[k];
                    var tex = res[k] = new float[TW * TH * 4];
                    for (int v = -1; v <= ny; v++)
                    {
                        double Yf = Math.Min(Math.Max(2 * ((v + 0.5) * ry - 0.5 + M), 0), H2 - 1);
                        int Y0 = Math.Min((int)Yf, H2 - 2);
                        double fy = Yf - Y0;
                        for (int u = -1; u <= nx; u++)
                        {
                            double Xf = Math.Min(Math.Max(2 * ((u + 0.5) * rx - 0.5 + M), 0), W2 - 1);
                            int X0 = Math.Min((int)Xf, W2 - 2);
                            double fx = Xf - X0;
                            int o = ((v + 1) * TW + u + 1) * 4;
                            for (int c = 0; c < 4; c++)
                                tex[o + c] = (float)((1 - fy) * ((1 - fx) * g[At(X0, Y0) * 4 + c] + fx * g[At(X0 + 1, Y0) * 4 + c]) +
                                                     fy * ((1 - fx) * g[At(X0, Y0 + 1) * 4 + c] + fx * g[At(X0 + 1, Y0 + 1) * 4 + c]));
                        }
                    }

                    var f = pm[k];
                    // 画素 p の中心はテクセルの座標 (p + 0.5) × 倍率 − 0.5 (添え字は +1 ずれる)
                    void Taps(int p, double r, out int j, out double fr)
                    {
                        double a = (p + 0.5) * r - 0.5;
                        j = (int)Math.Floor(a + 1e-9);
                        fr = Math.Max(0, a - j);
                    }

                    var delta = new float[TW * TH * 4];
                    var norm = new float[TW * TH];
                    bool exact = (nx == 2 * rw || nx == rw) && (ny == 2 * rh || ny == rh);
                    for (int it = 0; it < (exact ? 1 : FracMagnifyCorrect); it++)
                    {
                        Array.Clear(delta, 0, delta.Length);
                        Array.Clear(norm, 0, norm.Length);
                        for (int y = 0; y < rh; y++)
                        {
                            Taps(y, (double)ny / rh, out int jy, out double fy);
                            for (int x = 0; x < rw; x++)
                            {
                                Taps(x, (double)nx / rw, out int jx, out double fx);
                                int t00 = (jy + 1) * TW + jx + 1;
                                int[] ts = { t00, t00 + 1, t00 + TW, t00 + TW + 1 };
                                double[] ws = { (1 - fx) * (1 - fy), fx * (1 - fy), (1 - fx) * fy, fx * fy };
                                int q = ((y0 + y) * w + x0 + x) * 4;
                                for (int c = 0; c < 4; c++)
                                {
                                    double r0 = 0;
                                    for (int i = 0; i < 4; i++) r0 += ws[i] * tex[ts[i] * 4 + c];
                                    double e = f[q + c] - r0;
                                    for (int i = 0; i < 4; i++) delta[ts[i] * 4 + c] += (float)(ws[i] * e);
                                }

                                for (int i = 0; i < 4; i++) norm[ts[i]] += (float)ws[i];
                            }
                        }

                        for (int t = 0; t < norm.Length; t++)
                            if (norm[t] > 1e-6f)
                                for (int c = 0; c < 4; c++) tex[t * 4 + c] += delta[t * 4 + c] / norm[t];
                    }

                    for (int q = 0; q < tex.Length; q += 4)
                    {
                        float a = Mathf.Clamp01(tex[q + 3]);
                        tex[q + 3] = a;
                        for (int c = 0; c < 3; c++) tex[q + c] = Mathf.Clamp(tex[q + c], 0, a);
                    }
                }

                return res;
            }

            // 見た目の色の差の基準 (CIE76 の ΔE*ab。不透明度で重み付けし、不透明度の差は 1 を ΔE 100 として足す)。
            // よく使われる目安: ≤ 1 見分けられない、1–2 よく見ると分かる、2–10 ひと目で分かる、11–49 反対より似ている、100 正反対。
            // 「誤差とは呼べない色の違い」= ひと目で分かる範囲を超える差、「全く違う色」= 似ているより反対に近い差
            internal const float DiffColorDeltaE = 10f;
            internal const float OppositeColorDeltaE = 50f;

            static float SrgbToLinear(float c) => c <= 0.04045f ? c / 12.92f : (float)Math.Pow((c + 0.055) / 1.055, 2.4);
            static float LabF(float t) => t > 216f / 24389f ? (float)Math.Pow(t, 1.0 / 3) : (24389f / 27f * t + 16f) / 116f;

            /// <summary>乗算しない sRGB (0..1) → CIE L*a*b* (D65)。</summary>
            internal static void ToLab(float r, float g, float b, out float L, out float A, out float Bv)
            {
                r = SrgbToLinear(Mathf.Clamp01(r));
                g = SrgbToLinear(Mathf.Clamp01(g));
                b = SrgbToLinear(Mathf.Clamp01(b));
                float x = (0.4124f * r + 0.3576f * g + 0.1805f * b) / 0.95047f;
                float y = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                float z = (0.0193f * r + 0.1192f * g + 0.9505f * b) / 1.08883f;
                float fx = LabF(x), fy = LabF(y), fz = LabF(z);
                L = 116 * fy - 16;
                A = 500 * (fx - fy);
                Bv = 200 * (fy - fz);
            }

            static readonly float[] LinLut = BuildLinLut();

            static float[] BuildLinLut()
            {
                var t = new float[4097];
                for (int i = 0; i <= 4096; i++) t[i] = SrgbToLinear(i / 4096f);
                return t;
            }

            static float LinFast(float c)
            {
                if (c <= 0) return 0;
                if (c >= 1) return 1;
                float x = c * 4096f;
                int i = (int)x;
                return LinLut[i] + (LinLut[i + 1] - LinLut[i]) * (x - i);
            }

            static float LabFFast(float t) => t > 216f / 24389f ? (float)Math.Cbrt(t) : (24389f / 27f * t + 16f) / 116f;

            /// <summary>ToLab の速い版 (表引き・立方根)。</summary>
            internal static void ToLabFast(float r, float g, float b, out float L, out float A, out float Bv)
            {
                r = LinFast(r);
                g = LinFast(g);
                b = LinFast(b);
                float fx = LabFFast((0.4124f * r + 0.3576f * g + 0.1805f * b) / 0.95047f);
                float fy = LabFFast(0.2126f * r + 0.7152f * g + 0.0722f * b);
                float fz = LabFFast((0.0193f * r + 0.1192f * g + 0.9505f * b) / 1.08883f);
                L = 116 * fy - 16;
                A = 500 * (fx - fy);
                Bv = 200 * (fy - fz);
            }

            /// <summary>
            /// 乗算済みの 2 画素の差: ΔE (CIE76) × 不透明度の平均 と、不透明度の差 × 100 を合わせた長さ (LabDiff2 の平方根)。
            /// どちらかが透明なら不透明度の差だけ。縮小記録の「許容色変化量」はこの値。
            /// </summary>
            internal static float PremulDE(float r1, float g1, float b1, float a1, float r2, float g2, float b2, float a2)
            {
                float da = (a1 - a2) * AlphaDE;
                if (a1 <= 1e-4f || a2 <= 1e-4f) return Math.Abs(da);
                ToLabFast(r1 / a1, g1 / a1, b1 / a1, out float l1, out float x1, out float y1);
                ToLabFast(r2 / a2, g2 / a2, b2 / a2, out float l2, out float x2, out float y2);
                float am = (a1 + a2) * 0.5f;
                float e2 = ((l1 - l2) * (l1 - l2) + (x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2)) * am * am;
                return (float)Math.Sqrt(e2 + da * da);
            }

            /// <summary>乗算済み RGBA の絵 → (L, a, b, 不透明度) (透明な画素は L = a = b = 0)。</summary>
            internal static float[] LabPremulImage(float[] f)
            {
                var d = new float[f.Length];
                for (int o = 0; o < f.Length; o += 4)
                {
                    float a = f[o + 3];
                    d[o + 3] = a;
                    if (a > 1e-4f) ToLabFast(f[o] / a, f[o + 1] / a, f[o + 2] / a, out d[o], out d[o + 1], out d[o + 2]);
                }

                return d;
            }

            /// <summary>LabPremulImage の 2 画素の PremulDE。</summary>
            internal static float LabDE(float[] l1, int o1, float[] l2, int o2)
            {
                float a1 = l1[o1 + 3], a2 = l2[o2 + 3], da = (a1 - a2) * AlphaDE;
                if (a1 <= 1e-4f || a2 <= 1e-4f) return Math.Abs(da);
                float am = (a1 + a2) * 0.5f, dl = l1[o1] - l2[o2], d1 = l1[o1 + 1] - l2[o2 + 1], d2 = l1[o1 + 2] - l2[o2 + 2];
                return (float)Math.Sqrt((dl * dl + d1 * d1 + d2 * d2) * am * am + da * da);
            }

            /// <summary>目立ち度の割り引き: まわりとの差 (ΔE) がこれだけあると、差が半分に見える。</summary>
            internal const float VisMaskDE = 25f;
            /// <summary>目立ち度: 1 画素の位置ずれ (となりの画素となら合う) の差を数える割合。</summary>
            internal const float VisShiftKeep = 0.3f;

            /// <summary>差 (ΔE) を、まわりとの差 con (輪郭・模様の強さ) で割り引いた目立ち度。</summary>
            internal static float Masked(float de, float con) => de / (1f + con / VisMaskDE);

            /// <summary>画素ごとの、上下左右のとなりとの差 (LabDE) の最大 (輪郭・模様の強さ)。lab は LabPremulImage・LabImage の形。</summary>
            /// <summary>不透明度の差 1 を何 ΔE とみなすか (色の差と合わせるとき)。</summary>
            internal static float AlphaDE = 100f;
            /// <summary>線対称の差のマップで、左右の線・輪郭の位置のずれを何画素まで許すか (手描きの左右は 1〜2 画素ずれていることが多い)。</summary>
            internal static int MirrorShiftR = 2;

            internal static float[] ContrastMap(float[] lab, int w, int h)
            {
                var c = new float[w * h];
                System.Threading.Tasks.Parallel.For(0, h, y =>
                {
                    for (int x = 0; x < w; x++)
                    {
                        int q = y * w + x, o = q * 4;
                        float m = 0;
                        if (x > 0) m = Math.Max(m, LabDE(lab, o, lab, o - 4));
                        if (x + 1 < w) m = Math.Max(m, LabDE(lab, o, lab, o + 4));
                        if (y > 0) m = Math.Max(m, LabDE(lab, o, lab, o - w * 4));
                        if (y + 1 < h) m = Math.Max(m, LabDE(lab, o, lab, o + w * 4));
                        c[q] = m;
                    }
                });
                return c;
            }

            /// <summary>
            /// 目立ち度: 画素 qT (本当の絵 labT) に、別の絵 labS の (sx, sy) の色が描かれるときの、見た目の差の目立ちやすさ (ΔE)。
            /// 色の差 (ΔE × 不透明度の平均。不透明度の差は × 100) のうち、1 画素の位置ずれで説明できる分 (元のまわり 3 × 3 で一番近い色との差を
            /// 超える分) は VisShiftKeep だけ数え、輪郭・模様の所 (まわりとの差 conT) では割り引く (Masked)。
            /// 色違いごとに本当の色で測るので、インデックスを共有しても色違いごとに見た目で判定できる。
            /// </summary>
            /// <summary>つなぎ目の目立ち度で、1 画素の位置ずれの分を数える割合 (中より多め: 境目での線の段差は目立つ)。</summary>
            internal const float SeamShiftKeep = 0.5f;
            /// <summary>つなぎ目の目立ち度の割り引き (中の 2 倍の差で半分。輪郭の所でも、中より割り引かない)。</summary>
            internal const float SeamMaskDE = 50f;

            /// <summary>
            /// つなぎ目 (ブロックの辺) の目立ち度: Visibility と同じ考え方で、1 画素の位置ずれの分は SeamShiftKeep だけ数え、
            /// 輪郭・模様の所の割り引きは中の半分 (SeamMaskDE)。線が境目で途切れる (元のまわりにも同じ色が無い) なら大きく残る。
            /// 前は割り引かない色の差で見ていたので、輪郭線のアンチエイリアスの僅かな違いでも共有されなかった。
            /// </summary>
            internal static float SeamVisibility(float[] labT, int qT, float[] labS, int w, int h, int sx, int sy, float conT)
            {
                int oT = qT * 4;
                float D(int x, int y)
                {
                    if (x < 0 || y < 0 || x >= w || y >= h) return labT[oT + 3] * AlphaDE;
                    return LabDE(labT, oT, labS, (y * w + x) * 4);
                }

                float d0 = D(sx, sy);
                if (d0 <= 0) return 0;
                float dmin = d0;
                for (int oy = -1; oy <= 1; oy++)
                    for (int ox = -1; ox <= 1; ox++)
                        if (ox != 0 || oy != 0)
                            dmin = Math.Min(dmin, D(sx + ox, sy + oy));
                return (dmin + SeamShiftKeep * (d0 - dmin)) / (1f + conT / SeamMaskDE);
            }

            internal static float Visibility(float[] labT, int qT, float[] labS, int w, int h, int sx, int sy, float conT, int shiftR = 1)
            {
                int oT = qT * 4;
                float D(int x, int y)
                {
                    if (x < 0 || y < 0 || x >= w || y >= h) return labT[oT + 3] * AlphaDE;
                    return LabDE(labT, oT, labS, (y * w + x) * 4);
                }

                float d0 = D(sx, sy);
                if (d0 <= 0) return 0;
                float dmin = d0;
                for (int oy = -shiftR; oy <= shiftR; oy++)
                    for (int ox = -shiftR; ox <= shiftR; ox++)
                        if (ox != 0 || oy != 0)
                            dmin = Math.Min(dmin, D(sx + ox, sy + oy));
                return Masked(dmin + VisShiftKeep * (d0 - dmin), conT);
            }

            /// <summary>乗算しない RGBA の絵 → (L, a, b, 不透明度)。</summary>
            static float[] LabImage(float[] straight)
            {
                var dst = new float[straight.Length];
                for (int o = 0; o < straight.Length; o += 4)
                {
                    ToLab(straight[o], straight[o + 1], straight[o + 2], out dst[o], out dst[o + 1], out dst[o + 2]);
                    dst[o + 3] = straight[o + 3];
                }

                return dst;
            }

            /// <summary>2 つの画素の ΔE (不透明度の平均で重み付け) と、不透明度の差 × 100 の 2 乗和。f が null なら透明。</summary>
            static float LabDiff2(float[] f1, int o1, float a1, float[] f2, int o2, float a2)
            {
                float am = (a1 + a2) * 0.5f, da = (a1 - a2) * AlphaDE;
                if (f1 == null || f2 == null) return da * da;
                float dl = f1[o1] - f2[o2], d1 = f1[o1 + 1] - f2[o2 + 1], d2 = f1[o1 + 2] - f2[o2 + 2];
                return (dl * dl + d1 * d1 + d2 * d2) * am * am + da * da;
            }

            /// <summary>テクセルから補間した乗算済みの色と、元の画素 (乗算済み) が全く違う色か (ΔE > OppositeColorDeltaE)。</summary>
            static bool OppositePremul(float[] r0, int a00, int a10, int a01, int a11, float fx, float fy, float[] f, int q)
            {
                var c = new float[4];
                for (int i = 0; i < 4; i++)
                    c[i] = Mathf.Clamp01((r0[a00 + i] * (1 - fx) + r0[a10 + i] * fx) * (1 - fy) + (r0[a01 + i] * (1 - fx) + r0[a11 + i] * fx) * fy);
                float a1 = c[3], a2 = f[q + 3];
                var l1 = new float[4];
                var l2 = new float[4];
                if (a1 > 0) ToLab(c[0] / a1, c[1] / a1, c[2] / a1, out l1[0], out l1[1], out l1[2]);
                if (a2 > 0) ToLab(f[q] / a2, f[q + 1] / a2, f[q + 2] / a2, out l2[0], out l2[1], out l2[2]);
                return LabDiff2(a1 > 0 ? l1 : null, 0, a1, a2 > 0 ? l2 : null, 0, a2) > OppositeColorDeltaE * OppositeColorDeltaE;
            }

            /// <summary>乗算済みの色 (RGBA) の累積和 ((w + 1) × (h + 1) × 4)。</summary>
            static double[] Sat(float[] f, int w, int h)
            {
                int W = w + 1;
                var s = new double[W * (h + 1) * 4];
                for (int y = 0; y < h; y++)
                    for (int c = 0; c < 4; c++)
                    {
                        double row = 0;
                        for (int x = 0; x < w; x++)
                        {
                            row += f[(y * w + x) * 4 + c];
                            s[((y + 1) * W + x + 1) * 4 + c] = s[(y * W + x + 1) * 4 + c] + row;
                        }
                    }

                return s;
            }

            static float SatMean(double[] s, int w, int c, int x, int y, int cw, int ch)
            {
                int W = w + 1;
                double v = s[((y + ch) * W + x + cw) * 4 + c] - s[(y * W + x + cw) * 4 + c] - s[((y + ch) * W + x) * 4 + c] + s[(y * W + x) * 4 + c];
                return (float)(v / Math.Max(1, cw * ch));
            }

            /// <summary>
            /// 画像の窓 (sx, sy, nx × ny。まわり 1 画素も使う) をテクセルとして、範囲 (dx, dy, cw, ch) にバイリニアで引き伸ばして描いたとき
            /// (縮小した区間と同じ描き方) の、元の画素との差の最大 (どの色違いでも。ΔE と不透明度の差)。maxLimit を超えたら打ち切る。
            /// </summary>
            static float WindowFitMax(float[][] pm, int w, int sx, int sy, int nx, int ny, int dx, int dy, int cw, int ch, float maxLimit, bool point = false)
            {
                var axX = FitAxis.Get(cw, nx);
                var axY = FitAxis.Get(ch, ny);
                float maxErr = 0;
                var rc = new float[4];
                // 真ん中から見る (違う所で早く打ち切るため)、そのあと全部
                foreach (var f in pm)
                    for (int pass = 0; pass < 2; pass++)
                        for (int j = pass == 0 ? ch / 2 : 0; j < (pass == 0 ? ch / 2 + 1 : ch); j++)
                            for (int i = pass == 0 ? cw / 2 : 0; i < (pass == 0 ? cw / 2 + 1 : cw); i++)
                            {
                                int x0 = sx + axX.j0[i], y0 = sy + axY.j0[j];
                                float fx = axX.f[i], fy = axY.f[j];
                                if (point)
                                {
                                    // 一番近いテクセル
                                    x0 = sx + Math.Min(nx - 1, (int)((i + 0.5) * nx / cw));
                                    y0 = sy + Math.Min(ny - 1, (int)((j + 0.5) * ny / ch));
                                    fx = fy = 0;
                                }
                                int a00 = (y0 * w + x0) * 4, a10 = a00 + 4, a01 = a00 + w * 4, a11 = a01 + 4;
                                int q = ((dy + j) * w + dx + i) * 4;
                                float ra = 0, dmax = 0;
                                for (int c = 0; c < 4; c++)
                                {
                                    float r = (f[a00 + c] * (1 - fx) + f[a10 + c] * fx) * (1 - fy) + (f[a01 + c] * (1 - fx) + f[a11 + c] * fx) * fy;
                                    rc[c] = r;
                                    if (c == 3) ra = r;
                                    dmax = Math.Max(dmax, Math.Abs(r - f[q + c]));
                                }

                                if (f[q + 3] <= 0 && ra < 0.75f / 255f) continue;
                                if (dmax * 255f * 4f <= maxErr) continue;
                                float de = PremulDE(rc[0], rc[1], rc[2], rc[3], f[q], f[q + 1], f[q + 2], f[q + 3]);
                                if (de > maxErr)
                                {
                                    maxErr = de;
                                    if (maxErr > maxLimit) return maxErr;
                                }
                            }

                return maxErr;
            }

            /// <summary>
            /// 範囲 (sx, sy, cw, ch) をテクセル nx × ny で記録し (FitTexels)、向き t で範囲 (dx, dy) に描いたとき (共有するブロックと同じ:
            /// 共有先の画素 (i, j) は元の Xf(t) の位置) の、共有先の元の画素との差の最大 (どの色違いでも。ΔE と不透明度の差 (PremulDE)。
            /// どちらも透明な画素は数えない)。maxLimit を超えたら打ち切る。
            /// </summary>
            static float CrossFitMax(float[][] pm, int w, int h, int sx, int sy, int dx, int dy, int cw, int ch, int nx, int ny, int t, float maxLimit)
            {
                var axX = FitAxis.Get(cw, nx);
                var axY = FitAxis.Get(ch, ny);
                int tw = nx + 2;
                float maxErr = 0;
                var rc = new float[4];
                foreach (var f in pm)
                {
                    var tx = FitTexels(f, w, h, sx, sy, axX, axY);
                    for (int j = 0; j < ch; j++)
                        for (int i = 0; i < cw; i++)
                        {
                            // 共有先の画素 (i, j) に描かれるのは、元の (si, sj)
                            Xf(t, cw, ch, i, j, out int si, out int sj);
                            int i0 = axX.j0[si], j0 = axY.j0[sj];
                            float fx = axX.f[si], fy = axY.f[sj];
                            int a00 = ((j0 + 1) * tw + i0 + 1) * 4, a10 = a00 + 4, a01 = a00 + tw * 4, a11 = a01 + 4;
                            int q = ((dy + j) * w + dx + i) * 4;
                            float ra = 0, dmax = 0;
                            for (int c = 0; c < 4; c++)
                            {
                                float r = (tx[a00 + c] * (1 - fx) + tx[a10 + c] * fx) * (1 - fy) + (tx[a01 + c] * (1 - fx) + tx[a11 + c] * fx) * fy;
                                rc[c] = r;
                                if (c == 3) ra = r;
                                dmax = Math.Max(dmax, Math.Abs(r - f[q + c]));
                            }

                            if (f[q + 3] <= 0 && ra < 0.75f / 255f) continue;
                            // 全く違う色 (ΔE > OppositeColorDeltaE) になる画素が 1 つでもあれば採用しない
                            // (乗算済みの差が 0.1 以下なら ΔE は 50 に届かないので見ない)
                            if (dmax > 0.1f && OppositePremul(tx, a00, a10, a01, a11, fx, fy, f, q)) return float.MaxValue;
                            // 差は ΔE (チャンネルの差 1/255 で ΔE は 2 未満なので、それで今の最大を超えない画素は計算しない)
                            if (dmax * 255f * 4f <= maxErr) continue;
                            float de = PremulDE(rc[0], rc[1], rc[2], rc[3], f[q], f[q + 1], f[q + 2], f[q + 3]);
                            if (de > maxErr)
                            {
                                maxErr = de;
                                if (maxErr > maxLimit) return maxErr;
                            }
                        }
                }

                return maxErr;
            }

            /// <summary>
            /// 画像の最適加工 (仕上げ): 決まった並べ方で、ぎりぎり縮小記録・共有できなかったブロックを、少しだけ描き直して通るようにする。
            /// 1. 縮小記録: ほぼ平らなのに数画素 (影の 1 画素の突起など) だけ外れて縮小できないブロックは、その画素を縮小して引き伸ばした色にする
            /// 2. 共有 (線対称): 対称な位置のブロックと、数画素だけ違う・全体がわずかに違うブロックは、違う所を反対側の色にそろえる
            /// どちらも、描き直した画素の外側 2 画素 (となりのブロック) に、変えた量の 1/2・1/4 を足してなじませる (続いていた線は薄れて途切れない)。
            /// 色違いは全部同じ画素を描き直す (インデックスの対応を崩さない)。色違いごとに絵が違う所 (バッジなど) と、不透明でない画素があるブロックは変えない。
            /// 戻り値 = 描き直したブロックの数。
            /// </summary>
            internal static int TouchUp(Color32[][] src, int w, int h, DiceLayout lay, int mirrorX, int mirrorY, float strength, float shrinkMaxStep /* ΔE */, float tol,
                int fb, bool[][] variantDiff, out int shrinkFixed, out int shareFixed, out int spotFixed)
            {
                shrinkFixed = shareFixed = spotFixed = 0;
                int K = src.Length, B = lay.block, n = w * h;
                if (B <= 0 || strength <= 0) return 0;
                var pm = new float[K][];
                for (int k = 0; k < K; k++)
                {
                    pm[k] = new float[n * 4];
                    for (int i = 0; i < n; i++)
                    {
                        var c = src[k][i];
                        float a = c.a / 255f;
                        pm[k][i * 4] = c.r / 255f * a;
                        pm[k][i * 4 + 1] = c.g / 255f * a;
                        pm[k][i * 4 + 2] = c.b / 255f * a;
                        pm[k][i * 4 + 3] = a;
                    }
                }

                // そのまま (縮小・拡大・共有なし、全色違い) アトラスに入っている画素
                var plain = new bool[n];
                for (int r = 0; r < lay.Count; r++)
                {
                    int o = r * Stride, t = lay.rects[o + 6];
                    if ((t & ReuseFlag) != 0 || Resized(t) || lay.MaskOf(r) != 0) continue;
                    for (int y = Math.Max(0, lay.rects[o + 1]); y < Math.Min(h, lay.rects[o + 1] + lay.rects[o + 3]); y++)
                        for (int x = Math.Max(0, lay.rects[o]); x < Math.Min(w, lay.rects[o] + lay.rects[o + 2]); x++)
                            plain[y * w + x] = true;
                }

                var changed = new bool[n];
                bool BlockOk(int x0, int y0, bool needPlain)
                {
                    if (x0 < 0 || y0 < 0 || x0 + B > w || y0 + B > h) return false;
                    for (int y = y0; y < y0 + B; y++)
                        for (int x = x0; x < x0 + B; x++)
                        {
                            int q = y * w + x;
                            if (needPlain && !plain[q] || changed[q]) return false;
                            for (int k = 0; k < K; k++)
                                if (pm[k][q * 4 + 3] < 0.95f || variantDiff != null && variantDiff[k][q]) return false;
                        }

                    return true;
                }

                float MaxDiff(int q1, int q2)
                {
                    float m = 0;
                    for (int k = 0; k < K; k++)
                        for (int c = 0; c < 3; c++)
                            m = Math.Max(m, Math.Abs(pm[k][q1 * 4 + c] - pm[k][q2 * 4 + c]));
                    return m;
                }

                // 画素 q を色 (色違いごと) にし、外側 2 画素へ変えた量の 1/2・1/4 を足す (続いていた線・わずかな色の差は、なじませる)
                void Apply(List<(int q, float[][] col)> list, int x0, int y0)
                {
                    var before = list.Select(e => Enumerable.Range(0, K).Select(k => new[] { pm[k][e.q * 4], pm[k][e.q * 4 + 1], pm[k][e.q * 4 + 2] }).ToArray()).ToList();
                    for (int e = 0; e < list.Count; e++)
                    {
                        int q = list[e].q;
                        changed[q] = true;
                        for (int k = 0; k < K; k++)
                            for (int c = 0; c < 3; c++)
                                pm[k][q * 4 + c] = list[e].col[k][c];
                    }

                    for (int e = 0; e < list.Count; e++)
                    {
                        int q = list[e].q, x = q % w, y = q / w;
                        foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                            for (int s = 1; s <= 2; s++)
                            {
                                int nx = x + dx * s, ny = y + dy * s;
                                if (nx < 0 || ny < 0 || nx >= w || ny >= h) break;
                                if (nx >= x0 && ny >= y0 && nx < x0 + B && ny < y0 + B) break; // ブロックの中は描き直した色のまま
                                int r = ny * w + nx;
                                if (changed[r] || pm[0][r * 4 + 3] <= 0) break;
                                // 変える前の画素と似た色 (続いていた線・同じ面) のときだけ
                                float near = 0;
                                for (int k = 0; k < K; k++)
                                    for (int c = 0; c < 3; c++)
                                        near = Math.Max(near, Math.Abs(pm[k][r * 4 + c] - before[e][k][c]));
                                if (near > 0.12f) break;
                                float wgt = s == 1 ? 0.5f : 0.25f;
                                for (int k = 0; k < K; k++)
                                {
                                    float a = pm[k][r * 4 + 3];
                                    for (int c = 0; c < 3; c++)
                                        pm[k][r * 4 + c] = Mathf.Clamp(pm[k][r * 4 + c] + (list[e].col[k][c] - before[e][k][c]) * wgt, 0, a);
                                }
                            }
                    }
                }

                int maxPx = Math.Max(1, (int)Math.Round(AreaRef * 0.04f * strength)); // 面積の割合は 16 x 16 基準
                int minTex = Texels(B, ShrinkDensities[0], fb);
                int gx0 = ((lay.gridX % B) + B) % B, gy0 = ((lay.gridY % B) + B) % B;

                // ---- 1. 縮小記録
                if (shrinkMaxStep > 0 && minTex < B)
                    for (int y0 = gy0 - B; y0 < h; y0 += B)
                        for (int x0 = gx0 - B; x0 < w; x0 += B)
                        {
                            if (!BlockOk(x0, y0, true)) continue;
                            if (CrossFitMax(pm, w, h, x0, y0, x0, y0, B, B, minTex, minTex, 0, shrinkMaxStep) <= shrinkMaxStep) continue;
                            var axX = FitAxis.Get(B, minTex);
                            var axY = FitAxis.Get(B, minTex);
                            var work = pm.Select(f => (float[])f.Clone()).ToArray();
                            var outl = new HashSet<int>();
                            bool okFix = false;
                            for (int round = 0; round < 3; round++)
                            {
                                var rec = new float[K][];
                                for (int k = 0; k < K; k++)
                                {
                                    var tx = FitTexels(work[k], w, h, x0, y0, axX, axY);
                                    rec[k] = new float[B * B * 4];
                                    int tw = minTex + 2;
                                    for (int j = 0; j < B; j++)
                                        for (int i = 0; i < B; i++)
                                        {
                                            int i0 = axX.j0[i], j0 = axY.j0[j];
                                            float fx = axX.f[i], fy = axY.f[j];
                                            int a00 = ((j0 + 1) * tw + i0 + 1) * 4, a10 = a00 + 4, a01 = a00 + tw * 4, a11 = a01 + 4;
                                            for (int c = 0; c < 4; c++)
                                                rec[k][(j * B + i) * 4 + c] = (tx[a00 + c] * (1 - fx) + tx[a10 + c] * fx) * (1 - fy) + (tx[a01 + c] * (1 - fx) + tx[a11 + c] * fx) * fy;
                                        }
                                }

                                // 外れた画素 (どれかの色違いで差が縮小の限度を超える) を、引き伸ばした色にする
                                bool any = false;
                                for (int j = 0; j < B; j++)
                                    for (int i = 0; i < B; i++)
                                    {
                                        int q = (y0 + j) * w + x0 + i;
                                        float d = 0;
                                        for (int k = 0; k < K; k++)
                                        {
                                            int o = (j * B + i) * 4;
                                            d = Math.Max(d, PremulDE(rec[k][o], rec[k][o + 1], rec[k][o + 2], rec[k][o + 3], work[k][q * 4], work[k][q * 4 + 1], work[k][q * 4 + 2], work[k][q * 4 + 3]));
                                        }

                                        if (d <= shrinkMaxStep * 0.9f) continue;
                                        outl.Add(q);
                                        any = true;
                                        for (int k = 0; k < K; k++)
                                            for (int c = 0; c < 3; c++)
                                                work[k][q * 4 + c] = Mathf.Clamp(rec[k][(j * B + i) * 4 + c], 0, 1);
                                    }

                                if (outl.Count > maxPx) break;
                                if (!any || CrossFitMax(work, w, h, x0, y0, x0, y0, B, B, minTex, minTex, 0, shrinkMaxStep) <= shrinkMaxStep)
                                {
                                    okFix = outl.Count > 0 && CrossFitMax(work, w, h, x0, y0, x0, y0, B, B, minTex, minTex, 0, shrinkMaxStep) <= shrinkMaxStep;
                                    break;
                                }
                            }

                            // 縮小に任せるには、ブロックの中に急な色の変わり目 (となり (右・上) との差が縮小の限度を超える所) が無いこと
                            for (int y = y0; y < y0 + B && okFix; y++)
                                for (int x = x0; x < x0 + B && okFix; x++)
                                {
                                    int q = y * w + x;
                                    for (int k = 0; k < K && okFix; k++)
                                    {
                                        var f = work[k];
                                        if (x + 1 < w && PremulDE(f[q * 4], f[q * 4 + 1], f[q * 4 + 2], f[q * 4 + 3], f[q * 4 + 4], f[q * 4 + 5], f[q * 4 + 6], f[q * 4 + 7]) > shrinkMaxStep) okFix = false;
                                        int u = (q + w) * 4;
                                        if (y + 1 < h && PremulDE(f[q * 4], f[q * 4 + 1], f[q * 4 + 2], f[q * 4 + 3], f[u], f[u + 1], f[u + 2], f[u + 3]) > shrinkMaxStep) okFix = false;
                                    }
                                }

                            if (!okFix) continue;
                            Apply(outl.Select(q => (q, Enumerable.Range(0, K).Select(k => new[] { work[k][q * 4], work[k][q * 4 + 1], work[k][q * 4 + 2] }).ToArray())).ToList(), x0, y0);
                            shrinkFixed++;
                            ShareDiag?.AppendLine($"    touchup shrink {x0},{y0} px {outl.Count}");
                        }

                // ---- 2. 共有 (線対称): 対称な位置のブロックとの違いが小さいブロック
                foreach (bool vert in new[] { true, false })
                {
                    int S = vert ? mirrorX : mirrorY;
                    if (S < 0) continue;
                    for (int y0 = gy0 - B; y0 < h; y0 += B)
                        for (int x0 = gx0 - B; x0 < w; x0 += B)
                        {
                            int a0 = vert ? x0 : y0;
                            int p0 = S - (a0 + B - 1); // 相手のブロックの始まり
                            if (p0 >= a0) continue; // 反対側 (後の側) のブロックだけ
                            int px = vert ? p0 : x0, py = vert ? y0 : p0;
                            if (!BlockOk(x0, y0, true) || !BlockOk(px, py, false)) continue;
                            var bad = new List<int>();
                            double se = 0;
                            for (int j = 0; j < B; j++)
                                for (int i = 0; i < B; i++)
                                {
                                    int q = (y0 + j) * w + x0 + i;
                                    int si = vert ? B - 1 - i : i, sj = vert ? j : B - 1 - j;
                                    int qs = (py + sj) * w + px + si;
                                    float d = MaxDiff(q, qs);
                                    if (d > tol * 2.5f) bad.Add(q);
                                    else se += d * d;
                                }

                            double rms = Math.Sqrt(se / (B * B));
                            // 数画素だけ違う、または全体がわずかに違う (許容誤差の 1 + 1.5 × 加工度 倍まで)
                            bool few = bad.Count > 0 && bad.Count <= maxPx && rms <= tol;
                            bool drift = bad.Count == 0 && rms > tol * 0.5 && rms <= tol * (1 + 1.5 * strength);
                            ShareDiag?.AppendLine($"    touchcand {x0},{y0} bad {bad.Count} rms {rms * 100:F2} few {few} drift {drift}");
                            if (!few && !drift) continue;
                            var list = new List<(int q, float[][] col)>();
                            for (int j = 0; j < B; j++)
                                for (int i = 0; i < B; i++)
                                {
                                    int q = (y0 + j) * w + x0 + i;
                                    if (few && !bad.Contains(q)) continue;
                                    int si = vert ? B - 1 - i : i, sj = vert ? j : B - 1 - j;
                                    int qs = (py + sj) * w + px + si;
                                    list.Add((q, Enumerable.Range(0, K).Select(k => new[] { pm[k][qs * 4], pm[k][qs * 4 + 1], pm[k][qs * 4 + 2] }).ToArray()));
                                }

                            Apply(list, x0, y0);
                            shareFixed++;
                            ShareDiag?.AppendLine($"    touchup share {x0},{y0} <- {px},{py} {(few ? "few" : "drift")} {list.Count}");
                        }
                }

                // ---- 3. 共有したブロックの点: 共有元にだけある小さな違い (影のはみ出しなど) は、共有先では元に無い点になる。
                // 違いが加工度に応じた ΔE (100 で 1、1 で 10) 以上で、そのブロックのふつうの違い (中央値) の 2 倍以上の画素は、
                // 共有元・共有先の両方を中間の色にして、どちらでも目立たなくする
                spotFixed = SoftenShareSpots(pm, w, h, lay, strength, changed, variantDiff);

                for (int k = 0; k < K; k++)
                    for (int i = 0; i < n; i++)
                    {
                        float a = pm[k][i * 4 + 3];
                        if (a <= 0) continue;
                        var c = src[k][i];
                        src[k][i] = new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(pm[k][i * 4] / a * 255f), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(pm[k][i * 4 + 1] / a * 255f), 0, 255),
                            (byte)Mathf.Clamp(Mathf.RoundToInt(pm[k][i * 4 + 2] / a * 255f), 0, 255), c.a);
                    }

                return shrinkFixed + shareFixed + (spotFixed > 0 ? 1 : 0);
            }

            /// <summary>最適加工度 (0〜1) → 描き直す色の差の下限 (ΔE)。100 % で 1、1 % で 10。</summary>
            internal static float TouchDeltaE(float strength) => Mathf.Clamp(10f - 9f * (strength - 0.01f) / 0.99f, 1f, 10f);

            /// <summary>乗算済みの 2 画素 (色違いごと) の ΔE の最大 (どちらかが透明なら 0)。</summary>
            static float DeltaEMax(float[][] pm, int q1, int q2)
            {
                float m = 0;
                foreach (var f in pm)
                {
                    float a1 = f[q1 * 4 + 3], a2 = f[q2 * 4 + 3];
                    if (a1 <= 0 || a2 <= 0) continue;
                    ToLab(f[q1 * 4] / a1, f[q1 * 4 + 1] / a1, f[q1 * 4 + 2] / a1, out float l1, out float x1, out float y1);
                    ToLab(f[q2 * 4] / a2, f[q2 * 4 + 1] / a2, f[q2 * 4 + 2] / a2, out float l2, out float x2, out float y2);
                    m = Math.Max(m, (float)Math.Sqrt((l1 - l2) * (l1 - l2) + (x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2)));
                }

                return m;
            }

            /// <summary>
            /// 共有したブロックの点をやわらげる (TouchUp の 3.)。全部の色違いで同じ共有元を指す共有先の画素のうち、共有元との違い (ΔE) が
            /// 下限以上で、その区間のふつうの違い (中央値) の 2 倍以上のものは、共有元・共有先の両方を中間の色にする。
            /// 大きさを変えた区間・不透明でない画素・色違いごとに絵が違う所は変えない。戻り値 = 変えた画素の数。
            /// </summary>
            static int SoftenShareSpots(float[][] pm, int w, int h, DiceLayout lay, float strength, bool[] changed, bool[][] variantDiff)
            {
                int K = pm.Length, fixedPx = 0;
                float thr = TouchDeltaE(strength);
                for (int r = 0; r < lay.Count; r++)
                {
                    int o = r * Stride, t = lay.rects[o + 6];
                    if ((t & ReuseFlag) == 0 || Resized(t) || lay.MaskOf(r) != 0) continue;
                    var pairs = new List<(int q, int qs, float de)>();
                    for (int y = Math.Max(0, lay.rects[o + 1]); y < Math.Min(h, lay.rects[o + 1] + lay.rects[o + 3]); y++)
                        for (int x = Math.Max(0, lay.rects[o]); x < Math.Min(w, lay.rects[o] + lay.rects[o + 2]); x++)
                        {
                            if (lay.RectOf(x, y) != r) continue;
                            int ta = lay.WorkToAtlas(x, y);
                            if (ta < 0) continue;
                            lay.AtlasToWork(ta % lay.atlasWidth, ta / lay.atlasWidth, out int sx, out int sy);
                            if (sx < 0 || sy < 0 || sx >= w || sy >= h) continue;
                            int sr = lay.RectOf(sx, sy);
                            if (sr < 0 || Resized(lay.rects[sr * Stride + 6])) continue;
                            int q = y * w + x, qs = sy * w + sx;
                            if (q == qs) continue;
                            bool ok = true;
                            for (int k = 0; k < K && ok; k++)
                                if (pm[k][q * 4 + 3] < 0.95f || pm[k][qs * 4 + 3] < 0.95f || variantDiff != null && (variantDiff[k][q] || variantDiff[k][qs])) ok = false;
                            if (!ok) continue;
                            pairs.Add((q, qs, DeltaEMax(pm, q, qs)));
                        }

                    if (pairs.Count == 0) continue;
                    var sorted = pairs.Select(e => e.de).OrderBy(v => v).ToArray();
                    float median = sorted[sorted.Length / 2];
                    foreach (var (q, qs, de) in pairs)
                    {
                        if (de < thr || de < median * 2 || changed[q] || changed[qs]) continue;
                        for (int k = 0; k < K; k++)
                            for (int c = 0; c < 3; c++)
                            {
                                float m = (pm[k][q * 4 + c] + pm[k][qs * 4 + c]) * 0.5f;
                                pm[k][q * 4 + c] = pm[k][qs * 4 + c] = m;
                            }

                        changed[q] = changed[qs] = true;
                        fixedPx++;
                    }
                }

                ShareDiag?.AppendLine($"    touchup spots {fixedPx}");
                return fixedPx;
            }

            /// <summary>
            /// 共有先の境目をなじませる (画像の最適加工): 共有したブロックは共有元の絵で描かれるので、となりのブロックとの境で色がずれることがある。
            /// 境で、共有したブロックの描かれる色ととなりの画素の差が下限 (加工度に応じた ΔE。100 % で 1、1 % で 10) 以上で、となりの画素が
            /// 共有したブロックの元の色と同じ面 (ΔE 10 以内) なら、「描かれる色 − 元の色」をとなりへ足す (境でそのまま、8 画素先で 0)。
            /// ずれは境のまわり 5 × 5 の共有の画素の中央値 (共有元にだけある点などは広げない)。
            /// 広げるのは同じ面 (となりの画素の色から ΔE 10 以内) の、共有しない区間の不透明な画素だけ (線・ほかの共有・色違いごとのブロックは
            /// 変えない。縮小・拡大した区間は、なめらかな変化なので変えてよい: アトラスに入れるときにテクセルを解き直す)。戻り値 = 変えた画素の数。
            /// </summary>
            public int HarmonizeShareSeams(Color32[][] work, int w, int h, float strength)
            {
                const int D = 8;
                int K = work.Length, n = w * h;
                float thr = TouchDeltaE(strength);
                var pm = new float[K][];
                for (int k = 0; k < K; k++)
                {
                    pm[k] = new float[n * 4];
                    for (int i = 0; i < n; i++)
                    {
                        var c = work[k][i];
                        float a = c.a / 255f;
                        pm[k][i * 4] = c.r / 255f * a;
                        pm[k][i * 4 + 1] = c.g / 255f * a;
                        pm[k][i * 4 + 2] = c.b / 255f * a;
                        pm[k][i * 4 + 3] = a;
                    }
                }

                // 画素の種類: 1 = 共有 (全色違いで同じ元)、2 = 共有しない区間の不透明な画素 (変えてよい)、0 = それ以外
                var kind = new byte[n];
                var srcOf = new int[n];
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int q = y * w + x;
                        srcOf[q] = -1;
                        int r = RectOf(x, y);
                        if (r < 0 || MaskOf(r) != 0) continue;
                        bool same = true;
                        for (int k = 1; k < K && same; k++) same = RectOf(x, y, k) == r;
                        if (!same) continue;
                        int t = rects[r * Stride + 6];
                        bool opaque = true;
                        for (int k = 0; k < K && opaque; k++) opaque = pm[k][q * 4 + 3] >= 0.95f;
                        if (!opaque) continue;
                        if ((t & ReuseFlag) != 0)
                        {
                            int ta = WorkToAtlas(x, y);
                            if (ta < 0) continue;
                            AtlasToWork(ta % atlasWidth, ta / atlasWidth, out int sx, out int sy);
                            if (sx < 0 || sy < 0 || sx >= w || sy >= h) continue;
                            kind[q] = 1;
                            srcOf[q] = sy * w + sx;
                        }
                        else kind[q] = 2; // 縮小・拡大した区間もなめらかな変化なのでよい (アトラスに入れるときにテクセルを解き直す)
                    }

                // 種: 共有の画素ととなりの変えてよい画素の組 (境で色がずれていて、となりが同じ面)
                var delta = new float[n * K * 3]; // 画素ごとに足す量 (色違い × RGB、乗算済み)
                var dist = new int[n];
                var refQ = new int[n]; // 広げる元の画素 (同じ面かを測る基準)
                for (int i = 0; i < n; i++) dist[i] = int.MaxValue;
                var queue = new Queue<int>();
                var nb = new[] { (1, 0), (-1, 0), (0, 1), (0, -1) };
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int q = y * w + x;
                        if (kind[q] != 1) continue;
                        int qs = srcOf[q];
                        foreach (var (dx, dy) in nb)
                        {
                            int nx = x + dx, ny = y + dy;
                            if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                            int p = ny * w + nx;
                            if (kind[p] != 2 || dist[p] == 1) continue;
                            if (DeltaEMax(pm, q, p) > DiffColorDeltaE) continue; // 元は別の面 (線など)
                            // ずれは、境のまわり 5 × 5 の共有の画素の「描かれる色 − 元の色」の中央値 (点のような小さな違いは広げない)
                            var d = SeamDelta(x, y);
                            if (d == null) continue;
                            // 境で目立つほどずれているか (となりの画素と、ずれを足した共有の画素の ΔE)
                            float de = 0;
                            for (int k = 0; k < K; k++)
                            {
                                float a = pm[k][q * 4 + 3];
                                ToLab((pm[k][q * 4] + d[k * 3]) / a, (pm[k][q * 4 + 1] + d[k * 3 + 1]) / a, (pm[k][q * 4 + 2] + d[k * 3 + 2]) / a, out float l1, out float a1, out float b1);
                                float pa = pm[k][p * 4 + 3];
                                ToLab(pm[k][p * 4] / pa, pm[k][p * 4 + 1] / pa, pm[k][p * 4 + 2] / pa, out float l2, out float a2, out float b2);
                                de = Math.Max(de, (float)Math.Sqrt((l1 - l2) * (l1 - l2) + (a1 - a2) * (a1 - a2) + (b1 - b2) * (b1 - b2)));
                            }

                            if (de < thr) continue;
                            dist[p] = 1;
                            refQ[p] = p;
                            Array.Copy(d, 0, delta, p * K * 3, K * 3);
                            queue.Enqueue(p);
                        }
                    }

                float[] SeamDelta(int x0, int y0)
                {
                    int r0 = RectOf(x0, y0);
                    var vals = new List<float>[K * 3];
                    for (int i = 0; i < vals.Length; i++) vals[i] = new List<float>();
                    for (int y = Math.Max(0, y0 - 2); y <= Math.Min(h - 1, y0 + 2); y++)
                        for (int x = Math.Max(0, x0 - 2); x <= Math.Min(w - 1, x0 + 2); x++)
                        {
                            int q = y * w + x;
                            if (kind[q] != 1 || RectOf(x, y) != r0) continue;
                            int qs = srcOf[q];
                            for (int k = 0; k < K; k++)
                                for (int c = 0; c < 3; c++)
                                    vals[k * 3 + c].Add(pm[k][qs * 4 + c] - pm[k][q * 4 + c]);
                        }

                    if (vals[0].Count < 5) return null;
                    var d = new float[K * 3];
                    for (int i = 0; i < d.Length; i++)
                    {
                        vals[i].Sort();
                        d[i] = vals[i][vals[i].Count / 2];
                    }

                    return d;
                }

                // 同じ面を伝って D 画素まで広げる (近い種が先)
                while (queue.Count > 0)
                {
                    int p = queue.Dequeue();
                    if (dist[p] >= D) continue;
                    int x = p % w, y = p / w;
                    foreach (var (dx, dy) in nb)
                    {
                        int nx = x + dx, ny = y + dy;
                        if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                        int u = ny * w + nx;
                        if (kind[u] != 2 || dist[u] != int.MaxValue) continue;
                        if (DeltaEMax(pm, refQ[p], u) > DiffColorDeltaE) continue; // 線・別の面で止める
                        dist[u] = dist[p] + 1;
                        refQ[u] = refQ[p];
                        Array.Copy(delta, p * K * 3, delta, u * K * 3, K * 3);
                        queue.Enqueue(u);
                    }
                }

                int changedPx = 0;
                for (int q = 0; q < n; q++)
                {
                    if (dist[q] == int.MaxValue) continue;
                    float wgt = 1f - (dist[q] - 1) / (float)D;
                    changedPx++;
                    for (int k = 0; k < K; k++)
                    {
                        float a = pm[k][q * 4 + 3];
                        var c = work[k][q];
                        float r = Mathf.Clamp(pm[k][q * 4] + delta[(q * K + k) * 3] * wgt, 0, a);
                        float g = Mathf.Clamp(pm[k][q * 4 + 1] + delta[(q * K + k) * 3 + 1] * wgt, 0, a);
                        float b = Mathf.Clamp(pm[k][q * 4 + 2] + delta[(q * K + k) * 3 + 2] * wgt, 0, a);
                        work[k][q] = new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(r / a * 255f), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(g / a * 255f), 0, 255),
                            (byte)Mathf.Clamp(Mathf.RoundToInt(b / a * 255f), 0, 255), c.a);
                    }
                }

                return changedPx;
            }

            public void WriteTo(SvcSetData data)
            {
                data.diceBlock = block;
                data.diceRects = rects;
                data.diceMasks = masks;
                if (data.report != null)
                {
                    data.report.gridOffsetX = gridX;
                    data.report.gridOffsetY = gridY;
                }
            }
        }
    }
}
