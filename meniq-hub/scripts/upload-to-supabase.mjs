import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { createClient } from '@supabase/supabase-js';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const HUB_DIR = path.resolve(__dirname, '..');
const WALL_DIR = path.join(HUB_DIR, 'public', 'wallpapers');
const TPL_DIR = path.join(HUB_DIR, 'public', 'templates');
const CATALOG_PATH = path.join(HUB_DIR, 'public', 'catalog.json');

function loadEnv() {
  const map = { ...process.env };
  for (const f of ['.env.local', '.env.local.txt', '.env']) {
    const p = path.join(HUB_DIR, f);
    if (!fs.existsSync(p)) continue;
    for (const line of fs.readFileSync(p, 'utf8').split(/\r?\n/)) {
      const t = line.trim();
      if (!t || t.startsWith('#')) continue;
      const eq = t.indexOf('=');
      if (eq <= 0) continue;
      const k = t.slice(0, eq).trim();
      let v = t.slice(eq + 1).trim();
      if ((v.startsWith('"') && v.endsWith('"')) || (v.startsWith("'") && v.endsWith("'"))) v = v.slice(1, -1);
      if (!map[k]) map[k] = v;
    }
  }
  return map;
}

async function main() {
  const env = loadEnv();
  const url = (env.VITE_SUPABASE_URL || '').trim().replace(/\/+$/, '');
  const serviceKey = (env.SUPABASE_SERVICE_ROLE_KEY || '').trim();

  if (!url || url.includes('YOUR_PROJECT_ID') || !serviceKey || serviceKey.includes('YOUR_')) {
    console.error('[supabase] Missing real VITE_SUPABASE_URL or SUPABASE_SERVICE_ROLE_KEY in .env.local.');
    console.error('  Keeping local public/wallpapers/ intact so offline preview still works.');
    process.exit(2);
  }

  const supabase = createClient(url, serviceKey, { auth: { persistSession: false } });

  // 1. Ensure public 'wallpapers' bucket exists
  const { error: bucketErr } = await supabase.storage.createBucket('wallpapers', {
    public: true,
    fileSizeLimit: 15728640, // 15 MB per 4K image
  });
  if (bucketErr && !/already exists/i.test(bucketErr.message)) {
    throw new Error(`Bucket creation failed: ${bucketErr.message}`);
  }
  await supabase.storage.updateBucket('wallpapers', { public: true });
  console.log('[supabase] Storage bucket "wallpapers" verified (public).');

  // 2. Verify 'public.templates' table exists
  const { error: tableCheckErr } = await supabase.from('templates').select('id').limit(1);
  if (tableCheckErr) {
    throw new Error(
      `Table "public.templates" check failed (${tableCheckErr.message}). Run supabase/schema.sql in your Supabase SQL Editor first.`,
    );
  }

  const catalog = JSON.parse(fs.readFileSync(CATALOG_PATH, 'utf8'));
  const items = catalog.items || [];
  const cdnChecks = [];
  const rows = [];

  for (const item of items) {
    let cdn4k = '';
    let cdnPrev = '';
    let cdnVideo = item.liveVideoUrl || '';

    if (item.wallpaperType === 'shader' && item.shaderId) {
      const pJpg = `posters/${item.shaderId}-4k.jpg`;
      const pWebp = `posters/${item.shaderId}-preview.webp`;
      const jpgLocal = path.join(WALL_DIR, 'posters', `${item.shaderId}-4k.jpg`);
      const webpLocal = path.join(WALL_DIR, 'posters', `${item.shaderId}-preview.webp`);
      if (!fs.existsSync(jpgLocal) || !fs.existsSync(webpLocal)) {
        throw new Error(`Missing shader poster for ${item.id}: ${jpgLocal}`);
      }
      const { error: e1 } = await supabase.storage.from('wallpapers').upload(pJpg, fs.readFileSync(jpgLocal), {
        contentType: 'image/jpeg', cacheControl: '31536000', upsert: true,
      });
      if (e1) throw new Error(`Upload failed (${pJpg}): ${e1.message}`);
      const { error: e2 } = await supabase.storage.from('wallpapers').upload(pWebp, fs.readFileSync(webpLocal), {
        contentType: 'image/webp', cacheControl: '31536000', upsert: true,
      });
      if (e2) throw new Error(`Upload failed (${pWebp}): ${e2.message}`);
      cdn4k = `${url}/storage/v1/object/public/wallpapers/${pJpg}`;
      cdnPrev = `${url}/storage/v1/object/public/wallpapers/${pWebp}`;
      cdnChecks.push(cdn4k, cdnPrev);
    } else {
      const stem = path.basename(item.wallpaper4k).replace(/-4k\.jpg$/i, '');
      const jpgName = `${stem}-4k.jpg`;
      const webpName = `${stem}-preview.webp`;
      const jpgLocal = path.join(WALL_DIR, jpgName);
      const webpLocal = path.join(WALL_DIR, webpName);

      if (!fs.existsSync(jpgLocal) || !fs.existsSync(webpLocal)) {
        throw new Error(`Missing local asset for ${item.id}: ${jpgName} / ${webpName}`);
      }

      const { error: upJpgErr } = await supabase.storage.from('wallpapers').upload(jpgName, fs.readFileSync(jpgLocal), {
        contentType: 'image/jpeg',
        cacheControl: '31536000',
        upsert: true,
      });
      if (upJpgErr) throw new Error(`Upload failed (${jpgName}): ${upJpgErr.message}`);

      const { error: upWebpErr } = await supabase.storage.from('wallpapers').upload(webpName, fs.readFileSync(webpLocal), {
        contentType: 'image/webp',
        cacheControl: '31536000',
        upsert: true,
      });
      if (upWebpErr) throw new Error(`Upload failed (${webpName}): ${upWebpErr.message}`);

      cdn4k = `${url}/storage/v1/object/public/wallpapers/${jpgName}`;
      cdnPrev = `${url}/storage/v1/object/public/wallpapers/${webpName}`;
      cdnChecks.push(cdn4k, cdnPrev);
    }

    item.wallpaper4k = cdn4k;
    item.wallpaperPreview = cdnPrev;
    item.spec.Wallpaper.CustomWallpaperPath = cdn4k;
    if (cdnVideo) item.spec.Wallpaper.LiveVideoUrl = cdnVideo;

    fs.writeFileSync(path.join(TPL_DIR, `${item.id}.meniqtemplate`), JSON.stringify(item.spec, null, 2), 'utf8');

    rows.push({
      id: item.id,
      name: item.name,
      category: item.category,
      tagline: item.tagline,
      credit: item.credit || '',
      credit_url: item.creditUrl || '',
      wallpaper_4k_url: cdn4k,
      wallpaper_preview_url: cdnPrev,
      wallpaper_type: item.wallpaperType || 'static',
      shader_id: item.shaderId || '',
      shader_uniforms: item.shaderUniforms || {},
      live_video_url: cdnVideo,
      accent_hex: item.accentHex,
      secondary_hex: item.secondaryHex || '',
      surface_mode: item.surfaceMode || 'dark',
      font_family: item.fontFamily || 'Inter',
      clock_variant: item.clockVariant || 'bottom-left-editorial',
      badge_text: item.badgeText || '',
      layout_blueprint: item.spec,
      featured: Boolean(item.featured),
    });
    console.log(`  [uploaded] ${item.id}`);
  }

  const { error: upsertErr } = await supabase.from('templates').upsert(rows, { onConflict: 'id' });
  if (upsertErr) throw new Error(`Templates upsert failed: ${upsertErr.message}`);
  console.log(`[supabase] Upserted ${rows.length} templates into public.templates.`);

  // 3. Verify EVERY CDN URL returns HTTP 200 before removing local files
  for (const u of cdnChecks) {
    const res = await fetch(u, { method: 'HEAD', signal: AbortSignal.timeout(12000) });
    if (!res.ok) throw new Error(`CDN verification failed (${res.status}) for ${u}`);
  }
  console.log(`[supabase] Verified ${cdnChecks.length}/${cdnChecks.length} CDN URLs return HTTP 200.`);

  fs.writeFileSync(CATALOG_PATH, JSON.stringify({ ...catalog, items }, null, 2), 'utf8');

  // 4. Clean local heavy wallpaper images & shader posters now that Supabase CDN is verified
  const cleanDirImages = (dir) => {
    if (!fs.existsSync(dir)) return;
    for (const f of fs.readdirSync(dir)) {
      if (/\.(jpg|jpeg|webp|png|mp4|webm)$/i.test(f)) {
        fs.unlinkSync(path.join(dir, f));
      }
    }
  };
  cleanDirImages(WALL_DIR);
  cleanDirImages(path.join(WALL_DIR, 'posters'));
  cleanDirImages(path.join(WALL_DIR, 'live'));
  console.log('[cleanup] Removed local public/wallpapers/* binaries; catalog.json now points directly to Supabase CDN.');
}

main().catch((e) => {
  console.error(e);
  process.exit(1);
});
