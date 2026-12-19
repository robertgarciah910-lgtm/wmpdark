// Repairs the track labels of an album whose titles were assigned in the wrong order:
// the harmony (chroma) match decides which reference song each file really is, then the
// Title/Track/Composer tags are rewritten and the files renamed to their correct position.
//
//   node tools/apply-pistas.js <albumDir> <referenceDir> [--dry-run]
//
// Writes reports/pistas-plan.csv for TagScan's `setfile` mode.
'use strict';

const { spawnSync } = require('child_process');
const fs = require('fs');
const path = require('path');
const { chroma, compare } = require('./audio-match');

const TAGSCAN = path.join(__dirname, 'TagScan', 'bin', 'Release', 'net10.0', 'TagScan.exe');
const BACKUP = 'reports/pistas-tag-backup.csv';
const PLAN = 'reports/pistas-plan.csv';

// Display spelling and composer of each release track, keyed by the normalized title.
const TRACKS = {
  'todo lo que respira': { title: 'Todo Lo Que Respira', composer: 'Juan Salinas' },
  'echad la hoz': { title: 'Echad La Hoz', composer: 'Saúl Morales' },
  'que tu rio fluya': { title: 'Que Tu Río Fluya', composer: 'Sergio Villanueva' },
  'los que esperan': { title: 'Los Que Esperan', composer: 'Juan Salinas' },
  'el es el rey': { title: 'El Es El Rey', composer: 'Emmanuel Espinosa, Jesús Adrián Romero' },
  'eres todopoderoso': { title: 'Eres Todopoderoso', composer: 'Juan Salinas' },
  'solo jesus que esta en mi': { title: 'Solo Jesús Que Está En Mí', composer: 'Jamie Jiménez' },
  'usa mi vida': { title: 'Usa Mi Vida', composer: 'Rafael Espinoza' },
  'el senor es mi pastor': { title: 'El Señor Es Mi Pastor', composer: 'Marcos Witt' },
  'junto a tus pies': { title: 'Junto A Tus Pies', composer: 'Saúl Morales' },
  'al estar aqui': { title: 'Al Estar Aquí', composer: 'Marcos Witt' },
};

function norm(text) {
  return (text || '').normalize('NFD').replace(/[\u0300-\u036f]/g, '')
    .toLowerCase().replace(/[^a-z0-9]+/g, ' ').trim();
}

function audioFiles(dir) {
  return fs.readdirSync(dir)
    .filter((f) => /\.(wav|flac|mp3|m4a|ogg|wma|aiff)$/i.test(f))
    .sort();
}

function refInfo(name) {
  const base = path.basename(name, path.extname(name));
  const match = /^(\d+)\s*[^\-]*-\s*(.+)$/.exec(base);
  const title = norm(match[2]);
  const known = TRACKS[title];
  if (!known) throw new Error('no display title for reference "' + match[2] + '"');
  return { track: parseInt(match[1], 10), ...known };
}

function csv(value) {
  const text = String(value);
  return /[",\n]/.test(text) ? '"' + text.replace(/"/g, '""') + '"' : text;
}

function main(argv) {
  const [albumDir, refDir] = argv;
  const dryRun = argv.includes('--dry-run');
  if (!albumDir || !refDir) {
    console.error('usage: node tools/apply-pistas.js <albumDir> <referenceDir> [--dry-run]');
    return 2;
  }

  const refs = audioFiles(refDir).map((name) => ({ file: path.join(refDir, name), ...refInfo(name) }));
  for (const ref of refs) ref.data = chroma(ref.file);

  const plan = [];
  for (const name of audioFiles(albumDir)) {
    const file = path.join(albumDir, name);
    const ranked = refs.map((ref) => ({ ref, ...compare(chroma(file), ref.data) })).sort((a, b) => b.score - a.score);
    const best = ranked[0];
    if (best.score < 0.55) throw new Error('no clear match for ' + name + ' (best ' + best.score.toFixed(3) + ')');
    plan.push({ file, name, target: best.ref, score: best.score, margin: best.score - ranked[1].score });
  }

  plan.sort((a, b) => a.target.track - b.target.track);

  const rows = ['File,Field,Value'];
  const table = ['# old file -> new track/title (audio score)'];
  for (const item of plan) {
    const finalName = String(item.target.track).padStart(2, '0') + ' Danilo Montero - ' + item.target.title + path.extname(item.name);
    item.finalName = finalName;
    rows.push([csv(item.file), 'Title', csv(item.target.title)].join(','));
    rows.push([csv(item.file), 'Track', String(item.target.track)].join(','));
    rows.push([csv(item.file), 'Composer', csv(item.target.composer)].join(','));
    table.push(`${item.name}\t->\t${finalName}\t${item.score.toFixed(3)}\tmargin=${item.margin.toFixed(3)}`);
  }

  fs.mkdirSync('reports', { recursive: true });
  fs.writeFileSync(PLAN, rows.join('\r\n') + '\r\n', 'utf8');
  console.log(table.join('\n'));
  console.log('plan: ' + PLAN);

  if (dryRun) return 0;

  const tagged = spawnSync(TAGSCAN, ['setfile', PLAN, BACKUP], { encoding: 'utf8', stdio: 'inherit' });
  if (tagged.status !== 0) throw new Error('TagScan setfile failed with ' + tagged.status);

  // Two phases: the titles are a permutation, so every target name can be taken.
  const temp = plan.map((item, i) => {
    const tmp = path.join(albumDir, '.pistas-tmp-' + i + path.extname(item.name));
    fs.renameSync(item.file, tmp);
    return { ...item, tmp };
  });
  for (const item of temp) fs.renameSync(item.tmp, path.join(albumDir, item.finalName));
  console.log('renamed ' + temp.length + ' files');
  return 0;
}

try {
  process.exitCode = main(process.argv.slice(2));
} catch (error) {
  console.error('ERROR ' + error.message);
  process.exitCode = 1;
}
