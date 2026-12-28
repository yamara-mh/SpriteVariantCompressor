// Unity エディタの画面を、要点だけに簡略化して描く部品。座標は、窓の中では窓の左上からの位置。
import { add, pose, rise, glide, mix } from '../player/motion.js';

/** 窓。戻り値に部品を足していく。 */
export function win(parent, title, x, y, w, h) {
  const e = add(parent, 'div', { class: 'at uwin', x, y, w, h });
  add(e, 'div', { class: 'utitle', text: title });
  return e;
}

export const text = (parent, s, x, y, cls = '') => add(parent, 'div', { class: `at utext ${cls}`, x, y, text: s });
export const button = (parent, s, x, y, w, h = 44, cls = '') => add(parent, 'div', { class: `at ubutton ${cls}`, x, y, w, h, text: s });

/** 「名前 [値]」の 1 行。値の欄を返す。 */
export function field(parent, name, value, x, y, w, split = 0.42) {
  text(parent, name, x, y + 6);
  return add(parent, 'div', { class: 'at ufield', x: x + w * split, y, w: w * (1 - split), h: 42, text: value });
}

/** オン・オフの 1 行。戻り値の関数に true / false を渡す。 */
export function toggle(parent, name, x, y) {
  const box = add(parent, 'div', { class: 'at ucheck', x, y: y + 4, w: 28, h: 28 });
  text(parent, name, x + 42, y);
  return (on) => { box.textContent = on ? '✓' : ''; };
}

/** 右クリックなどで出るメニュー。items の空の文字は、関係のない項目 (灰色の棒)。 */
export function menu(parent, items, x, y, w, chosen) {
  const e = add(parent, 'div', { class: 'at umenu', x, y, w });
  items.forEach((s) => add(e, 'div', { class: s ? (s === chosen ? 'chosen' : '') : 'other', text: s }));
  return e;
}

/**
 * マウスカーソル。steps は [着く時刻, x, y, 押すか] の並びで、着く前の move 秒で動く。
 * 戻り値の関数に時刻を渡すと描く。until を過ぎたら消す。
 */
export function cursor(parent, steps, { from = [1180, 660], until = Infinity, move = 0.7 } = {}) {
  const ring = add(parent, 'div', { class: 'at uring', w: 64, h: 64 });
  const e = add(parent, 'svg', { class: 'at', w: 44, h: 44, viewBox: '0 0 22 22' });
  add(e, 'path', { d: 'M2 1l15 12-7 .8 4 7-3 1.6-4-7L2 20z', fill: '#fff', stroke: '#000', 'stroke-width': 1.4 });
  return (t) => {
    let [x, y] = from;
    let press = 0, clicked = -9, cx = 0, cy = 0;
    for (const [at, tx, ty, click] of steps) {
      const p = glide(t, at - move, move);
      x = mix(x, tx, p);
      y = mix(y, ty, p);
      if (click && t >= at) { clicked = at; cx = tx; cy = ty; press = 1 - rise(t, at, 0.25); }
    }
    const shown = steps.length ? rise(t, steps[0][0] - move - 0.3, 0.3) * (1 - rise(t, until, 0.3)) : 0;
    pose(e, { x: x - 4, y: y - 2, scale: 1 - 0.15 * press, opacity: shown });
    const r = rise(t, clicked, 0.5);
    pose(ring, { x: cx - 32, y: cy - 32, scale: mix(0.3, 1.2, r), opacity: (1 - r) * shown });
  };
}

/** 見てほしい所を囲む枠。戻り値の関数に 0〜1 の濃さを渡す。 */
export function spot(parent, x, y, w, h) {
  const e = add(parent, 'div', { class: 'at uspot', x, y, w, h });
  return (p) => pose(e, { scale: mix(1.06, 1, p), opacity: p });
}
