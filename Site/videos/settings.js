import { item } from '../parts/item.js';
import { basic } from '../settings/basic.js';

const guide = item({
  id: 'guide', title: '比較画像の見方', compareOf: 'indexBlock',
  steps: [
    ['compare', 5.6, '設定の項目を、１つずつ紹介します。知りたい項目へは、下の一覧や検索から飛べます。'],
    ['compare', 7.4, '比較画像は、その項目だけを変えて作ったものです。設定名の下は、全色を合わせた容量と、画質です。'],
    ['compare', 5.4, '画質は大きいほど、差の図は白いほど、元画像に近くなります。'],
  ],
  compare: [['ASTC 4x4', '157,328 B', '26.4 dB'], ['ASTC 8x8 (既定)', '55,944 B', '24.5 dB'], ['ASTC 12x12', '46,692 B', '22.9 dB']],
});

export const settings = {
  id: 'settings',
  title: '各種項目解説',
  lead: '設定の項目を、1 つずつ短く説明します。知りたい項目だけを選んで見られます (作成中)。',
  poster: 3,
  search: true, // 一覧に検索の欄を出す
  scenes: [guide, ...basic.map((s) => ({ ...s, group: `基本の設定: ${s.group}` }))],
};
