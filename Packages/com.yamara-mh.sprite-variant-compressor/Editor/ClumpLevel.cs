using System;
using System.Threading.Tasks;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// ブロックの値を、ブロックの境目によらずに測る。ブロックと同じ大きさの窓を細かくずらしながら画像の全体に当て、
    /// 崩れや細かい絵のまとまりが窓に収まったときの値を、そのまとまりを分け合うブロックすべての値にする
    /// (コップの縁のような小さなまとまりは、境目で切られると、どちらのブロックでも薄まって見落とされるため)。
    /// </summary>
    internal sealed class ClumpLevel
    {
        /// <summary>まとまりのうち、この割合以上が入っているブロックだけを、まとまりの一部とみなす (角をかすめただけのブロックまで広げない)。</summary>
        internal static float ShareMin = 0.33f;

        readonly float[] _map;
        readonly int _w, _h, _b, _step, _part, _nx, _ny;
        readonly bool _sum;
        readonly float[] _level, _cut;

        /// <summary>map = 画素ごとの値、part = 窓の中の大きい方から part 分の 1 の画素を平均する (0 = 平均せず、窓の合計)。</summary>
        internal ClumpLevel(float[] map, int w, int h, int block, int part)
        {
            (_map, _w, _h, _b, _part, _sum) = (map, w, h, block, part, part <= 0);
            _step = Math.Max(1, block / 5);
            _nx = (Math.Max(0, w - block) + _step - 1) / _step + 1;
            _ny = (Math.Max(0, h - block) + _step - 1) / _step + 1;
            _level = new float[_nx * _ny];
            _cut = new float[_nx * _ny];
            Parallel.For(0, _ny, () => new float[block * block], (j, _, buf) =>
            {
                for (int i = 0; i < _nx; i++)
                {
                    var (x0, y0, x1, y1) = Window(i, j);
                    _level[j * _nx + i] = Own(x0, y0, x1, y1, buf, out _cut[j * _nx + i]);
                }

                return buf;
            }, _ => { });
        }

        (int, int, int, int) Window(int i, int j)
        {
            int x = Math.Max(0, Math.Min(i * _step, _w - _b)), y = Math.Max(0, Math.Min(j * _step, _h - _b));
            return (x, y, Math.Min(_w, x + _b), Math.Min(_h, y + _b));
        }

        /// <summary>ブロックの中だけで測った値 (まわりの窓を見ない)。</summary>
        internal float Alone(int x0, int y0, int x1, int y1) => Own(x0, y0, x1, y1, new float[(x1 - x0) * (y1 - y0)], out _);

        /// <summary>範囲だけの値と、上位に入る下限。</summary>
        float Own(int x0, int y0, int x1, int y1, float[] v, out float cut)
        {
            int c = 0;
            float s = 0;
            cut = 0;
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    v[c] = _map[y * _w + x];
                    s += v[c++];
                }

            if (_sum || c == 0) return s;
            Array.Sort(v, 0, c);
            int m = Math.Max(1, c / _part);
            s = 0;
            for (int i = c - m; i < c; i++) s += v[i];
            cut = v[c - m];
            return s / m;
        }

        /// <summary>ブロック (x0, y0)–(x1, y1) の値: そのブロックだけの値と、まとまりを分け合う窓の値の大きい方。</summary>
        internal float Block(int x0, int y0, int x1, int y1)
        {
            float best = Own(x0, y0, x1, y1, new float[(x1 - x0) * (y1 - y0)], out _);
            for (int j = Math.Max(0, (y0 - _b) / _step); j < _ny && j * _step < y1 + _step; j++)
                for (int i = Math.Max(0, (x0 - _b) / _step); i < _nx && i * _step < x1 + _step; i++)
                {
                    int q = j * _nx + i;
                    if (_level[q] <= best) continue;
                    var (a0, b0, a1, b1) = Window(i, j);
                    float mine = 0, all = 0;
                    for (int y = b0; y < b1; y++)
                        for (int x = a0; x < a1; x++)
                        {
                            float v = _map[y * _w + x];
                            if (v < _cut[q]) continue;
                            all += v;
                            if (x >= x0 && x < x1 && y >= y0 && y < y1) mine += v;
                        }

                    if (all > 0 && mine >= all * ShareMin) best = _level[q];
                }

            return best;
        }
    }
}
