import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const HUB_DIR = path.resolve(__dirname, '..');
const WP_DIR = path.join(HUB_DIR, 'public', 'wallpapers');
const TMP_DIR = path.join(HUB_DIR, '.tmp_wp');

fs.mkdirSync(WP_DIR, { recursive: true });
fs.mkdirSync(TMP_DIR, { recursive: true });

const UA = 'meniq-hub/1.0 (https://github.com/JustNightt/OpenPixel; desktop-templates)';

export const PHOTO_SOURCES = [
  {
    file: 'saturn-rings.webp',
    url: 'https://images-assets.nasa.gov/image/PIA17172/PIA17172~orig.jpg',
    credit: 'NASA/JPL-Caltech/Space Science Institute — Cassini (Public Domain)',
    creditUrl: 'https://images.nasa.gov/details/PIA17172',
  },
  {
    file: 'black-hole.webp',
    url: "https://upload.wikimedia.org/wikipedia/commons/3/37/Black_hole%27s_accretion_disk_blank.jpg",
    credit: 'NASA Goddard Space Flight Center / J. Schnittman (Public Domain)',
    creditUrl: 'https://commons.wikimedia.org/wiki/File:Black_hole%27s_accretion_disk_blank.jpg',
  },
  {
    file: 'carina-cliffs.webp',
    url: 'https://images-assets.nasa.gov/image/carina_nebula/carina_nebula~large.jpg',
    credit: 'NASA, ESA, CSA, STScI — JWST NIRCam (Public Domain)',
    creditUrl: 'https://images.nasa.gov/details/carina_nebula',
  },
  {
    file: 'cricket-floodlights.webp',
    url: 'https://upload.wikimedia.org/wikipedia/commons/0/0d/Melbourne_%28AU%29%2C_View_from_Eureka_Tower%2C_Melbourne_Cricket_Ground_--_2019_--_1450.jpg',
    credit: 'Dietmar Rabich / Wikimedia Commons — MCG Aerial Bowl (CC BY-SA 4.0)',
    creditUrl: 'https://commons.wikimedia.org/wiki/File:Melbourne_(AU),_View_from_Eureka_Tower,_Melbourne_Cricket_Ground_--_2019_--_1450.jpg',
  },
  {
    file: 'football-arena.webp',
    url: 'https://upload.wikimedia.org/wikipedia/commons/3/36/Allianz_arena_at_night_Richard_Bartz.jpg',
    credit: 'Richard Bartz / Wikimedia Commons — Allianz Arena Night (CC BY-SA 2.5)',
    creditUrl: 'https://commons.wikimedia.org/wiki/File:Allianz_arena_at_night_Richard_Bartz.jpg',
  },
  {
    file: 'f1-circuit.webp',
    url: 'https://upload.wikimedia.org/wikipedia/commons/f/f0/1_singapore_f1_night_race_2012_city_skyline.jpg',
    credit: 'Wikimedia Commons — Singapore F1 Night Race (CC BY-SA 2.0)',
    creditUrl: 'https://commons.wikimedia.org/wiki/File:1_singapore_f1_night_race_2012_city_skyline.jpg',
  },
  {
    file: 'taj-mahal-dusk.webp',
    url: 'https://upload.wikimedia.org/wikipedia/commons/1/1f/Taj_Mahal_N-UP-A28-a.jpg',
    credit: 'Wikimedia Commons — Taj Mahal Marble Reflection (CC BY-SA 3.0)',
    creditUrl: 'https://commons.wikimedia.org/wiki/File:Taj_Mahal_N-UP-A28-a.jpg',
  },
  {
    file: 'golden-temple-night.webp',
    url: 'https://upload.wikimedia.org/wikipedia/commons/4/4a/Night_View_of_The_Golden_Temple.jpg',
    credit: 'Wikimedia Commons — Harmandir Sahib Night Sarovar (CC BY-SA 4.0)',
    creditUrl: 'https://commons.wikimedia.org/wiki/File:Night_View_of_The_Golden_Temple.jpg',
  },
  {
    file: 'kyoto-torii.webp',
    url: 'https://upload.wikimedia.org/wikipedia/commons/f/f3/Romon_at_dusk%2C_view_from_inside%2C_Fushimi_Inari-taisha%2C_Kyoto%2C_2016.jpg',
    credit: 'Basile Morin / Wikimedia Commons — Fushimi Inari Dusk (CC0)',
    creditUrl: 'https://commons.wikimedia.org/wiki/File:Romon_at_dusk,_view_from_inside,_Fushimi_Inari-taisha,_Kyoto,_2016.jpg',
  },
  {
    file: 'dolomites-alpenglow.webp',
    url: 'https://upload.wikimedia.org/wikipedia/commons/6/6f/Alpengl%C3%BChen_5236.jpg',
    credit: 'Wikimedia Commons — Dolomites Alpenglow (CC BY-SA 3.0)',
    creditUrl: 'https://commons.wikimedia.org/wiki/File:Alpengl%C3%BChen_5236.jpg',
  },
  {
    file: 'iceland-aurora.webp',
    url: 'https://upload.wikimedia.org/wikipedia/commons/1/17/Iceland_lake_Northern_Lights_%28Unsplash%29.jpg',
    credit: 'Jonatan Pie / Wikimedia Commons (CC0 Public Domain)',
    creditUrl: 'https://commons.wikimedia.org/wiki/File:Iceland_lake_Northern_Lights_(Unsplash).jpg',
  },
  {
    file: 'mount-fuji-dusk.webp',
    url: 'https://upload.wikimedia.org/wikipedia/commons/6/63/Mount_Fuji_from_Lake_Kawaguchi_20170206.jpg',
    credit: 'Wikimedia Commons — Mount Fuji, Lake Kawaguchi (CC BY-SA 4.0)',
    creditUrl: 'https://commons.wikimedia.org/wiki/File:Mount_Fuji_from_Lake_Kawaguchi_20170206.jpg',
  },
];

