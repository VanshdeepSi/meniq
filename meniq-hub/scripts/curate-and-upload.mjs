import fs from 'node:fs';
import path from 'node:path';
import { execFileSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const HUB_ROOT = path.resolve(__dirname, '..');
const OUT_DIR = path.join(HUB_ROOT, 'public', 'wallpapers');
const META_PATH = path.join(OUT_DIR, '_meta.json');

fs.mkdirSync(OUT_DIR, { recursive: true });

function loadEnvMap() {
  const map = { ...process.env };
  for (const name of ['.env.local', '.env.local.txt', '.env']) {
    const p = path.join(HUB_ROOT, name);
    if (!fs.existsSync(p)) continue;
    const raw = fs.readFileSync(p, 'utf8');
    for (const line of raw.split(/\r?\n/)) {
      const trimmed = line.trim();
      if (!trimmed || trimmed.startsWith('#')) continue;
      const eq = trimmed.indexOf('=');
      if (eq <= 0) continue;
      const k = trimmed.slice(0, eq).trim();
      let v = trimmed.slice(eq + 1).trim();
      if ((v.startsWith('"') && v.endsWith('"')) || (v.startsWith("'") && v.endsWith("'"))) {
        v = v.slice(1, -1);
      }
      if (!map[k]) map[k] = v;
    }
  }
  return map;
}

const ENV = loadEnvMap();

const NEW_TARGETS = [
  {
    id: 'lamine-yamal-19',
    wallhavenQueries: ['lamine yamal barcelona', 'barcelona camp nou night', 'football player neon dark'],
    prompt:
      'Cinematic editorial photography of a young football winger silhouette in dark garnet and deep navy stadium tunnel floodlights, subtle crimson mist, wet pitch reflections, subject composed on right third leaving clean dark negative space on top left, 85mm f/1.4, ultra-detailed wallpaper, zero text, no watermarks',
    credit: 'meniq Studio · Wallhaven',
  },
  {
    id: 'kevin-de-bruyne-17',
    wallhavenQueries: ['kevin de bruyne', 'manchester city night stadium', 'football playmaker floodlights'],
    prompt:
      'Moody sports editorial wide shot of a football playmaker in sky-blue kit amidst night stadium rain and crisp cyan floodlight beams, clean dark background on left side for minimalist clock typography, volumetric mist, 16:9 desktop wallpaper, zero text',
    credit: 'meniq Studio · Wallhaven',
  },
  {
    id: 'spiderman-neon-rain',
    wallhavenQueries: ['spider man neon dark 4k', 'spiderman rain night', 'spider-man skyline'],
    prompt:
      'Cinematic ultra-wide wallpaper of Spider-Man crouching silently on a dark rain-soaked gargoyle high above Manhattan at midnight, soft bokeh crimson and electric cyan neon reflections, clean dark sky on left side, moody chiaroscuro lighting, 16:9, zero text',
    credit: 'Wallhaven · Hero Archive',
  },
  {
    id: 'avengers-endgame-hud',
    wallhavenQueries: ['avengers endgame dark', 'iron man helmet dark', 'cosmic citadel twilight'],
    prompt:
      'Epic cosmic sci-fi horizon wallpaper of ancient ruined temple stones under a vast deep indigo twilight sky with subtle glowing gold sparks drifting upward along lower third, wide clean dark upper sky negative space, IMAX 70mm look, 16:9, zero text',
    credit: 'Wallhaven · Hero Archive',
  },
  {
    id: 'batman-gotham-noir',
    wallhavenQueries: ['batman dark rain 4k', 'batman gotham noir', 'dark knight rooftop night'],
    prompt:
      'Neo-noir gothic architecture wallpaper, solitary dark armored silhouette on wet stone gargoyle overlooking moody misty Gotham cityscape with faint amber glow and obsidian clouds on left, Roger Deakins cinematography, 16:9, zero text',
    credit: 'Wallhaven · Noir Archive',
  },
  {
    id: 'interstellar-beyond',
    wallhavenQueries: ['interstellar astronaut space', 'astronaut planet horizon 4k', 'sci-fi space ring'],
    prompt:
      'Hard sci-fi wide wallpaper, solitary white EVA astronaut suspended before an immense illuminated ring spacecraft orbiting a deep sapphire-and-obsidian ocean planet, crisp starfield negative space, Interstellar 70mm look, 16:9, zero text',
    credit: 'Wallhaven · Sci-Fi Archive',
  },
  {
    id: 'cyberpunk-tokyo-drift',
    wallhavenQueries: ['cyberpunk tokyo rain neon 4k', 'neo tokyo night street', 'cyberpunk rain alley'],
    prompt:
      'Architectural anime-realism wide wallpaper of rainy midnight Neo-Tokyo elevated highway and wet black asphalt shimmering with electric cyan and coral neon reflections, clean dark upper-right sky negative space, 16:9, zero text',
    credit: 'Wallhaven · Cyber Archive',
  },
  {
    id: 'samurai-ronin-eclipse',
    wallhavenQueries: ['samurai eclipse red', 'ronin dark minimal', 'samurai silhouette moon'],
    prompt:
      'Minimalist painterly dark anime wallpaper, solitary samurai silhouette beside misty reeds under a glowing crimson-and-gold lunar eclipse, expansive dark charcoal sky negative space on left for vertical clock, 16:9, zero text',
    credit: 'Wallhaven · Anime Archive',
  },
  {
    id: 'porsche-gt3rs-carbon',
    wallhavenQueries: ['porsche 911 gt3 rs night', 'porsche gt3 rs dark', 'supercar dark studio'],
    prompt:
      'Luxury automotive night photography, matte stealth carbon Porsche 911 GT3 RS parked on wet obsidian paddock asphalt at twilight with razor-thin glowing crimson LED taillight bar, clean dark sky negative space above roofline, 16:9, zero text',
    credit: 'Wallhaven · Motorsport Archive',
  },
  {
    id: 'virat-kohli-king',
    wallhavenQueries: ['virat kohli', 'cricket stadium floodlights night', 'cricket night match'],
    prompt:
      'Dramatic cricket night match photography, helmeted batsman silhouette standing centered at pitch under towering warm amber and emerald stadium floodlights and twilight mist, clean dark sky left negative space, 16:9, zero text',
    credit: 'meniq Studio · Cricket Archive',
  },
  {
    id: 'meniq-obsidian-metal',
    wallhavenQueries: ['abstract black wave liquid metal', 'minimalist dark wave 4k', 'black obsidian abstract'],
    prompt:
      'Ultra-minimalist industrial design wallpaper, smooth sculptural dark obsidian liquid titanium wave suspended over matte pitch-black void caught by a single ice-cyan rim reflection, Apple hardware keynote aesthetic, 16:9, zero text',
    credit: 'meniq Studio Original',
  },
  {
    id: 'elden-ashen-crown',
    wallhavenQueries: ['dark fantasy castle mist 4k', 'elden ring erdtree dark', 'gothic spire fog'],
    prompt:
      'Epic dark fantasy concept art wallpaper, monumental gothic obsidian spire citadel rising out of silver valley fog illuminated by faint warm golden embers against deep slate twilight sky, clean upper-left sky negative space, 16:9, zero text',
    credit: 'Wallhaven · Fantasy Archive',
  },
];

function probeImage(filePath) {
  try {
    const out = execFileSync('ffprobe', [
      '-v', 'error',
      '-select_streams', 'v:0',
      '-show_entries', 'stream=width,height',
      '-of', 'csv=s=x:p=0',
      filePath,
    ], { encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] }).trim();
    const m = out.match(/(\d+)x(\d+)/);
    if (!m) return null;
    return { width: parseInt(m[1], 10), height: parseInt(m[2], 10) };
  } catch {
    return null;
  }
}

