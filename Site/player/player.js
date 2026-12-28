import { layout, sceneAt, captionAt, clock } from './timeline.js';
import { onVoice, say, hush, speaking } from './voice.js';
import { clamp } from './motion.js';
import { videos } from '../videos/index.js';
import { loadAssets } from '../data/facts.js';

const $ = (id) => document.getElementById(id);
const ui = Object.fromEntries(['frame', 'screen', 'stage', 'caption', 'bigplay', 'play', 'prev', 'next', 'seek', 'ticks', 'time', 'rate', 'voice', 'full',
  'chapters', 'videos', 'title', 'lead', 'message', 'search', 'query', 'none'].map((id) => [id, $(id)]));

const params = new URLSearchParams(location.search);
let video, assets, time = 0, playing = false, last = 0, touched = false;
let voiceOn = false, said = null, moved = 0; // 読み上げ: オンか、最後に読んだ字幕、最後に位置を動かした時刻
let preview = 0; // 再生前に映しておく時刻
let roots = []; // 場面ごとの { root, render }。初めて映すときに作る

const chosen = () => videos.find((v) => v.id === params.get('v') && v.scenes) ?? videos.find((v) => v.scenes);

function fail(e) {
  console.error(e);
  ui.message.hidden = false;
  ui.message.textContent = `表示できませんでした: ${e.message}`;
}

function draw() {
  // 再生前は、内容が分かる見本の時刻を映しておく
  const shown = touched ? time : preview;
  const i = sceneAt(video, shown), scene = video.scenes[i], local = Math.min(shown - scene.start, scene.duration);
  if (!roots[i]) {
    const root = document.createElement('div');
    root.className = `scene scene-${scene.id}`;
    ui.stage.append(root);
    roots[i] = { root, render: scene.setup(root, assets, scene) };
  }
  roots.forEach((r, k) => { if (r) r.root.hidden = k !== i; });
  roots[i].render(local, scene.at, scene.duration);

  const now = sceneAt(video, time);
  ui.caption.textContent = captionAt(scene, local).text;
  ui.seek.value = time;
  ui.seek.style.setProperty('--done', `${(time / video.duration) * 100}%`);
  ui.seek.setAttribute('aria-valuetext', `${clock(time)} ${video.scenes[now].title}`);
  ui.time.textContent = `${clock(time)} / ${clock(video.duration)}`;
  ui.play.dataset.state = playing ? 'pause' : time >= video.duration ? 'replay' : 'play';
  ui.play.setAttribute('aria-label', { pause: '停止', replay: '最初から再生', play: '再生' }[ui.play.dataset.state]);
  ui.bigplay.hidden = playing || touched;
  ui.chapters.querySelectorAll('button').forEach((b, k) => {
    if (k === now) b.setAttribute('aria-current', 'true'); else b.removeAttribute('aria-current');
  });
}

function safeDraw() {
  try { draw(); } catch (e) { playing = false; fail(e); }
}

function remember() {
  const q = new URLSearchParams({ v: video.id });
  if (time > 0) q.set('t', time.toFixed(1).replace(/\.0$/, ''));
  history.replaceState(null, '', `?${q}`);
}

function tick(now) {
  if (!playing) return;
  const to = Math.min(video.duration, time + (Math.max(0, now - last) / 1000) * Number(ui.rate.value));
  time = voiceOn ? narrate(to, now) : to;
  last = now;
  if (time >= video.duration) { playing = false; remember(); }
  safeDraw();
  if (playing) requestAnimationFrame(tick);
}

/** 字幕を読み上げる。読み終わるまでは、次の字幕へ進めない。進めてよい時刻を返す。 */
function narrate(to, now) {
  const scene = video.scenes[sceneAt(video, time)], caption = captionAt(scene, time - scene.start);
  if (said !== caption) {
    if (now - moved < 250) return time; // シークバーを動かしている間は読まない
    said = caption;
    say(caption.spoken, Number(ui.rate.value));
  }
  const end = scene.start + caption.at + caption.seconds;
  return speaking() ? Math.min(to, end - 0.001) : to;
}