async function downloadWithRetry(url, destRaw, attempts = 3) {
  for (let i = 1; i <= attempts; i++) {
    try {
      const res = await fetch(url, { headers: { 'User-Agent': UA } });
      if (!res.ok) throw new Error(`HTTP ${res.status} ${res.statusText}`);
      const ctype = res.headers.get('content-type') || '';
      if (!ctype.startsWith('image/')) throw new Error(`Invalid Content-Type: ${ctype}`);
      const buf = Buffer.from(await res.arrayBuffer());
      if (buf.length < 150_000) throw new Error(`Downloaded image too small (${buf.length} bytes)`);
      fs.writeFileSync(destRaw, buf);
      return buf.length;
    } catch (err) {
      if (i === attempts) throw err;
      await new Promise((r) => setTimeout(r, 1000 * i));
    }
  }
}

function probeSize(filePath) {
  const out = execFileSync('ffprobe', [
    '-v', 'error',
    '-select_streams', 'v:0',
    '-show_entries', 'stream=width,height',
    '-of', 'csv=p=0',
    filePath,
  ], { encoding: 'utf8' }).trim();
  const [w, h] = out.split(',').map(Number);
  return { w, h };
}

function toHighResWebp(srcRaw, destWebp) {
  execFileSync('ffmpeg', [
    '-y', '-v', 'error',
    '-i', srcRaw,
    '-vf', 'scale=1920:1080:force_original_aspect_ratio=increase,crop=1920:1080',
    '-c:v', 'libwebp',
    '-quality', '88',
    '-compression_level', '5',
    destWebp,
  ]);
}

async function run() {
  // Remove stale non-curated placeholder files
  const keepSet = new Set(PHOTO_SOURCES.map((p) => p.file));
  for (const existing of fs.readdirSync(WP_DIR)) {
    if (!keepSet.has(existing)) {
      fs.unlinkSync(path.join(WP_DIR, existing));
    }
  }

  for (const src of PHOTO_SOURCES) {
    const destWebp = path.join(WP_DIR, src.file);
    const rawTmp = path.join(TMP_DIR, src.file + '.jpg');

    if (fs.existsSync(destWebp)) {
      try {
        const stat = fs.statSync(destWebp);
        const dim = probeSize(destWebp);
        if (stat.size >= 50_000 && dim.w >= 1920 && dim.h >= 1080) {
          console.log(`[SKIP] ${src.file} (${dim.w}x${dim.h}, ${Math.round(stat.size / 1024)} KB)`);
          continue;
        }
      } catch {}
    }

    process.stdout.write(`[FETCH] ${src.file} ... `);
    const rawBytes = await downloadWithRetry(src.url, rawTmp);
    const rawDim = probeSize(rawTmp);
    if (rawDim.w < 1920 || rawDim.w / Math.max(1, rawDim.h) < 1.35) {
      throw new Error(`Source ${src.file} failed dimension gate: ${rawDim.w}x${rawDim.h}`);
    }
    toHighResWebp(rawTmp, destWebp);
    const finalDim = probeSize(destWebp);
    const finalSize = fs.statSync(destWebp).size;
    console.log(`${rawDim.w}x${rawDim.h} (${Math.round(rawBytes / 1024)} KB) -> ${finalDim.w}x${finalDim.h} (${Math.round(finalSize / 1024)} KB)`);
    fs.unlinkSync(rawTmp);
  }

  fs.rmSync(TMP_DIR, { recursive: true, force: true });
  console.log('ALL 12 REAL HIGH-RES WALLPAPERS VERIFIED.');
}

run().catch((err) => {
  console.error(err);
  process.exit(1);
});
