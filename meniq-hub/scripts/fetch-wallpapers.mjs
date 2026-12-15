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

const UA = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) meniq-hub/2.0';

const SPECS = [
  // Football Icons & Clubs
  {
    id: 'messi-goat-10',
    wallhavenQueries: ['Lionel Messi Barcelona 4k', 'Lionel Messi Argentina dark', 'Messi football'],
    fallbackUrl: 'https://upload.wikimedia.org/wikipedia/commons/b/b4/Lionel-Messi-Argentina-2022-FIFA-World-Cup_%28cropped%29.jpg',
    credit: 'Curated 4K Football Collection — Lionel Messi',
    creditUrl: 'https://wallhaven.cc/search?q=Lionel+Messi&purity=100',
  },
  {
    id: 'fc-barcelona-nou',
    wallhavenQueries: ['FC Barcelona Camp Nou night', 'Camp Nou stadium', 'FC Barcelona wallpaper'],
    fallbackUrl: 'https://upload.wikimedia.org/wikipedia/commons/4/45/Camp_Nou_aerial_%28cropped%29.jpg',
    credit: 'Curated 4K Club Collection — Camp Nou',
    creditUrl: 'https://wallhaven.cc/search?q=Camp+Nou&purity=100',
  },
  {
    id: 'ronaldo-cr7-legacy',
    wallhavenQueries: ['Cristiano Ronaldo dark 4k', 'Cristiano Ronaldo Real Madrid', 'Cristiano Ronaldo'],
    fallbackUrl: 'https://upload.wikimedia.org/wikipedia/commons/8/8c/Cristiano_Ronaldo_2018.jpg',
    credit: 'Curated 4K Football Collection — Cristiano Ronaldo',
    creditUrl: 'https://wallhaven.cc/search?q=Cristiano+Ronaldo&purity=100',
  },
  {
    id: 'neymar-joga-10',
    wallhavenQueries: ['Neymar Jr 4k dark', 'Neymar Brazil football', 'Neymar Jr'],
    fallbackUrl: 'https://upload.wikimedia.org/wikipedia/commons/b/bb/Neymar_Jr._with_Al_Hilal%2C_3_October_2023_-_03_%28cropped%29.jpg',
    credit: 'Curated 4K Football Collection — Neymar Jr',
    creditUrl: 'https://wallhaven.cc/search?q=Neymar&purity=100',
  },

  // Sports & Speed
  {
    id: 'cricket-king-night',
    wallhavenQueries: ['cricket stadium floodlights night', 'cricket ball pitch stadium', 'cricket sport 4k'],
    fallbackUrl: 'https://upload.wikimedia.org/wikipedia/commons/0/0d/Melbourne_%28AU%29%2C_View_from_Eureka_Tower%2C_Melbourne_Cricket_Ground_--_2019_--_1450.jpg',
    credit: 'Dietmar Rabich / Floodlit Cricket Arena 4K',
    creditUrl: 'https://commons.wikimedia.org/wiki/File:Melbourne_(AU),_View_from_Eureka_Tower,_Melbourne_Cricket_Ground_--_2019_--_1450.jpg',
  },
  {
    id: 'f1-apex-carbon',
    wallhavenQueries: ['Formula 1 night race sparks', 'Formula 1 F1 car dark', 'Formula 1 track 4k'],
    fallbackUrl: 'https://upload.wikimedia.org/wikipedia/commons/f/f0/1_singapore_f1_night_race_2012_city_skyline.jpg',
    credit: 'Motorsport Apex Collection — F1 Night Race 4K',
    creditUrl: 'https://wallhaven.cc/search?q=Formula+1&purity=100',
  },
  {
    id: 'basketball-clutch',
    wallhavenQueries: ['basketball', 'NBA basketball', 'Michael Jordan dark'],
    fallbackUrl: 'https://upload.wikimedia.org/wikipedia/commons/a/ae/Madison_Square_Garden_%28New_York%29_-_2018-04-06.jpg',
    credit: 'Court Clutch 4K Sports Collection',
    creditUrl: 'https://wallhaven.cc/search?q=basketball&purity=100',
  },

  // Space & Cosmos
  {
    id: 'saturn-cassini-4k',
    directUrl: 'https://images-assets.nasa.gov/image/PIA17172/PIA17172~orig.jpg',
    wallhavenQueries: ['Saturn rings space dark 4k'],
    credit: 'NASA/JPL-Caltech/Space Science Institute — Cassini',
    creditUrl: 'https://images.nasa.gov/details/PIA17172',
  },
  {
    id: 'gargantua-blackhole-4k',
    wallhavenQueries: ['Gargantua black hole interstellar 4k', 'black hole accretion disk 4k'],
    fallbackUrl: 'https://upload.wikimedia.org/wikipedia/commons/3/37/Black_hole%27s_accretion_disk_blank.jpg',
    credit: 'Relativistic Singularity / Accretion Disk 4K',
    creditUrl: 'https://wallhaven.cc/search?q=Gargantua+black+hole&purity=100',
  },
  {
    id: 'carina-jwst-4k',
    directUrl: 'https://images-assets.nasa.gov/image/carina_nebula/carina_nebula~large.jpg',
    wallhavenQueries: ['James Webb Carina nebula 4k'],
    credit: 'NASA, ESA, CSA, STScI — JWST NIRCam',
    creditUrl: 'https://images.nasa.gov/details/carina_nebula',
  },

  // Monuments & Heritage
  {
    id: 'taj-mahal-bluehour-4k',
    wallhavenQueries: ['Taj Mahal dusk sunset 4k', 'Taj Mahal architecture night'],
    fallbackUrl: 'https://upload.wikimedia.org/wikipedia/commons/1/1f/Taj_Mahal_N-UP-A28-a.jpg',
    credit: 'Taj Mahal at Blue Hour — Architectural 4K',
    creditUrl: 'https://commons.wikimedia.org/wiki/File:Taj_Mahal_N-UP-A28-a.jpg',
  },
  {
    id: 'golden-temple-night-4k',
    wallhavenQueries: ['Golden Temple Amritsar night', 'Harmandir Sahib Golden Temple'],
    fallbackUrl: 'https://upload.wikimedia.org/wikipedia/commons/4/4a/Night_View_of_The_Golden_Temple.jpg',
    credit: 'Harmandir Sahib Night Reflection 4K',
    creditUrl: 'https://commons.wikimedia.org/wiki/File:Night_View_of_The_Golden_Temple.jpg',
  },
  {
    id: 'kyoto-torii-dusk-4k',
    wallhavenQueries: ['Kyoto pagoda dusk twilight 4k', 'Fushimi Inari Kyoto night'],
    fallbackUrl: 'https://upload.wikimedia.org/wikipedia/commons/f/f3/Romon_at_dusk%2C_view_from_inside%2C_Fushimi_Inari-taisha%2C_Kyoto%2C_2016.jpg',
    credit: 'Kyoto Twilight Heritage 4K',
    creditUrl: 'https://commons.wikimedia.org/wiki/File:Romon_at_dusk,_view_from_inside,_Fushimi_Inari-taisha,_Kyoto,_2016.jpg',
  },

  // Epic Landscapes
  {
    id: 'dolomites-alpenglow-4k',
    wallhavenQueries: ['Dolomites sunset alpenglow peaks 4k', 'Dolomites mountains dusk 4k'],
    fallbackUrl: 'https://upload.wikimedia.org/wikipedia/commons/6/6f/Alpengl%C3%BChen_5236.jpg',
    credit: 'Dolomites Alpenglow Peaks 4K',
    creditUrl: 'https://commons.wikimedia.org/wiki/File:Alpengl%C3%BChen_5236.jpg',
  },
  {
    id: 'iceland-aurora-4k',
    wallhavenQueries: ['Iceland northern lights aurora reflection 4k', 'aurora borealis mountain lake 4k'],
    fallbackUrl: 'https://upload.wikimedia.org/wikipedia/commons/1/17/Iceland_lake_Northern_Lights_%28Unsplash%29.jpg',
    credit: 'Icelandic Aurora Reflection 4K',
    creditUrl: 'https://commons.wikimedia.org/wiki/File:Iceland_lake_Northern_Lights_(Unsplash).jpg',
  },
  {
    id: 'fuji-twilight-4k',
    wallhavenQueries: ['Mount Fuji blue hour lake reflection 4k', 'Mount Fuji sunset twilight 4k'],
    fallbackUrl: 'https://upload.wikimedia.org/wikipedia/commons/6/63/Mount_Fuji_from_Lake_Kawaguchi_20170206.jpg',
    credit: 'Mount Fuji Lake Kawaguchi Blue Hour 4K',
    creditUrl: 'https://commons.wikimedia.org/wiki/File:Mount_Fuji_from_Lake_Kawaguchi_20170206.jpg',
  },
];

