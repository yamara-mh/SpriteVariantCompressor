import { intro } from './intro.js';
import { usage } from './usage.js';
import { settings } from './settings.js';

// 並び順がそのままページの並びになる。scenes が無いものは「準備中」と出る。
export const videos = [
  intro,
  usage,
  settings,
];