function render4kAndPreview(rawPath, id) {
  const out4k = path.join(OUT_DIR, `${id}-4k.jpg`);
  const outPreview = path.join(OUT_DIR, `${id}-preview.webp`);
  const tmp4k = path.join(OUT_DIR, `.__tmp_${id}_4k.jpg`);
  const tmpPrev = path.join(OUT_DIR, `.__tmp_${id}_prev.webp`);

  execFileSync('ffmpeg', [
    '-y', '-v', 'error',
    '-i', rawPath,
    '-vf', 'scale=3840:2160:flags=lanczos:force_original_aspect_ratio=increase,crop=3840:2160',
    '-q:v', '2',
    tmp4k,
  ], { stdio: 'inherit' });

  execFileSync('ffmpeg', [
    '-y', '-v', 'error',
    '-i', tmp4k,
    '-vf', 'scale=1920:1080:flags=lanczos',
    '-c:v', 'libwebp',
    '-quality', '88',
    tmpPrev,
  ], { stdio: 'inherit' });

  fs.renameSync(tmp4k, out4k);
  fs.renameSync(tmpPrev, outPreview);
  return { out4k, outPreview };
}

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

async function fetchWallhavenCandidate(queries) {
  for (const q of queries) {
    for (const minRes of ['3840x2160', '2560x1440', '1920x1080']) {
      await sleep(1250);
      const url = `https://wallhaven.cc/api/v1/search?q=${encodeURIComponent(q)}&purity=100&categories=111&atleast=${minRes}&ratios=16x9,16x10&sorting=favorites`;
      try {
        const res = await fetch(url, {
          headers: { 'User-Agent': 'meniq-hub-curator/1.0' },
          signal: AbortSignal.timeout(12000),
        });
        if (!res.ok) continue;
        const json = await res.json();
        const hits = json?.data || [];
        for (const item of hits.slice(0, 3)) {
          if (!item?.path) continue;
          const imgRes = await fetch(item.path, {
            headers: { 'User-Agent': 'meniq-hub-curator/1.0' },
            signal: AbortSignal.timeout(18000),
          });
          if (!imgRes.ok) continue;
          const ct = imgRes.headers.get('content-type') || '';
          if (!ct.startsWith('image/')) continue;
          const buf = Buffer.from(await imgRes.arrayBuffer());
          if (buf.length < 120 * 1024) continue;
          return { buf, sourceUrl: item.url || item.path };
        }
      } catch {
        // try next query
      }
    }
  }
  return null;
}

