// 項目解説と文書 (Docs/settings-*.md) の食い違いを調べる。使い方: node Tools/explainer/check_items.mjs
// 見出し・既定値・比較画像が合わなければ、内容を出して失敗で終わる。まだ作っていない項目は数だけ出す。
import { createHash } from 'node:crypto';
import { readFile, readdir } from 'node:fs/promises';

const root = new URL('../../', import.meta.url), read = (p) => readFile(new URL(p, root));
globalThis.window = {}; // 場面の定義を読むだけなので、画面は要らない
const { settings } = await import(new URL('Site/videos/settings.js', root));

const docs = new Map();
for (const file of (await readdir(new URL('Docs/', root))).filter((f) => /^settings-.*\.md$/.test(f))) {
  const text = (await read(`Docs/${file}`)).toString().replace(/\r/g, '');
  for (const [, title, body] of text.matchAll(/^### (.+)\n([\s\S]*?)(?=^#{2,3} |$(?![\s\S]))/gm))
    docs.set(title, { file, fallback: body.match(/^> \*\*既定\*\*: (.+)$/m)?.[1] ?? '', image: body.match(/images\/item_(\w+)\.png/)?.[1] });
}

const errors = [], seen = new Set(), sources = JSON.parse(await read('Site/assets/items/sources.json'));
for (const s of settings.scenes) {
  if (seen.has(s.id)) errors.push(`${s.id}: 同じ項目が 2 つあります`);
  seen.add(s.id);
  const image = (s.compare || s.pair) && (s.compareOf ?? s.id);
  if (image) {
    const now = createHash('sha256').update(await read(`Docs/images/item_${image}.png`)).digest('hex').slice(0, 16);
    if (sources[image] !== now) errors.push(`${s.id}: 比較画像が作り直されています。cut_items.py を実行し、容量・画質の数字も直してください`);
  }
  if (!s.fallback) continue; // 見方の説明など、項目ではない場面
  const doc = docs.get(s.title);
  if (!doc) { errors.push(`${s.id}: 文書に「${s.title}」がありません`); continue; }
  const rest = doc.fallback.slice(s.fallback.length);
  if (!doc.fallback.startsWith(s.fallback) || /^[\d.]/.test(rest)) errors.push(`${s.id}: 既定が違います (動画: ${s.fallback} / 文書: ${doc.fallback})`);
  if (doc.image && doc.image !== s.id) errors.push(`${s.id}: 文書の画像の名前は ${doc.image} です`);
  if (doc.image && !s.compare && !s.pair) errors.push(`${s.id}: 文書にある比較画像を使っていません`);
  docs.delete(s.title);
}
console.log(`動画の項目 ${settings.scenes.filter((s) => s.fallback).length}、まだ作っていない項目 ${docs.size}`);
if (process.argv.includes('--list')) for (const [title, { file }] of docs) console.log(`  ${file}: ${title}`);
for (const e of errors) console.error(e);
if (errors.length) process.exitCode = 1;
