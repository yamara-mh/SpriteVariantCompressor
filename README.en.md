<h1 align="center">Sprite Variant Compressor</h1>

<p align="center">
  A Unity package that packs color variants of an image into one shared index texture plus a small palette per variant.
</p>

<p align="center">
  <img width="100%" src="Docs/images/hero.png" alt="Five color variants become one index texture and five palettes">
</p>

<div align="center" markdown="1">

[日本語](README.md) &#124; English

</div>

> [!WARNING]
> **This is a prototype.** It has only been checked in the Unity Editor on Windows and **has not been tested on real devices (iOS, Android, etc.)**. Before using it in a product, check rendering, variant switching and performance on your target devices. Settings and file formats may change without notice.

## Features

- Five color variants take roughly 20 % of the original size. Each extra variant adds only about 1 KB (its palette)
- Quality equal to or better than compressing the source images directly with ASTC 8x8 (measured with the bundled sample)
- Variants that differ in part of the picture (expressions, badges) are supported: only the different parts are stored separately
- Works with SpriteRenderer and uGUI. Mixing many variants barely increases SetPass calls (SRP Batcher)
- Can search for settings that suit your images
- The settings UI is available in English and Japanese

**Requirements**: Unity 6.3 or later, URP 17.3 or later. The Built-in Render Pipeline and URP 2D lighting are not supported.

## Install

Package Manager → `+` → **Add package from git URL...**

```
https://github.com/yamara-mh/SpriteVariantCompressor.git?path=/Packages/com.yamara-mh.sprite-variant-compressor
```

To modify the code, import the `.unitypackage` from [Releases](https://github.com/yamara-mh/SpriteVariantCompressor/releases) instead. It goes into `Assets/SpriteVariantCompressor`.

## Quick start

1. Add PNGs of the color variants to your project. They must all be the same size.
2. Select them in the Project window, then right-click → **Create → Sprite Variant Compressor → Variant Set From Selection**. A `.svcset` file is created.
3. Select the `.svcset` and press **Build** in the Inspector. Settings are not saved until you build.
4. Show it:
   - **SpriteRenderer**: add **Sprite Variant Renderer**, then assign the set and a variant number.
   - **uGUI**: turn on the uGUI material option, build, then add **Sprite Variant Image**. Mask and RectMask2D (including Softness) work.

```csharp
using SpriteVariantCompressor;

var sv = GetComponent<SpriteVariantRenderer>();
sv.Variant = 2;                 // by number
sv.SetVariant("jacket_teal");   // by name (source file name)
```

## Limitations

- Not tested on real devices.
- Do not put the index texture into a Sprite Atlas. It will break.
- Mipmaps are not supported, so sprites shrunk to about 1/3 or less may flicker.
- Drawing reads textures several times more often than a normal sprite. It is not suited to many full-screen layers.

## More information

The detailed documents are in Japanese only: the [user guide](README.md) and the [package README](Packages/com.yamara-mh.sprite-variant-compressor/README.md) (how it works, API, all settings).

## License

[MIT](LICENSE). Third-party notices: [Third Party Notices.md](https://github.com/yamara-mh/SpriteVariantCompressor/blob/main/Packages/com.yamara-mh.sprite-variant-compressor/Third%20Party%20Notices.md)
