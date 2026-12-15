import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const HUB_DIR = path.resolve(__dirname, '..');
const TPL_DIR = path.join(HUB_DIR, 'public', 'templates');
const META_PATH = path.join(HUB_DIR, 'public', 'wallpapers', '_meta.json');

fs.mkdirSync(TPL_DIR, { recursive: true });
for (const oldFile of fs.readdirSync(TPL_DIR)) {
  if (oldFile.endsWith('.meniqtemplate')) fs.unlinkSync(path.join(TPL_DIR, oldFile));
}

let fetchedMeta = {};
try {
  if (fs.existsSync(META_PATH)) {
    fetchedMeta = JSON.parse(fs.readFileSync(META_PATH, 'utf8'));
  }
} catch {}

function hexToInt32(hex) {
  const unsigned = (0xff000000 | parseInt(hex.replace('#', ''), 16)) >>> 0;
  return unsigned > 0x7fffffff ? unsigned - 0x100000000 : unsigned;
}

const ITEMS = [
  // FOOTBALL (4)
  {
    id: 'messi-goat-10',
    name: 'Lionel Messi · No. 10',
    category: 'Football',
    tagline: 'Dramatic dark-lit 4K Messi composition with upper-corner condensed typography, champagne gold rim & Kinetic Editorial lyrics.',
    wallpaperPreview: '/wallpapers/messi-goat-10-preview.webp',
    wallpaper4k: '/wallpapers/messi-goat-10-4k.jpg',
    accentHex: '#EAB308',
    secondaryHex: '#38BDF8',
    surfaceMode: 'dark',
    fontFamily: '"Bebas Neue", "Oswald", sans-serif',
    clockVariant: 'messi-editorial',
    badgeText: 'Bebas Neue · Championship Gold',
    spec: {
      Id: 'messi-goat-10',
      Name: 'Lionel Messi · No. 10',
      Description: 'Lionel Messi 4K composition with oversized condensed corner time, gold rim accent, and Kinetic Editorial lyrics.',
      IsBuiltIn: false,
      Wallpaper: { ProceduralTheme: 0, BuiltInWallpaperName: '', CustomWallpaperPath: '/wallpapers/messi-goat-10-4k.jpg' },
      Notch: { Shape: 1, Theme: 0, GlassBlurRadius: 20.0, AccentColorArgb: hexToInt32('#EAB308'), NotchAutoHide: true },
      Taskbar: { Enabled: true, AutoHideMaximized: false, DockMagnification: true },
      Widgets: [
        { Type: 20, NormX: 0.04, NormY: 0.08, ScalePercent: 112, StyleMode: 3, OpacityPercent: 98, GlassBlurOverride: 0, CornerRadiusDip: 18, CustomAccentArgb: 0 },
        { Type: 21, NormX: 0.77, NormY: 0.67, ScalePercent: 92, StyleMode: 0, OpacityPercent: 92, GlassBlurOverride: -1, CornerRadiusDip: 22, CustomAccentArgb: 0 },
      ],
      Lyrics: { Preset: 2, FloatingEnabled: true, DesktopLayerEnabled: false, FloatingLayout: 0, NormX: 0.27, NormY: 0.77, NormW: 0.46, NormH: 0.12, ShowTranslation: false, ShowRomanization: false },
    },
  },
  {
    id: 'fc-barcelona-nou',
    name: 'FC Barcelona · Camp Nou',
    category: 'Football',
    tagline: 'Blaugrana night lights framed by split garnet & sapphire Liquid Glass accents and clean telemetry pill.',
    wallpaperPreview: '/wallpapers/fc-barcelona-nou-preview.webp',
    wallpaper4k: '/wallpapers/fc-barcelona-nou-4k.jpg',
    accentHex: '#A50044',
    secondaryHex: '#004D98',
    surfaceMode: 'dark',
    fontFamily: '"Oswald", sans-serif',
    clockVariant: 'barca-blaugrana',
    badgeText: 'Blaugrana · Smoked Glass',
    spec: {
      Id: 'fc-barcelona-nou',
      Name: 'FC Barcelona · Camp Nou',
      Description: 'FC Barcelona 4K backdrop with Blaugrana glass rim accents, top-left poster clock, and floating lyrics.',
      IsBuiltIn: false,
      Wallpaper: { ProceduralTheme: 0, BuiltInWallpaperName: '', CustomWallpaperPath: '/wallpapers/fc-barcelona-nou-4k.jpg' },
      Notch: { Shape: 1, Theme: 0, GlassBlurRadius: 22.0, AccentColorArgb: hexToInt32('#A50044'), NotchAutoHide: true },
      Taskbar: { Enabled: true, AutoHideMaximized: false, DockMagnification: true },
      Widgets: [
        { Type: 0, NormX: 0.04, NormY: 0.07, ScalePercent: 108, StyleMode: 3, OpacityPercent: 98, GlassBlurOverride: 0, CornerRadiusDip: 20, CustomAccentArgb: 0 },
        { Type: 9, NormX: 0.78, NormY: 0.08, ScalePercent: 92, StyleMode: 0, OpacityPercent: 90, GlassBlurOverride: -1, CornerRadiusDip: 20, CustomAccentArgb: 0 },
      ],
      Lyrics: { Preset: 0, FloatingEnabled: true, DesktopLayerEnabled: false, FloatingLayout: 0, NormX: 0.28, NormY: 0.78, NormW: 0.44, NormH: 0.12, ShowTranslation: false, ShowRomanization: false },
    },
  },
  {
    id: 'ronaldo-cr7-legacy',
    name: 'Cristiano Ronaldo · CR7',
    category: 'Football',
    tagline: 'High-contrast nocturnal spotlight with Cinzel championship gold display serif and vertical telemetry rings.',
    wallpaperPreview: '/wallpapers/ronaldo-cr7-legacy-preview.webp',
    wallpaper4k: '/wallpapers/ronaldo-cr7-legacy-4k.jpg',
    accentHex: '#D4AF37',
    secondaryHex: '#F8FAFC',
    surfaceMode: 'dark',
    fontFamily: '"Cinzel", serif',
    clockVariant: 'cr7-nocturne',
    badgeText: 'Cinzel Serif · Nocturne Gold',
    spec: {
      Id: 'ronaldo-cr7-legacy',
      Name: 'Cristiano Ronaldo · CR7',
      Description: 'CR7 Nocturne 4K portrait frame with luxury serif typography, dark glass corner rings, and Poster Bold lyrics.',
      IsBuiltIn: false,
      Wallpaper: { ProceduralTheme: 0, BuiltInWallpaperName: '', CustomWallpaperPath: '/wallpapers/ronaldo-cr7-legacy-4k.jpg' },
      Notch: { Shape: 0, Theme: 4, GlassBlurRadius: 18.0, AccentColorArgb: hexToInt32('#D4AF37'), NotchAutoHide: true },
      Taskbar: { Enabled: true, AutoHideMaximized: false, DockMagnification: true },
      Widgets: [
        { Type: 20, NormX: 0.04, NormY: 0.08, ScalePercent: 112, StyleMode: 3, OpacityPercent: 98, GlassBlurOverride: 0, CornerRadiusDip: 18, CustomAccentArgb: 0 },
        { Type: 9, NormX: 0.78, NormY: 0.70, ScalePercent: 92, StyleMode: 0, OpacityPercent: 88, GlassBlurOverride: -1, CornerRadiusDip: 20, CustomAccentArgb: 0 },
      ],
      Lyrics: { Preset: 5, FloatingEnabled: true, DesktopLayerEnabled: false, FloatingLayout: 0, NormX: 0.27, NormY: 0.77, NormW: 0.46, NormH: 0.12, ShowTranslation: false, ShowRomanization: false },
    },
  },
  {
    id: 'neymar-joga-10',
    name: 'Neymar Jr · Joga Bonito',
    category: 'Football',
    tagline: 'Electric emerald-and-gold night atmosphere paired with slanted kinetic typography and refractive cyan rim glow.',
    wallpaperPreview: '/wallpapers/neymar-joga-10-preview.webp',
    wallpaper4k: '/wallpapers/neymar-joga-10-4k.jpg',
    accentHex: '#2BE4EA',
    secondaryHex: '#22C55E',
    surfaceMode: 'dark',
    fontFamily: '"Oswald", sans-serif',
    clockVariant: 'neymar-joga',
    badgeText: 'Kinetic Pop · Neon Canary',
    spec: {
      Id: 'neymar-joga-10',
      Name: 'Neymar Jr · Joga Bonito',
      Description: 'Neymar Jr electric 4K setup with bold italic poster clock, sleek Now Playing card, and Kinetic Pop lyrics.',
      IsBuiltIn: false,
      Wallpaper: { ProceduralTheme: 0, BuiltInWallpaperName: '', CustomWallpaperPath: '/wallpapers/neymar-joga-10-4k.jpg' },
      Notch: { Shape: 1, Theme: 0, GlassBlurRadius: 20.0, AccentColorArgb: hexToInt32('#2BE4EA'), NotchAutoHide: true },
      Taskbar: { Enabled: true, AutoHideMaximized: false, DockMagnification: true },
      Widgets: [
        { Type: 20, NormX: 0.04, NormY: 0.08, ScalePercent: 110, StyleMode: 3, OpacityPercent: 98, GlassBlurOverride: 0, CornerRadiusDip: 18, CustomAccentArgb: 0 },
        { Type: 14, NormX: 0.74, NormY: 0.68, ScalePercent: 94, StyleMode: 0, OpacityPercent: 90, GlassBlurOverride: -1, CornerRadiusDip: 20, CustomAccentArgb: 0 },
      ],
      Lyrics: { Preset: 1, FloatingEnabled: true, DesktopLayerEnabled: false, FloatingLayout: 0, NormX: 0.25, NormY: 0.78, NormW: 0.48, NormH: 0.12, ShowTranslation: false, ShowRomanization: false },
    },
  },

  // SPORTS & SPEED (3)
  {
    id: 'cricket-king-night',
    name: 'Floodlit Cricket · Test Night',
    category: 'Sports & Speed',
    tagline: 'Dramatic night-test floodlight atmosphere with scoreboard mono digits and frosted broadcast stats strip.',
    wallpaperPreview: '/wallpapers/cricket-king-night-preview.webp',
    wallpaper4k: '/wallpapers/cricket-king-night-4k.jpg',
    accentHex: '#38BDF8',
    secondaryHex: '#34D399',
    surfaceMode: 'dark',
    fontFamily: '"Oswald", sans-serif',
    clockVariant: 'scoreboard-mono',
    badgeText: 'Oswald · Broadcast Glass',
    spec: {
      Id: 'cricket-king-night',
      Name: 'Floodlit Cricket · Test Night',
      Description: 'Night floodlit cricket 4K frame with condensed scoreboard typography, weather sky card, and crisp cyan rim.',
      IsBuiltIn: false,
      Wallpaper: { ProceduralTheme: 0, BuiltInWallpaperName: '', CustomWallpaperPath: '/wallpapers/cricket-king-night-4k.jpg' },
      Notch: { Shape: 1, Theme: 0, GlassBlurRadius: 20.0, AccentColorArgb: hexToInt32('#38BDF8'), NotchAutoHide: true },
      Taskbar: { Enabled: true, AutoHideMaximized: false, DockMagnification: true },
      Widgets: [
        { Type: 20, NormX: 0.04, NormY: 0.07, ScalePercent: 112, StyleMode: 3, OpacityPercent: 100, GlassBlurOverride: 0, CornerRadiusDip: 18, CustomAccentArgb: 0 },
        { Type: 3, NormX: 0.78, NormY: 0.08, ScalePercent: 94, StyleMode: 0, OpacityPercent: 90, GlassBlurOverride: -1, CornerRadiusDip: 18, CustomAccentArgb: 0 },
      ],
      Lyrics: { Preset: 2, FloatingEnabled: true, DesktopLayerEnabled: false, FloatingLayout: 0, NormX: 0.28, NormY: 0.78, NormW: 0.44, NormH: 0.12, ShowTranslation: false, ShowRomanization: false },
    },
  },
  {
    id: 'f1-apex-carbon',
    name: 'F1 Night Apex',
    category: 'Sports & Speed',
    tagline: 'Carbon asphalt speed trails synced with JetBrains Mono pit-wall telemetry and racing crimson accents.',
    wallpaperPreview: '/wallpapers/f1-apex-carbon-preview.webp',
    wallpaper4k: '/wallpapers/f1-apex-carbon-4k.jpg',
    accentHex: '#EF4444',
    secondaryHex: '#F97316',
    surfaceMode: 'dark',
    fontFamily: '"JetBrains Mono", monospace',
    clockVariant: 'pit-telemetry',
    badgeText: 'Pit Telemetry · JetBrains Mono',
    spec: {
      Id: 'f1-apex-carbon',
      Name: 'F1 Night Apex',
      Description: 'F1 night telemetry HUD setup with carbon monospace rings, dark smoked notch, and Retro Synthwave lyrics.',
      IsBuiltIn: false,
      Wallpaper: { ProceduralTheme: 0, BuiltInWallpaperName: '', CustomWallpaperPath: '/wallpapers/f1-apex-carbon-4k.jpg' },
      Notch: { Shape: 1, Theme: 4, GlassBlurRadius: 16.0, AccentColorArgb: hexToInt32('#EF4444'), NotchAutoHide: true },
      Taskbar: { Enabled: true, AutoHideMaximized: false, DockMagnification: true },
      Widgets: [
        { Type: 9, NormX: 0.04, NormY: 0.07, ScalePercent: 96, StyleMode: 0, OpacityPercent: 92, GlassBlurOverride: -1, CornerRadiusDip: 16, CustomAccentArgb: 0 },
        { Type: 20, NormX: 0.76, NormY: 0.07, ScalePercent: 108, StyleMode: 3, OpacityPercent: 98, GlassBlurOverride: 0, CornerRadiusDip: 16, CustomAccentArgb: 0 },
      ],
      Lyrics: { Preset: 3, FloatingEnabled: true, DesktopLayerEnabled: false, FloatingLayout: 0, NormX: 0.28, NormY: 0.79, NormW: 0.44, NormH: 0.11, ShowTranslation: false, ShowRomanization: false },
    },
  },
  {
    id: 'basketball-clutch',
    name: 'Hardwood Clutch',
    category: 'Sports & Speed',
    tagline: 'Arena spotlight silhouette under amber rim lights with geometric corner numerals and clean bottom strip.',
    wallpaperPreview: '/wallpapers/basketball-clutch-preview.webp',
    wallpaper4k: '/wallpapers/basketball-clutch-4k.jpg',
    accentHex: '#F59E0B',
    secondaryHex: '#FFFFFF',
    surfaceMode: 'dark',
    fontFamily: '"Bebas Neue", sans-serif',
    clockVariant: 'court-clutch',
    badgeText: 'Spotlight Amber · Poster',
    spec: {
      Id: 'basketball-clutch',
      Name: 'Hardwood Clutch',
      Description: 'Dramatic basketball spotlight arena with amber glass accents, clean corner clock, and bottom strip lyrics.',
      IsBuiltIn: false,
      Wallpaper: { ProceduralTheme: 0, BuiltInWallpaperName: '', CustomWallpaperPath: '/wallpapers/basketball-clutch-4k.jpg' },
      Notch: { Shape: 1, Theme: 0, GlassBlurRadius: 20.0, AccentColorArgb: hexToInt32('#F59E0B'), NotchAutoHide: true },
      Taskbar: { Enabled: true, AutoHideMaximized: false, DockMagnification: true },
      Widgets: [
        { Type: 20, NormX: 0.04, NormY: 0.08, ScalePercent: 112, StyleMode: 3, OpacityPercent: 98, GlassBlurOverride: 0, CornerRadiusDip: 18, CustomAccentArgb: 0 },
        { Type: 14, NormX: 0.75, NormY: 0.68, ScalePercent: 92, StyleMode: 0, OpacityPercent: 90, GlassBlurOverride: -1, CornerRadiusDip: 20, CustomAccentArgb: 0 },
      ],
      Lyrics: { Preset: 5, FloatingEnabled: true, DesktopLayerEnabled: false, FloatingLayout: 0, NormX: 0.28, NormY: 0.78, NormW: 0.44, NormH: 0.11, ShowTranslation: false, ShowRomanization: false },
    },
  },

  // COSMOS (3)
  {
    id: 'saturn-cassini-4k',
    name: 'Cassini Orbital · Saturn',
    category: 'Cosmos',
    tagline: 'NASA Cassini backlit golden rings paired with ultra-thin Space Grotesk orbital digits and silver Liquid Glass.',
    wallpaperPreview: '/wallpapers/saturn-cassini-4k-preview.webp',
    wallpaper4k: '/wallpapers/saturn-cassini-4k-4k.jpg',
    accentHex: '#E8CFA2',
    surfaceMode: 'dark',
    fontFamily: '"Space Grotesk", sans-serif',
    clockVariant: 'orbital-corner',
    badgeText: 'Space Grotesk · NASA Cassini',
    spec: {
      Id: 'saturn-cassini-4k',
      Name: 'Cassini Orbital · Saturn',
      Description: 'NASA Cassini Saturn 4K setup with orbital corner time, subtle telemetry ring, and Apple Liquid Glass lyrics.',
      IsBuiltIn: false,
      Wallpaper: { ProceduralTheme: 0, BuiltInWallpaperName: '', CustomWallpaperPath: '/wallpapers/saturn-cassini-4k-4k.jpg' },
      Notch: { Shape: 1, Theme: 0, GlassBlurRadius: 20.0, AccentColorArgb: hexToInt32('#E8CFA2'), NotchAutoHide: true },
      Taskbar: { Enabled: true, AutoHideMaximized: false, DockMagnification: true },
      Widgets: [
        { Type: 20, NormX: 0.04, NormY: 0.07, ScalePercent: 112, StyleMode: 3, OpacityPercent: 95, GlassBlurOverride: 0, CornerRadiusDip: 18, CustomAccentArgb: 0 },
        { Type: 9, NormX: 0.77, NormY: 0.08, ScalePercent: 94, StyleMode: 0, OpacityPercent: 86, GlassBlurOverride: -1, CornerRadiusDip: 20, CustomAccentArgb: 0 },
      ],
      Lyrics: { Preset: 0, FloatingEnabled: true, DesktopLayerEnabled: false, FloatingLayout: 0, NormX: 0.28, NormY: 0.79, NormW: 0.44, NormH: 0.11, ShowTranslation: false, ShowRomanization: false },
    },
  },
  {
    id: 'gargantua-blackhole-4k',
    name: 'Event Horizon · Gargantua',
    category: 'Cosmos',
    tagline: 'Glowing relativistic accretion disk against pure obsidian space with wide-tracked amber typography and vinyl deck.',
    wallpaperPreview: '/wallpapers/gargantua-blackhole-4k-preview.webp',
    wallpaper4k: '/wallpapers/gargantua-blackhole-4k-4k.jpg',
    accentHex: '#FF8A2B',
    surfaceMode: 'dark',
    fontFamily: '"Space Grotesk", sans-serif',
    clockVariant: 'horizon-wide',
    badgeText: 'Ambient Dream · Accretion Amber',
    spec: {
      Id: 'gargantua-blackhole-4k',
      Name: 'Event Horizon · Gargantua',
      Description: 'Glowing accretion disk black hole in 4K with wide horizon typography, vinyl player, and Ambient Dream lyrics.',
      IsBuiltIn: false,
      Wallpaper: { ProceduralTheme: 0, BuiltInWallpaperName: '', CustomWallpaperPath: '/wallpapers/gargantua-blackhole-4k-4k.jpg' },
      Notch: { Shape: 0, Theme: 4, GlassBlurRadius: 18.0, AccentColorArgb: hexToInt32('#FF8A2B'), NotchAutoHide: true },
      Taskbar: { Enabled: true, AutoHideMaximized: false, DockMagnification: true },
      Widgets: [
        { Type: 0, NormX: 0.04, NormY: 0.06, ScalePercent: 108, StyleMode: 3, OpacityPercent: 96, GlassBlurOverride: 0, CornerRadiusDip: 20, CustomAccentArgb: 0 },
        { Type: 21, NormX: 0.77, NormY: 0.68, ScalePercent: 96, StyleMode: 0, OpacityPercent: 92, GlassBlurOverride: -1, CornerRadiusDip: 24, CustomAccentArgb: 0 },
      ],
      Lyrics: { Preset: 4, FloatingEnabled: true, DesktopLayerEnabled: false, FloatingLayout: 0, NormX: 0.25, NormY: 0.78, NormW: 0.50, NormH: 0.12, ShowTranslation: false, ShowRomanization: false },
    },
  },
  {
    id: 'carina-jwst-4k',
    name: 'Carina Cliffs · JWST',
    category: 'Cosmos',
    tagline: 'James Webb Space Telescope infrared cliffs framed by astronomical moon-phase clock and starlight glass.',
    wallpaperPreview: '/wallpapers/carina-jwst-4k-preview.webp',
    wallpaper4k: '/wallpapers/carina-jwst-4k-4k.jpg',
    accentHex: '#F2A852',
    surfaceMode: 'dark',
    fontFamily: '"Inter", sans-serif',
    clockVariant: 'nebula-moon',
    badgeText: 'JWST NIRCam · Starlight',
    spec: {
      Id: 'carina-jwst-4k',
      Name: 'Carina Cliffs · JWST',
      Description: 'JWST Carina Cosmic Cliffs 4K frame with Moon Phase clock, sky weather pill, and frosted bottom strip.',
      IsBuiltIn: false,
      Wallpaper: { ProceduralTheme: 0, BuiltInWallpaperName: '', CustomWallpaperPath: '/wallpapers/carina-jwst-4k-4k.jpg' },
      Notch: { Shape: 1, Theme: 0, GlassBlurRadius: 22.0, AccentColorArgb: hexToInt32('#F2A852'), NotchAutoHide: true },
      Taskbar: { Enabled: true, AutoHideMaximized: false, DockMagnification: true },
      Widgets: [
        { Type: 0, NormX: 0.04, NormY: 0.07, ScalePercent: 112, StyleMode: 3, OpacityPercent: 100, GlassBlurOverride: 0, CornerRadiusDip: 20, CustomAccentArgb: 0 },
        { Type: 3, NormX: 0.79, NormY: 0.08, ScalePercent: 94, StyleMode: 0, OpacityPercent: 90, GlassBlurOverride: -1, CornerRadiusDip: 20, CustomAccentArgb: 0 },
      ],
      Lyrics: { Preset: 6, FloatingEnabled: true, DesktopLayerEnabled: false, FloatingLayout: 0, NormX: 0.28, NormY: 0.77, NormW: 0.44, NormH: 0.12, ShowTranslation: false, ShowRomanization: false },
    },
  },

  // HERITAGE (3)
  {
    id: 'taj-mahal-bluehour-4k',
    name: 'Taj Mahal · Blue Hour',
    category: 'Heritage',
    tagline: 'Unobstructed twilight marble dome with Playfair Display heritage serif suspended in clear upper sky.',
    wallpaperPreview: '/wallpapers/taj-mahal-bluehour-4k-preview.webp',
    wallpaper4k: '/wallpapers/taj-mahal-bluehour-4k-4k.jpg',
    accentHex: '#E6C280',
    surfaceMode: 'dark',
    fontFamily: '"Playfair Display", Georgia, serif',
    clockVariant: 'serif-heritage',
    badgeText: 'Playfair Display · Marble Dusk',
    spec: {
      Id: 'taj-mahal-bluehour-4k',
      Name: 'Taj Mahal · Blue Hour',
      Description: 'Taj Mahal twilight dome kept unobstructed in center with sky-anchored editorial serif time and serene lyrics.',
      IsBuiltIn: false,
      Wallpaper: { ProceduralTheme: 0, BuiltInWallpaperName: '', CustomWallpaperPath: '/wallpapers/taj-mahal-bluehour-4k-4k.jpg' },
      Notch: { Shape: 1, Theme: 0, GlassBlurRadius: 24.0, AccentColorArgb: hexToInt32('#E6C280'), NotchAutoHide: true },
      Taskbar: { Enabled: true, AutoHideMaximized: false, DockMagnification: true },
      Widgets: [
        { Type: 0, NormX: 0.05, NormY: 0.06, ScalePercent: 110, StyleMode: 3, OpacityPercent: 96, GlassBlurOverride: 0, CornerRadiusDip: 20, CustomAccentArgb: 0 },
        { Type: 3, NormX: 0.79, NormY: 0.07, ScalePercent: 92, StyleMode: 0, OpacityPercent: 86, GlassBlurOverride: -1, CornerRadiusDip: 20, CustomAccentArgb: 0 },
      ],
      Lyrics: { Preset: 2, FloatingEnabled: true, DesktopLayerEnabled: false, FloatingLayout: 0, NormX: 0.28, NormY: 0.78, NormW: 0.44, NormH: 0.11, ShowTranslation: false, ShowRomanization: false },
    },
  },
  {
    id: 'golden-temple-night-4k',
    name: 'Harmandir Sahib · Gold',
    category: 'Heritage',
    tagline: 'Illuminated golden sanctuary mirrored in calm water, framed with Cormorant Garamond italic time in clear top sky.',
    wallpaperPreview: '/wallpapers/golden-temple-night-4k-preview.webp',
    wallpaper4k: '/wallpapers/golden-temple-night-4k-4k.jpg',
    accentHex: '#F5C451',
    surfaceMode: 'dark',
    fontFamily: '"Cormorant Garamond", Georgia, serif',
    clockVariant: 'gold-serif',
    badgeText: 'Cormorant Serif · Sacred Gold',
    spec: {
      Id: 'golden-temple-night-4k',
      Name: 'Harmandir Sahib · Gold',
      Description: 'Golden Temple night reflection with upper-sky warm gold serif clock and unobstructed sarovar mirror.',
      IsBuiltIn: false,
      Wallpaper: { ProceduralTheme: 0, BuiltInWallpaperName: '', CustomWallpaperPath: '/wallpapers/golden-temple-night-4k-4k.jpg' },
      Notch: { Shape: 1, Theme: 4, GlassBlurRadius: 20.0, AccentColorArgb: hexToInt32('#F5C451'), NotchAutoHide: true },
      Taskbar: { Enabled: true, AutoHideMaximized: false, DockMagnification: true },
      Widgets: [
        { Type: 0, NormX: 0.04, NormY: 0.06, ScalePercent: 108, StyleMode: 3, OpacityPercent: 95, GlassBlurOverride: 0, CornerRadiusDip: 20, CustomAccentArgb: 0 },
      ],
      Lyrics: { Preset: 2, FloatingEnabled: true, DesktopLayerEnabled: false, FloatingLayout: 0, NormX: 0.30, NormY: 0.10, NormW: 0.40, NormH: 0.11, ShowTranslation: false, ShowRomanization: false },
    },
  },
  {
    id: 'kyoto-torii-dusk-4k',
    name: 'Kyoto Twilight Shrine',
    category: 'Heritage',
    tagline: 'Lantern-warm Kyoto twilight gates paired with vermilion notch accents and vertical serene side clock.',
    wallpaperPreview: '/wallpapers/kyoto-torii-dusk-4k-preview.webp',
    wallpaper4k: '/wallpapers/kyoto-torii-dusk-4k-4k.jpg',
    accentHex: '#FF6B4A',
    surfaceMode: 'dark',
    fontFamily: '"Cormorant Garamond", serif',
    clockVariant: 'vermilion-zen',
    badgeText: 'Zen Editorial · Vermilion',
    spec: {
      Id: 'kyoto-torii-dusk-4k',
      Name: 'Kyoto Twilight Shrine',
      Description: 'Kyoto dusk temple gates with serene vermilion accent rim and minimalist corner vinyl card.',
      IsBuiltIn: false,
      Wallpaper: { ProceduralTheme: 0, BuiltInWallpaperName: '', CustomWallpaperPath: '/wallpapers/kyoto-torii-dusk-4k-4k.jpg' },
      Notch: { Shape: 0, Theme: 0, GlassBlurRadius: 22.0, AccentColorArgb: hexToInt32('#FF6B4A'), NotchAutoHide: true },
      Taskbar: { Enabled: true, AutoHideMaximized: false, DockMagnification: true },
      Widgets: [
        { Type: 20, NormX: 0.04, NormY: 0.08, ScalePercent: 106, StyleMode: 3, OpacityPercent: 96, GlassBlurOverride: 0, CornerRadiusDip: 18, CustomAccentArgb: 0 },
        { Type: 21, NormX: 0.77, NormY: 0.67, ScalePercent: 94, StyleMode: 0, OpacityPercent: 90, GlassBlurOverride: -1, CornerRadiusDip: 24, CustomAccentArgb: 0 },
      ],
      Lyrics: { Preset: 6, FloatingEnabled: true, DesktopLayerEnabled: false, FloatingLayout: 0, NormX: 0.04, NormY: 0.76, NormW: 0.40, NormH: 0.12, ShowTranslation: false, ShowRomanization: false },
    },
  },

  // LANDSCAPES (3)
  {
    id: 'dolomites-alpenglow-4k',
    name: 'Dolomites Alpenglow',
    category: 'Landscapes',
    tagline: 'Last light striking jagged alpine spires below open twilight sky, clean weather pill & whisper lyrics.',
    wallpaperPreview: '/wallpapers/dolomites-alpenglow-4k-preview.webp',
    wallpaper4k: '/wallpapers/dolomites-alpenglow-4k-4k.jpg',
    accentHex: '#FF8C42',
    surfaceMode: 'dark',
    fontFamily: '"Playfair Display", serif',
    clockVariant: 'sky-alpenglow',
    badgeText: 'Alpine Dusk · Rose Amber',
    spec: {
      Id: 'dolomites-alpenglow-4k',
      Name: 'Dolomites Alpenglow',
      Description: 'Alpenglow Dolomites peaks with open-sky serif time, weather pill, and minimalist lyrics.',
      IsBuiltIn: false,
      Wallpaper: { ProceduralTheme: 0, BuiltInWallpaperName: '', CustomWallpaperPath: '/wallpapers/dolomites-alpenglow-4k-4k.jpg' },
      Notch: { Shape: 1, Theme: 0, GlassBlurRadius: 20.0, AccentColorArgb: hexToInt32('#FF8C42'), NotchAutoHide: true },
      Taskbar: { Enabled: true, AutoHideMaximized: false, DockMagnification: true },
      Widgets: [
        { Type: 0, NormX: 0.05, NormY: 0.07, ScalePercent: 112, StyleMode: 3, OpacityPercent: 96, GlassBlurOverride: 0, CornerRadiusDip: 18, CustomAccentArgb: 0 },
        { Type: 3, NormX: 0.79, NormY: 0.08, ScalePercent: 94, StyleMode: 0, OpacityPercent: 86, GlassBlurOverride: -1, CornerRadiusDip: 20, CustomAccentArgb: 0 },
      ],
      Lyrics: { Preset: 6, FloatingEnabled: true, DesktopLayerEnabled: false, FloatingLayout: 0, NormX: 0.28, NormY: 0.78, NormW: 0.44, NormH: 0.11, ShowTranslation: false, ShowRomanization: false },
    },
  },
  {
    id: 'iceland-aurora-4k',
    name: 'Icelandic Aurora',
    category: 'Landscapes',
    tagline: 'Emerald Northern Lights arcing over glassy basalt lagoons with Nordic Focus widget & bottom corner time.',
    wallpaperPreview: '/wallpapers/iceland-aurora-4k-preview.webp',
    wallpaper4k: '/wallpapers/iceland-aurora-4k-4k.jpg',
    accentHex: '#3EE88A',
    surfaceMode: 'dark',
    fontFamily: '"Space Grotesk", sans-serif',
    clockVariant: 'nordic-clean',
    badgeText: 'Nordic Clean · Aurora Green',
    spec: {
      Id: 'iceland-aurora-4k',
      Name: 'Icelandic Aurora',
      Description: 'Emerald aurora sky left pure in center with corner Nordic clock and focus pill.',
      IsBuiltIn: false,
      Wallpaper: { ProceduralTheme: 0, BuiltInWallpaperName: '', CustomWallpaperPath: '/wallpapers/iceland-aurora-4k-4k.jpg' },
      Notch: { Shape: 0, Theme: 0, GlassBlurRadius: 22.0, AccentColorArgb: hexToInt32('#3EE88A'), NotchAutoHide: true },
      Taskbar: { Enabled: true, AutoHideMaximized: false, DockMagnification: true },
      Widgets: [
        { Type: 8, NormX: 0.04, NormY: 0.07, ScalePercent: 94, StyleMode: 0, OpacityPercent: 84, GlassBlurOverride: -1, CornerRadiusDip: 20, CustomAccentArgb: 0 },
        { Type: 0, NormX: 0.72, NormY: 0.69, ScalePercent: 106, StyleMode: 3, OpacityPercent: 95, GlassBlurOverride: 0, CornerRadiusDip: 18, CustomAccentArgb: 0 },
      ],
      Lyrics: { Preset: 4, FloatingEnabled: true, DesktopLayerEnabled: false, FloatingLayout: 0, NormX: 0.04, NormY: 0.77, NormW: 0.40, NormH: 0.12, ShowTranslation: false, ShowRomanization: false },
    },
  },
  {
    id: 'fuji-twilight-4k',
    name: 'Mount Fuji · Twilight',
    category: 'Landscapes',
    tagline: 'Calm Kawaguchi water surface reflecting Fuji under frosted bright-glass Swiss widgets and crisp cobalt edge.',
    wallpaperPreview: '/wallpapers/fuji-twilight-4k-preview.webp',
    wallpaper4k: '/wallpapers/fuji-twilight-4k-4k.jpg',
    accentHex: '#60A5FA',
    surfaceMode: 'light',
    fontFamily: '"Inter", sans-serif',
    clockVariant: 'fuji-calm',
    badgeText: 'PureWhite Frosted · Fuji',
    spec: {
      Id: 'fuji-twilight-4k',
      Name: 'Mount Fuji · Twilight',
      Description: 'Lake Kawaguchi view with bright frosted calendar, corner time, and crisp Editorial Minimal lyrics.',
      IsBuiltIn: false,
      Wallpaper: { ProceduralTheme: 0, BuiltInWallpaperName: '', CustomWallpaperPath: '/wallpapers/fuji-twilight-4k-4k.jpg' },
      Notch: { Shape: 1, Theme: 6, GlassBlurRadius: 20.0, AccentColorArgb: hexToInt32('#60A5FA'), NotchAutoHide: true },
      Taskbar: { Enabled: true, AutoHideMaximized: false, DockMagnification: true },
      Widgets: [
        { Type: 4, NormX: 0.04, NormY: 0.08, ScalePercent: 94, StyleMode: 2, OpacityPercent: 90, GlassBlurOverride: -1, CornerRadiusDip: 18, CustomAccentArgb: 0 },
        { Type: 0, NormX: 0.74, NormY: 0.70, ScalePercent: 106, StyleMode: 2, OpacityPercent: 90, GlassBlurOverride: -1, CornerRadiusDip: 18, CustomAccentArgb: 0 },
      ],
      Lyrics: { Preset: 2, FloatingEnabled: true, DesktopLayerEnabled: false, FloatingLayout: 0, NormX: 0.28, NormY: 0.77, NormW: 0.44, NormH: 0.12, ShowTranslation: false, ShowRomanization: false },
    },
  },
];

for (const item of ITEMS) {
  const outPath = path.join(TPL_DIR, `${item.id}.meniqtemplate`);
  fs.writeFileSync(outPath, JSON.stringify(item.spec, null, 2), 'utf8');
}

const catalogOut = ITEMS.map((item) => {
  const m = fetchedMeta[item.id] || {};
  return {
    ...item,
    credit: m.credit || item.name,
    creditUrl: m.creditUrl || 'https://wallhaven.cc',
    templateUrl: `/templates/${item.id}.meniqtemplate`,
  };
});

fs.writeFileSync(
  path.join(HUB_DIR, 'public', 'catalog.json'),
  JSON.stringify({ version: '2.0.0', items: catalogOut }, null, 2),
  'utf8',
);

console.log(`Generated ${ITEMS.length} 4K .meniqtemplate files and public/catalog.json.`);
