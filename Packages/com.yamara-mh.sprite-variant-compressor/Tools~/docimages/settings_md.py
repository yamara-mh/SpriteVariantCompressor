"""README の「設定の項目」の節を、設定画面の定義 (SVCSettingsGUI.cs) とツールチップ (SVCTexts.cs) から作る。

使い方: python settings_md.py <出力.md>
項目の並び・まとまり・「詳しい設定」・自動調整の対象は設定画面と同じ。説明はツールチップの文。
Documentation~/images/item_<フィールド名>.png があれば、その項目の比較画像として貼る。
"""
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
PKG = os.path.normpath(os.path.join(HERE, '..', '..'))
IMG = 'Packages/com.yamara-mh.sprite-variant-compressor/Documentation~/images'

# 既定値の書き方 (設定の既定値と同じ。表示用)
DEFAULTS = {
    'autoTune': 'オフ', 'autoTuneMinutes': '1.0 分', 'autoTuneBalance': '0.5', 'originalFidelity': '100 (0〜100)',
    'autoTuneDownscale': 'オフ', 'indexBlock': 'ASTC 8x8', 'noVariants': 'オフ (元画像が 1 枚のときだけ出る)',
    'gridSize': '32 (16 / 32 / 48 / 64)', 'paletteFormat': 'ASTC 4x4', 'rdoLz4': '0 (0〜100)', 'uniformBlockDeltaE': 'ΔE 1 (0〜5)',
    'downscale': '1 (0.1〜1)', 'downscaleMethod': '復元に合わせて強調', 'optimizeImage': '25 (0〜100)', 'cropToContent': 'オフ',
    'useSkinning': 'オフ', 'alignVariants': 'オン', 'diceBlockSize': '16 px', 'reuseBlocks': 'オン', 'shareDeltaE': 'ΔE 3 (0〜30)',
    'mirrorDeltaE': 'ΔE 10 (0〜50)', 'mirrorFlipExceptDiff': 'オフ (オリジナル維持度 50 以下でオン)', 'noiseTolerance': '50 %',
    'shareCenterLooseness': '1 (0〜3)', 'shareByLines': 'オフ (オリジナル維持度 100 未満でオン)',
    'shareClumpTolerance': '0 (0〜1。オリジナル維持度で決まる)', 'shareLooseness': '0 (0〜1。オリジナル維持度で決まる)',
    'mirrorBlendWidth': '4 px (0〜16)', 'featherAlongSurfaces': 'オフ (オリジナル維持度 100 未満でオン)', 'shiftShare': 'オン',
    'shrinkSimpleAreas': 'オン', 'shrinkDeltaE': 'ΔE 3 (0〜25。ポイントでは ΔE 1)', 'magnifyComplexAreas': 'オン',
    'magnifyLambda': '0.02 (0.005〜0.2)', 'magnifyMode': 'ブロック基準', 'magnifyFactor': 'ブロック基準で決まる倍率 (手動なら 1.1〜2)',
    'seamBlend': '100 %', 'sameSpotDeltaE': 'ΔE 5 (0〜30)', 'differenceThreshold': '0.3 (0.02〜0.9)', 'differenceMinPixels': '8 px (1〜256)',
    'differenceDilate': '2 px (0〜8)', 'variantSpread': '30 %', 'paletteRefinePasses': '1 回 (0〜3)', 'somContrastWeight': '32 (0〜64)',
    'somBlendSamples': '0.5 (0〜1)', 'somFinalSigma': '0.6 (0.3〜4)', 'somIterations': '50 回 (10〜100)', 'somSamples': '40,000',
    'smoothness': '0.0001', 'smoothIterations': '30 回 (0〜100)', 'paletteSmoothness': '0.001', 'seed': '1',
    'filterMode': 'バイリニア', 'snapPaletteCoords': 'オン', 'noPadding': 'オフ (ポイントではオン)', 'edgeInset': '0.05 (0〜0.5)',
    'pixelsPerUnit': 'オフ (先頭の元画像と同じ)', 'pivot': '元画像と同じ', 'meshType': 'Tight', 'generatePhysicsShape': 'オフ',
    'generateUiMaterial': 'オフ', 'variantMaterials': 'オフ', 'baselineBlock': 'ASTC 8x8', 'qualityMetric': 'FLIP',
    'measureQuality': 'オン', 'measureBaseline': 'オン', 'compressionQuality': '100 (0〜100)', 'gridSearch': '10 (0〜100)',
    'precision': '100 (0〜100)', 'lz4AwareCost': 'オン',
}