/** 読み上げを止め、次に再生したときに今の字幕を頭から読む。 */
function resetVoice() {
  hush();
  said = null;
  moved = performance.now();
}

function setVoice(on) {
  voiceOn = on;
  ui.voice.setAttribute('aria-pressed', on);
  resetVoice();
  try { localStorage.setItem('voice', on ? '1' : ''); } catch { /* 保存できない環境では、毎回オフから始まる */ }
}

function setPlaying(on) {
  if (on === playing) return;
  touched = true;
  if (on && time >= video.duration) time = 0;
  playing = on;
  resetVoice();
  moved = 0;
  if (on) { last = performance.now(); requestAnimationFrame(tick); } else remember();
  safeDraw();
}

function seek(t) {
  touched = true;
  time = clamp(t, 0, video.duration);
  last = performance.now();
  resetVoice();
  if (!playing) remember();
  safeDraw();
}

function jump(step) {
  const i = sceneAt(video, time);
  // 場面の途中で「前へ」を押したら、まずその場面の頭へ
  const to = step < 0 && time - video.scenes[i].start > 1 ? i : i + step;
  seek(to >= video.scenes.length ? video.duration : video.scenes[Math.max(0, to)].start);
}

function fit() {
  ui.stage.style.transform = `scale(${ui.screen.clientWidth / 1280})`;
}

function buildPage() {
  document.title = `${video.title} | Sprite Variant Compressor`;
  ui.title.textContent = video.title;
  ui.lead.textContent = video.lead;
  ui.seek.max = video.duration;
  for (const v of videos) {
    const li = document.createElement('li');
    const a = document.createElement(v.scenes ? 'a' : 'span');
    if (v.scenes) a.href = `?v=${v.id}`;
    if (v.id === video.id) a.setAttribute('aria-current', 'page');
    const name = document.createElement('strong'), note = document.createElement('small');
    name.textContent = v.title;
    note.textContent = v.scenes ? clock(layout(v).duration) : '準備中';
    a.append(name, note);
    li.append(a);
    ui.videos.append(li);
  }
  ui.search.hidden = !video.search;
  let group;
  for (const s of video.scenes) {
    if (s.group && s.group !== group) {
      const head = document.createElement('li'), name = document.createElement('h3');
      head.className = 'group';
      name.textContent = group = s.group;
      head.append(name);
      ui.chapters.append(head);
    }
    if (s.start > 0) {
      const mark = document.createElement('i');
      mark.style.left = `${(s.start / video.duration) * 100}%`;
      ui.ticks.append(mark);
    }
    const li = document.createElement('li'), b = document.createElement('button'), text = document.createElement('p');
    b.type = 'button';
    const at = document.createElement('time'), name = document.createElement('span');
    at.textContent = clock(s.start);
    name.textContent = s.title;
    b.append(at, name);
    b.addEventListener('click', () => {
      seek(s.start);
      if (video.search) setPlaying(true); // 項目を選んだら、すぐに見始める
      ui.frame.scrollIntoView({ block: 'nearest' }); // 一覧が長いと、プレイヤーが画面の外にある
    });
    text.textContent = s.captions.map((c) => c.text).join(' ');
    li.dataset.words = plain([s.title, s.group, s.fallback, s.good, s.bad, s.when, text.textContent].join(' '));
    li.append(b, text);
    ui.chapters.append(li);
  }
}

/** 検索用に、全角と半角・大文字と小文字・ひらがなとカタカナの違いをなくす。 */
const plain = (s) => s.normalize('NFKC').toLowerCase().replace(/[ァ-ヶ]/g, (c) => String.fromCharCode(c.charCodeAt(0) - 0x60));

