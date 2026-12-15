import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const HUB_DIR = path.resolve(__dirname, '..');
const TPL_DIR = path.join(HUB_DIR, 'public', 'templates');
const WALL_DIR = path.join(HUB_DIR, 'public', 'wallpapers');
const META_PATH = path.join(WALL_DIR, '_meta.json');

fs.mkdirSync(TPL_DIR, { recursive: true });
const fetchedMeta = fs.existsSync(META_PATH) ? JSON.parse(fs.readFileSync(META_PATH, 'utf8')) : {};

function hexToInt32(hex) {
  const clean = hex.replace('#', '');
  const u = (0xff000000 | parseInt(clean, 16)) >>> 0;
  return u > 0x7fffffff ? u - 0x100000000 : u;
}

function wSpec(partial) {
  return {
    Type: partial.Type,
    NormX: partial.NormX,
    NormY: partial.NormY,
    NormW: partial.NormW ?? 0,
    NormH: partial.NormH ?? 0,
    ScalePercent: partial.ScalePercent ?? 100,
    StyleMode: partial.StyleMode ?? 0,
    OpacityPercent: partial.OpacityPercent ?? 96,
    GlassBlurOverride: partial.GlassBlurOverride ?? -1,
    CornerRadiusDip: partial.CornerRadiusDip ?? 20,
    CustomAccentArgb: partial.CustomAccentArgb ?? (partial.AccentHex ? hexToInt32(partial.AccentHex) : 0),
    Archetype: partial.Archetype ?? '',
    Align: partial.Align ?? 'left',
    FontFamily: partial.FontFamily ?? '',
    AccentHex: partial.AccentHex ?? '',
    Label: partial.Label ?? '',
    SizeClass: partial.SizeClass ?? 'medium',
    StackTypes: partial.StackTypes ?? [],
  };
}

function makeItem({
  id,
  wallStem,
  name,
  category,
  tagline,
  accentHex,
  secondaryHex,
  surfaceMode = 'dark',
  fontFamily,
  badgeText,
  featured = false,
  notchShape = 1,
  blur = 22,
  widgets,
  lyrics,
}) {
  const stem = wallStem || id;
  const jpgName = `${stem}-4k.jpg`;
  const webpName = `${stem}-preview.webp`;
  if (!fs.existsSync(path.join(WALL_DIR, jpgName))) {
    throw new Error(`Missing 4K JPG for ${id}: ${jpgName}`);
  }
  const m = fetchedMeta[id] || fetchedMeta[stem] || {};
  const wallpaper4k = `/wallpapers/${jpgName}`;
  const wallpaperPreview = `/wallpapers/${webpName}`;
  return {
    id,
    name,
    category,
    tagline,
    credit: m.credit || 'meniq Curated 4K',
    creditUrl: m.creditUrl || 'https://wallhaven.cc',
    wallpaperPreview,
    wallpaper4k,
    accentHex,
    secondaryHex,
    surfaceMode,
    fontFamily,
    clockVariant: widgets[0]?.Archetype || 'bottom-left-editorial',
    badgeText,
    featured,
    templateUrl: `/templates/${id}.meniqtemplate`,
    spec: {
      Id: id,
      Name: name,
      Description: tagline,
      IsBuiltIn: false,
      Wallpaper: {
        ProceduralTheme: 0,
        BuiltInWallpaperName: '',
        CustomWallpaperPath: wallpaper4k,
      },
      Notch: {
        Shape: notchShape,
        Theme: surfaceMode === 'light' ? 6 : 0,
        GlassBlurRadius: blur,
        AccentColorArgb: hexToInt32(accentHex),
        NotchAutoHide: true,
      },
      Taskbar: {
        Enabled: true,
        AutoHideMaximized: false,
        DockMagnification: true,
      },
      Widgets: widgets.map(wSpec),
      Lyrics: {
        Preset: lyrics.Preset ?? 0,
        FloatingEnabled: lyrics.FloatingEnabled ?? true,
        DesktopLayerEnabled: false,
        FloatingLayout: 0,
        NormX: lyrics.NormX ?? 0.25,
        NormY: lyrics.NormY ?? 0.77,
        NormW: lyrics.NormW ?? 0.5,
        NormH: lyrics.NormH ?? 0.12,
        ShowTranslation: lyrics.ShowTranslation ?? false,
        ShowRomanization: false,
        Align: lyrics.Align ?? 'center',
        FontFamily: lyrics.FontFamily ?? fontFamily,
        AccentHex: accentHex,
        GlowColor: lyrics.GlowColor ?? accentHex,
      },
    },
  };
}

