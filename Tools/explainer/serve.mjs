// 解説サイトの確認用サーバー。使い方: node Tools/explainer/serve.mjs [ポート]
// Site/ のファイルを保存すると、開いているページが見ていた位置のまま更新される。
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { watch } from 'node:fs';
import { extname, resolve, sep } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('../../Site', import.meta.url));
const port = Number(process.argv[2] ?? process.env.PORT ?? 8123);
const types = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.json': 'application/json', '.png': 'image/png', '.webp': 'image/webp', '.svg': 'image/svg+xml' };
const hook = `<script>new EventSource('/__changes').onmessage = () => dispatchEvent(new Event('site-changed'))</script>`;
const pages = new Set();

let timer;
watch(root, { recursive: true }, () => {
  clearTimeout(timer);
  timer = setTimeout(() => pages.forEach((p) => p.write('data: 1\n\n')), 120);
});

createServer(async (req, res) => {
  const path = decodeURIComponent(new URL(req.url, 'http://x').pathname);
  if (path === '/__changes') {
    res.writeHead(200, { 'Content-Type': 'text/event-stream', 'Cache-Control': 'no-store' });
    res.write('\n');
    pages.add(res);
    req.on('close', () => pages.delete(res));
    return;
  }
  const file = resolve(root, `.${path.endsWith('/') ? `${path}index.html` : path}`);
  try {
    if (!file.startsWith(root + sep)) throw new Error('outside');
    let body = await readFile(file);
    const ext = extname(file);
    if (ext === '.html') body = body.toString().replace('</body>', `${hook}</body>`);
    const type = types[ext] ?? 'application/octet-stream';
    res.writeHead(200, { 'Content-Type': /text|json/.test(type) ? `${type}; charset=utf-8` : type, 'Cache-Control': 'no-store' });
    res.end(body);
  } catch {
    res.writeHead(404, { 'Content-Type': 'text/plain; charset=utf-8' });
    res.end('Not found');
  }
}).listen(port, '127.0.0.1', () => console.log(`http://localhost:${port}/`));
