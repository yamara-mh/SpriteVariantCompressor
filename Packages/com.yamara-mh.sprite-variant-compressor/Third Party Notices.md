# Third Party Notices

このパッケージには、次のソフトウェアの考え方を書き直したコードと、学習済みのモデルが含まれます。 / This package contains code adapted from, and a trained model of, the following software.

## AMD FidelityFX Super Resolution 1 (EASU)

フィルターモード「FSR 1」の拡大 (`Runtime/Shaders/SpriteVariantCompressor.hlsl` の `SVC_Easu`、`Editor/Easu.cs`)。 / Used by the "FSR 1" filter mode.

https://github.com/GPUOpen-Effects/FidelityFX-FSR

```
Copyright (c) 2021 Advanced Micro Devices, Inc. All rights reserved.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```

## waifu2x (upconv_7, anime style art, 2x)

「waifu2x の参考度合い」の学習済みモデル (`Editor/Waifu2x.bytes`。waifu2x-ncnn-vulkan に同梱の ncnn 形式。中身は変えていません)。計算は `Editor/Upscaler.cs` で書き直したものです。 / The trained model used by "waifu2x reference strength", unmodified, in the ncnn format shipped with waifu2x-ncnn-vulkan. The inference code in `Editor/Upscaler.cs` is our own.

https://github.com/nagadomi/waifu2x / https://github.com/nihui/waifu2x-ncnn-vulkan

```
The MIT License (MIT)

Copyright (c) 2015 nagadomi
Copyright (c) 2019 nihui

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```
