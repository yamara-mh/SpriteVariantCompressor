using System;
using System.Collections.Generic;
using System.Diagnostics;
using SpriteVariantCompressor.Editor.Core;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>
    /// waifu2x の畳み込みを GPU (コンピュートシェーダー) で行う。入力の用意と 8 ビットにまとめる所は CPU のまま。
    /// 使えない環境や、CPU より遅そうなときは CPU で計算する。
    /// </summary>
    internal sealed unsafe partial class Upscaler
    {
        const string ShaderGuid = "5b0e3d7a92c14f6fa8d1c7e46b3f2095";
        /// <summary>1 度に読み戻す区画の数と、1 度に計算する絵の数 (1 区画 = 色と、半透明があれば不透明度で 1〜2 枚)。</summary>
        const int Chunk = 32, Batch = 8;
        /// <summary>1 枚あたりこれより遅い GPU (内蔵 GPU など) は、次から使わない。</summary>
        const double SlowMs = 30;

        static bool s_gpuOff;
        static uint4[] s_gpuModel;
        static float4[] s_gpuLast;
        bool _useGpu;
        static bool GpuUsable => !s_gpuOff && GpuBmu.Available;

        /// <summary>区画を GPU で計算する。戻り値 = 済んだ区画の数 (残りは CPU で)。</summary>
        int RunGpu(ref Ctx c, int count)
        {
            if (!_useGpu || count < 2 || !InternalEditorUtility.CurrentThreadIsMainThread() || !GpuUsable) return 0;
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(AssetDatabase.GUIDToAssetPath(ShaderGuid));
            if (cs == null) return 0;
            const int In = Tile + 2 * Margin, InSize = In * In * 2, OutSize = 4 * Tile * Tile;
            const int WorkSize = (In - 12) * (In - 12) * 64; // 一番大きいのは最後の畳み込みの出力
            ComputeBuffer input = null, output = null, weights = null, last = null, a = null, b = null;
            var slots = new NativeArray<float4>(Chunk * 2 * InSize, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            var result = new float4[Chunk * 2 * OutSize];
            var jobs = new int[Chunk];
            int finished = 0;
            try
            {
                if (s_gpuModel == null) GpuModel();
                input = new ComputeBuffer(Chunk * 2 * InSize, 16);
                output = new ComputeBuffer(Chunk * 2 * OutSize, 16);
                weights = new ComputeBuffer(s_gpuModel.Length, 16);
                a = new ComputeBuffer(Batch * WorkSize, 16);
                b = new ComputeBuffer(Batch * WorkSize, 16);
                last = new ComputeBuffer(s_gpuLast.Length, 16);
                weights.SetData(s_gpuModel);
                last.SetData(s_gpuLast);
                int conv = cs.FindKernel("Conv"), deconv = cs.FindKernel("Deconv");
                var tiles = c.tiles;
                fixed (int* j = jobs)
                fixed (float4* r = result)
                    while (finished < count)
                    {
                        var time = Stopwatch.StartNew();
                        int n = Math.Min(Chunk, count - finished);
                        c.tiles = tiles + finished;
                        c.input = (float4*)slots.GetUnsafePtr();
                        c.jobs = j;
                        c.output = r;
                        BurstOps.Run(PrepareF, ref c, n);
                        // 計算の要る絵だけを前に詰める
                        int total = 0;
                        for (int i = 0; i < n; i++)
                        {
                            int kind = j[i];
                            j[i] = kind == 0 ? -1 : total * 2 + (kind - 1);
                            for (int s = 0; s < kind; s++, total++)
                                if (total != i * 2 + s) UnsafeUtility.MemCpy(c.input + total * InSize, c.input + (i * 2 + s) * InSize, InSize * 16L);
                        }

                        if (total > 0)
                        {
                            input.SetData(slots, 0, 0, total * InSize);
                            for (int at = 0; at < total; at += Batch)
                            {
                                int m = Math.Min(Batch, total - at), size = In, ci = 2, w = 0;
                                ComputeBuffer from = input, to = a;
                                for (int l = 0; l < Layers; l++)
                                {
                                    int co = Chan(l + 1) / 8;
                                    cs.SetInt("_N", size);
                                    cs.SetInt("_Ci", ci);
                                    cs.SetInt("_Co", co);
                                    cs.SetInt("_InOffset", l == 0 ? at * InSize : 0);
                                    cs.SetInt("_OutOffset", 0);
                                    cs.SetInt("_WOffset", w);
                                    cs.SetBuffer(conv, "_In", from);
                                    cs.SetBuffer(conv, "_Out", to);
                                    cs.SetBuffer(conv, "_Weights", weights);
                                    size -= 2;
                                    cs.Dispatch(conv, (size + 7) / 8, (size + 7) / 8, m * co);
                                    w += co * (2 + 36 * ci);
                                    ci = co * 2;
                                    (from, to) = (to, l == 0 ? b : from);
                                }

                                cs.SetInt("_N", size);
                                cs.SetInt("_Ci", ci);
                                cs.SetInt("_D", 2 * Tile);
                                cs.SetInt("_InOffset", 0);
                                cs.SetInt("_OutOffset", at * OutSize);
                                cs.SetBuffer(deconv, "_In", from);
                                cs.SetBuffer(deconv, "_Out", output);
                                cs.SetBuffer(deconv, "_Last", last);
                                cs.Dispatch(deconv, 2 * Tile / 8, 2 * Tile / 8, m);
                                GL.Flush(); // 遅い GPU で、1 度に送る計算が長くなりすぎないように
                            }

                            output.GetData(result, 0, 0, total * OutSize);
                            BurstOps.Run(ComposeF, ref c, n);
                        }

                        finished += n;
                        // 最初の 1 回はシェーダーの準備を含むので、判断に使わない
                        if (s_warm && total >= Batch && time.Elapsed.TotalMilliseconds / total > SlowMs)
                        {
                            s_gpuOff = true;
                            break;
                        }

                        s_warm |= total > 0;
                    }
            }
            catch (Exception e)
            {
                GpuBmu.Disable(e);
            }
            finally
            {
                input?.Release();
                output?.Release();
                weights?.Release();
                last?.Release();
                a?.Release();
                b?.Release();
                slots.Dispose();
            }

            return finished;
        }

        static bool s_warm;

        /// <summary>重みを、シェーダーが順に読む並び (Waifu2x.compute の _Weights と _Last) にする。もとが半精度なので、詰めても値は変わらない。</summary>
        static void GpuModel()
        {
            var res = new List<uint4>();
            int at = 0;
            float4 Read(int i) => new float4(s_model[i], s_model[i + 1], s_model[i + 2], s_model[i + 3]);
            for (int l = 0; l < Layers; l++)
            {
                int ci = Chan(l), co = Chan(l + 1);
                for (int o = 0; o < co; o += 8)
                {
                    res.Add(math.asuint(Read(at + o)));
                    res.Add(math.asuint(Read(at + o + 4)));
                    for (int i = 0; i < 9 * ci; i++)
                    {
                        int w = at + co + i * co + o;
                        res.Add(math.f32tof16(Read(w)) | math.f32tof16(Read(w + 4)) << 16);
                    }
                }

                at += co + 9 * ci * co;
            }

            var end = new List<float4> { new float4(s_model[at], s_model[at + 1], s_model[at + 2], 0) };
            for (int i = at + 3; i < s_model.Length; i += 4) end.Add(Read(i));
            s_gpuLast = end.ToArray();
            s_gpuModel = res.ToArray();
        }
    }
}
