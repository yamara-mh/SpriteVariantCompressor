// 時刻の計算。場面は長さだけを持ち、開始時刻はここで順に足して決める。

/** 動画の定義に、場面ごとの開始時刻・長さ・字幕の時刻を付ける。 */
export function layout(video) {
  let start = 0;
  const scenes = video.scenes.map((scene) => {
    let t = 0;
    const captions = scene.captions.map(([seconds, text, spoken = text]) => {
      const c = { at: t, seconds, text, spoken };
      t += seconds;
      return c;
    });
    const duration = scene.duration ?? t;
    const s = { ...scene, start, duration, captions, at: captions.map((c) => c.at) };
    start += duration;
    return s;
  });
  return { ...video, scenes, duration: start };
}

/** 時刻 t の場面 (終わりの時刻なら最後の場面)。 */
export function sceneAt(video, t) {
  for (let i = video.scenes.length - 1; i >= 0; i--) if (t >= video.scenes[i].start) return i;
  return 0;
}

export function captionAt(scene, local) {
  let now = scene.captions[0];
  for (const c of scene.captions) if (local >= c.at) now = c;
  return now;
}

export function clock(t) {
  const s = Math.floor(t + 1e-6);
  return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;
}