const ITEMS = [
  // ================= FOOTBALL =================
  makeItem({
    id: 'messi-goat-10',
    wallStem: 'messi-goat-10',
    name: 'Lionel Messi — No. 10 Campeón',
    category: 'Football',
    tagline: 'Midnight spotlight framing Messi #10 paired with split condensed championship numerals and gold rim accents.',
    accentHex: '#FACC15',
    secondaryHex: '#38BDF8',
    fontFamily: '"Oswald", "Bahnschrift Condensed", sans-serif',
    badgeText: 'Football · No. 10',
    featured: true,
    widgets: [
      { Type: 20, Archetype: 'split-poster-condensed', NormX: 0.05, NormY: 0.14, NormW: 0.26, NormH: 0.20, StyleMode: 3, Align: 'left', FontFamily: 'Oswald', AccentHex: '#FACC15', Label: 'NO. 10 · CAMPEÓN' },
      { Type: 21, Archetype: 'vinyl-sleeve', NormX: 0.71, NormY: 0.67, ScalePercent: 95, StyleMode: 0, OpacityPercent: 90, AccentHex: '#38BDF8' },
    ],
    lyrics: { Preset: 1, NormX: 0.05, NormY: 0.76, NormW: 0.44, Align: 'left', FontFamily: 'Oswald', GlowColor: '#FACC15' },
  }),
  makeItem({
    id: 'lamine-yamal-19',
    wallStem: 'lamine-yamal-19',
    name: 'Lamine Yamal — #19 Blaugrana Gold',
    category: 'Football',
    tagline: 'Copa del Rey confetti night with tall Blaugrana stacked numerals on the dark left canopy.',
    accentHex: '#EDBB00',
    secondaryHex: '#A50044',
    fontFamily: '"Oswald", "Bahnschrift Condensed", sans-serif',
    badgeText: 'Football · #19',
    featured: true,
    widgets: [
      { Type: 20, Archetype: 'split-poster-condensed', NormX: 0.04, NormY: 0.10, NormW: 0.25, NormH: 0.21, StyleMode: 3, Align: 'left', FontFamily: 'Oswald', AccentHex: '#EDBB00', Label: 'LAMINE · 19' },
      { Type: 12, Archetype: 'matchday-badge', NormX: 0.75, NormY: 0.11, ScalePercent: 95, StyleMode: 0, OpacityPercent: 88, AccentHex: '#A50044', Label: 'BARÇA · CAMPIONS' },
    ],
    lyrics: { Preset: 5, NormX: 0.27, NormY: 0.09, NormW: 0.46, Align: 'center', GlowColor: '#EDBB00' },
  }),
  makeItem({
    id: 'kevin-de-bruyne-17',
    wallStem: 'kevin-de-bruyne-17',
    name: 'Kevin De Bruyne — Maestro 17',
    category: 'Football',
    tagline: 'Sharp shallow-DOF portrait framed with vertical stacked neon numerals in ice cyan and editorial space on the left.',
    accentHex: '#38BDF8',
    secondaryHex: '#F43F5E',
    fontFamily: '"Space Grotesk", "Segoe UI", sans-serif',
    badgeText: 'Football · KDB 17',
    featured: true,
    widgets: [
      { Type: 20, Archetype: 'vertical-stacked-neon', NormX: 0.05, NormY: 0.20, NormW: 0.14, NormH: 0.34, StyleMode: 3, Align: 'left', FontFamily: 'Space Grotesk', AccentHex: '#38BDF8', Label: 'KDB · 17' },
      { Type: 9, Archetype: 'telemetry-cluster', NormX: 0.74, NormY: 0.13, ScalePercent: 94, StyleMode: 0, OpacityPercent: 86, AccentHex: '#38BDF8' },
    ],
    lyrics: { Preset: 0, NormX: 0.56, NormY: 0.75, NormW: 0.40, Align: 'right', GlowColor: '#38BDF8' },
  }),
  makeItem({
    id: 'fc-barcelona-nou',
    wallStem: 'fc-barcelona-nou',
    name: 'FC Barcelona — Més Que Un Club',
    category: 'Football',
    tagline: 'Blaugrana floodlit stadium paired with a live scoreboard capsule and symmetrical center-stage vinyl.',
    accentHex: '#A50044',
    secondaryHex: '#004D98',
    fontFamily: '"Space Grotesk", "Segoe UI", sans-serif',
    badgeText: 'Football · Camp Nou',
    widgets: [
      { Type: 20, Archetype: 'broadcast-scoreboard', NormX: 0.04, NormY: 0.11, NormW: 0.26, NormH: 0.13, StyleMode: 0, OpacityPercent: 90, AccentHex: '#EDBB00', Label: 'MÉS QUE UN CLUB' },
      { Type: 14, Archetype: 'vinyl-sleeve', NormX: 0.73, NormY: 0.69, ScalePercent: 94, StyleMode: 0, OpacityPercent: 88, AccentHex: '#004D98' },
    ],
    lyrics: { Preset: 0, NormX: 0.26, NormY: 0.78, NormW: 0.48, Align: 'center', GlowColor: '#A50044' },
  }),
  makeItem({
    id: 'ronaldo-cr7-legacy',
    wallStem: 'ronaldo-cr7-legacy',
    name: 'Cristiano Ronaldo — CR7 Nocturne',
    category: 'Football',
    tagline: 'High-contrast spotlight paired with right-aligned editorial serif time in sovereign champagne gold.',
    accentHex: '#D4AF37',
    secondaryHex: '#FFFFFF',
    fontFamily: '"Cinzel", "Georgia", serif',
    badgeText: 'Football · CR7',
    widgets: [
      { Type: 0, Archetype: 'giant-hero-serif', NormX: 0.56, NormY: 0.13, NormW: 0.39, NormH: 0.24, StyleMode: 3, Align: 'right', FontFamily: 'Cinzel', AccentHex: '#D4AF37', Label: 'CR7 · NOCTURNE' },
      { Type: 9, Archetype: 'telemetry-cluster', NormX: 0.04, NormY: 0.72, ScalePercent: 92, StyleMode: 0, OpacityPercent: 84, AccentHex: '#D4AF37' },
    ],
    lyrics: { Preset: 5, NormX: 0.52, NormY: 0.76, NormW: 0.43, Align: 'right', FontFamily: 'Cinzel', GlowColor: '#D4AF37' },
  }),
  makeItem({
    id: 'neymar-joga-10',
    wallStem: 'neymar-joga-10',
    name: 'Neymar Jr — Joga Bonito',
    category: 'Football',
    tagline: 'Electric stadium night haze balanced by emerald-gold bottom-left editorial numerals.',
    accentHex: '#10B981',
    secondaryHex: '#FACC15',
    fontFamily: '"Space Grotesk", "Segoe UI", sans-serif',
    badgeText: 'Football · Joga 10',
    widgets: [
      { Type: 20, Archetype: 'bottom-left-editorial', NormX: 0.04, NormY: 0.61, NormW: 0.27, NormH: 0.21, StyleMode: 3, Align: 'left', FontFamily: 'Space Grotesk', AccentHex: '#10B981', Label: 'JOGA BONITO · 10' },
      { Type: 21, Archetype: 'vinyl-sleeve', NormX: 0.73, NormY: 0.12, ScalePercent: 92, StyleMode: 0, OpacityPercent: 88, AccentHex: '#FACC15' },
    ],
    lyrics: { Preset: 1, NormX: 0.34, NormY: 0.77, NormW: 0.42, Align: 'center', GlowColor: '#10B981' },
  }),

  // ================= CINEMA & HEROES =================
  makeItem({
    id: 'spiderman-neon-rain',
    wallStem: 'spiderman-neon-rain',
    name: 'Spider-Man — Midnight Symbiote',
    category: 'Cinema & Heroes',
    tagline: 'Black-suit perched atop a crimson beacon in pouring Manhattan rain with tall crimson-cyan neon column time.',
    accentHex: '#F43F5E',
    secondaryHex: '#22D3EE',
    fontFamily: '"Oswald", "Bahnschrift Condensed", sans-serif',
    badgeText: 'Hero · Midnight Rain',
    featured: true,
    widgets: [
      { Type: 20, Archetype: 'vertical-stacked-neon', NormX: 0.05, NormY: 0.16, NormW: 0.13, NormH: 0.35, StyleMode: 3, Align: 'left', FontFamily: 'Oswald', AccentHex: '#F43F5E', Label: 'MANHATTAN · 02' },
      { Type: 21, Archetype: 'vinyl-sleeve', NormX: 0.72, NormY: 0.14, ScalePercent: 95, StyleMode: 0, OpacityPercent: 86, AccentHex: '#22D3EE' },
    ],
    lyrics: { Preset: 1, NormX: 0.05, NormY: 0.76, NormW: 0.36, Align: 'left', GlowColor: '#F43F5E' },
  }),
  makeItem({
    id: 'avengers-endgame-hud',
    wallStem: 'avengers-endgame-hud',
    name: 'Avengers — Thunder & Stark HUD',
    category: 'Cinema & Heroes',
    tagline: 'Electric crimson-blue storm paired with Stark monochrome telemetry HUD and sleek bottom-right media bar.',
    accentHex: '#EF4444',
    secondaryHex: '#38BDF8',
    fontFamily: '"JetBrains Mono", "Consolas", monospace',
    badgeText: 'Hero · Stark HUD',
    widgets: [
      { Type: 20, Archetype: 'pitwall-telemetry-hud', NormX: 0.04, NormY: 0.11, NormW: 0.25, NormH: 0.17, StyleMode: 0, OpacityPercent: 88, CornerRadiusDip: 14, AccentHex: '#38BDF8', Label: 'MARK LXXXV · HUD' },
      { Type: 12, Archetype: 'matchday-badge', NormX: 0.74, NormY: 0.70, ScalePercent: 94, StyleMode: 0, OpacityPercent: 88, AccentHex: '#EF4444', Label: 'ASGARD · STORM' },
    ],
    lyrics: { Preset: 3, NormX: 0.05, NormY: 0.77, NormW: 0.42, Align: 'left', GlowColor: '#38BDF8' },
  }),
  makeItem({
    id: 'batman-gotham-noir',
    wallStem: 'batman-gotham-noir',
    name: 'The Batman — Gotham Noir',
    category: 'Cinema & Heroes',
    tagline: 'Monochrome Crime Alley shadow geometry anchored by warm sodium-amber bottom-left editorial numerals.',
    accentHex: '#F59E0B',
    secondaryHex: '#94A3B8',
    fontFamily: '"Cinzel", "Georgia", serif',
    badgeText: 'Hero · Noir',
    featured: true,
    widgets: [
      { Type: 0, Archetype: 'bottom-left-editorial', NormX: 0.04, NormY: 0.62, NormW: 0.28, NormH: 0.21, StyleMode: 3, Align: 'left', FontFamily: 'Cinzel', AccentHex: '#F59E0B', Label: 'GOTHAM · 02:42' },
      { Type: 8, Archetype: 'focus-pill', NormX: 0.74, NormY: 0.12, ScalePercent: 94, StyleMode: 0, OpacityPercent: 88, AccentHex: '#F59E0B' },
    ],
    lyrics: { Preset: 2, NormX: 0.56, NormY: 0.76, NormW: 0.40, Align: 'right', FontFamily: 'Georgia', GlowColor: '#F59E0B' },
  }),

  // ================= SPORTS & SPEED =================
  makeItem({
    id: 'porsche-gt3rs-carbon',
    wallStem: 'porsche-gt3rs-carbon',
    name: 'Porsche 911 GT3 RS — Night Apex',
    category: 'Sports & Speed',
    tagline: 'Wet obsidian bridge tarmac and glowing crimson lightbar matched to a race-spec telemetry HUD in open sky.',
    accentHex: '#F43F5E',
    secondaryHex: '#FBBF24',
    fontFamily: '"JetBrains Mono", "Consolas", monospace',
    badgeText: 'Motorsport · GT3 RS',
    featured: true,
    widgets: [
      { Type: 20, Archetype: 'pitwall-telemetry-hud', NormX: 0.04, NormY: 0.09, NormW: 0.26, NormH: 0.17, StyleMode: 0, OpacityPercent: 90, CornerRadiusDip: 12, AccentHex: '#F43F5E', Label: 'WEISSACH · GT3 RS' },
      { Type: 20, Archetype: 'minimal-bar-clock', NormX: 0.66, NormY: 0.09, NormW: 0.30, NormH: 0.08, StyleMode: 0, OpacityPercent: 88, CornerRadiusDip: 28, AccentHex: '#F43F5E', Label: 'WET PADDOCK' },
    ],
    lyrics: { Preset: 0, NormX: 0.04, NormY: 0.77, NormW: 0.42, Align: 'left', GlowColor: '#F43F5E' },
  }),
  makeItem({
    id: 'virat-kohli-king',
    wallStem: 'virat-kohli-king',
    name: 'Virat Kohli — King #18',
    category: 'Sports & Speed',
    tagline: 'Test match concentration framed in deep pitch contrast with condensed azure-blue scoreboard & right-side focus.',
    accentHex: '#38BDF8',
    secondaryHex: '#FACC15',
    fontFamily: '"Oswald", "Bahnschrift Condensed", sans-serif',
    badgeText: 'Cricket · King 18',
    widgets: [
      { Type: 20, Archetype: 'broadcast-scoreboard', NormX: 0.04, NormY: 0.09, NormW: 0.27, NormH: 0.13, StyleMode: 0, OpacityPercent: 90, AccentHex: '#38BDF8', Label: 'INDIA · NO. 18' },
      { Type: 12, Archetype: 'matchday-badge', NormX: 0.74, NormY: 0.70, ScalePercent: 94, StyleMode: 0, OpacityPercent: 88, AccentHex: '#FACC15', Label: 'TEST · DAY NIGHT' },
    ],
    lyrics: { Preset: 0, NormX: 0.04, NormY: 0.77, NormW: 0.44, Align: 'left', GlowColor: '#38BDF8' },
  }),
  makeItem({
    id: 'cricket-king-night',
    wallStem: 'cricket-king-night',
    name: 'Night Test — Floodlight Oval',
    category: 'Sports & Speed',
    tagline: 'Under-the-lights stadium twilight with electric-cyan broadcast scoreboard and live vinyl lounge.',
    accentHex: '#2BE4EA',
    secondaryHex: '#FFFFFF',
    fontFamily: '"Space Grotesk", "Segoe UI", sans-serif',
    badgeText: 'Cricket · Floodlit',
    widgets: [
      { Type: 20, Archetype: 'broadcast-scoreboard', NormX: 0.04, NormY: 0.11, NormW: 0.27, NormH: 0.13, StyleMode: 0, OpacityPercent: 90, AccentHex: '#2BE4EA', Label: 'OVAL · NIGHT TEST' },
      { Type: 21, Archetype: 'vinyl-sleeve', NormX: 0.72, NormY: 0.68, ScalePercent: 95, StyleMode: 0, OpacityPercent: 90, AccentHex: '#2BE4EA' },
    ],
    lyrics: { Preset: 0, NormX: 0.26, NormY: 0.78, NormW: 0.48, Align: 'center', GlowColor: '#2BE4EA' },
  }),
  makeItem({
    id: 'f1-apex-carbon',
    wallStem: 'f1-apex-carbon',
    name: 'F1 Night Apex — Carbon Telemetry',
    category: 'Sports & Speed',
    tagline: 'Monochrome carbon grid aesthetic featuring monospace race telemetry and ultra-slim pitwall bar.',
    accentHex: '#EF4444',
    secondaryHex: '#FBBF24',
    fontFamily: '"JetBrains Mono", "Consolas", monospace',
    badgeText: 'Motorsport · F1',
    widgets: [
      { Type: 20, Archetype: 'pitwall-telemetry-hud', NormX: 0.04, NormY: 0.11, NormW: 0.26, NormH: 0.17, StyleMode: 0, OpacityPercent: 92, CornerRadiusDip: 12, AccentHex: '#EF4444', Label: 'SECTOR 02 · APEX' },
      { Type: 9, Archetype: 'telemetry-cluster', NormX: 0.74, NormY: 0.11, ScalePercent: 94, StyleMode: 0, OpacityPercent: 90, AccentHex: '#FBBF24' },
    ],
    lyrics: { Preset: 3, NormX: 0.26, NormY: 0.77, NormW: 0.48, Align: 'center', GlowColor: '#EF4444' },
  }),
  makeItem({
    id: 'basketball-clutch-4k',
    wallStem: 'basketball-clutch',
    name: 'Hardwood Clutch — Arena Gold',
    category: 'Sports & Speed',
    tagline: 'Moody spotlight hoop rim lighting matched with condensed amber shot-clock numerals.',
    accentHex: '#F59E0B',
    secondaryHex: '#FB7185',
    fontFamily: '"Oswald", "Bahnschrift Condensed", sans-serif',
    badgeText: 'Basketball · 4th Qtr',
    widgets: [
      { Type: 20, Archetype: 'split-poster-condensed', NormX: 0.05, NormY: 0.15, NormW: 0.25, NormH: 0.20, StyleMode: 3, Align: 'left', FontFamily: 'Oswald', AccentHex: '#F59E0B', Label: 'FOURTH QUARTER · 24' },
      { Type: 8, Archetype: 'focus-pill', NormX: 0.74, NormY: 0.69, ScalePercent: 95, StyleMode: 0, OpacityPercent: 90, AccentHex: '#F59E0B' },
    ],
    lyrics: { Preset: 5, NormX: 0.26, NormY: 0.78, NormW: 0.48, Align: 'center', GlowColor: '#F59E0B' },
  }),

  // ================= COSMOS =================
  makeItem({
    id: 'interstellar-beyond',
    wallStem: 'interstellar-beyond',
    name: 'Interstellar — Gargantua Horizon',
    category: 'Cosmos',
    tagline: 'Tidal wave exoplanet & Ranger lander under starry negative space with orbital moon telemetry and subtle lyrics.',
    accentHex: '#F59E0B',
    secondaryHex: '#60A5FA',
    fontFamily: '"Space Grotesk", "Segoe UI", sans-serif',
    badgeText: 'Cosmos · Miller Planet',
    featured: true,
    widgets: [
      { Type: 20, Archetype: 'orbital-ring-minimal', NormX: 0.58, NormY: 0.10, NormW: 0.27, NormH: 0.16, StyleMode: 0, OpacityPercent: 86, CornerRadiusDip: 26, AccentHex: '#F59E0B', Label: 'ENDURANCE · ORBIT' },
      { Type: 12, Archetype: 'astronomy-moon', NormX: 0.04, NormY: 0.11, ScalePercent: 95, StyleMode: 0, OpacityPercent: 86, AccentHex: '#60A5FA', Label: 'MILLER TIDAL PHASE' },
    ],
    lyrics: { Preset: 4, NormX: 0.44, NormY: 0.77, NormW: 0.50, Align: 'right', GlowColor: '#60A5FA' },
  }),
  makeItem({
    id: 'saturn-cassini-4k',
    wallStem: 'saturn-cassini-4k',
    name: 'Saturn Rings — Cassini Orbit',
    category: 'Cosmos',
    tagline: 'NASA Cassini backlit golden rings paired cleanly with circular orbital ring clock and lunar telemetry.',
    accentHex: '#FBBF24',
    secondaryHex: '#38BDF8',
    fontFamily: '"Space Grotesk", "Segoe UI", sans-serif',
    badgeText: 'NASA · Cassini',
    featured: true,
    widgets: [
      { Type: 20, Archetype: 'orbital-ring-minimal', NormX: 0.04, NormY: 0.11, NormW: 0.26, NormH: 0.16, StyleMode: 0, OpacityPercent: 88, CornerRadiusDip: 24, AccentHex: '#FBBF24', Label: 'CASSINI · SATURN' },
      { Type: 12, Archetype: 'astronomy-moon', NormX: 0.73, NormY: 0.70, ScalePercent: 94, StyleMode: 0, OpacityPercent: 88, AccentHex: '#FBBF24', Label: 'ENCELADUS EPOCH' },
    ],
    lyrics: { Preset: 4, NormX: 0.26, NormY: 0.77, NormW: 0.46, Align: 'center', GlowColor: '#FBBF24' },
  }),
  makeItem({
    id: 'gargantua-blackhole-4k',
    wallStem: 'gargantua-blackhole-4k',
    name: 'Event Horizon — Accretion Disk',
    category: 'Cosmos',
    tagline: 'Relativistic gravitational lensing disk framed cleanly by ultra-minimal amber capsule bar at top-left.',
    accentHex: '#FB923C',
    secondaryHex: '#F43F5E',
    fontFamily: '"Space Grotesk", "Segoe UI", sans-serif',
    badgeText: 'NASA · Singularity',
    widgets: [
      { Type: 20, Archetype: 'minimal-bar-clock', NormX: 0.04, NormY: 0.10, NormW: 0.31, NormH: 0.08, StyleMode: 0, OpacityPercent: 88, CornerRadiusDip: 28, AccentHex: '#FB923C', Label: 'HORIZON · 0.04C' },
      { Type: 12, Archetype: 'astronomy-moon', NormX: 0.73, NormY: 0.10, ScalePercent: 94, StyleMode: 0, OpacityPercent: 86, AccentHex: '#FB923C', Label: 'ACCRETION SYNC' },
    ],
    lyrics: { Preset: 4, NormX: 0.25, NormY: 0.78, NormW: 0.50, Align: 'center', GlowColor: '#FB923C' },
  }),
  makeItem({
    id: 'carina-jwst-4k',
    wallStem: 'carina-jwst-4k',
    name: 'Cosmic Cliffs — JWST NIRCam',
    category: 'Cosmos',
    tagline: 'James Webb infrared ridge paired with translucent editorial clock in copper-cyan starlight tones.',
    accentHex: '#38BDF8',
    secondaryHex: '#F59E0B',
    fontFamily: '"Space Grotesk", "Segoe UI", sans-serif',
    badgeText: 'NASA · JWST 4K',
    widgets: [
      { Type: 0, Archetype: 'giant-hero-serif', NormX: 0.04, NormY: 0.09, NormW: 0.34, NormH: 0.20, StyleMode: 3, Align: 'left', FontFamily: 'Georgia', AccentHex: '#F59E0B', Label: 'CARINA · NIRCAM' },
      { Type: 21, Archetype: 'vinyl-sleeve', NormX: 0.72, NormY: 0.68, ScalePercent: 94, StyleMode: 0, OpacityPercent: 88, AccentHex: '#38BDF8' },
    ],
    lyrics: { Preset: 4, NormX: 0.24, NormY: 0.77, NormW: 0.46, Align: 'center', GlowColor: '#38BDF8' },
  }),

  // ================= HERITAGE =================
  makeItem({
    id: 'taj-mahal-bluehour-4k',
    wallStem: 'taj-mahal-bluehour-4k',
    name: 'Taj Mahal — Cobalt Blue Hour',
    category: 'Heritage',
    tagline: 'Symmetrical marble silhouette under deep sapphire twilight sky with centered floating serif typography.',
    accentHex: '#60A5FA',
    secondaryHex: '#FDE68A',
    fontFamily: '"Playfair Display", "Georgia", serif',
    badgeText: 'Heritage · Blue Hour',
    featured: true,
    widgets: [
      { Type: 0, Archetype: 'giant-hero-serif', NormX: 0.31, NormY: 0.09, NormW: 0.38, NormH: 0.21, StyleMode: 3, Align: 'center', FontFamily: 'Georgia', AccentHex: '#FDE68A', Label: 'AGRA · BLUE HOUR' },
      { Type: 3, NormX: 0.04, NormY: 0.71, ScalePercent: 92, StyleMode: 0, OpacityPercent: 86, AccentHex: '#60A5FA' },
    ],
    lyrics: { Preset: 2, NormX: 0.27, NormY: 0.78, NormW: 0.46, Align: 'center', FontFamily: 'Georgia', GlowColor: '#60A5FA' },
  }),
  makeItem({
    id: 'golden-temple-night-4k',
    wallStem: 'golden-temple-night-4k',
    name: 'Harmandir Sahib — Sarovar Gold',
    category: 'Heritage',
    tagline: 'Luminous gold shrine reflection balanced by sovereign serif typography in upper-left midnight sky.',
    accentHex: '#FBBF24',
    secondaryHex: '#FEF08A',
    fontFamily: '"Cinzel", "Georgia", serif',
    badgeText: 'Heritage · Amritsar',
    featured: true,
    widgets: [
      { Type: 0, Archetype: 'giant-hero-serif', NormX: 0.04, NormY: 0.11, NormW: 0.35, NormH: 0.21, StyleMode: 3, Align: 'left', FontFamily: 'Cinzel', AccentHex: '#FBBF24', Label: 'AMRITSAR · SAROVAR' },
      { Type: 8, Archetype: 'focus-pill', NormX: 0.74, NormY: 0.12, ScalePercent: 94, StyleMode: 0, OpacityPercent: 86, AccentHex: '#FBBF24' },
    ],
    lyrics: { Preset: 2, NormX: 0.27, NormY: 0.78, NormW: 0.46, Align: 'center', FontFamily: 'Georgia', GlowColor: '#FBBF24' },
  }),
  makeItem({
    id: 'kyoto-torii-dusk-4k',
    wallStem: 'kyoto-torii-dusk-4k',
    name: 'Kyoto Shrine — Vermilion Dusk',
    category: 'Heritage',
    tagline: 'Crimson shrine lanterns paired with vertical neon kanji-inspired column time and quiet focus pill.',
    accentHex: '#F43F5E',
    secondaryHex: '#FB923C',
    fontFamily: '"Space Grotesk", "Segoe UI", sans-serif',
    badgeText: 'Heritage · Kyoto',
    widgets: [
      { Type: 20, Archetype: 'vertical-stacked-neon', NormX: 0.05, NormY: 0.16, NormW: 0.13, NormH: 0.34, StyleMode: 3, Align: 'left', FontFamily: 'Space Grotesk', AccentHex: '#F43F5E', Label: 'KYOTO · DUSK' },
      { Type: 21, Archetype: 'vinyl-sleeve', NormX: 0.72, NormY: 0.68, ScalePercent: 92, StyleMode: 0, OpacityPercent: 88, AccentHex: '#FB923C' },
    ],
    lyrics: { Preset: 4, NormX: 0.26, NormY: 0.78, NormW: 0.46, Align: 'center', GlowColor: '#F43F5E' },
  }),

  // ================= ANIME & CYBER =================
  makeItem({
    id: 'cyberpunk-tokyo-drift',
    wallStem: 'cyberpunk-tokyo-drift',
    name: 'Neo-Tokyo — Orbital Rain',
    category: 'Anime & Cyber',
    tagline: 'Rain-slick Shinjuku backstreet shimmer matched to Retro CRT synth lyrics and monospace system telemetry.',
    accentHex: '#2BE4EA',
    secondaryHex: '#F43F5E',
    fontFamily: '"JetBrains Mono", "Consolas", monospace',
    badgeText: 'Cyber · Neo-Tokyo',
    featured: true,
    widgets: [
      { Type: 20, Archetype: 'vertical-stacked-neon', NormX: 0.04, NormY: 0.14, NormW: 0.13, NormH: 0.34, StyleMode: 0, OpacityPercent: 86, CornerRadiusDip: 14, AccentHex: '#2BE4EA', Label: 'SHINJUKU · 2077' },
      { Type: 9, Archetype: 'telemetry-cluster', NormX: 0.73, NormY: 0.12, ScalePercent: 94, StyleMode: 0, OpacityPercent: 88, CornerRadiusDip: 14, AccentHex: '#F43F5E' },
    ],
    lyrics: { Preset: 3, NormX: 0.25, NormY: 0.76, NormW: 0.50, Align: 'center', FontFamily: 'Consolas', GlowColor: '#2BE4EA' },
  }),
  makeItem({
    id: 'samurai-ronin-eclipse',
    wallStem: 'samurai-ronin-eclipse',
    name: 'Ronin — Crimson Moon',
    category: 'Anime & Cyber',
    tagline: 'Text-free crimson maple night beneath a full silver moon with tall left-margin vertical clock and lunar badge.',
    accentHex: '#EF4444',
    secondaryHex: '#E2E8F0',
    fontFamily: '"Cinzel", "Georgia", serif',
    badgeText: 'Anime · Tsushima',
    widgets: [
      { Type: 20, Archetype: 'vertical-stacked-neon', NormX: 0.05, NormY: 0.22, NormW: 0.13, NormH: 0.34, StyleMode: 3, Align: 'left', FontFamily: 'Cinzel', AccentHex: '#EF4444', Label: 'TSUSHIMA · MOON' },
      { Type: 12, Archetype: 'astronomy-moon', NormX: 0.73, NormY: 0.11, ScalePercent: 92, StyleMode: 0, OpacityPercent: 84, AccentHex: '#EF4444', Label: 'FULL SILVER MOON' },
    ],
    lyrics: { Preset: 2, NormX: 0.26, NormY: 0.77, NormW: 0.48, Align: 'center', FontFamily: 'Georgia', GlowColor: '#EF4444' },
  }),

  // ================= LANDSCAPES =================
  makeItem({
    id: 'dolomites-alpenglow-4k',
    wallStem: 'dolomites-alpenglow-4k',
    name: 'Dolomites — Rose Alpenglow',
    category: 'Landscapes',
    tagline: 'Jagged Alpine ridge glow paired cleanly with frosted light editorial numerals and minimal focus timer.',
    accentHex: '#FB7185',
    secondaryHex: '#FDE68A',
    surfaceMode: 'light',
    fontFamily: '"Playfair Display", "Georgia", serif',
    badgeText: 'Landscape · Alps',
    widgets: [
      { Type: 0, Archetype: 'giant-hero-serif', NormX: 0.04, NormY: 0.10, NormW: 0.36, NormH: 0.20, StyleMode: 2, OpacityPercent: 86, AccentHex: '#FB7185', Label: 'DOLOMITES · 2840M' },
      { Type: 8, Archetype: 'focus-pill', NormX: 0.74, NormY: 0.11, ScalePercent: 92, StyleMode: 2, OpacityPercent: 86, AccentHex: '#FB7185' },
    ],
    lyrics: { Preset: 0, NormX: 0.26, NormY: 0.77, NormW: 0.48, Align: 'center', GlowColor: '#FB7185' },
  }),
  makeItem({
    id: 'iceland-aurora-4k',
    wallStem: 'iceland-aurora-4k',
    name: 'Icelandic Aurora — Obsidian Basalt',
    category: 'Landscapes',
    tagline: 'Emerald Northern Lights horizon balanced cleanly by slim frosted capsule bar and glacial ambient lyrics.',
    accentHex: '#34D399',
    secondaryHex: '#38BDF8',
    fontFamily: '"Space Grotesk", "Segoe UI", sans-serif',
    badgeText: 'Landscape · Aurora',
    featured: true,
    widgets: [
      { Type: 20, Archetype: 'minimal-bar-clock', NormX: 0.04, NormY: 0.10, NormW: 0.31, NormH: 0.08, StyleMode: 0, OpacityPercent: 86, CornerRadiusDip: 28, AccentHex: '#34D399', Label: 'KIRKJUFELL · KP5' },
      { Type: 26, Archetype: 'ios-weather-sky', SizeClass: 'medium', NormX: 0.72, NormY: 0.10, StyleMode: 0, OpacityPercent: 94, CornerRadiusDip: 26, AccentHex: '#34D399' },
      { Type: 24, Archetype: 'ios-battery-rings', SizeClass: 'small', NormX: 0.04, NormY: 0.70, StyleMode: 0, OpacityPercent: 92, CornerRadiusDip: 26, AccentHex: '#34D399' },
    ],
    lyrics: { Preset: 4, NormX: 0.26, NormY: 0.78, NormW: 0.48, Align: 'center', GlowColor: '#34D399' },
  }),
  makeItem({
    id: 'fuji-twilight-4k',
    wallStem: 'fuji-twilight-4k',
    name: 'Mount Fuji — Indigo Twilight',
    category: 'Landscapes',
    tagline: 'Tranquil snow-capped silhouette framed with calm lower-left editorial numerals and frosted calendar pill.',
    accentHex: '#60A5FA',
    secondaryHex: '#C084FC',
    surfaceMode: 'light',
    fontFamily: '"Inter", "Segoe UI", sans-serif',
    badgeText: 'Landscape · Fuji',
    widgets: [
      { Type: 20, Archetype: 'bottom-left-editorial', NormX: 0.04, NormY: 0.60, NormW: 0.28, NormH: 0.21, StyleMode: 2, OpacityPercent: 84, AccentHex: '#2563EB', Label: 'SHIZUOKA · 3776M' },
      { Type: 28, Archetype: 'ios-calendar-countdown', SizeClass: 'small', NormX: 0.80, NormY: 0.11, StyleMode: 2, OpacityPercent: 92, CornerRadiusDip: 26, AccentHex: '#2563EB' },
    ],
    lyrics: { Preset: 6, NormX: 0.34, NormY: 0.77, NormW: 0.42, Align: 'center', GlowColor: '#60A5FA' },
  }),

  // ================= GAMING & MINIMAL =================
  makeItem({
    id: 'meniq-obsidian-metal',
    wallStem: 'meniq-obsidian-metal',
    name: 'Obsidian Liquid Metal — meniq Original',
    category: 'Gaming & Minimal',
    tagline: 'Sculpted matte titanium ribbons over pitch obsidian with floating minimal capsule bar and crisp stereo vinyl.',
    accentHex: '#818CF8',
    secondaryHex: '#2BE4EA',
    fontFamily: '"Space Grotesk", "Segoe UI", sans-serif',
    badgeText: 'Minimal · Obsidian',
    featured: true,
    widgets: [
      { Type: 20, Archetype: 'minimal-bar-clock', NormX: 0.33, NormY: 0.09, NormW: 0.34, NormH: 0.08, StyleMode: 0, OpacityPercent: 90, CornerRadiusDip: 28, AccentHex: '#818CF8', Label: 'MENIQ · STUDIO' },
      { Type: 25, Archetype: 'ios-smart-stack', SizeClass: 'medium', StackTypes: [26, 27, 28, 29], NormX: 0.04, NormY: 0.68, StyleMode: 0, OpacityPercent: 94, CornerRadiusDip: 26, AccentHex: '#2BE4EA' },
      { Type: 31, Archetype: 'ios-now-playing', SizeClass: 'medium', NormX: 0.72, NormY: 0.68, StyleMode: 0, OpacityPercent: 94, CornerRadiusDip: 26, AccentHex: '#818CF8' },
    ],
    lyrics: { Preset: 0, NormX: 0.32, NormY: 0.76, NormW: 0.48, Align: 'center', GlowColor: '#818CF8' },
  }),
  makeItem({
    id: 'elden-ashen-crown',
    wallStem: 'elden-ashen-crown',
    name: 'Abyssal Woods — Golden Frenzy',
    category: 'Gaming & Minimal',
    tagline: 'Atmospheric dark-fantasy forest twilight paired with left-sky gothic serif clock and subtle ember lyrics.',
    accentHex: '#F59E0B',
    secondaryHex: '#94A3B8',
    fontFamily: '"Cinzel", "Georgia", serif',
    badgeText: 'Gaming · Dark Fantasy',
    widgets: [
      { Type: 0, Archetype: 'giant-hero-serif', NormX: 0.04, NormY: 0.11, NormW: 0.36, NormH: 0.21, StyleMode: 3, Align: 'left', FontFamily: 'Cinzel', AccentHex: '#F59E0B', Label: 'ABYSSAL · EMBER' },
      { Type: 9, Archetype: 'telemetry-cluster', NormX: 0.04, NormY: 0.71, ScalePercent: 92, StyleMode: 0, OpacityPercent: 86, AccentHex: '#F59E0B' },
    ],
    lyrics: { Preset: 2, NormX: 0.28, NormY: 0.77, NormW: 0.46, Align: 'center', FontFamily: 'Georgia', GlowColor: '#F59E0B' },
  }),
];

for (const item of ITEMS) {
  const outPath = path.join(TPL_DIR, `${item.id}.meniqtemplate`);
  fs.writeFileSync(outPath, JSON.stringify(item.spec, null, 2), 'utf8');
}

const catalogOut = ITEMS.map((item) => ({
  ...item,
}));

fs.writeFileSync(
  path.join(HUB_DIR, 'public', 'catalog.json'),
  JSON.stringify({ version: '3.0.0', items: catalogOut }, null, 2),
  'utf8',
);

console.log(`Generated ${ITEMS.length} UHD 4K .meniqtemplate files and public/catalog.json.`);
