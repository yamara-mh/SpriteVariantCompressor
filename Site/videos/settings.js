import { item } from '../parts/item.js';
import auto from '../settings/auto.js';
import pack from '../settings/pack.js';
import prepare from '../settings/prepare.js';
import optimize from '../settings/optimize.js';
import sharing from '../settings/sharing.js';
import detail from '../settings/detail.js';
import learning from '../settings/learning.js';
import project from '../settings/project.js';

const guide = item({
  id: 'guide', title: '比較画像の見方', compareOf: 'indexBlock',
  steps: [
    ['compare', 5.6, '設定の項目を、１つずつ紹介します。知りたい項目へは、下の一覧や検索から飛べます。'],
    ['compare', 7.4, '比較画像は、その項目だけを変えて作ったものです。設定名の下は、全色を合わせた容量と、画質です。'],
    ['compare', 5.4, '画質は大きいほど、差の図は白いほど、元画像に近くなります。'],
  ],
  compare: [['ASTC 4x4', '157,328 B', '26.4 dB'], ['ASTC 8x8 (既定)', '55,944 B', '24.5 dB'], ['ASTC 12x12', '46,692 B', '22.9 dB']],
});

/** 文書 (Docs/settings-*.md) の章の名前を、一覧の見出しに付ける。項目の並びも文書と同じにする。 */
const in_ = (chapter, ...lists) => lists.flat().map((s) => ({ ...s, group: `${chapter}: ${s.group}` }));

export const settings = {
  id: 'settings',
  title: '各種項目解説',
  lead: '設定の項目を、1 つずつ短く説明します。知りたい項目だけを選んで見られます。',
  poster: 3,
  search: true, // 一覧に検索の欄を出す
  scenes: [guide, ...in_('基本の設定', auto, pack, prepare, optimize), ...in_('詰め方と共有', sharing), ...in_('解像度・色違い・学習', detail, learning), ...in_('プロジェクト共通', project)],
};
