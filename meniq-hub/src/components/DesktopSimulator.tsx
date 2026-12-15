import React, { useEffect, useMemo, useState } from 'react';
import { motion } from 'framer-motion';
import {
  Check,
  Download,
  ExternalLink,
  ImageDown,
  Maximize2,
  Minimize2,
  Moon,
  Sparkles,
  Sun,
  X,
  Zap,
} from 'lucide-react';
import {
  DesktopTemplateSpec,
  HubTemplateItem,
  LYRICS_PRESET_NAMES,
  downloadMeniqTemplate,
  hexToArgbInt32,
} from '../types';
import { DesktopStage } from './DesktopStage';
import { applyTemplateToDesktop } from '../utils/desktopBridge';

const LIVE_SHADER_ACCENT_SWATCHES = [
  { label: 'Glacier', a: '#60A5FA', b: '#818CF8' },
  { label: 'Gargantua', a: '#F59E0B', b: '#FDE68A' },
  { label: 'Nordic', a: '#10B981', b: '#8B5CF6' },
  { label: 'Shibuya', a: '#06B6D4', b: '#EC4899' },
  { label: 'Spider-Noir', a: '#EF4444', b: '#38BDF8' },
  { label: 'Lo-Fi Amber', a: '#FB923C', b: '#38BDF8' },
];

interface DesktopSimulatorProps {
  item: HubTemplateItem;
  onClose: () => void;
  onApplied?: (id: string) => void;
}

