"""設定の項目の説明 (リポジトリの Docs/settings-*.md と、README の代表的な項目。画像つきの人向け) と、
AI エージェント向けの設定一覧 (パッケージの Documentation~/SettingsReference.md。画像なし) を、設定画面の定義 (SVCSettingsGUI.cs) とツールチップ (SVCTexts.cs) から作る。

使い方: python settings_md.py <README に入れる節の出力.md>
項目の並び・まとまり・「詳しい設定」・自動調整の対象は設定画面と同じ。説明はツールチップの文。
Docs/images/item_<フィールド名>.png があれば、その項目の比較画像として貼る。
"""
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, '..', '..'))
PKG = os.path.join(ROOT, 'Packages', 'com.yamara-mh.sprite-variant-compressor')

# 既定値の書き方 (設定の既定値と同じ。表示用)
DEFAULTS = {
    'autoTune': 'オフ', 'autoTuneMinutes': '5.0 分', 'autoTuneTrials': '3 回 (1〜40)', 'autoTuneMinDb': '−1 dB (−10〜+10)', 'autoTuneGoalDb': '0 dB (−10〜+10)', 'autoTuneTradeoff': '1 (0〜4。0 = 使わない)', 'originalFidelity': '100 (0〜100)',
    'indexBlock': 'ASTC 8x8', 'noVariants': 'オフ (色違いが 1 つのときだけ効く)',
    'gridSize': '32 × 32 (8〜72。設定画面では、パレットの圧縮で無駄の出ない大きさから選ぶ)', 'paletteFormat': 'ASTC 4x4', 'rdoDeltaE': 'ΔE 1 (0〜10)', 'uniformBlockDeltaE': 'ΔE 1 (0〜5)',
    'downscale': '1 (0.1〜1)', 'downscaleMethod': '復元に合わせて強調', 'optimizeEnabled': 'オン', 'optimizeSmoothDeltaE': 'ΔE 4 (0〜12。0 = しない)', 'optimizeFlatDeltaE': 'ΔE 0.5 (0〜3。0 = しない)', 'optimizeMirrorDeltaE': 'ΔE 2 (0〜6。0 = しない)',
    'optimizeRedrawPixels': '3 画素 (0〜16。0 = しない)', 'optimizeStrayDeltaE': 'ΔE 80 (10〜100。100 = しない)', 'optimizeSpotDeltaE': 'ΔE 8 (1〜10。10 = しない)', 'optimizeSeamDeltaE': 'ΔE 8 (1〜10。10 = しない)', 'cropToContent': 'オフ', 'sourceAntialias': '0 (0〜100。0 = しない。ポイントでは出ない)',
    'useSkinning': 'オフ', 'alignVariants': 'オン', 'diceBlockSize': '16 px', 'reuseBlocks': 'オン', 'shareDeltaE': 'ΔE 3 (0〜30)',
    'mirrorDeltaE': 'ΔE 10 (0〜50)', 'mirrorFlipExceptDiff': 'オフ (オリジナル維持度 50 以下でオン。自動調整では線対称の一致度が維持度を超えたらオン)', 'noiseTolerance': '50 %',
    'shareByLines': 'オフ (オリジナル維持度 100 未満でオン)',
    'shareClumpTolerance': '0 (0〜1。オリジナル維持度で決まる)', 'shareLooseness': '0 (0〜1。オリジナル維持度で決まる)',
    'mirrorBlendWidth': '4 px (0〜16)', 'shiftShare': 'オン',
    'shrinkSimpleAreas': 'オン', 'shrinkDeltaE': 'ΔE 2 (0〜25。ポイントでは ΔE 1)', 'shrinkMaxInfo': '4 (0〜10。10 = 見ない)', 'magnifyComplexAreas': 'オン',
    'magnifyLambda': '0.02 (0.01〜0.2)', 'magnifyPattern': '50 (0〜100。0 = しない)', 'upscaleHint': '50 (0〜100。0 = 使わない。ポイントでは出ない)', 'magnifyMode': 'ブロック基準',
    'seamBlend': '100 %', 'sameSpotDeltaE': 'ΔE 5 (0〜30)', 'differenceThreshold': '0.3 (0.02〜0.9)', 'differenceMinPixels': '8 px (1〜256)',
    'differenceDilate': '2 px (0〜8)', 'paletteRefinePasses': '1 回 (0〜3)', 'somContrastWeight': '32 (0〜64)',
    'somBlendSamples': '0.5 (0〜1)', 'somFinalSigma': '0.6 (0.3〜4)', 'somIterations': '50 回 (10〜100)', 'somSamples': '40,000',
    'smoothness': '0.0001', 'smoothIterations': '30 回 (0〜100)', 'paletteSmoothness': '0.001', 'seed': '1',
    'filterMode': 'バイリニア', 'easuUse': 'バイリニアと使い分ける (FSR 1 のときだけ出る)', 'easuMaxScale': '0.99 (0.1〜1。「一定以下の倍率で使う」のときだけ出る)', 'leaveFsrToScreen': 'オフ (FSR 1 のときだけ出る)', 'snapPaletteCoords': 'オン', 'noPadding': 'オフ (ポイントではオン)',
    'pixelsPerUnit': 'オフ (先頭の元画像と同じ)', 'pivot': '元画像と同じ', 'meshType': 'Tight', 'generatePhysicsShape': 'オフ',
    'generateUiMaterial': 'オフ', 'variantMaterials': 'オフ', 'baselineBlock': 'ASTC 8x8', 'qualityMetric': 'FLIP',
    'measureQuality': 'オン', 'measureBaseline': 'オン', 'compressionQuality': '100 (0〜100)', 'gridSearch': '10 (0〜100)',
    'precision': '100 (0〜100)', 'lz4AwareCost': 'オン', 'seedTries': '3 (1〜8)',
    'colorMethod': '自動判定 (色違いが 2 つ以上のときだけ出る)', 'sharedTolerance': '5 (1〜40)', 'sharedMiddle': '140 (0〜300。0 = 使わない)',
    'sharedMapCell': '14 px (設定画面では 6 / 8 / 10 / 14 / 20 / 28 から選ぶ。枚数が多いときは、地図の高さが 4096 に収まるように自動で広げる)',
    'sharedMapFormat': '自動 (`-1` = 自動、`0` = 無圧縮、`4`・`5`・`6`・`8`・`10`・`12` = ASTC のブロックの一辺)',
    'sizeTarget': '0 = 決めない (0〜100。単純描画のときだけ出る)',
}

