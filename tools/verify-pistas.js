// Verifies an album whose titles were reassigned after a wrong track order:
// for every file, the harmony (chroma) decides which reference song it is, and the
// file's own Title/Track tags and filename must agree with that decision.
// The expected title never comes from the file's tags, so a wrong tag cannot pass.
//
//   node tools/verify-pistas.js <albumDir> <referenceDir> <report.txt>
//
// Prints PISTAS_VERIFY=PASS or PISTAS_VERIFY=FAILED and exits 0/1.
'use strict';

const { spawnSync } = require('child_process');
const fs = require('fs');
const path = require('path');
const { chroma, compare } = require('./audio-match');

const TAGSCAN = path.join(__dirname, 'TagScan', 'bin', 'Release', 'net10.0', 'TagScan.exe');
const MIN_SCORE = 0.55;
const MIN_MARGIN = 0.05;

function norm(text) {
  return (text || '')
    .normalize('NFD')
    .replace(/[\u0300-\u036f]/g, '')
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, ' ')
    .trim();
}

function audioFiles(dir) {
  return fs.readdirSync(dir)
    .filter((f) => /\.(wav|flac|mp3|m4a|ogg|wma|aiff)$/i.test(f))
    .sort()
    .map((f) => path.join(dir, f));
}

/** Reference track number and title, taken from the file name, not from its tags. */
function refInfo(file) {
  const base = path.basename(file, path.extname(file));
  const match = /^(\d+)\s*[^\-]*-\s*(.+)$/.exec(base);
  if (!match) throw new Error('reference file name has no "NN <artist> - <title>" shape: ' + base);
  return { track: parseInt(match[1], 10), title: match[2].trim() };
}

/** Title/Track as TagLib (the same reader the app uses) reports them. */
function readTags(dir) {
  const r = spawnSync(TAGSCAN, ['list', dir], { encoding: 'utf8' });
  if (r.status !== 0) throw new Error('TagScan list failed: ' + (r.stderr || '').slice(0, 300));
  const rows = new Map();
  for (const line of r.stdout.split(/\r?\n/)) {
    if (!line.trim()) continue;
    const parts = line.split('\t');
    const row = { file: parts[0] };
    for (const part of parts.slice(1)) {
      const eq = part.indexOf('=');
      if (eq > 0) row[part.slice(0, eq)] = part.slice(eq + 1);
    }
    rows.set(row.file, row);
  }
  return rows;
}

function main(argv) {
  const [albumDir, refDir, reportPath] = argv;
  if (!albumDir || !refDir || !reportPath) {
    console.error('usage: node tools/verify-pistas.js <albumDir> <referenceDir> <report.txt>');
    return 2;
  }

  const refs = audioFiles(refDir).map((file) => ({ file, ...refInfo(file), data: chroma(file) }));
  const tags = readTags(albumDir);
  const lines = [];
  const problems = [];
  const claimed = new Map();

  for (const file of audioFiles(albumDir)) {
    const name = path.basename(file);
    const tag = tags.get(name) || {};
    const data = chroma(file);
    const ranked = refs.map((ref) => ({ ref, ...compare(data, ref.data) })).sort((a, b) => b.score - a.score);
    const best = ranked[0];
    const second = ranked[1];
    const margin = best && second ? best.score - second.score : 0;
    const expected = best ? best.ref : null;

    const notes = [];
    if (!best || best.score < MIN_SCORE) notes.push('no clear audio match (best ' + (best ? best.score.toFixed(3) : 'n/a') + ')');
    if (margin < MIN_MARGIN) notes.push('ambiguous audio match (margin ' + margin.toFixed(3) + ')');
    if (expected && norm(tag.title) !== norm(expected.title)) {
      notes.push(`TITLE MISMATCH tag='${tag.title}' audio='${expected.title}'`);
    }
    if (expected && String(tag.track) !== String(expected.track)) {
      notes.push(`TRACK MISMATCH tag=${tag.track} audio=${expected.track}`);
    }
    const wanted = expected
      ? String(expected.track).padStart(2, '0') + ' Danilo Montero - ' + (tag.title || expected.title) + path.extname(file)
      : null;
    if (wanted && name !== wanted) notes.push(`FILENAME MISMATCH expected '${wanted}'`);

    if (expected) {
      const key = norm(expected.title);
      if (claimed.has(key)) notes.push(`DUPLICATE match with ${claimed.get(key)}`);
      else claimed.set(key, name);
    }

    const detail = expected
      ? `score=${best.score.toFixed(3)} margin=${margin.toFixed(3)} audio='${expected.title}' (#${expected.track})`
      : 'no reference';
    lines.push(`${name}\t${detail}\t${notes.length ? 'FAIL ' + notes.join('; ') : 'ok'}`);
    for (const note of notes) problems.push(name + ': ' + note);
  }

  if (claimed.size !== refs.length) {
    problems.push(`only ${claimed.size} of ${refs.length} reference songs were identified`);
  }

  const passed = problems.length === 0;
  const summary = passed
    ? `PISTAS_VERIFY=PASS files=${claimed.size}`
    : `PISTAS_VERIFY=FAILED problems=${problems.length}`;

  const report = [
    'album=' + albumDir,
    'reference=' + refDir,
    'files=' + lines.length,
    ...lines,
    ...problems.map((p) => 'problem=' + p),
    summary,
  ].join('\r\n') + '\r\n';

  fs.mkdirSync(path.dirname(path.resolve(reportPath)), { recursive: true });
  fs.writeFileSync(reportPath, report, 'utf8');
  process.stdout.write(report);
  return passed ? 0 : 1;
}

process.exitCode = main(process.argv.slice(2));
