"""パッケージを .unitypackage にする (取り込むと Assets/SpriteVariantCompressor に入り、自由に書き換えられる)。

使い方: python make_unitypackage.py <出力ファイル.unitypackage>

入れるもの: Editor/・Runtime/ (.meta の GUID はそのまま)、README.md・CHANGELOG.md・Third Party Notices.md、リポジトリの LICENSE (LICENSE.md として)、Documentation~ (AI エージェント向けの資料。Documentation として)、Samples~/JacketDemo (Samples/JacketDemo として)。
.meta が無いファイル・フォルダには、パスから決まる GUID の .meta を作る (何度作っても同じ GUID になる)。
"""
import hashlib
import io
import os
import sys
import tarfile

REPO = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..'))
PKG = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', 'Packages', 'com.yamara-mh.sprite-variant-compressor'))
ROOT = 'Assets/SpriteVariantCompressor'


def guid_of(path):
    return hashlib.md5(('sprite-variant-compressor:' + path).encode('utf-8')).hexdigest()


def read_meta(src):
    m = src + '.meta'
    if os.path.exists(m):
        text = open(m, 'rb').read()
        for line in text.decode('utf-8').splitlines():
            if line.startswith('guid:'):
                return line.split(':', 1)[1].strip(), text
    return None, None


PNG_IMPORTER = '''TextureImporter:
  internalIDToNameTable: []
  externalObjects: {}
  serializedVersion: 13
  mipmaps:
    enableMipMap: 0
  textureType: 8
  textureShape: 1
  spriteMode: 1
  spritePixelsToUnits: 100
  spritePivot: {x: 0.5, y: 0.5}
  alphaIsTransparency: 1
  userData: 
  assetBundleName: 
  assetBundleVariant: 
'''


def default_meta(guid, folder, path=''):
    s = 'fileFormatVersion: 2\nguid: %s\n' % guid
    if path.lower().endswith('.png'):
        s += PNG_IMPORTER  # .meta が無い画像は Sprite (1 枚) として取り込む
    if folder:
        s += 'folderAsset: yes\nDefaultImporter:\n  externalObjects: {}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n'
    return s.encode('utf-8')


def collect():
    """(取り込み先のパス, 元のパス or None (フォルダ)) の一覧。"""
    items = [(ROOT, None)]
    def walk(src_dir, dst_dir):
        for name in sorted(os.listdir(src_dir)):
            if name.endswith('.meta') or name.endswith('~') or name.startswith('.'):
                continue
            s, d = os.path.join(src_dir, name), dst_dir + '/' + name
            if os.path.isdir(s):
                items.append((d, s))
                walk(s, d)
            else:
                items.append((d, s))
    for top in ['Editor', 'Runtime']:
        items.append((ROOT + '/' + top, os.path.join(PKG, top)))
        walk(os.path.join(PKG, top), ROOT + '/' + top)
    for f in ['README.md', 'CHANGELOG.md', 'Third Party Notices.md']:
        items.append((ROOT + '/' + f, os.path.join(PKG, f)))
    items.append((ROOT + '/LICENSE.md', os.path.join(REPO, 'LICENSE')))
    # AI エージェント向けの資料 (画像なし)。Documentation~ は取り込まれないので Documentation として入れる
    docs = os.path.join(PKG, 'Documentation~')
    items.append((ROOT + '/Documentation', None))
    walk(docs, ROOT + '/Documentation')
    sample = os.path.join(PKG, 'Samples~', 'JacketDemo')
    items.append((ROOT + '/Samples', None))
    items.append((ROOT + '/Samples/JacketDemo', sample))
    walk(sample, ROOT + '/Samples/JacketDemo')
    return items


def add(tar, name, data):
    info = tarfile.TarInfo(name)
    info.size = len(data)
    info.mtime = 0
    info.mode = 0o644
    tar.addfile(info, io.BytesIO(data))


def main(out):
    items = collect()
    seen = set()
    buf = io.BytesIO()
    with tarfile.open(fileobj=buf, mode='w:gz', format=tarfile.GNU_FORMAT) as tar:
        for dst, src in items:
            is_dir = src is None or os.path.isdir(src)
            guid, meta = read_meta(src) if src else (None, None)
            if guid is None:
                guid, meta = guid_of(dst), default_meta(guid_of(dst), is_dir, dst)
            if guid in seen:
                raise SystemExit('GUID が重複しています: ' + dst)
            seen.add(guid)
            if not is_dir:
                add(tar, guid + '/asset', open(src, 'rb').read())
            add(tar, guid + '/asset.meta', meta)
            add(tar, guid + '/pathname', dst.encode('utf-8'))
    open(out, 'wb').write(buf.getvalue())
    print('%s: %d 件, %d バイト' % (out, len(items), len(buf.getvalue())))


if __name__ == '__main__':
    main(sys.argv[1])
