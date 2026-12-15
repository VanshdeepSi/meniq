import { createClient, SupabaseClient } from '@supabase/supabase-js';
import { HUB_TEMPLATES } from '../data/templates';
import { DesktopTemplateSpec, HubCategory, HubTemplateItem, ShaderUniformSpec, WallpaperType } from '../types';

const SUPABASE_URL = (import.meta.env.VITE_SUPABASE_URL || '').trim().replace(/\/+$/, '');
const SUPABASE_ANON_KEY = (import.meta.env.VITE_SUPABASE_ANON_KEY || '').trim();

let _client: SupabaseClient | null = null;

export function isSupabaseConfigured(): boolean {
  return (
    SUPABASE_URL.startsWith('https://') &&
    !SUPABASE_URL.includes('YOUR_PROJECT_ID') &&
    SUPABASE_ANON_KEY.length > 20 &&
    !SUPABASE_ANON_KEY.includes('YOUR_')
  );
}

export function getSupabaseClient(): SupabaseClient | null {
  if (!isSupabaseConfigured()) return null;
  if (!_client) {
    _client = createClient(SUPABASE_URL, SUPABASE_ANON_KEY);
  }
  return _client;
}

interface SupabaseTemplateRow {
  id: string;
  name: string;
  category: string;
  tagline: string;
  credit: string;
  credit_url: string;
  wallpaper_4k_url: string;
  wallpaper_preview_url: string;
  wallpaper_type?: WallpaperType;
  shader_id?: string;
  shader_uniforms?: ShaderUniformSpec;
  live_video_url?: string;
  accent_hex: string;
  secondary_hex?: string;
  surface_mode: 'dark' | 'light';
  font_family: string;
  clock_variant: string;
  badge_text: string;
  layout_blueprint: DesktopTemplateSpec;
  featured: boolean;
  applies_count: number;
  likes_count: number;
  created_at: string;
}

export async function fetchLiveTemplates(): Promise<{ items: HubTemplateItem[]; source: 'supabase' | 'catalog' }> {
  const client = getSupabaseClient();
  if (!client) {
    return { items: HUB_TEMPLATES, source: 'catalog' };
  }
  try {
    const { data, error } = await client
      .from('templates')
      .select('*')
      .order('featured', { ascending: false })
      .order('applies_count', { ascending: false });

    if (error || !data || data.length === 0) {
      return { items: HUB_TEMPLATES, source: 'catalog' };
    }

    const mapped: HubTemplateItem[] = (data as SupabaseTemplateRow[]).map((row) => ({
      id: row.id,
      name: row.name,
      category: row.category as Exclude<HubCategory, 'All' | 'Template Builder' | 'How to Install'>,
      tagline: row.tagline,
      credit: row.credit || 'meniq Curated 4K',
      creditUrl: row.credit_url || 'https://wallhaven.cc',
      wallpaperPreview: row.wallpaper_preview_url,
      wallpaper4k: row.wallpaper_4k_url,
      wallpaperType: row.wallpaper_type || row.layout_blueprint?.Wallpaper?.WallpaperType || 'static',
      shaderId: row.shader_id || row.layout_blueprint?.Wallpaper?.ShaderId || undefined,
      shaderUniforms: row.shader_uniforms || row.layout_blueprint?.Wallpaper?.ShaderUniforms,
      liveVideoUrl: row.live_video_url || row.layout_blueprint?.Wallpaper?.LiveVideoUrl || undefined,
      accentHex: row.accent_hex || '#2BE4EA',
      secondaryHex: row.secondary_hex || undefined,
      surfaceMode: row.surface_mode === 'light' ? 'light' : 'dark',
      fontFamily: row.font_family || 'Inter',
      clockVariant: row.clock_variant || 'bottom-left-editorial',
      badgeText: row.badge_text || row.category,
      templateUrl: `/templates/${row.id}.meniqtemplate`,
      featured: row.featured,
      applies_count: row.applies_count || 0,
      likes_count: row.likes_count || 0,
      created_at: row.created_at,
      spec: {
        ...row.layout_blueprint,
        Wallpaper: {
          ...row.layout_blueprint.Wallpaper,
          CustomWallpaperPath: row.wallpaper_4k_url || row.layout_blueprint.Wallpaper.CustomWallpaperPath,
          WallpaperType: row.wallpaper_type || row.layout_blueprint.Wallpaper.WallpaperType || 'static',
          ShaderId: row.shader_id || row.layout_blueprint.Wallpaper.ShaderId || '',
          ShaderUniforms: row.shader_uniforms || row.layout_blueprint.Wallpaper.ShaderUniforms,
          LiveVideoUrl: row.live_video_url || row.layout_blueprint.Wallpaper.LiveVideoUrl || '',
        },
      },
    }));

    return { items: mapped, source: 'supabase' };
  } catch {
    return { items: HUB_TEMPLATES, source: 'catalog' };
  }
}