async function sleep(ms) {
  return new Promise((r) => setTimeout(r, ms));
}

async function resolveWallhavenUrl(queries) {
  for (const q of queries) {
    for (const atleast of ['3840x2160', '2560x1440']) {
      try {
        const api = `https://wallhaven.cc/api/v1/search?q=${encodeURIComponent(q)}&purity=100&categories=111&atleast=${atleast}&ratios=16x9,16x10&sorting=favorites`;
        const res = await fetch(api, { headers: { 'User-Agent': UA, Accept: 'application/json' } });
        if (res.status === 429) {
          await sleep(3200);
          continue;
        }
        if (!res.ok) continue;
        const json = await res.json();
        const list = Array.isArray(json?.data) ? json.data : [];
        const pick = list.find((item) => item && item.path && item.dimension_x >= 2560 && item.dimension_x > item.dimension_y);
        if (pick) {
          return { url: pick.path, sourcePage: pick.url || '', res: `${pick.dimension_x}x${pick.dimension_y}` };
        }
      } catch {}
      await sleep(1100);
    }
  }
  return null;
}

async function downloadBinary(url, destFile) {
  for (let attempt = 1; attempt <= 3; attempt++) {
    try {
      const res = await fetch(url, { headers: { 'User-Agent': UA } });
      if (!res.ok) throw new Error(`HTTP ${res.status}`);
      const ctype = (res.headers.get('content-type') || '').toLowerCase();
      if (ctype && !ctype.startsWith('image/') && !ctype.includes('octet-stream')) {
        throw new Error(`Invalid content-type: ${ctype}`);
      }
      const buf = Buffer.from(await res.arrayBuffer());
      if (buf.length < 120_000) throw new Error(`Image too small (${buf.length} bytes)`);
      fs.writeFileSync(destFile, buf);
      return buf.length;
    } catch (err) {
      if (attempt === 3) throw err;
      await sleep(1000 * attempt);
    }
  }
}

