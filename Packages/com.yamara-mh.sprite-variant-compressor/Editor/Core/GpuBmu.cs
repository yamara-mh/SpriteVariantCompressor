using System;
using UnityEditor;
using UnityEngine;

namespace SpriteVariantCompressor.Editor.Core
{
    /// <summary>
    /// SOM の最近傍ノード (BMU) 探索を GPU (コンピュートシェーダー) で行う。
    /// サンプルは最初に 1 回だけ GPU に送り、ノードを更新するたびに BMU だけを読み戻す。
    /// GPU が使えない環境 (バッチモード、コンピュートシェーダー非対応) では TryCreate が null を返すので、
    /// 呼び出し側は CPU で計算する。メインスレッドから使うこと。
    /// </summary>
    public sealed class GpuBmu : IDisposable
    {
        // パッケージ (Packages/…) と .unitypackage (Assets/…) のどちらに置いても見つかるよう、GUID で探す
        const string ShaderGuid = "cec78b265be846aa91ef1246bdd12d6d";
        const int ThreadsPerGroup = 64;
        const int MaxGroupsPerDispatch = 65535;

        static ComputeShader s_shader;
        static bool s_failed;

        readonly ComputeShader _cs;
        readonly int _kernel;
        readonly int _count, _d, _groups;
        readonly bool _useW;
        ComputeBuffer _x, _w, _nodes, _out;

        /// <summary>GPU が使える状態か (最初の呼び出しでシェーダーを読み込む)。</summary>
        public static bool Available
        {
            get
            {
                if (s_failed || !SystemInfo.supportsComputeShaders || Application.isBatchMode) return false;
                if (s_shader == null) s_shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(AssetDatabase.GUIDToAssetPath(ShaderGuid));
                return s_shader != null;
            }
        }

        public static GpuBmu TryCreate(float[] samples, int count, int d, float[] weights = null, int groups = 1)
        {
            if (!Available || count <= 0 || groups <= 0 || d % groups != 0 || d > 4096) return null; // 4096 = シェーダーの共有メモリ (1 ノード分は必ず入ること)
            try
            {
                return new GpuBmu(samples, count, d, weights, groups);
            }
            catch (Exception e)
            {
                Disable(e);
                return null;
            }
        }

        /// <summary>GPU で失敗したら、このエディタセッション中は CPU に切り替える。</summary>
        public static void Disable(Exception e)
        {
            if (!s_failed) Debug.LogWarning("[SpriteVariantCompressor] GPU を使えないため CPU で計算します / falling back to CPU: " + e.Message);
            s_failed = true;
        }

        GpuBmu(float[] samples, int count, int d, float[] weights, int groups)
        {
            _cs = s_shader;
            // 次元が小さければレジスタ版 (速い)、大きければ共有メモリ版
            _kernel = _cs.FindKernel(d <= 64 && groups <= 16 ? "BmuSmall" : "Bmu");
            _count = count;
            _d = d;
            _x = new ComputeBuffer(count * d, sizeof(float));
            _x.SetData(samples, 0, 0, count * d);
            bool useW = weights != null;
            _w = new ComputeBuffer(useW ? count * groups : 1, sizeof(float));
            if (useW) _w.SetData(weights, 0, 0, count * groups);
            _out = new ComputeBuffer(count, sizeof(int));
            _groups = Math.Max(1, groups);
            _useW = useW;
        }

        /// <summary>全サンプルの BMU を求めて result (count) に書く。</summary>
        public void FindBmu(float[] nodes, int nodeCount, int[] result)
        {
            if (_nodes == null || _nodes.count != nodeCount * _d)
            {
                _nodes?.Release();
                _nodes = new ComputeBuffer(nodeCount * _d, sizeof(float));
            }

            _nodes.SetData(nodes, 0, 0, nodeCount * _d);
            // 複数の GpuBmu が同じシェーダーを使うので、毎回パラメータを設定し直す
            _cs.SetInt("_Count", _count);
            _cs.SetInt("_D", _d);
            _cs.SetInt("_Groups", _groups);
            _cs.SetInt("_GroupSize", Math.Max(1, _d / _groups));
            _cs.SetInt("_UseWeights", _useW ? 1 : 0);
            _cs.SetInt("_NodeCount", nodeCount);
            _cs.SetBuffer(_kernel, "_X", _x);
            _cs.SetBuffer(_kernel, "_W", _w);
            _cs.SetBuffer(_kernel, "_Nodes", _nodes);
            _cs.SetBuffer(_kernel, "_Out", _out);

            int groupsTotal = (_count + ThreadsPerGroup - 1) / ThreadsPerGroup;
            for (int start = 0; start < groupsTotal; start += MaxGroupsPerDispatch)
            {
                int n = Math.Min(MaxGroupsPerDispatch, groupsTotal - start);
                _cs.SetInt("_Offset", start * ThreadsPerGroup);
                _cs.Dispatch(_kernel, n, 1, 1);
            }

            _out.GetData(result, 0, 0, _count);
        }

        public void Dispose()
        {
            _x?.Release();
            _w?.Release();
            _nodes?.Release();
            _out?.Release();
            _x = _w = _nodes = _out = null;
        }
    }
}