# AI エージェント向けの一覧だけに足す説明 (画面の文には無い、値の意味・古い書き方など)
AGENT_NOTES = {
    'rdoDeltaE': '0.108 までの `rdoLz4` (0〜100) も読める (`rdoDeltaE` = `rdoLz4` × 0.0258)。新しく書くときは使わない。',
    'optimizeEnabled': '`false` なら、下の `optimize…` の値を渡しても使わない (値は残る)。7 項目がどれも「しない」の設定は、読み込むと `false` になる (固定・自動調整のときを除く) ので、値を渡して使うときは `true` も一緒に渡す。',
    'optimizeSmoothDeltaE': '0.108 までの `optimizeImage` (0〜100) も読める (7 つの項目へ振り分ける。25 が今の既定とほぼ同じ、0 は全部しない)。新しく書くときは使わない。',
    'noVariants': '色違いが 2 つ以上・追加の色違いで `true` にしても、エラーにならずオフとして作る (設定には `true` のまま残る)。',
    'colorMethod': '値: 0 = 自動判定、1 = カラーパレット、2 = カラーシフト。0.102 までの `sharedBackground: true` は、0 のときだけ 2 と同じ意味で読む (新しく書くときは使わない)。',
    'sharedTolerance': '自動調整は、既定で得が小さいときは 12 くらいまで上げる。',
    'seedTries': '自動調整の速い試行では 1 つだけ使い、選んだ設定で作り直すときに試す。',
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
    for m in re.finditer(r'G\("(\w+)", (\w+), "([^"]+)"|P\(SVCTexts\.(\w+), [^,]+, "([^"]+)",(.*?)\)(?:\.\w+ = \w+)?;\s*$|// =+ (\S+)',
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


# 分けて書くファイル: (ファイル名, 題, 入れるまとまり)
FILES = [
    ('settings-basic.md', '基本の設定', ['おまかせ', '圧縮とパレット', '画像の前処理', '画像の最適加工']),
    ('settings-sharing.md', '詰め方と共有', ['詰め方と共有']),
    ('settings-detail.md', '区画ごとの解像度・色違い・パレットの学習', ['区画ごとの解像度', '色違いごとに形が違う部分', 'パレットの学習 (ふだんは触らなくてよい)']),
    ('settings-project.md', 'プロジェクト共通の設定', ['描き方', 'Sprite', 'いっしょに作るマテリアル', '画質の目安と測り方', 'ビルドの丁寧さ']),
]
# README に載せる代表的な項目
README_ITEMS = ['autoTune', 'autoTuneMinDb', 'autoTuneGoalDb', 'autoTuneTradeoff', 'originalFidelity', 'indexBlock', 'gridSize', 'downscale', 'filterMode']
DOC = 'Docs'


def item_lines(field, label, desc, merit, demerit, detail, auto, img, head):
    lines = [head + ' ' + label, '']
    tags = ['**既定**: ' + DEFAULTS.get(field, '')]
    if auto:
        tags.append('自動調整で決まる')
    if detail:
        tags.append('「詳しい設定」の中')
    lines += ['> ' + '　／　'.join(tags), '', para(desc), '']
    if merit:
        lines.append('- **良い点**: ' + para(merit).replace('\n\n', ' '))
    if demerit:
        lines.append('- **注意点**: ' + para(demerit).replace('\n\n', ' '))
    if merit or demerit:
        lines.append('')
    if os.path.exists(os.path.join(ROOT, 'Docs', 'images', 'item_%s.png' % field)):
        lines += ['<p align="center"><img src="%s/item_%s.png" alt="%s"></p>' % (img, field, label), '']
    if field in MAPS:
        name, cap = MAPS[field]
        lines += ['<details><summary>%s</summary>\n\n<p align="center"><img width="100%%" src="%s/%s.png" alt="%s"></p>\n\n</details>' % (cap, img, name, cap), '']
    return lines


FIG_NOTE = ('比較画像は、ほかの項目は既定のまま、その項目だけを変えてビルドし、**描画結果の違いが一番大きい所**を切り出して並べたものです '
            '(左端の「全体」の赤枠がその場所)。見出しの下の数字は「ゲームに入る容量 (色違いすべての合計) / その色違いの画質 '
            '(FLIP、dB。大きいほど元画像に近い)」で、LZ4 向けの項目は配布サイズ (圧縮後) も書いています。下の段は元画像との差を 8 倍に強めて赤で示したもので、'
            '白いほど元画像に近いことを表します。容量・画質の差がわずか (おおよそ 1 KB・0.3 dB 未満) な所は、レイアウトの偶然でも同じくらい揺れるので、'
            '傾向だけを見てください。描画結果に違いが出ない項目や、見た目に関わらない項目は、画像を省いています。')


def main(readme_out):
    """Docs に分けたファイルを書き、readme_out に README の「代表的な設定」の節を書く。返り値: 見出しの slug → ファイル名。"""
    groups, cur = {}, None
    items = {}
    for e in load():
        if e[0] == 'tab':
            continue
        if e[0] == 'group':
            cur = e[1]
            groups[cur] = []
            continue
        groups[cur].append(e)
        items[e[1]] = (cur, e)
    where = {}
    for i, (fn, title, gs) in enumerate(FILES):
        lines = ['# 設定の項目: %s' % title, '',
                 '[← 使い方ガイド (README) に戻る](../README.md#設定の項目)', '',
                 'ほかの項目: ' + '　'.join(('**%s**' % t) if f == fn else '[%s](%s)' % (t, f) for f, t, _ in FILES), '',
                 FIG_NOTE, '']
        toc = []
        body = []
        for g in gs:
            body += ['## %s' % g, '']
            toc.append('- [%s](#%s)' % (g, slug(g)))
            where[slug(g)] = fn
            for _, field, (label, desc, merit, demerit), detail, auto in groups[g]:
                body += item_lines(field, label, desc, merit, demerit, detail, auto, 'images', '###')
                toc.append('    - [%s](#%s)' % (label, slug(label)))
                where[slug(label)] = fn
        lines += ['<details>', '<summary>この資料の目次</summary>', ''] + toc + ['', '</details>', ''] + body
        lines += ['---', '', 'ほかの項目: ' + '　'.join(('**%s**' % t) if f == fn else '[%s](%s)' % (t, f) for f, t, _ in FILES), '']
        open(os.path.join(ROOT, 'Docs', fn), 'w', encoding='utf-8', newline='\n').write('\n'.join(lines))
    # README の節
    r = []
    for field in README_ITEMS:
        g, (_, _, (label, desc, merit, demerit), detail, auto) = items[field]
        r += item_lines(field, label, desc, merit, demerit, detail, auto, DOC + '/images', '####')
    open(readme_out, 'w', encoding='utf-8', newline='\n').write('\n'.join(r))
    reference(groups)
    return where


def reference(groups):
    """AI エージェント向けの設定一覧 (画像なし。フィールド名・既定・説明・良い点・注意点)。"""
    lines = ['# Sprite Variant Compressor — 設定の一覧 (AI エージェント向け)', '',
             'ビルド設定 `SpriteVariantBuildSettings` の全項目を、設定画面と同じ順・同じまとまりで並べたものです。'
             '`SpriteVariantAgent.Build(path, overridesJson)` の上書きや `.svcset` の `settings` には、各項目の**フィールド名**を使います。'
             '説明は設定画面のツールチップと同じ文です。画像つきの説明は、リポジトリの `Docs/` (人向けの使い方ガイド) にあります。', '',
             '- 「自動調整で決まる」項目は、`autoTune` がオンのとき自動で決まります (上書きしても使われません)。',
             '- 「詳しい設定」は、設定画面で折りたたまれている項目です。', '']
    for fn, title, gs in FILES:
        lines += ['## %s' % title, '']
        for g in gs:
            lines += ['### %s' % g, '']
            for _, field, (label, desc, merit, demerit), detail, auto in groups[g]:
                tags = ['既定: ' + DEFAULTS.get(field, '')]
                if auto:
                    tags.append('自動調整で決まる')
                if detail:
                    tags.append('詳しい設定')
                lines += ['#### `%s` — %s' % (field, label), '', '(' + '／'.join(tags) + ')', '', para(desc), '']
                if merit:
                    lines.append('- 良い点: ' + para(merit).replace('\n\n', ' '))
                if demerit:
                    lines.append('- 注意点: ' + para(demerit).replace('\n\n', ' '))
                if field in AGENT_NOTES:
                    lines.append('- 補足: ' + AGENT_NOTES[field])
                if merit or demerit or field in AGENT_NOTES:
                    lines.append('')
    missing = [f for g in groups.values() for _, f, *_ in g if f not in DEFAULTS]
    if missing:
        sys.exit('DEFAULTS に既定値の無い項目があります: ' + ', '.join(missing))
    open(os.path.join(PKG, 'Documentation~', 'SettingsReference.md'), 'w', encoding='utf-8', newline='\n').write('\n'.join(lines))


if __name__ == '__main__':
    main(sys.argv[1])
