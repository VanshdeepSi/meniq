import React, { useEffect, useMemo, useState } from 'react';
import { CloudUpload, Download, Film, ImagePlus, MonitorDown, Plus, Sparkles, Trash2, Zap } from 'lucide-react';
import {
  DesktopTemplateSpec,
  LYRICS_PRESET_NAMES,
  TemplateWidgetSpec,
  WIDGET_LABELS,
  WallpaperType,
  WidgetKindId,
  downloadMeniqTemplate,
  hexToArgbInt32,
} from '../types';
import { DesktopStage } from './DesktopStage';
import { publishTemplateToSupabase } from '../lib/supabase';

const LIVE_SHADERS: { id: string; label: string; accentA: string; accentB: string }[] = [
  { id: 'obsidian-meniscus', label: 'Obsidian Liquid Meniscus', accentA: '#60A5FA', accentB: '#818CF8' },
  { id: 'gargantua-horizon', label: 'Gargantua Event Horizon', accentA: '#F59E0B', accentB: '#FDE68A' },
  { id: 'aurora-borealis', label: 'Nordic Aurora Curtains', accentA: '#10B981', accentB: '#8B5CF6' },
  { id: 'cyber-rain-tokyo', label: 'Neo-Tokyo Midnight Rain', accentA: '#06B6D4', accentB: '#EC4899' },
  { id: 'prism-audio-nebula', label: 'Audio-Reactive Prism Nebula', accentA: '#38BDF8', accentB: '#C084FC' },
  { id: 'saturn-drift', label: 'Saturn Orbital Dust Drift', accentA: '#FACC15', accentB: '#60A5FA' },
  { id: 'matchday-floodlights', label: 'Matchday Floodlight Mist', accentA: '#3B82F6', accentB: '#EF4444' },
  { id: 'spider-noir-rain', label: 'Spider-Noir Halftone Storm', accentA: '#EF4444', accentB: '#38BDF8' },
  { id: 'lofi-rainy-window', label: 'Lo-Fi Midnight Rainy Window', accentA: '#FB923C', accentB: '#38BDF8' },
  { id: 'apex-telemetry-grid', label: 'Apex Telemetry Horizon', accentA: '#10B981', accentB: '#E5E7EB' },
];

const PROCEDURAL_THEMES = [
  { id: 0, label: 'Custom / Backdrop Image' },
  { id: 1, label: 'Aurora Silk (Shader)' },
  { id: 2, label: 'Obsidian Mesh (Shader)' },
  { id: 3, label: 'Carbon Minimal (Shader)' },
  { id: 4, label: 'Sunset Grain (Shader)' },
  { id: 5, label: 'Deep Ocean (Shader)' },
  { id: 6, label: 'Album Chameleon (Shader)' },
];

