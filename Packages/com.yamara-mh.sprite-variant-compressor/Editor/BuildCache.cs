using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// ビルドの途中結果のキャッシュ (メモリ上、エディタを閉じるかスクリプトを再コンパイルすると消える)。
    /// 入力の中身のハッシュをキーにするので、設定を少し変えて何度もビルドするとき、
    /// 変わっていない工程 (元画像の読み込み・差分の検出・色の並べ方の学習・ASTC 圧縮など) を飛ばせる。
    /// 結果はキャッシュが無いときと完全に同じ。
    /// </summary>
    public static class BuildCache
    {
        /// <summary>キャッシュを使うか (既定: 使う)。</summary>
        public static bool Enabled = true;

        const string PrefKey = "SpriteVariantCompressor.BuildCacheMaxMB";

        /// <summary>保持する量の上限 (バイト、目安)。超えたら古いものから捨てる。MaxMegabytes で変える。</summary>
        public static long MaxBytes { get; private set; } = 512L << 20;

        /// <summary>上限の初期値 (MB): この PC のメモリの 2% (16 GB なら 320 MB、32 GB なら 640 MB)。</summary>
        public static int DefaultMegabytes => Math.Max(64, UnityEngine.SystemInfo.systemMemorySize / 50);

        static int s_maxMb;

        /// <summary>保持する量の上限 (MB)。エディタの設定として保存される。</summary>
        public static int MaxMegabytes
        {
            get => s_maxMb;
            set
            {
                value = Math.Max(0, value);
                if (value == s_maxMb) return;
                s_maxMb = value;
                UnityEditor.EditorPrefs.SetInt(PrefKey, value);
                MaxBytes = (long)value << 20;
                Trim();
            }
        }

        [UnityEditor.InitializeOnLoadMethod]
        static void LoadSettings()
        {
            s_maxMb = UnityEditor.EditorPrefs.GetInt(PrefKey, DefaultMegabytes);
            MaxBytes = (long)s_maxMb << 20;
        }

        static void Trim()
        {
            lock (s_lock)
            {
                while (Bytes > MaxBytes && s_lru.Last != null)
                {
                    var k = s_lru.Last.Value;
                    s_lru.RemoveLast();
                    Bytes -= s_map[k].bytes;
                    s_map.Remove(k);
                }
            }
        }

        public static int Hits { get; private set; }
        public static int Misses { get; private set; }
        public static long Bytes { get; private set; }

        sealed class Entry
        {
            public object value;
            public long bytes;
            public LinkedListNode<string> node;
        }

        static readonly Dictionary<string, Entry> s_map = new Dictionary<string, Entry>();
        static readonly LinkedList<string> s_lru = new LinkedList<string>();
        static readonly object s_lock = new object();

        public static void Clear()
        {
            lock (s_lock)
            {
                s_map.Clear();
                s_lru.Clear();
                Bytes = 0;
                Hits = Misses = 0;
            }
        }

        public static bool TryGet<T>(string key, out T value)
        {
            value = default;
            if (!Enabled) return false;
            lock (s_lock)
            {
                if (s_map.TryGetValue(key, out var e) && e.value is T v)
                {
                    s_lru.Remove(e.node);
                    s_lru.AddFirst(e.node);
                    value = v;
                    Hits++;
                    return true;
                }

                Misses++;
                return false;
            }
        }

        public static void Put(string key, object value, long bytes)
        {
            if (!Enabled || bytes > MaxBytes / 4) return;
            lock (s_lock)
            {
                if (s_map.TryGetValue(key, out var old))
                {
                    s_lru.Remove(old.node);
                    Bytes -= old.bytes;
                }

                var e = new Entry { value = value, bytes = bytes, node = s_lru.AddFirst(key) };
                s_map[key] = e;
                Bytes += bytes;
                while (Bytes > MaxBytes && s_lru.Last != null)
                {
                    var k = s_lru.Last.Value;
                    s_lru.RemoveLast();
                    Bytes -= s_map[k].bytes;
                    s_map.Remove(k);
                }
            }
        }

        // ------------------------------------------------------------------ 中身のハッシュ (64 bit)
        public static ulong Hash<T>(T[] a, ulong seed = 0) where T : unmanaged =>
            a == null ? 0x6A09E667F3BCC908UL ^ seed : Hash(MemoryMarshal.AsBytes(a.AsSpan()), seed ^ (ulong)a.Length);

        public static ulong Hash(ReadOnlySpan<byte> bytes, ulong seed = 0)
        {
            const ulong M = 0x9E3779B97F4A7C15UL;
            ulong h = seed ^ 0xCBF29CE484222325UL ^ (ulong)bytes.Length * M;
            var words = MemoryMarshal.Cast<byte, ulong>(bytes);
            for (int i = 0; i < words.Length; i++)
            {
                h = (h ^ words[i]) * M;
                h ^= h >> 31;
            }

            for (int i = words.Length * 8; i < bytes.Length; i++) h = (h ^ bytes[i]) * M;
            h ^= h >> 33;
            h *= 0xFF51AFD7ED558CCDUL;
            h ^= h >> 33;
            return h;
        }

        public static string Key(params object[] parts) => string.Join("|", parts);
    }
}
