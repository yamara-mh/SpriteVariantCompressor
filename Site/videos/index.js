import { intro } from './intro.js';
import { usage } from './usage.js';

// 並び順がそのままページの並びになる。scenes が無いものは「準備中」と出る。
export const videos = [
  intro,
  usage,
  { id: 'settings', title: '各種項目解説' },
];
