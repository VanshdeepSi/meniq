export type HubCategory =
  | 'All'
  | 'Live Wallpapers'
  | 'Football'
  | 'Cinema & Heroes'
  | 'Sports & Speed'
  | 'Cosmos'
  | 'Heritage'
  | 'Anime & Cyber'
  | 'Landscapes'
  | 'Gaming & Minimal'
  | 'Template Builder'
  | 'How to Install';

export type WallpaperType = 'static' | 'shader' | 'video';

export interface ShaderUniformSpec {
  Speed: number;
  AccentA: string;
  AccentB: string;
  Intensity: number;
  MouseReactive: boolean;
  AudioReactive: boolean;
}

export type WidgetKindId = 0 | 3 | 4 | 8 | 9 | 12 | 14 | 20 | 21 | 22 | 23 | 24 | 25 | 26 | 27 | 28 | 29 | 30 | 31;

export type ClockArchetype =
  | 'giant-hero-serif'
  | 'vertical-stacked-neon'
  | 'split-poster-condensed'
  | 'orbital-ring-minimal'
  | 'pitwall-telemetry-hud'
  | 'broadcast-scoreboard'
  | 'bottom-left-editorial'
  | 'minimal-bar-clock';

export type CompanionArchetype =
  | 'vinyl-sleeve'
  | 'telemetry-cluster'
  | 'astronomy-moon'
  | 'focus-pill'
  | 'matchday-badge'
  | 'accent-stripe';

export type ClockVisualVariant = string;

export interface TemplateWidgetSpec {
  Type: WidgetKindId;
  NormX: number;
  NormY: number;
  NormW?: number;
  NormH?: number;
  ScalePercent: number;
  StyleMode: number; // 0 = Glass, 2 = Light, 3 = BorderlessText
  OpacityPercent: number;
  GlassBlurOverride: number;
  CornerRadiusDip: number;
  CustomAccentArgb: number;
  Archetype?: string;
  Align?: 'left' | 'center' | 'right';
  FontFamily?: string;
  AccentHex?: string;
  Label?: string;
  SizeClass?: 'small' | 'medium' | 'large';
  StackTypes?: number[];
}

export interface TemplateWallpaperSpec {
  ProceduralTheme: number;
  BuiltInWallpaperName: string;
  CustomWallpaperPath: string;
  WallpaperType?: WallpaperType;
  ShaderId?: string;
  ShaderUniforms?: ShaderUniformSpec;
  LiveVideoUrl?: string;
}

export interface TemplateNotchSpec {
  Shape: 0 | 1; // 0 = Island, 1 = Notch
  Theme: number;
  GlassBlurRadius: number;
  AccentColorArgb: number;
  NotchAutoHide: boolean;
}

export interface TemplateTaskbarSpec {
  Enabled: boolean;
  AutoHideMaximized: boolean;
  DockMagnification: boolean;
}

export interface TemplateLyricsSpec {
  Preset: 0 | 1 | 2 | 3 | 4 | 5 | 6;
  FloatingEnabled: boolean;
  DesktopLayerEnabled: boolean;
  FloatingLayout: 0 | 1 | 2 | 3;
  NormX: number;
  NormY: number;
  NormW: number;
  NormH: number;
  ShowTranslation: boolean;
  ShowRomanization: boolean;
  Align?: 'left' | 'center' | 'right';
  FontFamily?: string;
  AccentHex?: string;
  GlowColor?: string;
}

export interface DesktopTemplateSpec {
  Id: string;
  Name: string;
  Description: string;
  IsBuiltIn: boolean;
  CreatedUtc?: string;
  Wallpaper: TemplateWallpaperSpec;
  Notch: TemplateNotchSpec;
  Taskbar: TemplateTaskbarSpec;
  Widgets: TemplateWidgetSpec[];
  Lyrics: TemplateLyricsSpec;
}

export interface HubTemplateItem {
  id: string;
  name: string;
  category: Exclude<HubCategory, 'All' | 'Template Builder' | 'How to Install'>;
  tagline: string;
  credit: string;
  creditUrl: string;
  wallpaperPreview: string;
  wallpaper4k: string;
  accentHex: string;
  secondaryHex?: string;
  surfaceMode: 'dark' | 'light';
  fontFamily: string;
  clockVariant: ClockVisualVariant;
  badgeText: string;
  templateUrl: string;
  wallpaperType?: WallpaperType;
  shaderId?: string;
  shaderUniforms?: ShaderUniformSpec;
  liveVideoUrl?: string;
  featured?: boolean;
  applies_count?: number;
  likes_count?: number;
  created_at?: string;
  spec: DesktopTemplateSpec;
}

export const LYRICS_PRESET_NAMES: Record<number, string> = {
  0: 'Apple Liquid Glass',
  1: 'Kinetic Pop',
  2: 'Editorial Minimal',
  3: 'Retro CRT / Synth',
  4: 'Ambient Dream',
  5: 'Poster Bold',
  6: 'Floating Minimal',
};

export const WIDGET_LABELS: Record<WidgetKindId, string> = {
  0: 'Day Clock + Moon',
  3: 'Weather Sky',
  4: 'Calendar Month',
  8: 'Focus + Ambient',
  9: 'Telemetry Rings',
  12: 'Custom Accent Badge',
  14: 'Now Playing Glass',
  20: 'Archetype Clock',
  21: 'Vinyl Turntable',
  22: 'Album Cover Card',
  23: 'Lyrics Studio Card',
  24: 'iOS Batteries Rings',
  25: 'iOS Smart Stack',
  26: 'iOS Weather Sky',
  27: 'iOS Activity Rings',
  28: 'iOS Calendar & Tasks',
  29: 'iOS World Clock',
  30: 'iOS Photos Memory',
  31: 'iOS StandBy Music',
};

export function hexToArgbInt32(hex: string): number {
  const clean = hex.replace('#', '');
  if (clean.length !== 6) return -13900566;
  const unsigned = (0xff000000 | parseInt(clean, 16)) >>> 0;
  return unsigned > 0x7fffffff ? unsigned - 0x100000000 : unsigned;
}

export function downloadMeniqTemplate(spec: DesktopTemplateSpec, filenameSlug?: string): void {
  const payload: DesktopTemplateSpec = {
    ...spec,
    CreatedUtc: new Date().toISOString(),
  };
  const blob = new Blob([JSON.stringify(payload, null, 2)], { type: 'application/json' });
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = `${filenameSlug || spec.Id || 'meniq-setup'}.meniqtemplate`;
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}
