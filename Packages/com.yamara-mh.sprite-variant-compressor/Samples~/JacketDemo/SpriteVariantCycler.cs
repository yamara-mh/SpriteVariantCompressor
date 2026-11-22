using SpriteVariantCompressor;
using UnityEngine;

/// <summary>一定間隔で色違いを切り替えるデモ。</summary>
public class SpriteVariantCycler : MonoBehaviour
{
    public SpriteVariantRenderer target;
    public float interval = 1f;

    float _t;

    void Update()
    {
        if (target == null || target.VariantSet == null || interval <= 0) return;
        _t += Time.deltaTime;
        if (_t < interval) return;
        _t = 0;
        target.Variant = (target.Variant + 1) % Mathf.Max(1, target.VariantSet.VariantCount);
    }
}
