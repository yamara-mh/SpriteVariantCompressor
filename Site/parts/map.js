// 区画のマップ: 実際に作ったセットの区画を、Unity の「結果」タブと同じ色の枠で描く。
import { add } from '../player/motion.js';

/** variant 番目の色違いの枠。{ shrunk, magnified, source, reused, own } の <g> を返す。 */
export function areaMap(parent, assets, box, variant) {
  const { facts, size, height } = assets;
  const svg = add(parent, 'svg', { class: 'at map', ...box, h: box.w, viewBox: `0 0 ${size} ${size}` });
  const groups = Object.fromEntries(['shrunk', 'magnified', 'source', 'reused', 'own'].map((k) => [k, add(svg, 'g', { class: `map-${k}` })]));
  const used = facts.blocks.filter((b) => b.w >= 8 && (b.variants === 'all' || b.variants.split(',').includes(String(variant))));
  for (const b of used) {
    const rect = (kind, x = b.imgX, y = b.imgY) => add(groups[kind], 'rect', { x, y, w: b.w, h: b.h });
    if (b.kind === 'shared') {
      rect('reused');
      rect('source', b.srcX, height - b.srcY - b.h);
    } else if (b.variants !== 'all') rect('own');
    else if (b.texScaleX * b.texScaleY > 1.01) rect('magnified');
    else if (b.texScaleX * b.texScaleY < 0.99) rect('shrunk');
  }
  return groups;
}
