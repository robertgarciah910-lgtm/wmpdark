// Matches audio files by harmony: extracts a 12-bin chroma feature per second
// with ffmpeg + a local FFT, then cross-correlates two tracks over time.
// Used to find which reference song an untitled/instrumental file really is.
//
//   node tools/audio-match.js a.wav b.wav ...
//   node tools/audio-match.js --set A "dirA" --set B "dirB"
'use strict';

const { spawnSync } = require('child_process');
const fs = require('fs');
const os = require('os');
const path = require('path');
const crypto = require('crypto');

const FS = 11025;
const N = 4096;
const HOP = 1102;           // ~0.1 s per analysis frame
const FRAMES_PER_SECOND = 10;
const MIN_HZ = 60;
const MAX_HZ = 2200;

// ---------- FFT ----------
function makeTables() {
  const cos = new Float64Array(N / 2);
  const sin = new Float64Array(N / 2);
  for (let i = 0; i < N / 2; i++) {
    cos[i] = Math.cos((2 * Math.PI * i) / N);
    sin[i] = Math.sin((2 * Math.PI * i) / N);
  }
  return { cos, sin };
}
const T = makeTables();

function fft(re, im) {
  const n = re.length;
  for (let i = 1, j = 0; i < n; i++) {
    let bit = n >> 1;
    for (; j & bit; bit >>= 1) j ^= bit;
    j ^= bit;
    if (i < j) {
      let t = re[i]; re[i] = re[j]; re[j] = t;
      t = im[i]; im[i] = im[j]; im[j] = t;
    }
  }
  for (let len = 2; len <= n; len <<= 1) {
    const half = len >> 1;
    const step = n / len;
    for (let i = 0; i < n; i += len) {
      for (let j = 0; j < half; j++) {
        const k = j * step;
        const wr = T.cos[k], wi = -T.sin[k];
        const xr = re[i + j + half] * wr - im[i + j + half] * wi;
        const xi = re[i + j + half] * wi + im[i + j + half] * wr;
        re[i + j + half] = re[i + j] - xr;
        im[i + j + half] = im[i + j] - xi;
        re[i + j] += xr;
        im[i + j] += xi;
      }
    }
  }
}

// ---------- chroma ----------
const BINS = [];
for (let k = 1; k < N / 2; k++) {
  const hz = (k * FS) / N;
  if (hz < MIN_HZ || hz > MAX_HZ) continue;
  const midi = 69 + 12 * Math.log2(hz / 440);
  BINS.push({ k, pc: ((Math.round(midi) % 12) + 12) % 12 });
}

const WINDOW = new Float64Array(N);
for (let i = 0; i < N; i++) WINDOW[i] = 0.5 - 0.5 * Math.cos((2 * Math.PI * i) / (N - 1));

function readPcm(file) {
  const r = spawnSync('ffmpeg', ['-v', 'error', '-i', file, '-ac', '1', '-ar', String(FS), '-f', 's16le', '-'], {
    maxBuffer: 1024 * 1024 * 900,
  });
  if (r.status !== 0) throw new Error('ffmpeg failed for ' + file + ': ' + (r.stderr || '').toString().slice(0, 300));
  const samples = Math.floor(r.stdout.length / 2);
  const pcm = new Float32Array(samples);
  for (let i = 0; i < samples; i++) pcm[i] = r.stdout.readInt16LE(i * 2) / 32768;
  return pcm;
}