export async function incrementTemplateStat(
  id: string,
  field: 'applies_count' | 'likes_count',
): Promise<void> {
  const client = getSupabaseClient();
  if (!client) return;
  try {
    await client.rpc('increment_template_stat', { p_id: id, p_field: field });
  } catch {
    // non-fatal telemetry failure
  }
}

export async function publishTemplateToSupabase(params: {
  item: {
    id: string;
    name: string;
    category: string;
    tagline: string;
    accentHex: string;
    secondaryHex?: string;
    surfaceMode: 'dark' | 'light';
    wallpaperType?: WallpaperType;
    shaderId?: string;
    shaderUniforms?: ShaderUniformSpec;
    liveVideoUrl?: string;
    fontFamily: string;
    spec: DesktopTemplateSpec;
  };
  wallpaperFile?: File | null;
  fallbackWallpaperUrl: string;
}): Promise<{ ok: boolean; message: string }> {
  const client = getSupabaseClient();
  if (!client) {
    return {
      ok: false,
      message: 'Supabase not configured yet. Add your real VITE_SUPABASE_URL & VITE_SUPABASE_ANON_KEY in .env.local.',
    };
  }

  let cdn4k = params.fallbackWallpaperUrl;
  let cdnPrev = params.fallbackWallpaperUrl;
  if (cdn4k.startsWith('/') && typeof window !== 'undefined') {
    cdn4k = `${window.location.origin}${cdn4k}`;
    cdnPrev = cdn4k;
  }

  let cdnLiveVideo = params.item.liveVideoUrl || params.item.spec.Wallpaper?.LiveVideoUrl || '';
  if (cdnLiveVideo.startsWith('blob:')) cdnLiveVideo = '';
  if (cdnLiveVideo.startsWith('/') && typeof window !== 'undefined') {
    cdnLiveVideo = `${window.location.origin}${cdnLiveVideo}`;
  }

  if (params.wallpaperFile) {
    const ext = params.wallpaperFile.name.split('.').pop()?.toLowerCase() || 'jpg';
    const isVid = params.wallpaperFile.type.startsWith('video/') || ext === 'mp4' || ext === 'webm';
    const key = isVid
      ? `live/${params.item.id}-${Date.now()}.${ext}`
      : `community/${params.item.id}-${Date.now()}.${ext}`;
    const { error: upErr } = await client.storage.from('wallpapers').upload(key, params.wallpaperFile, {
      contentType: params.wallpaperFile.type || (isVid ? 'video/mp4' : 'image/jpeg'),
      cacheControl: '31536000',
      upsert: true,
    });
    if (upErr) {
      return { ok: false, message: `Wallpaper upload failed: ${upErr.message}` };
    }
    const pubUrl = `${SUPABASE_URL}/storage/v1/object/public/wallpapers/${key}`;
    if (isVid) {
      cdnLiveVideo = pubUrl;
    } else {
      cdn4k = pubUrl;
      cdnPrev = pubUrl;
    }
  }

  const blueprint: DesktopTemplateSpec = {
    ...params.item.spec,
    Wallpaper: {
      ...params.item.spec.Wallpaper,
      CustomWallpaperPath: cdn4k,
      LiveVideoUrl: cdnLiveVideo,
    },
  };

  const { error } = await client.from('templates').insert({
    id: `${params.item.id}-${Date.now().toString(36).slice(-4)}`,
    name: params.item.name,
    category: params.item.category || 'Gaming & Minimal',
    tagline: params.item.tagline,
    credit: 'Community Creator',
    credit_url: '',
    wallpaper_4k_url: cdn4k,
    wallpaper_preview_url: cdnPrev,
    wallpaper_type: params.item.wallpaperType || params.item.spec.Wallpaper?.WallpaperType || 'static',
    shader_id: params.item.shaderId || params.item.spec.Wallpaper?.ShaderId || '',
    shader_uniforms: params.item.shaderUniforms || params.item.spec.Wallpaper?.ShaderUniforms || {},
    live_video_url: cdnLiveVideo,
    accent_hex: params.item.accentHex,
    secondary_hex: params.item.secondaryHex || '',
    surface_mode: params.item.surfaceMode,
    font_family: params.item.fontFamily,
    clock_variant: params.item.spec.Widgets[0]?.Archetype || 'bottom-left-editorial',
    badge_text: 'Community',
    layout_blueprint: blueprint,
    featured: false,
  });

  if (error) {
    return { ok: false, message: `Database insert failed: ${error.message}` };
  }
  return { ok: true, message: 'Published live to meniq Hub!' };
}