function filter() {
  const words = plain(ui.query.value).split(/\s+/).filter(Boolean);
  let head = null, found = 0;
  for (const li of ui.chapters.children) {
    if (li.className === 'group') { head = li; head.hidden = true; continue; }
    li.hidden = !words.every((w) => li.dataset.words.includes(w));
    if (li.hidden) continue;
    found++;
    if (head) head.hidden = false;
  }
  ui.none.hidden = found > 0;
}

function wire() {
  ui.query.addEventListener('input', filter);
  ui.play.addEventListener('click', () => setPlaying(!playing));
  ui.bigplay.addEventListener('click', () => { setPlaying(true); ui.play.focus({ preventScroll: true }); });
  ui.stage.addEventListener('click', () => setPlaying(!playing));
  ui.prev.addEventListener('click', () => jump(-1));
  ui.next.addEventListener('click', () => jump(1));
  ui.seek.addEventListener('input', () => seek(Number(ui.seek.value)));
  ui.rate.addEventListener('change', resetVoice);
  ui.voice.addEventListener('click', () => setVoice(!voiceOn));
  onVoice((found) => {
    ui.voice.hidden = !found;
    let wanted = false;
    try { wanted = !!localStorage.getItem('voice'); } catch { /* 上と同じ */ }
    if (found && wanted && !voiceOn) setVoice(true);
  });
  window.addEventListener('pagehide', hush);
  const toggleFull = () => (document.fullscreenElement ? document.exitFullscreen() : ui.frame.requestFullscreen?.())?.catch(() => {});
  ui.full.hidden = !document.fullscreenEnabled;
  ui.full.addEventListener('click', toggleFull);
  document.addEventListener('keydown', (e) => {
    if (e.ctrlKey || e.metaKey || e.altKey || e.target.closest('select, input[type=search]')) return;
    const onButton = e.target.closest('button, a');
    const act = {
      ' ': () => (onButton ? null : setPlaying(!playing)), k: () => setPlaying(!playing),
      ArrowLeft: () => seek(time - 5), ArrowRight: () => seek(time + 5),
      ',': () => seek(time - 0.1), '.': () => seek(time + 0.1),
      '[': () => jump(-1), ']': () => jump(1), Home: () => seek(0), End: () => seek(video.duration), f: toggleFull,
      v: () => (ui.voice.hidden ? null : setVoice(!voiceOn)),
    }[e.key];
    if (!act || (e.key === ' ' && onButton)) return;
    e.preventDefault();
    act();
  });
  // 別のタブを見ていた間の分は進めない
  document.addEventListener('visibilitychange', () => { last = performance.now(); });
  new ResizeObserver(fit).observe(ui.screen);
  // 編集中の自動更新: 見ていた位置と再生中かどうかを次の読み込みへ渡す (Tools/explainer/serve.mjs が知らせる)
  window.addEventListener('site-changed', () => {
    sessionStorage.setItem('resume', JSON.stringify({ v: video.id, time, playing, touched, rate: ui.rate.value }));
    location.reload();
  });
}

try {
  video = layout(chosen());
  buildPage();
  assets = await loadAssets();
  if (params.has('t')) { time = clamp(Number(params.get('t')) || 0, 0, video.duration); touched = time > 0; }
  // 項目への直リンク。長さが変わっても同じ項目へ飛べる
  const linked = video.scenes.find((s) => s.id === params.get('item'));
  if (linked) time = linked.start;
  preview = time + (video.poster ?? 0);
  const resume = JSON.parse(sessionStorage.getItem('resume') ?? 'null');
  sessionStorage.removeItem('resume');
  wire();
  fit();
  if (resume?.v === video.id) {
    time = clamp(resume.time, 0, video.duration);
    touched = resume.touched;
    ui.rate.value = resume.rate;
    if (resume.playing) setPlaying(true);
  }
  safeDraw();
} catch (e) {
  fail(e);
}