async function generateWithGemini(prompt) {
  const apiKey = ENV.GEMINI_API_KEY;
  if (!apiKey) return null;

  const models = [
    'gemini-3-pro-image-preview',
    'gemini-2.5-flash-image',
    'gemini-3.1-flash-image-preview',
  ];

  for (const model of models) {
    for (const useAspect of [true, false]) {
      const url = `https://generativelanguage.googleapis.com/v1beta/models/${model}:generateContent?key=${encodeURIComponent(apiKey)}`;
      const generationConfig = useAspect
        ? { responseModalities: ['TEXT', 'IMAGE'], imageConfig: { aspectRatio: '16:9' } }
        : { responseModalities: ['TEXT', 'IMAGE'] };
      try {
        const res = await fetch(url, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          signal: AbortSignal.timeout(45000),
          body: JSON.stringify({
            contents: [{ parts: [{ text: `Generate an ultra-crisp 16:9 widescreen desktop wallpaper photography/art with zero text or watermarks: ${prompt}` }] }],
            generationConfig,
          }),
        });
        if (!res.ok) {
          const errTxt = await res.text().catch(() => '');
          console.log(`  [${model} aspect=${useAspect}] HTTP ${res.status}: ${errTxt.slice(0, 120)}`);
          continue;
        }
        const json = await res.json();
        const parts = json?.candidates?.[0]?.content?.parts || [];
        const img = parts.find((p) => p?.inlineData?.data);
        if (img?.inlineData?.data) {
          return { buf: Buffer.from(img.inlineData.data, 'base64'), sourceUrl: 'https://ai.google.dev' };
        }
      } catch (e) {
        console.log(`  [${model}] err: ${e.message}`);
      }
    }
  }
  return null;
}

async function ensureExistingAre4k(meta) {
  const existing4k = fs.readdirSync(OUT_DIR).filter((f) => f.endsWith('-4k.jpg') && !f.startsWith('.__tmp'));
  console.log(`Checking ${existing4k.length} existing -4k.jpg files...`);
  for (const file of existing4k) {
    const full = path.join(OUT_DIR, file);
    const dims = probeImage(full);
    if (!dims) {
      console.warn(`! Invalid image ${file}`);
      continue;
    }
    if (dims.width < 3840 || dims.height < 2160) {
      console.log(`  Upscaling ${file} (${dims.width}x${dims.height} -> 3840x2160)...`);
      const id = file.replace(/-4k\.jpg$/, '');
      const copyRaw = path.join(OUT_DIR, `.__orig_${file}`);
      fs.copyFileSync(full, copyRaw);
      try {
        render4kAndPreview(copyRaw, id);
      } finally {
        if (fs.existsSync(copyRaw)) fs.unlinkSync(copyRaw);
      }
    }
    if (!meta[file]) {
      meta[file] = { width: 3840, height: 2160 };
    }
  }
}

async function main() {
  const meta = fs.existsSync(META_PATH) ? JSON.parse(fs.readFileSync(META_PATH, 'utf8')) : {};
  await ensureExistingAre4k(meta);

  for (const target of NEW_TARGETS) {
    const jpgPath = path.join(OUT_DIR, `${target.id}-4k.jpg`);
    const webpPath = path.join(OUT_DIR, `${target.id}-preview.webp`);
    if (fs.existsSync(jpgPath) && fs.existsSync(webpPath)) {
      const dims = probeImage(jpgPath);
      if (dims && dims.width >= 3840 && dims.height >= 2160) {
        console.log(`[skip] ${target.id} already verified ${dims.width}x${dims.height}`);
        continue;
      }
    }

    console.log(`[curate] ${target.id}...`);
    let found = await fetchWallhavenCandidate(target.wallhavenQueries);
    let via = 'Wallhaven';
    if (!found) {
      found = await generateWithGemini(target.prompt);
      via = 'Gemini Imagen';
    }
    if (!found) {
      console.error(`! Failed to acquire image for ${target.id}`);
      continue;
    }

    const rawTmp = path.join(OUT_DIR, `.__raw_${target.id}.bin`);
    fs.writeFileSync(rawTmp, found.buf);
    try {
      render4kAndPreview(rawTmp, target.id);
      const dims = probeImage(jpgPath);
      console.log(`  -> saved ${target.id}-4k.jpg (${dims?.width}x${dims?.height}) via ${via}`);
      meta[target.id] = {
        credit: target.credit,
        creditUrl: found.sourceUrl,
        via,
        width: dims?.width || 3840,
        height: dims?.height || 2160,
      };
    } finally {
      if (fs.existsSync(rawTmp)) fs.unlinkSync(rawTmp);
    }
  }

  fs.writeFileSync(META_PATH, JSON.stringify(meta, null, 2));
  const total4k = fs.readdirSync(OUT_DIR).filter((f) => f.endsWith('-4k.jpg')).length;
  console.log(`\nCurator complete: ${total4k} UHD 4K wallpapers ready in public/wallpapers/`);
  process.exit(0);
}

main().catch((err) => {
  console.error(err);
  process.exit(1);
});