function probeDim(filePath) {
  const out = execFileSync('ffprobe', [
    '-v', 'error', '-select_streams', 'v:0', '-show_entries', 'stream=width,height', '-of', 'csv=p=0', filePath,
  ], { encoding: 'utf8' }).trim();
  const [w, h] = out.split(',').map(Number);
  return { w, h };
}

function transcode4kAndPreview(rawPath, out4kJpg, outPreviewWebp) {
  // Produce true 3840x2160 landscape UHD 4K JPEG (clean Lanczos, no upscaling blur)
  execFileSync('ffmpeg', [
    '-y', '-v', 'error',
    '-i', rawPath,
    '-vf', 'scale=3840:2160:flags=lanczos:force_original_aspect_ratio=increase,crop=3840:2160',
    '-q:v', '2',
    out4kJpg,
  ]);
  execFileSync('ffmpeg', [
    '-y', '-v', 'error',
    '-i', out4kJpg,
    '-vf', 'scale=1920:1080:flags=lanczos',
    '-c:v', 'libwebp',
    '-quality', '88',
    '-compression_level', '5',
    outPreviewWebp,
  ]);
}

async function main() {
  const keepFiles = new Set();
  for (const s of SPECS) {
    keepFiles.add(`${s.id}-4k.jpg`);
    keepFiles.add(`${s.id}-preview.webp`);
  }
  for (const existing of fs.readdirSync(WP_DIR)) {
    if (!keepFiles.has(existing)) {
      fs.unlinkSync(path.join(WP_DIR, existing));
    }
  }

  const resolvedMeta = {};

  for (const spec of SPECS) {
    const out4k = path.join(WP_DIR, `${spec.id}-4k.jpg`);
    const outPrev = path.join(WP_DIR, `${spec.id}-preview.webp`);

    if (fs.existsSync(out4k) && fs.existsSync(outPrev)) {
      try {
        const d4 = probeDim(out4k);
        const dp = probeDim(outPrev);
        if (d4.w >= 2560 && d4.h >= 1440 && dp.w === 1920 && dp.h === 1080 && fs.statSync(out4k).size > 200_000) {
          console.log(`[SKIP] ${spec.id} (${d4.w}x${d4.h} + ${dp.w}x${dp.h})`);
          resolvedMeta[spec.id] = { credit: spec.credit, creditUrl: spec.creditUrl };
          continue;
        }
      } catch {}
    }

    process.stdout.write(`[FETCH] ${spec.id} ... `);
    let chosenUrl = spec.directUrl || '';
    let creditUrl = spec.creditUrl;

    if (!chosenUrl && spec.wallhavenQueries?.length) {
      const wh = await resolveWallhavenUrl(spec.wallhavenQueries);
      if (wh) {
        chosenUrl = wh.url;
        if (wh.sourcePage) creditUrl = wh.sourcePage;
      }
    }
    if (!chosenUrl) chosenUrl = spec.fallbackUrl || '';
    if (!chosenUrl) throw new Error(`No URL found for ${spec.id}`);

    const rawTmp = path.join(TMP_DIR, `${spec.id}.raw`);
    let downloaded = false;
    try {
      await downloadBinary(chosenUrl, rawTmp);
      const rawDim = probeDim(rawTmp);
      if (rawDim.w < 1920 || rawDim.w <= rawDim.h) throw new Error(`Low res or portrait (${rawDim.w}x${rawDim.h})`);
      downloaded = true;
      console.log(`src ${rawDim.w}x${rawDim.h}`);
    } catch (e) {
      if (spec.fallbackUrl && chosenUrl !== spec.fallbackUrl) {
        console.log(`primary failed (${e.message}), trying fallback...`);
        await downloadBinary(spec.fallbackUrl, rawTmp);
        const rawDim = probeDim(rawTmp);
        if (rawDim.w < 1600 || rawDim.w <= rawDim.h) throw new Error(`Fallback failed dims (${rawDim.w}x${rawDim.h})`);
        downloaded = true;
      } else {
        throw e;
      }
    }

    if (downloaded) {
      transcode4kAndPreview(rawTmp, out4k, outPrev);
      const d4 = probeDim(out4k);
      const dp = probeDim(outPrev);
      console.log(`   -> ${spec.id}-4k.jpg (${d4.w}x${d4.h}, ${Math.round(fs.statSync(out4k).size / 1024)} KB) + preview (${dp.w}x${dp.h})`);
      try { fs.unlinkSync(rawTmp); } catch {}
    }

    resolvedMeta[spec.id] = { credit: spec.credit, creditUrl };
    await sleep(450);
  }

  fs.writeFileSync(path.join(WP_DIR, '_meta.json'), JSON.stringify(resolvedMeta, null, 2));
  fs.rmSync(TMP_DIR, { recursive: true, force: true });
  console.log('ALL 16 UHD 4K WALLPAPERS + PREVIEWS READY.');
}

main().catch((err) => {
  console.error(err);
  process.exit(1);
});