# 区画のマップ (枠の付いた図) も見せる項目と、その画像・説明
MAPS = {
    'alignVariants': ('align', '区画のマップ: オフだと、ずれた分が「色違い特有のブロック」(白枠) になり容量が倍になる'),
    'diceBlockSize': ('dice', '区画のマップ: 紫の線が帯と区間'),
    'shareDeltaE': ('share', '区画のマップ: 緑 = 共有元、黄 = 共有先'),
    'mirrorDeltaE': ('mirror', '区画のマップ: 黄 = 反対側の反転として共有したブロック。星のまわりは共有しない'),
    'shrinkDeltaE': ('shrink', '区画のマップ: 赤 = 縮小記録した所'),
    'magnifyLambda': ('magnify', '区画のマップ: 青 = 拡大記録した所'),
    'sameSpotDeltaE': ('variant_blocks', '区画のマップ: 白枠 = 色違い特有のブロック'),
}


def load():
    gui = open(os.path.join(PKG, 'Editor', 'SVCSettingsGUI.cs'), encoding='utf-8').read()
    txt = open(os.path.join(PKG, 'Editor', 'SVCTexts.cs'), encoding='utf-8').read()
    start = gui.index('// ================================================================ 画像ごと')
    end = gui.index('\n        }', gui.index('P(SVCTexts.Lz4AwareCost'))
    groups = []
    for m in re.finditer(r'G\("(\w+)", (\w+), "([^"]+)"|P\(SVCTexts\.(\w+), [^,]+, "([^"]+)",(.*?)\);\s*$|// =+ (\S+)',
                         gui[start:end], re.M | re.S):
        if m.group(7):
            groups.append(('tab', m.group(7)))
        elif m.group(1):
            groups.append(('group', m.group(3)))
        else:
            name, field, rest = m.group(4), m.group(5).split(' ')[0], m.group(6)
            lm = re.search(r'\b' + name + r'\s*=\s*(new\s+)?\w+\(\s*"([^"]*)",\s*"[^"]*",\s*"((?:[^"\\]|\\.)*)"(?:,\s*"((?:[^"\\]|\\.)*)")?(?:,\s*"((?:[^"\\]|\\.)*)")?', txt, re.S)
            if lm:
                g = lm.groups()
                # new LocText(日本語, 英語, 説明, 英語の説明) は説明だけ。S(日本語, 英語, 説明, 良い点, 注意点) は全部
                parts = (g[1], g[2], '', '') if g[0] else g[1:]
            else:
                parts = (name, '', '', '')
            groups.append(('item', field, parts, 'detail: true' in rest, 'auto: true' in rest))
    return groups


def para(s):
    return s.replace('\\n', '\n\n').replace('\\"', '"').strip()


def slug(h):
    h = h.strip().lower()
    return re.sub(r'\s', '-', re.sub(r'[^\w\- ]', '', h))


def main(out):
    lines = []
    for e in load():
        if e[0] == 'tab':
            lines.append('### %s' % ('画像ごとの設定' if e[1] == '画像ごと' else 'プロジェクト共通の設定'))
            lines.append('')
            continue
        if e[0] == 'group':
            lines.append('#### %s' % e[1])
            lines.append('')
            continue
        _, field, (label, desc, merit, demerit), detail, auto = e
        lines.append('##### %s' % label)
        lines.append('')
        tags = ['**既定**: ' + DEFAULTS.get(field, '')]
        if auto:
            tags.append('自動調整で決まる')
        if detail:
            tags.append('「詳しい設定」の中')
        lines.append('> ' + '　／　'.join(tags))
        lines.append('')
        lines.append(para(desc))
        lines.append('')
        if merit:
            lines.append('- **良い点**: ' + para(merit).replace('\n\n', ' '))
        if demerit:
            lines.append('- **注意点**: ' + para(demerit).replace('\n\n', ' '))
        if merit or demerit:
            lines.append('')
        img = os.path.join(PKG, 'Documentation~', 'images', 'item_%s.png' % field)
        if os.path.exists(img):
            lines.append('<p align="center"><img src="%s/item_%s.png" alt="%s"></p>' % (IMG, field, label))
            lines.append('')
        if field in MAPS:
            name, cap = MAPS[field]
            lines.append('<details><summary>%s</summary>\n\n<p align="center"><img width="100%%" src="%s/%s.png" alt="%s"></p>\n\n</details>' % (cap, IMG, name, cap))
            lines.append('')
    open(out, 'w', encoding='utf-8', newline='\n').write('\n'.join(lines))


if __name__ == '__main__':
    main(sys.argv[1])