/** One normalized 12-bin chroma vector per second of audio. */
function chroma(file) {
  const key = crypto.createHash('sha1')
    .update(file + '|' + fs.statSync(file).size + '|' + fs.statSync(file).mtimeMs + '|v1')
    .digest('hex');
  const cacheDir = path.join(os.tmpdir(), 'wmpdark-chroma');
  fs.mkdirSync(cacheDir, { recursive: true });
  const cache = path.join(cacheDir, key + '.json');
  if (fs.existsSync(cache)) return JSON.parse(fs.readFileSync(cache, 'utf8'));

  const pcm = readPcm(file);
  const frames = [];
  const re = new Float64Array(N);
  const im = new Float64Array(N);
  for (let start = 0; start + N <= pcm.length; start += HOP) {
    for (let i = 0; i < N; i++) { re[i] = pcm[start + i] * WINDOW[i]; im[i] = 0; }
    fft(re, im);
    const vec = new Float64Array(12);
    for (const { k, pc } of BINS) {
      const mag = Math.sqrt(re[k] * re[k] + im[k] * im[k]);
      vec[pc] += Math.log(1 + mag);
    }
    let mean = 0;
    for (let i = 0; i < 12; i++) mean += vec[i];
    mean /= 12;
    let norm = 0;
    for (let i = 0; i < 12; i++) { vec[i] -= mean; norm += vec[i] * vec[i]; }
    norm = Math.sqrt(norm);
    if (norm > 1e-9) for (let i = 0; i < 12; i++) vec[i] /= norm;
    else vec.fill(0);
    frames.push(Array.from(vec, (v) => Math.round(v * 1000) / 1000));
  }

  // Average 0.1 s frames into one vector per second.
  const seconds = [];
  for (let i = 0; i + FRAMES_PER_SECOND <= frames.length; i += FRAMES_PER_SECOND) {
    const avg = new Float64Array(12);
    for (let f = 0; f < FRAMES_PER_SECOND; f++) for (let c = 0; c < 12; c++) avg[c] += frames[i + f][c];
    let mean = 0;
    for (let c = 0; c < 12; c++) mean += avg[c];
    mean /= 12;
    let norm = 0;
    for (let c = 0; c < 12; c++) { avg[c] -= mean; norm += avg[c] * avg[c]; }
    norm = Math.sqrt(norm);
    if (norm > 1e-9) for (let c = 0; c < 12; c++) avg[c] /= norm; else avg.fill(0);
    seconds.push(Array.from(avg, (v) => Math.round(v * 1000) / 1000));
  }

  const result = { file, duration: pcm.length / FS, seconds };
  fs.writeFileSync(cache, JSON.stringify(result));
  return result;
}

/** Best mean cosine similarity across time lags (seconds) and the lag that gave it. */
function compare(a, b, maxLagSeconds = 40) {
  const A = a.seconds, B = b.seconds;
  const maxLag = Math.min(maxLagSeconds, Math.max(A.length, B.length) - 1);
  let best = { score: -2, lag: 0, overlap: 0 };
  for (let lag = -maxLag; lag <= maxLag; lag++) {
    let sum = 0, n = 0;
    for (let i = 0; i < A.length; i++) {
      const j = i + lag;
      if (j < 0 || j >= B.length) continue;
      let dot = 0;
      const va = A[i], vb = B[j];
      for (let k = 0; k < 12; k++) dot += va[k] * vb[k];
      sum += dot; n++;
    }
    if (n < Math.min(A.length, B.length) * 0.6) continue;
    const score = sum / n;
    if (score > best.score) best = { score, lag, overlap: n };
  }
  return best;
}

function filesIn(dir) {
  return fs.readdirSync(dir)
    .filter((f) => /\.(wav|flac|mp3|m4a|ogg|wma|aiff)$/i.test(f))
    .sort()
    .map((f) => path.join(dir, f));
}

function main(argv) {
  const refs = [];
  const targets = [];
  let i = 0;
  while (i < argv.length) {
    if (argv[i] === '--set') {
      targets.push(...filesIn(argv[i + 1]));
      i += 2;
    } else if (argv[i] === '--ref') {
      refs.push(...filesIn(argv[i + 1]));
      i += 2;
    } else {
      (refs.length ? targets : refs).push(argv[i]);
      i += 1;
    }
  }

  const refData = refs.map((f) => ({ file: f, data: chroma(f) }));
  if (targets.length === 0) {
    for (let a = 0; a < refData.length; a++) {
      for (let b = a + 1; b < refData.length; b++) {
        const r = compare(refData[a].data, refData[b].data);
        console.log(`${path.basename(refData[a].file)}\t${path.basename(refData[b].file)}\t${r.score.toFixed(3)}\tlag=${r.lag}s`);
      }
    }
    return;
  }

  const targetData = targets.map((f) => ({ file: f, data: chroma(f) }));
  for (const t of targetData) {
    const ranked = refData
      .map((r) => ({ ref: r, ...compare(t.data, r.data) }))
      .sort((x, y) => y.score - x.score);
    console.log(`\n== ${path.basename(t.file)}  (${t.data.duration.toFixed(1)} s)`);
    for (const row of ranked.slice(0, 4)) {
      console.log(`   ${row.score.toFixed(3)}\tlag=${row.lag}s\t${path.basename(row.ref.file)}`);
    }
  }
}

if (require.main === module) main(process.argv.slice(2));

module.exports = { chroma, compare, filesIn };
