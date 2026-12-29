// 字幕の読み上げ。ブラウザに付いている機能 (Web Speech API) を使う。日本語の声は OS・ブラウザのもの。

const synth = window.speechSynthesis;
const findVoice = () => {
  const ja = (synth?.getVoices() ?? []).filter((v) => /^ja\b/i.test(v.lang.replace('_', '-')));
  return ja.find((v) => v.localService && v.default) ?? ja.find((v) => v.localService) ?? ja[0];
};

let voice, current = null;

/** 日本語の声があるかどうかを知らせる (声の一覧は、あとから届くブラウザがある)。 */
export function onVoice(callback) {
  const look = () => { voice = findVoice(); callback(!!voice); };
  look();
  synth?.addEventListener?.('voiceschanged', look);
}

export function hush() {
  if (!current) return;
  current = null;
  synth.cancel();
}

export function say(text, rate) {
  hush();
  if (!voice || !text) return;
  const u = new SpeechSynthesisUtterance(text);
  u.voice = voice;
  u.lang = voice.lang;
  u.rate = Math.min(3, 1.3 * rate);
  // 終わりの知らせが来ないブラウザがあるので、長くても limit までしか待たせない
  const me = current = { u, limit: performance.now() + 3000 + (text.length * 300) / rate };
  u.onend = u.onerror = () => { if (current === me) current = null; };
  synth.speak(u);
}

export const speaking = () => !!current && performance.now() < current.limit;