export const DesktopSimulator: React.FC<DesktopSimulatorProps> = ({ item, onClose, onApplied }) => {
  const [aspect, setAspect] = useState<'16:9' | '21:9'>('16:9');
  const [surfaceMode, setSurfaceMode] = useState<'dark' | 'light'>(item.surfaceMode);
  const [lyricsPreset, setLyricsPreset] = useState<number>(item.spec.Lyrics?.Preset ?? 0);
  const [blurPx, setBlurPx] = useState<number>(Math.round(item.spec.Notch?.GlassBlurRadius ?? 20));
  const [opacityPct, setOpacityPct] = useState<number>(92);
  const [expanded, setExpanded] = useState(false);
  const [applyStatus, setApplyStatus] = useState<'idle' | 'http' | 'protocol'>('idle');
  const isLiveTemplate = item.wallpaperType === 'shader' || item.wallpaperType === 'video' || Boolean(item.shaderId);
  const [shaderSpeed, setShaderSpeed] = useState<number>(item.shaderUniforms?.Speed ?? 1.0);
  const [shaderAccentA, setShaderAccentA] = useState<string>(item.shaderUniforms?.AccentA ?? item.accentHex);
  const [shaderAccentB, setShaderAccentB] = useState<string>(item.shaderUniforms?.AccentB ?? item.secondaryHex ?? '#818CF8');
  const [shaderIntensity, setShaderIntensity] = useState<number>(item.shaderUniforms?.Intensity ?? 1.0);
  const [mouseReactive, setMouseReactive] = useState<boolean>(item.shaderUniforms?.MouseReactive ?? true);
  const [simulateAudio, setSimulateAudio] = useState<boolean>(false);
  const [livePaused, setLivePaused] = useState<boolean>(false);

  const closeClean = () => {
    document.body.style.overflow = '';
    onClose();
  };

  useEffect(() => {
    const prevOverflow = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        if (expanded) setExpanded(false);
        else closeClean();
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => {
      document.body.style.overflow = prevOverflow;
      window.removeEventListener('keydown', onKeyDown);
    };
  }, [expanded, onClose]);

  const previewSpec: DesktopTemplateSpec = useMemo(() => {
    const activeAccentA = isLiveTemplate ? shaderAccentA : item.accentHex;
    const updatedShaderUniforms = isLiveTemplate && item.shaderId
      ? {
          Speed: shaderSpeed,
          AccentA: shaderAccentA,
          AccentB: shaderAccentB,
          Intensity: shaderIntensity,
          MouseReactive: mouseReactive,
          AudioReactive: item.shaderUniforms?.AudioReactive ?? true,
        }
      : item.spec.Wallpaper.ShaderUniforms;

    return {
      ...item.spec,
      Wallpaper: {
        ...item.spec.Wallpaper,
        ShaderUniforms: updatedShaderUniforms,
      },
      Notch: {
        ...item.spec.Notch,
        GlassBlurRadius: blurPx,
        AccentColorArgb: hexToArgbInt32(activeAccentA),
        Theme: surfaceMode === 'light' ? 6 : item.spec.Notch.Theme === 6 ? 0 : item.spec.Notch.Theme,
      },
      Widgets: item.spec.Widgets.map((w) => ({
        ...w,
        OpacityPercent: w.StyleMode === 3 ? w.OpacityPercent : opacityPct,
        GlassBlurOverride: w.StyleMode === 3 ? 0 : blurPx,
        StyleMode: surfaceMode === 'light' ? 2 : w.StyleMode === 2 ? 0 : w.StyleMode,
        AccentHex: isLiveTemplate ? shaderAccentA : w.AccentHex,
      })),
      Lyrics: {
        ...item.spec.Lyrics,
        Preset: lyricsPreset as 0 | 1 | 2 | 3 | 4 | 5 | 6,
        AccentHex: activeAccentA,
        GlowColor: activeAccentA,
      },
    };
  }, [blurPx, isLiveTemplate, item.accentHex, item.shaderId, item.shaderUniforms?.AudioReactive, item.spec, lyricsPreset, mouseReactive, opacityPct, shaderAccentA, shaderAccentB, shaderIntensity, shaderSpeed, surfaceMode]);

  const handleApply = async () => {
    const mode = await applyTemplateToDesktop(previewSpec, item.templateUrl);
    onApplied?.(item.id);
    setApplyStatus(mode);
    setTimeout(() => setApplyStatus('idle'), 2600);
  };

  return (
    <motion.div
      initial={{ opacity: 0 }}
      animate={{ opacity: 1 }}
      exit={{ opacity: 0 }}
      className="fixed inset-0 z-50 flex items-center justify-center bg-black/84 p-3 backdrop-blur-xl sm:p-5"
      onClick={closeClean}
    >
      <motion.div
        initial={{ opacity: 0, scale: 0.965, y: 12 }}
        animate={{ opacity: 1, scale: 1, y: 0 }}
        exit={{ opacity: 0, scale: 0.965, y: 12 }}
        transition={{ type: 'spring', damping: 28, stiffness: 320 }}
        onClick={(e) => e.stopPropagation()}
        role="dialog"
        aria-modal="true"
        aria-label={item.name}
        className={`flex w-full flex-col overflow-hidden rounded-3xl border border-white/14 bg-[#080A0F]/96 shadow-[0_32px_100px_rgba(0,0,0,0.86)] ${
          expanded ? 'h-[95vh] max-w-[96vw]' : 'max-h-[92vh] max-w-6xl'
        }`}
      >
        {/* Fixed Header */}
        <div className="flex shrink-0 flex-wrap items-center justify-between gap-3 border-b border-white/10 px-5 py-3.5 sm:px-6">
          <div className="min-w-0">
            <div className="flex flex-wrap items-center gap-2.5">
              <span
                className="h-2.5 w-2.5 rounded-full"
                style={{ backgroundColor: isLiveTemplate ? shaderAccentA : item.accentHex, boxShadow: `0 0 10px ${isLiveTemplate ? shaderAccentA : item.accentHex}` }}
              />
              <h2 className="truncate text-base font-semibold tracking-tight text-white sm:text-lg">{item.name}</h2>
              <span className="rounded-md bg-white/[0.06] px-2 py-0.5 text-[10px] font-medium uppercase tracking-wider text-zinc-300">
                {isLiveTemplate ? '60FPS LIVE SHADER' : '4K UHD'} · {item.category}
              </span>
            </div>
            <p className="mt-0.5 truncate text-xs text-zinc-400">{item.tagline}</p>
          </div>

          <div className="flex flex-wrap items-center gap-2">
            {/* Aspect Switch */}
            <div className="flex items-center rounded-xl border border-white/10 bg-white/[0.04] p-0.5 text-xs">
              {(['16:9', '21:9'] as const).map((a) => (
                <button
                  key={a}
                  type="button"
                  onClick={() => setAspect(a)}
                  className={`flex items-center gap-1 rounded-lg px-2.5 py-1 font-medium transition ${
                    aspect === a ? 'bg-white/14 text-white' : 'text-zinc-400 hover:text-zinc-200'
                  }`}
                >
                  {a}
                </button>
              ))}
            </div>

            {/* Expand Stage */}
            <button
              type="button"
              onClick={() => setExpanded((e) => !e)}
              title={expanded ? 'Compact modal' : 'Fullscreen Live Stage'}
              className="flex items-center gap-1.5 rounded-xl border border-white/10 bg-white/[0.04] px-2.5 py-1.5 text-xs font-medium text-zinc-200 transition hover:bg-white/10"
            >
              {expanded ? <Minimize2 className="h-3.5 w-3.5" /> : <Maximize2 className="h-3.5 w-3.5" />}
              <span className="hidden sm:inline">{expanded ? 'Compact' : 'Fullscreen Live Stage'}</span>
            </button>

            <button
              type="button"
              onClick={closeClean}
              aria-label="Close simulator"
              className="rounded-xl border border-white/10 bg-white/[0.04] p-2 text-zinc-400 transition hover:bg-white/10 hover:text-white"
            >
              <X className="h-4 w-4" />
            </button>
          </div>
        </div>

        {/* Internally Scrollable Stage & Live Customizer */}
        <div className="min-h-0 flex-1 overflow-y-auto bg-[#050609] px-5 py-4 sm:px-6">
          <div className={expanded ? 'mx-auto w-full' : 'mx-auto max-w-5xl'}>
            <DesktopStage
              spec={previewSpec}
              wallpaperUrl={item.wallpaperPreview}
              accentHex={isLiveTemplate ? shaderAccentA : item.accentHex}
              secondaryHex={isLiveTemplate ? shaderAccentB : item.secondaryHex}
              surfaceMode={surfaceMode}
              fontFamily={item.fontFamily}
              clockVariant={item.clockVariant}
              blurPxOverride={blurPx}
              opacityPctOverride={opacityPct}
              aspect={aspect}
              shaderSpeed={shaderSpeed}
              shaderAccentA={shaderAccentA}
              shaderAccentB={shaderAccentB}
              shaderIntensity={shaderIntensity}
              mouseReactive={mouseReactive}
              audioReactive={item.shaderUniforms?.AudioReactive ?? true}
              simulateAudio={simulateAudio}
              paused={livePaused}
            />
          </div>

          {/* Live Shader Tuning Strip (when previewing an interactive Live Shader or Video template) */}
          {isLiveTemplate && (
            <div className="mx-auto mt-3 flex max-w-5xl flex-wrap items-center justify-between gap-3 rounded-2xl border border-cyan-400/20 bg-cyan-500/[0.06] px-4 py-2.5 text-xs text-zinc-200">
              <div className="flex flex-wrap items-center gap-4">
                <label className="flex items-center gap-2 text-[11px] font-medium text-cyan-100">
                  <span>Speed ({shaderSpeed.toFixed(2)}x)</span>
                  <input
                    type="range"
                    min={0.25}
                    max={2.0}
                    step={0.05}
                    value={shaderSpeed}
                    onChange={(e) => setShaderSpeed(Number(e.target.value))}
                    className="w-24 accent-[#2BE4EA]"
                  />
                </label>

                <label className="flex items-center gap-2 text-[11px] font-medium text-cyan-100">
                  <span>Glow ({Math.round(shaderIntensity * 100)}%)</span>
                  <input
                    type="range"
                    min={0.6}
                    max={1.45}
                    step={0.05}
                    value={shaderIntensity}
                    onChange={(e) => setShaderIntensity(Number(e.target.value))}
                    className="w-20 accent-[#2BE4EA]"
                  />
                </label>

                <div className="flex items-center gap-1.5">
                  <span className="text-[11px] text-zinc-400">Accent:</span>
                  {LIVE_SHADER_ACCENT_SWATCHES.map((sw) => {
                    const active = shaderAccentA.toLowerCase() === sw.a.toLowerCase();
                    return (
                      <button
                        key={sw.label}
                        type="button"
                        title={sw.label}
                        onClick={() => {
                          setShaderAccentA(sw.a);
                          setShaderAccentB(sw.b);
                        }}
                        className={`h-4 w-4 rounded-full border transition ${
                          active ? 'scale-125 border-white shadow-[0_0_8px_rgba(255,255,255,0.75)]' : 'border-white/25 hover:scale-110'
                        }`}
                        style={{ background: `linear-gradient(135deg, ${sw.a}, ${sw.b})` }}
                      />
                    );
                  })}
                </div>
              </div>

              <div className="flex flex-wrap items-center gap-2">
                <button
                  type="button"
                  onClick={() => setMouseReactive((m) => !m)}
                  className={`rounded-lg border px-2.5 py-1 text-[11px] font-medium transition ${
                    mouseReactive
                      ? 'border-cyan-400/50 bg-cyan-400/15 text-cyan-200'
                      : 'border-white/10 bg-white/[0.04] text-zinc-400'
                  }`}
                >
                  Mouse Interactive {mouseReactive ? 'ON' : 'OFF'}
                </button>
                <button
                  type="button"
                  onClick={() => setSimulateAudio((a) => !a)}
                  className={`rounded-lg border px-2.5 py-1 text-[11px] font-medium transition ${
                    simulateAudio
                      ? 'border-purple-400/60 bg-purple-500/20 text-purple-200 shadow-[0_0_12px_rgba(192,132,252,0.28)]'
                      : 'border-white/10 bg-white/[0.04] text-zinc-300 hover:bg-white/10'
                  }`}
                >
                  {simulateAudio ? 'Music Bass Pulse: LIVE' : 'Simulate Music Bass Pulse'}
                </button>
                <button
                  type="button"
                  onClick={() => setLivePaused((p) => !p)}
                  className="rounded-lg border border-white/10 bg-white/[0.04] px-2.5 py-1 text-[11px] text-zinc-300 hover:bg-white/10"
                >
                  {livePaused ? 'Resume Shader' : 'Pause'}
                </button>
              </div>
            </div>
          )}

          {/* Live Customizer Bar */}
          <div className="mx-auto mt-4 flex max-w-5xl flex-wrap items-center justify-between gap-4 rounded-2xl border border-white/8 bg-white/[0.025] px-4 py-3 text-xs text-zinc-300">
            <div className="flex flex-wrap items-center gap-4">
              <button
                type="button"
                onClick={() => setSurfaceMode((m) => (m === 'dark' ? 'light' : 'dark'))}
                className="flex items-center gap-1.5 rounded-xl border border-white/10 bg-white/[0.04] px-3 py-1.5 text-xs font-medium text-zinc-200 transition hover:bg-white/10"
              >
                {surfaceMode === 'dark' ? <Moon className="h-3.5 w-3.5 text-[#2BE4EA]" /> : <Sun className="h-3.5 w-3.5 text-amber-300" />}
                {surfaceMode === 'dark' ? 'Obsidian Glass' : 'Light Glass'}
              </button>

              <label className="flex items-center gap-1.5 rounded-xl border border-white/10 bg-white/[0.04] px-2.5 py-1.5 text-xs text-zinc-300">
                <Sparkles className="h-3.5 w-3.5 text-[#2BE4EA]" />
                <select
                  value={lyricsPreset}
                  onChange={(e) => setLyricsPreset(Number(e.target.value))}
                  className="bg-transparent text-xs font-medium text-white outline-none"
                >
                  {Object.entries(LYRICS_PRESET_NAMES).map(([k, label]) => (
                    <option key={k} value={k} className="bg-[#0B0D14] text-white">
                      {label}
                    </option>
                  ))}
                </select>
              </label>

              <label className="flex items-center gap-2 text-[11px] text-zinc-300">
                <span>Blur ({blurPx}px)</span>
                <input
                  type="range"
                  min={4}
                  max={36}
                  value={blurPx}
                  onChange={(e) => setBlurPx(Number(e.target.value))}
                  className="w-24 accent-[#2BE4EA]"
                />
              </label>

              <label className="flex items-center gap-2 text-[11px] text-zinc-300">
                <span>Opacity ({opacityPct}%)</span>
                <input
                  type="range"
                  min={45}
                  max={100}
                  value={opacityPct}
                  onChange={(e) => setOpacityPct(Number(e.target.value))}
                  className="w-24 accent-[#2BE4EA]"
                />
              </label>
            </div>

            {item.creditUrl ? (
              <a
                href={item.creditUrl}
                target="_blank"
                rel="noreferrer"
                className="inline-flex items-center gap-1 text-[11px] text-zinc-400 hover:text-[#2BE4EA]"
              >
                <span>{item.credit}</span>
                <ExternalLink className="h-3 w-3" />
              </a>
            ) : (
              <span className="text-[11px] text-zinc-400">{item.credit}</span>
            )}
          </div>
        </div>

        {/* Fixed Footer Actions */}
        <div className="flex shrink-0 flex-wrap items-center justify-between gap-3 border-t border-white/10 bg-[#080A0F] px-5 py-3.5 sm:px-6">
          <div className="text-xs text-zinc-400">
            Includes {previewSpec.Widgets.length} widgets, {previewSpec.Notch.Shape === 1 ? 'Notch' : 'Island'} physics, and true 3840×2160 wallpaper.
          </div>
          <div className="flex flex-wrap items-center gap-2">
            <a
              href={item.wallpaper4k}
              download={`${item.id}-4k.jpg`}
              className="flex items-center gap-1.5 rounded-xl border border-white/12 bg-white/[0.04] px-3.5 py-2 text-xs font-medium text-zinc-200 transition hover:bg-white/10 hover:text-white"
            >
              <ImageDown className="h-3.5 w-3.5" />
              <span>Download 4K JPEG</span>
            </a>
            <button
              type="button"
              onClick={() => downloadMeniqTemplate(previewSpec, item.id)}
              className="flex items-center gap-1.5 rounded-xl border border-white/12 bg-white/[0.04] px-3.5 py-2 text-xs font-medium text-zinc-200 transition hover:bg-white/10 hover:text-white"
            >
              <Download className="h-3.5 w-3.5" />
              <span>.meniqtemplate</span>
            </button>
            <button
              type="button"
              onClick={handleApply}
              className="flex items-center gap-2 rounded-xl bg-[#2BE4EA] px-4 py-2 text-xs font-semibold text-[#06070A] shadow-[0_0_24px_rgba(43,228,234,0.35)] transition hover:brightness-110"
            >
              {applyStatus !== 'idle' ? <Check className="h-3.5 w-3.5" /> : <Zap className="h-3.5 w-3.5" />}
              <span>
                {applyStatus === 'http'
                  ? 'Applied Live to meniq!'
                  : applyStatus === 'protocol'
                  ? 'Launched meniq:// URI'
                  : 'Apply Directly to meniq'}
              </span>
            </button>
          </div>
        </div>
      </motion.div>
    </motion.div>
  );
};
