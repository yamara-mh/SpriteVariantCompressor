using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace SpriteVariantCompressor
{
    /// <summary>
    /// 描いているカメラの画面が、あとで FSR 1 で拡大される (URP の Render Scale が 1 未満で、Upscaling Filter が FSR) かをシェーダーに伝える。
    /// 設定の「画面全体の FSR 1 に任せる」がオンのセットは、そのときだけ画像側の FSR 1 を使わない。
    /// カメラの描画が終わると 0 に戻すので、カメラを使わない Overlay の Canvas (拡大されたあとの画面に描かれる) では、画像側の FSR 1 が使われる。
    /// </summary>
    static class ScreenFsr
    {
        static readonly int Id = Shader.PropertyToID("_SVC_ScreenFsr");

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
#endif
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Init()
        {
            RenderPipelineManager.beginCameraRendering -= Begin;
            RenderPipelineManager.endCameraRendering -= End;
            RenderPipelineManager.beginCameraRendering += Begin;
            RenderPipelineManager.endCameraRendering += End;
            Shader.SetGlobalFloat(Id, 0);
        }

        /// <summary>このカメラの画面が FSR 1 で拡大されるか。シーンビューは縮小されない。</summary>
        internal static bool Upscaled(Camera camera) =>
            camera.cameraType == CameraType.Game && GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp &&
            urp.upscalingFilter == UpscalingFilterSelection.FSR && urp.renderScale <= 0.95f; // URP は 1 との差が 0.05 未満なら縮小しない

        static void Begin(ScriptableRenderContext context, Camera camera) => Shader.SetGlobalFloat(Id, Upscaled(camera) ? 1 : 0);

        static void End(ScriptableRenderContext context, Camera camera) => Shader.SetGlobalFloat(Id, 0);
    }
}
