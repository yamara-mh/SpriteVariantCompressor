using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.U2D.Sprites;
using UnityEngine;

namespace SpriteVariantCompressor.Editor
{
    /// <summary>インデックス画像 (Sprite) の輪郭・Physics Shape を設定する。</summary>
    public static class IndexSpriteUtil
    {
        /// <summary>
        /// 輪郭 (Custom Outline) と Physics Shape をインポーターに設定する (再インポートは呼び出し側で)。
        /// インデックスの A はアルファではないので、元画像のアルファから作った輪郭を渡す。
        /// </summary>
        public static void ApplyOutline(TextureImporter importer, List<Vector2[]> outline)
        {
            if (importer == null || outline == null || outline.Count == 0) return;
            try
            {
                var factory = new SpriteDataProviderFactories();
                factory.Init();
                var dp = factory.GetSpriteEditorDataProviderFromObject(importer);
                dp.InitSpriteEditorDataProvider();
                var rects = dp.GetSpriteRects();
                if (rects == null || rects.Length == 0) return;
                var id = rects[0].spriteID;
                dp.GetDataProvider<ISpriteOutlineDataProvider>()?.SetOutlines(id, outline);
                dp.GetDataProvider<ISpritePhysicsOutlineDataProvider>()?.SetOutlines(id, outline);

                dp.Apply();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[SpriteVariantCompressor] " + SVCLoc.T("輪郭を設定できませんでした: ", "Could not set the outline: ") + e.Message);
            }
        }
    }

    /// <summary>新しく作ったインデックス画像の最初のインポートで、インポート設定を整える。</summary>
    sealed class SpriteVariantIndexPostprocessor : AssetPostprocessor
    {
        void OnPreprocessTexture()
        {
            if (!SpriteVariantBuilder.TryTakePendingIndex(assetPath, out var info)) return;
            SpriteVariantBuilder.ConfigureIndexImporter((TextureImporter)assetImporter, info.settings, info.ppu, info.pivot, true, info.diced);
        }
    }
}
