import { intro } from './intro.js';

// 並び順がそのままページの並びになる。scenes が無いものは「準備中」と出る。
export const videos = [
  intro,
  { id: 'usage', title: '基本的な使い方' },
  { id: 'settings', title: '各種項目解説' },
];