export const TemplateBuilder: React.FC<{ onPublished?: () => void }> = ({ onPublished }) => {
  const [name, setName] = useState('Obsidian Meniscus Custom');
  const [wallpaperType, setWallpaperType] = useState<WallpaperType>('shader');
  const [shaderId, setShaderId] = useState<string>('obsidian-meniscus');
  const [shaderSpeed, setShaderSpeed] = useState<number>(1.0);
  const [shaderIntensity, setShaderIntensity] = useState<number>(1.0);
  const [secondaryHex, setSecondaryHex] = useState<string>('#818CF8');
  const [mouseReactive, setMouseReactive] = useState<boolean>(true);
  const [audioReactive, setAudioReactive] = useState<boolean>(true);
  const [liveVideoUrl, setLiveVideoUrl] = useState<string>('');
  const [wallpaperUrl, setWallpaperUrl] = useState('/wallpapers/posters/obsidian-meniscus-preview.webp');
  const [wallpaperFile, setWallpaperFile] = useState<File | null>(null);
  const [publishState, setPublishState] = useState<{ busy: boolean; msg: string; ok?: boolean }>({
    busy: false,
    msg: '',
  });
  const [proceduralTheme, setProceduralTheme] = useState<number>(0);
  const [surfaceMode, setSurfaceMode] = useState<'dark' | 'light'>('dark');
  const [accentHex, setAccentHex] = useState('#60A5FA');
  const [notchShape, setNotchShape] = useState<0 | 1>(1);
  const [blurRadius, setBlurRadius] = useState(22);
  const [dockMag, setDockMag] = useState(true);
  const [lyricsEnabled, setLyricsEnabled] = useState(true);
  const [lyricsPreset, setLyricsPreset] = useState<0 | 1 | 2 | 3 | 4 | 5 | 6>(0);
  const [selectedIdx, setSelectedIdx] = useState<number | null>(0);
  const [widgets, setWidgets] = useState<TemplateWidgetSpec[]>([
    { Type: 0, NormX: 0.04, NormY: 0.09, ScalePercent: 108, StyleMode: 3, OpacityPercent: 100, GlassBlurOverride: 0, CornerRadiusDip: 20, CustomAccentArgb: 0 },
    { Type: 14, NormX: 0.74, NormY: 0.68, ScalePercent: 98, StyleMode: 0, OpacityPercent: 94, GlassBlurOverride: -1, CornerRadiusDip: 22, CustomAccentArgb: 0 },
  ]);

  const builtSpec: DesktopTemplateSpec = useMemo(() => {
    const slug =
      name
        .toLowerCase()
        .replace(/[^a-z0-9]+/g, '-')
        .replace(/^-|-$/g, '') || 'custom-setup';
    return {
      Id: slug,
      Name: name,
      Description: 'Created with meniq Hub Template Builder.',
      IsBuiltIn: false,
      Wallpaper: {
        ProceduralTheme: wallpaperType === 'static' ? proceduralTheme : 0,
        BuiltInWallpaperName: '',
        CustomWallpaperPath:
          wallpaperType === 'shader'
            ? `/wallpapers/posters/${shaderId}-4k.jpg`
            : wallpaperUrl.startsWith('blob:')
            ? ''
            : wallpaperUrl,
        WallpaperType: wallpaperType,
        ShaderId: wallpaperType === 'shader' ? shaderId : '',
        ShaderUniforms:
          wallpaperType === 'shader'
            ? {
                Speed: shaderSpeed,
                AccentA: accentHex,
                AccentB: secondaryHex,
                Intensity: shaderIntensity,
                MouseReactive: mouseReactive,
                AudioReactive: audioReactive,
              }
            : undefined,
        LiveVideoUrl: wallpaperType === 'video' && !liveVideoUrl.startsWith('blob:') ? liveVideoUrl : '',
      },
      Notch: {
        Shape: notchShape,
        Theme: surfaceMode === 'light' ? 6 : 0,
        GlassBlurRadius: blurRadius,
        AccentColorArgb: hexToArgbInt32(accentHex),
        NotchAutoHide: true,
      },
      Taskbar: {
        Enabled: true,
        AutoHideMaximized: false,
        DockMagnification: dockMag,
      },
      Widgets: widgets,
      Lyrics: {
        Preset: lyricsPreset,
        FloatingEnabled: lyricsEnabled,
        DesktopLayerEnabled: false,
        FloatingLayout: 0,
        NormX: 0.25,
        NormY: 0.76,
        NormW: 0.5,
        NormH: 0.13,
        ShowTranslation: false,
        ShowRomanization: false,
      },
    };
  }, [accentHex, audioReactive, blurRadius, dockMag, liveVideoUrl, lyricsEnabled, lyricsPreset, mouseReactive, name, notchShape, proceduralTheme, secondaryHex, shaderId, shaderIntensity, shaderSpeed, surfaceMode, wallpaperType, wallpaperUrl, widgets]);

  const handleUploadWallpaper = (e: React.ChangeEvent<HTMLInputElement>) => {
    const file = e.target.files?.[0];
    if (!file) return;
    const objUrl = URL.createObjectURL(file);
    setWallpaperFile(file);
    if (file.type.startsWith('video/') || /\.(mp4|webm)$/i.test(file.name)) {
      setWallpaperType('video');
      setLiveVideoUrl(objUrl);
    } else {
      setWallpaperType('static');
      setWallpaperUrl(objUrl);
      setProceduralTheme(0);
    }
  };

  const handlePublishToSupabase = async () => {
    setPublishState({ busy: true, msg: 'Publishing template to Supabase...' });
    const res = await publishTemplateToSupabase({
      item: {
        id: builtSpec.Id,
        name: builtSpec.Name,
        category: wallpaperType === 'static' ? 'Gaming & Minimal' : 'Live Wallpapers',
        tagline: builtSpec.Description,
        accentHex,
        secondaryHex,
        surfaceMode,
        wallpaperType,
        shaderId: wallpaperType === 'shader' ? shaderId : undefined,
        shaderUniforms: builtSpec.Wallpaper.ShaderUniforms,
        liveVideoUrl: wallpaperType === 'video' ? liveVideoUrl : undefined,
        fontFamily: '"Space Grotesk", "Segoe UI", sans-serif',
        spec: builtSpec,
      },
      wallpaperFile,
      fallbackWallpaperUrl: wallpaperUrl,
    });
    setPublishState({ busy: false, msg: res.message, ok: res.ok });
    if (res.ok) onPublished?.();
  };

  const handleAddWidget = (kind: WidgetKindId) => {
    const iosArchetype: Partial<Record<WidgetKindId, string>> = {
      24: 'ios-battery-rings',
      25: 'ios-smart-stack',
      26: 'ios-weather-sky',
      27: 'ios-activity-rings',
      28: 'ios-calendar-countdown',
      29: 'ios-world-clock',
      30: 'ios-photos-memory',
      31: 'ios-now-playing',
    };
    const isSmallDefault = kind === 24 || kind === 27 || kind === 28 || kind === 30;
    setWidgets((prev) => {
      const idx = prev.length;
      const next: TemplateWidgetSpec = {
        Type: kind,
        NormX: Number((0.06 + (idx % 4) * 0.20).toFixed(2)),
        NormY: Number((0.12 + (idx % 3) * 0.24).toFixed(2)),
        ScalePercent: 100,
        StyleMode: surfaceMode === 'light' ? 2 : 0,
        OpacityPercent: 95,
        GlassBlurOverride: -1,
        CornerRadiusDip: kind >= 24 ? 26 : 20,
        CustomAccentArgb: 0,
        Archetype: iosArchetype[kind] || '',
        SizeClass: kind >= 24 ? (isSmallDefault ? 'small' : 'medium') : undefined,
        StackTypes: kind === 25 ? [26, 27, 28, 29] : undefined,
      };
      setSelectedIdx(idx);
      return [...prev, next];
    });
  };

  const handleMoveWidget = (idx: number, nx: number, ny: number) => {
    setWidgets((prev) => prev.map((w, i) => (i === idx ? { ...w, NormX: nx, NormY: ny } : w)));
  };

  const handleRemoveWidget = (idx: number) => {
    setWidgets((prev) => prev.filter((_, i) => i !== idx));
    setSelectedIdx(null);
  };

  const handleApplyUri = () => {
    const dataUri = `meniq://install-template?id=${encodeURIComponent(builtSpec.Id)}`;
    downloadMeniqTemplate(builtSpec, builtSpec.Id);
    window.location.href = dataUri;
  };

  const handleImportFromPc = async () => {
    setPublishState({ busy: true, msg: 'Reading active setup from meniq PC...' });
    for (const p of [47821, 47822, 47820]) {
      try {
        const res = await fetch(`http://127.0.0.1:${p}/api/templates/current`, { mode: 'cors' });
        if (!res.ok) continue;
        const json = await res.json();
        const spec = json?.spec as DesktopTemplateSpec | undefined;
        if (!spec) continue;
        if (spec.Name) setName(spec.Name);
        if (spec.Wallpaper) {
          const wt = (spec.Wallpaper.WallpaperType as WallpaperType) || 'static';
          setWallpaperType(wt);
          setProceduralTheme(spec.Wallpaper.ProceduralTheme || 0);
          if (spec.Wallpaper.ShaderId) setShaderId(spec.Wallpaper.ShaderId);
          if (spec.Wallpaper.ShaderUniforms) {
            setShaderSpeed(spec.Wallpaper.ShaderUniforms.Speed ?? 1.0);
            setShaderIntensity(spec.Wallpaper.ShaderUniforms.Intensity ?? 1.0);
            if (spec.Wallpaper.ShaderUniforms.AccentA) setAccentHex(spec.Wallpaper.ShaderUniforms.AccentA);
            if (spec.Wallpaper.ShaderUniforms.AccentB) setSecondaryHex(spec.Wallpaper.ShaderUniforms.AccentB);
            setMouseReactive(spec.Wallpaper.ShaderUniforms.MouseReactive !== false);
            setAudioReactive(spec.Wallpaper.ShaderUniforms.AudioReactive !== false);
          }
          if (spec.Wallpaper.LiveVideoUrl) setLiveVideoUrl(spec.Wallpaper.LiveVideoUrl);
          if (spec.Wallpaper.ShaderId) setWallpaperUrl(`/wallpapers/posters/${spec.Wallpaper.ShaderId}-preview.webp`);
        }
        if (spec.Notch) {
          setNotchShape(spec.Notch.Shape === 0 ? 0 : 1);
          setBlurRadius(Math.round(spec.Notch.GlassBlurRadius || 20));
          setSurfaceMode(spec.Notch.Theme === 6 ? 'light' : 'dark');
          if (spec.Notch.AccentColorArgb) {
            setAccentHex('#' + (spec.Notch.AccentColorArgb & 0xffffff).toString(16).padStart(6, '0'));
          }
        }
        if (spec.Taskbar) setDockMag(spec.Taskbar.DockMagnification !== false);
        if (spec.Lyrics) {
          setLyricsEnabled(!!spec.Lyrics.FloatingEnabled);
          setLyricsPreset((spec.Lyrics.Preset ?? 0) as 0 | 1 | 2 | 3 | 4 | 5 | 6);
        }
        if (Array.isArray(spec.Widgets)) setWidgets(spec.Widgets);
        setPublishState({ busy: false, ok: true, msg: `Imported active setup from ${json.pcName || 'PC'}!` });
        return;
      } catch {
        // try next port
      }
    }
    setPublishState({
      busy: false,
      ok: false,
      msg: 'Could not reach meniq Desktop on localhost:47821. Ensure meniq is running on this PC.',
    });
  };

  useEffect(() => {
    if (typeof window !== 'undefined' && new URLSearchParams(window.location.search).get('importLocal') === '1') {
      void handleImportFromPc();
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  return (
    <div className="grid gap-6 lg:grid-cols-[1fr_340px]">
      {/* Left Interactive Canvas */}
      <div className="space-y-3">
        <div className="flex flex-wrap items-center justify-between gap-3 rounded-2xl border border-white/10 bg-white/[0.03] px-4 py-3">
          <div className="text-xs text-zinc-300">
            Drag any widget on the canvas to position it cleanly across displays.
          </div>
          <button
            type="button"
            onClick={handleImportFromPc}
            className="inline-flex items-center gap-1.5 rounded-xl border border-white/15 bg-white/[0.07] px-3 py-1.5 text-xs font-medium text-white transition hover:bg-white/12"
          >
            <MonitorDown className="h-3.5 w-3.5" />
            Import Active PC Setup
          </button>
          <div className="flex flex-wrap items-center gap-2">
            {(['shader', 'static', 'video'] as WallpaperType[]).map((mode) => (
              <button
                key={mode}
                type="button"
                onClick={() => {
                  setWallpaperType(mode);
                  if (mode === 'shader') {
                    setWallpaperUrl(`/wallpapers/posters/${shaderId}-preview.webp`);
                  }
                }}
                className={`inline-flex items-center gap-1.5 rounded-xl border px-3 py-1.5 text-xs font-medium transition ${
                  wallpaperType === mode
                    ? 'border-[#2BE4EA] bg-[#2BE4EA]/15 text-[#2BE4EA]'
                    : 'border-white/10 bg-white/[0.04] text-zinc-300 hover:bg-white/10'
                }`}
              >
                {mode === 'shader' && <Sparkles className="h-3.5 w-3.5" />}
                {mode === 'static' && <ImagePlus className="h-3.5 w-3.5" />}
                {mode === 'video' && <Film className="h-3.5 w-3.5" />}
                <span>
                  {mode === 'shader'
                    ? 'Live Interactive Shader'
                    : mode === 'static'
                    ? 'Static 4K Image'
                    : 'Live Video Loop'}
                </span>
              </button>
            ))}
            <label className="inline-flex cursor-pointer items-center gap-1.5 rounded-xl border border-white/14 bg-white/[0.06] px-3 py-1.5 text-xs font-medium text-white hover:bg-white/12">
              <ImagePlus className="h-3.5 w-3.5 text-[#2BE4EA]" />
              <span>{wallpaperType === 'video' ? 'Upload .mp4 / .webm' : 'Upload Wallpaper'}</span>
              <input
                type="file"
                accept={wallpaperType === 'video' ? 'video/mp4,video/webm' : 'image/*,video/mp4,video/webm'}
                onChange={handleUploadWallpaper}
                className="hidden"
              />
            </label>
          </div>
        </div>

        <DesktopStage
          spec={builtSpec}
          wallpaperUrl={wallpaperUrl}
          accentHex={accentHex}
          secondaryHex={secondaryHex}
          surfaceMode={surfaceMode}
          interactiveDrag
          selectedWidgetIndex={selectedIdx}
          onSelectWidget={setSelectedIdx}
          onMoveWidget={handleMoveWidget}
        />

        {/* Quick Widget Palette */}
        <div className="rounded-2xl border border-white/10 bg-white/[0.03] p-4">
          <div className="mb-2.5 text-xs font-semibold uppercase tracking-wider text-zinc-400">
            Add Widget to Stage
          </div>
          <div className="flex flex-wrap gap-2">
            {(Object.entries(WIDGET_LABELS) as [string, string][]).map(([idStr, label]) => (
              <button
                key={idStr}
                type="button"
                onClick={() => handleAddWidget(Number(idStr) as WidgetKindId)}
                className="inline-flex items-center gap-1 rounded-xl border border-white/10 bg-black/30 px-3 py-1.5 text-xs text-zinc-200 transition hover:border-[#2BE4EA]/50 hover:text-white"
              >
                <Plus className="h-3 w-3 text-[#2BE4EA]" />
                {label}
              </button>
            ))}
          </div>
        </div>
      </div>

      {/* Right Inspector Panel */}
      <aside className="space-y-4 rounded-2xl border border-white/10 bg-white/[0.03] p-5 backdrop-blur-xl">
        <div>
          <label className="block text-[11px] font-medium uppercase tracking-wider text-zinc-400">Template Name</label>
          <input
            type="text"
            value={name}
            onChange={(e) => setName(e.target.value)}
            className="mt-1.5 w-full rounded-xl border border-white/12 bg-black/40 px-3 py-2 text-xs text-white outline-none focus:border-[#2BE4EA]"
          />
        </div>

        <div className="grid grid-cols-2 gap-3">
          <div>
            <label className="block text-[11px] font-medium uppercase tracking-wider text-zinc-400">Glass Mode</label>
            <select
              value={surfaceMode}
              onChange={(e) => setSurfaceMode(e.target.value as 'dark' | 'light')}
              className="mt-1.5 w-full rounded-xl border border-white/12 bg-[#0B0D14] px-2.5 py-2 text-xs text-white outline-none"
            >
              <option value="dark">Obsidian Dark</option>
              <option value="light">Alabaster Light</option>
            </select>
          </div>
          <div>
            <label className="block text-[11px] font-medium uppercase tracking-wider text-zinc-400">Accent</label>
            <div className="mt-1.5 flex items-center gap-2 rounded-xl border border-white/12 bg-black/40 px-2.5 py-1.5">
              <input
                type="color"
                value={accentHex}
                onChange={(e) => setAccentHex(e.target.value)}
                className="h-5 w-6 cursor-pointer border-0 bg-transparent p-0"
              />
              <span className="font-mono text-[11px] text-zinc-300">{accentHex.toUpperCase()}</span>
            </div>
          </div>
        </div>

        {wallpaperType === 'shader' ? (
          <div className="space-y-2.5 rounded-xl border border-cyan-400/20 bg-cyan-500/[0.05] p-3">
            <label className="block text-[11px] font-medium uppercase tracking-wider text-cyan-200">
              Live Interactive Shader (SkSL + WebGL2)
            </label>
            <select
              value={shaderId}
              onChange={(e) => {
                const nextId = e.target.value;
                setShaderId(nextId);
                setWallpaperUrl(`/wallpapers/posters/${nextId}-preview.webp`);
                const match = LIVE_SHADERS.find((s) => s.id === nextId);
                if (match) {
                  setAccentHex(match.accentA);
                  setSecondaryHex(match.accentB);
                }
              }}
              className="w-full rounded-xl border border-white/12 bg-[#0B0D14] px-2.5 py-2 text-xs text-white outline-none"
            >
              {LIVE_SHADERS.map((s) => (
                <option key={s.id} value={s.id}>
                  {s.label}
                </option>
              ))}
            </select>
            <div className="grid grid-cols-2 gap-2.5 text-[11px] text-zinc-300">
              <label className="space-y-1">
                <span>Speed ({shaderSpeed.toFixed(2)}x)</span>
                <input
                  type="range"
                  min={0.25}
                  max={2.0}
                  step={0.05}
                  value={shaderSpeed}
                  onChange={(e) => setShaderSpeed(Number(e.target.value))}
                  className="w-full accent-[#2BE4EA]"
                />
              </label>
              <label className="space-y-1">
                <span>Glow ({Math.round(shaderIntensity * 100)}%)</span>
                <input
                  type="range"
                  min={0.6}
                  max={1.45}
                  step={0.05}
                  value={shaderIntensity}
                  onChange={(e) => setShaderIntensity(Number(e.target.value))}
                  className="w-full accent-[#2BE4EA]"
                />
              </label>
            </div>
            <div className="flex items-center justify-between text-[11px] text-zinc-300">
              <label className="flex items-center gap-1.5">
                <input
                  type="checkbox"
                  checked={mouseReactive}
                  onChange={(e) => setMouseReactive(e.target.checked)}
                  className="h-3.5 w-3.5 accent-[#2BE4EA]"
                />
                Mouse parallax
              </label>
              <label className="flex items-center gap-1.5">
                <input
                  type="checkbox"
                  checked={audioReactive}
                  onChange={(e) => setAudioReactive(e.target.checked)}
                  className="h-3.5 w-3.5 accent-[#2BE4EA]"
                />
                Audio bass pulse
              </label>
            </div>
          </div>
        ) : wallpaperType === 'video' ? (
          <div className="space-y-2 rounded-xl border border-white/12 bg-black/30 p-3">
            <label className="block text-[11px] font-medium uppercase tracking-wider text-zinc-400">
              Video Loop URL (.mp4 / .webm)
            </label>
            <input
              type="text"
              placeholder="https://.../loop-4k.mp4 or upload above"
              value={liveVideoUrl}
              onChange={(e) => setLiveVideoUrl(e.target.value)}
              className="w-full rounded-xl border border-white/12 bg-black/50 px-2.5 py-2 text-xs text-white outline-none focus:border-[#2BE4EA]"
            />
          </div>
        ) : (
          <div>
            <label className="block text-[11px] font-medium uppercase tracking-wider text-zinc-400">Backdrop Source</label>
            <select
              value={proceduralTheme}
              onChange={(e) => setProceduralTheme(Number(e.target.value))}
              className="mt-1.5 w-full rounded-xl border border-white/12 bg-[#0B0D14] px-2.5 py-2 text-xs text-white outline-none"
            >
              {PROCEDURAL_THEMES.map((t) => (
                <option key={t.id} value={t.id}>
                  {t.label}
                </option>
              ))}
            </select>
          </div>
        )}

        <div className="grid grid-cols-2 gap-3">
          <div>
            <label className="block text-[11px] font-medium uppercase tracking-wider text-zinc-400">Notch Style</label>
            <select
              value={notchShape}
              onChange={(e) => setNotchShape(Number(e.target.value) as 0 | 1)}
              className="mt-1.5 w-full rounded-xl border border-white/12 bg-[#0B0D14] px-2.5 py-2 text-xs text-white outline-none"
            >
              <option value={1}>Bezel Notch</option>
              <option value={0}>Floating Island</option>
            </select>
          </div>
          <div>
            <label className="block text-[11px] font-medium uppercase tracking-wider text-zinc-400">
              Blur ({blurRadius}px)
            </label>
            <input
              type="range"
              min={4}
              max={36}
              value={blurRadius}
              onChange={(e) => setBlurRadius(Number(e.target.value))}
              className="mt-3 w-full accent-[#2BE4EA]"
            />
          </div>
        </div>

        <div className="space-y-2 border-t border-white/10 pt-3">
          <div className="flex items-center justify-between text-xs">
            <span className="text-zinc-300">Floating Lyrics Studio</span>
            <input
              type="checkbox"
              checked={lyricsEnabled}
              onChange={(e) => setLyricsEnabled(e.target.checked)}
              className="h-4 w-4 accent-[#2BE4EA]"
            />
          </div>
          {lyricsEnabled && (
            <select
              value={lyricsPreset}
              onChange={(e) => setLyricsPreset(Number(e.target.value) as 0 | 1 | 2 | 3 | 4 | 5 | 6)}
              className="w-full rounded-xl border border-white/12 bg-[#0B0D14] px-2.5 py-2 text-xs text-white outline-none"
            >
              {Object.entries(LYRICS_PRESET_NAMES).map(([k, label]) => (
                <option key={k} value={k}>
                  {label}
                </option>
              ))}
            </select>
          )}
          <div className="flex items-center justify-between text-xs pt-1">
            <span className="text-zinc-300">Dock Magnification</span>
            <input
              type="checkbox"
              checked={dockMag}
              onChange={(e) => setDockMag(e.target.checked)}
              className="h-4 w-4 accent-[#2BE4EA]"
            />
          </div>
        </div>

        {/* Selected / Active Widgets List */}
        <div className="border-t border-white/10 pt-3">
          <div className="mb-2 text-[11px] font-medium uppercase tracking-wider text-zinc-400">
            Placed Widgets ({widgets.length})
          </div>
          <div className="max-h-40 space-y-1.5 overflow-y-auto pr-1">
            {widgets.map((w, idx) => (
              <div
                key={`${w.Type}-${idx}`}
                onClick={() => setSelectedIdx(idx)}
                className={`flex cursor-pointer items-center justify-between rounded-xl border px-2.5 py-1.5 text-xs ${
                  selectedIdx === idx ? 'border-[#2BE4EA]/60 bg-[#2BE4EA]/10 text-white' : 'border-white/10 bg-black/30 text-zinc-300'
                }`}
              >
                <span className="truncate">
                  {WIDGET_LABELS[w.Type]} ({Math.round(w.NormX * 100)}%, {Math.round(w.NormY * 100)}%)
                </span>
                <button
                  type="button"
                  onClick={(e) => {
                    e.stopPropagation();
                    handleRemoveWidget(idx);
                  }}
                  className="text-zinc-400 hover:text-rose-400"
                >
                  <Trash2 className="h-3.5 w-3.5" />
                </button>
              </div>
            ))}
          </div>
          {selectedIdx !== null && widgets[selectedIdx] && widgets[selectedIdx].Type >= 24 && (
            <div className="mt-2.5 flex items-center justify-between rounded-xl border border-white/10 bg-white/[0.03] px-2.5 py-2 text-xs">
              <span className="text-zinc-300">iOS Size</span>
              <div className="flex gap-1.5">
                {(['small', 'medium'] as const).map((sz) => (
                  <button
                    key={sz}
                    type="button"
                    onClick={() =>
                      setWidgets((prev) =>
                        prev.map((item, i) => (i === selectedIdx ? { ...item, SizeClass: sz } : item)),
                      )
                    }
                    className={`rounded-lg px-2 py-0.5 text-[11px] font-medium capitalize ${
                      (widgets[selectedIdx].SizeClass || 'medium') === sz
                        ? 'bg-[#2BE4EA] text-[#06070A]'
                        : 'bg-white/10 text-zinc-300'
                    }`}
                  >
                    {sz === 'small' ? '2x2 Small' : '4x2 Medium'}
                  </button>
                ))}
              </div>
            </div>
          )}
        </div>

        <div className="space-y-2 border-t border-white/10 pt-3">
          <button
            type="button"
            onClick={() => downloadMeniqTemplate(builtSpec, builtSpec.Id)}
            className="flex w-full items-center justify-center gap-2 rounded-xl bg-[#2BE4EA] px-4 py-2.5 text-xs font-semibold text-[#06070A] shadow-[0_0_24px_rgba(43,228,234,0.28)] transition hover:brightness-110"
          >
            <Download className="h-3.5 w-3.5" />
            Export .meniqtemplate JSON
          </button>
          <button
            type="button"
            onClick={handleApplyUri}
            className="flex w-full items-center justify-center gap-2 rounded-xl border border-white/14 bg-white/[0.05] px-4 py-2 text-xs font-medium text-white transition hover:bg-white/10"
          >
            <Zap className="h-3.5 w-3.5 text-[#2BE4EA]" />
            Export &amp; Launch meniq://
          </button>
          <button
            type="button"
            disabled={publishState.busy}
            onClick={handlePublishToSupabase}
            className="flex w-full items-center justify-center gap-2 rounded-xl border border-[#2BE4EA]/35 bg-[#2BE4EA]/10 px-4 py-2 text-xs font-medium text-[#2BE4EA] transition hover:bg-[#2BE4EA]/20 disabled:opacity-60"
          >
            <CloudUpload className="h-3.5 w-3.5" />
            <span>{publishState.busy ? 'Publishing...' : 'Publish Directly to Supabase'}</span>
          </button>
          {publishState.msg && (
            <div
              className={`rounded-xl border px-3 py-2 text-[11px] ${
                publishState.ok
                  ? 'border-emerald-400/35 bg-emerald-500/12 text-emerald-300'
                  : 'border-amber-400/35 bg-amber-500/12 text-amber-200'
              }`}
            >
              {publishState.msg}
            </div>
          )}
        </div>
      </aside>
    </div>
  );
};
