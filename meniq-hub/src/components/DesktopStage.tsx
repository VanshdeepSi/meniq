import React, { useEffect, useRef, useState } from 'react';
import {
  Disc3,
  Folder,
  Globe,
  Moon,
  Music2,
  Pause,
  Play,
  SkipBack,
  SkipForward,
  Terminal,
  Volume2,
  Wifi,
} from 'lucide-react';
import {
  DesktopTemplateSpec,
  LYRICS_PRESET_NAMES,
  TemplateWidgetSpec,
  WidgetKindId,
} from '../types';
import { LiveWallpaperCanvas } from './LiveWallpaperCanvas';

interface DesktopStageProps {
  spec: DesktopTemplateSpec;
  wallpaperUrl: string;
  accentHex: string;
  secondaryHex?: string;
  surfaceMode: 'dark' | 'light';
  fontFamily?: string;
  clockVariant?: string;
  blurPxOverride?: number;
  opacityPctOverride?: number;
  aspect?: '16:9' | '21:9';
  interactiveDrag?: boolean;
  selectedWidgetIndex?: number | null;
  onSelectWidget?: (index: number | null) => void;
  onMoveWidget?: (index: number, normX: number, normY: number) => void;
  shaderSpeed?: number;
  shaderAccentA?: string;
  shaderAccentB?: string;
  shaderIntensity?: number;
  mouseReactive?: boolean;
  audioReactive?: boolean;
  simulateAudio?: boolean;
  paused?: boolean;
}

const SAMPLE_LYRICS = [
  'Light bends along the obsidian glass',
  'Frames locking clean to the midnight pulse',
  'Every syllable drifting into quiet clarity',
];

const DOCK_APPS = [
  { id: 'finder', label: 'Files', icon: Folder, tint: '#38BDF8' },
  { id: 'browser', label: 'Edge', icon: Globe, tint: '#A78BFA' },
  { id: 'term', label: 'Terminal', icon: Terminal, tint: '#34D399' },
  { id: 'music', label: 'Music', icon: Music2, tint: '#F43F5E' },
  { id: 'disc', label: 'Spotify', icon: Disc3, tint: '#22C55E' },
];

export const DesktopStage: React.FC<DesktopStageProps> = ({
  spec,
  wallpaperUrl,
  accentHex,
  secondaryHex,
  surfaceMode,
  fontFamily = '"Inter", sans-serif',
  clockVariant = 'nebula-moon',
  blurPxOverride,
  opacityPctOverride,
  aspect = '16:9',
  interactiveDrag = false,
  selectedWidgetIndex = null,
  onSelectWidget,
  onMoveWidget,
  shaderSpeed,
  shaderAccentA,
  shaderAccentB,
  shaderIntensity,
  mouseReactive,
  audioReactive,
  simulateAudio,
  paused = false,
}) => {
  const stageRef = useRef<HTMLDivElement>(null);
  const [notchExpanded, setNotchExpanded] = useState(false);
  const [playing, setPlaying] = useState(true);
  const [hoverDockX, setHoverDockX] = useState<number | null>(null);
  const [syllableTick, setSyllableTick] = useState(0);
  const dragState = useRef<{ idx: number; offsetX: number; offsetY: number } | null>(null);

  useEffect(() => {
    if (!playing) return;
    const id = window.setInterval(() => {
      setSyllableTick((t) => (t + 2) % 300);
    }, 50);
    return () => window.clearInterval(id);
  }, [playing]);

  const activeLineIdx = Math.floor(syllableTick / 100) % SAMPLE_LYRICS.length;
  const lineProgress = syllableTick % 100;

  const isLightGlass = surfaceMode === 'light';
  const glassCardClass = isLightGlass
    ? 'bg-white/75 text-zinc-900 border-black/10 shadow-[0_12px_36px_rgba(0,0,0,0.12)]'
    : 'bg-[#090B10]/76 text-zinc-100 border-white/14 shadow-[0_14px_40px_rgba(0,0,0,0.48)]';

  const handlePointerMove = (e: React.PointerEvent<HTMLDivElement>) => {
    if (!dragState.current || !stageRef.current || !onMoveWidget) return;
    const rect = stageRef.current.getBoundingClientRect();
    const nx = Math.max(0.02, Math.min(0.84, (e.clientX - rect.left - dragState.current.offsetX) / rect.width));
    const ny = Math.max(0.05, Math.min(0.80, (e.clientY - rect.top - dragState.current.offsetY) / rect.height));
    onMoveWidget(dragState.current.idx, Number(nx.toFixed(3)), Number(ny.toFixed(3)));
  };

  const handlePointerUp = () => {
    dragState.current = null;
  };

  const renderWidget = (w: TemplateWidgetSpec, idx: number) => {
    const isBorderless = w.StyleMode === 3;
    const isLight = w.StyleMode === 2 || isLightGlass;
    const selected = interactiveDrag && selectedWidgetIndex === idx;
    const effOpacity = opacityPctOverride ?? (w.OpacityPercent || 100);
    const baseOpacity = Math.max(0.35, Math.min(1, effOpacity / 100));
    const scale = Math.max(0.65, Math.min(1.4, (w.ScalePercent || 100) / 100));
    const blurStyle =
      !isBorderless && blurPxOverride !== undefined
        ? { backdropFilter: `blur(${blurPxOverride}px)` }
        : undefined;

    const containerCls = isBorderless
      ? 'bg-transparent border-transparent shadow-none'
      : isLight
      ? 'bg-white/74 text-zinc-900 border-black/10 backdrop-blur-xl shadow-lg'
      : 'bg-[#080A0F]/72 text-zinc-100 border-white/14 backdrop-blur-xl shadow-[0_10px_28px_rgba(0,0,0,0.45)]';

    const onDown = (e: React.PointerEvent<HTMLDivElement>) => {
      if (!interactiveDrag) return;
      e.stopPropagation();
      onSelectWidget?.(idx);
      const rect = e.currentTarget.getBoundingClientRect();
      dragState.current = {
        idx,
        offsetX: e.clientX - rect.left,
        offsetY: e.clientY - rect.top,
      };
    };

    const effAccent = w.AccentHex || accentHex;
    const effFont = w.FontFamily || fontFamily;
    const widthStyle = w.NormW && w.NormW > 0
      ? { width: `${w.NormW * 100}%` }
      : w.Type >= 24
      ? { width: w.SizeClass === 'small' ? 'clamp(92px,14.5cqw,176px)' : 'clamp(178px,28.5cqw,364px)' }
      : undefined;
    const heightStyle = w.NormH && w.NormH > 0 ? { minHeight: `${w.NormH * 100}%` } : undefined;
    const alignCls = w.Align === 'center' ? 'text-center' : w.Align === 'right' ? 'text-right' : 'text-left';

    return (
      <div
        key={`${w.Type}-${w.Archetype || 'def'}-${idx}`}
        onPointerDown={onDown}
        style={{
          left: `${w.NormX * 100}%`,
          top: `${w.NormY * 100}%`,
          ...widthStyle,
          ...heightStyle,
          opacity: baseOpacity,
          transform: `scale(${scale})`,
          transformOrigin: 'top left',
          borderRadius: `${w.CornerRadiusDip || 20}px`,
          fontFamily: effFont,
          ...blurStyle,
        }}
        className={`absolute select-none border transition-shadow ${alignCls} ${containerCls} ${
          interactiveDrag ? 'cursor-grab active:cursor-grabbing hover:ring-1 hover:ring-[#2BE4EA]/70' : ''
        } ${selected ? 'ring-2 ring-[#2BE4EA]' : ''}`}
      >
        {renderWidgetInner(w, effAccent, secondaryHex, isLight && !isBorderless, clockVariant, effFont)}
      </div>
    );
  };

  const lyricPreset = spec.Lyrics?.Preset ?? 0;

  return (
    <div
      ref={stageRef}
      onPointerMove={handlePointerMove}
      onPointerUp={handlePointerUp}
      onPointerLeave={handlePointerUp}
      onClick={() => interactiveDrag && onSelectWidget?.(null)}
      style={{ containerType: 'inline-size' }}
      className={`relative w-full overflow-hidden rounded-2xl border border-white/12 bg-[#06070A] select-none ${
        aspect === '21:9' ? 'aspect-[21/9]' : 'aspect-video'
      }`}
    >
      {/* Live Shader, Video Loop, Procedural, or Static Image Backdrop */}
      {(spec.Wallpaper.WallpaperType === 'shader' || Boolean(spec.Wallpaper.ShaderId)) && spec.Wallpaper.ShaderId ? (
        <LiveWallpaperCanvas
          shaderId={spec.Wallpaper.ShaderId}
          speed={shaderSpeed ?? spec.Wallpaper.ShaderUniforms?.Speed ?? 1.0}
          accentA={shaderAccentA ?? spec.Wallpaper.ShaderUniforms?.AccentA ?? accentHex}
          accentB={shaderAccentB ?? spec.Wallpaper.ShaderUniforms?.AccentB ?? secondaryHex ?? '#818CF8'}
          intensity={shaderIntensity ?? spec.Wallpaper.ShaderUniforms?.Intensity ?? 1.0}
          mouseReactive={mouseReactive ?? spec.Wallpaper.ShaderUniforms?.MouseReactive ?? true}
          audioReactive={audioReactive ?? spec.Wallpaper.ShaderUniforms?.AudioReactive ?? true}
          simulateAudio={simulateAudio ?? false}
          paused={paused}
          posterUrl={wallpaperUrl}
          className="absolute inset-0 h-full w-full"
        />
      ) : spec.Wallpaper.WallpaperType === 'video' && spec.Wallpaper.LiveVideoUrl ? (
        <video
          src={spec.Wallpaper.LiveVideoUrl}
          poster={wallpaperUrl || undefined}
          autoPlay={!paused}
          loop
          muted
          playsInline
          className="absolute inset-0 h-full w-full object-cover"
        />
      ) : (
        <>
          {spec.Wallpaper.ProceduralTheme > 0 ? (
            <div
              className="absolute inset-0"
              style={{
                background:
                  spec.Wallpaper.ProceduralTheme === 3
                    ? 'repeating-linear-gradient(135deg, #0b0c0f 0px, #0b0c0f 12px, #101218 12px, #101218 24px)'
                    : `radial-gradient(circle at 28% 28%, ${accentHex}29, transparent 52%), radial-gradient(circle at 76% 70%, #6366f12e, transparent 56%), #06070A`,
              }}
            />
          ) : null}

          {wallpaperUrl && (
            <img
              src={wallpaperUrl}
              alt={spec.Name}
              className={`absolute inset-0 h-full w-full object-cover ${
                spec.Wallpaper.ProceduralTheme > 0 ? 'opacity-35 mix-blend-screen' : 'opacity-100'
              }`}
              draggable={false}
            />
          )}
        </>
      )}

      {/* Subtle legibility gradient */}
      <div
        className={`pointer-events-none absolute inset-0 ${
          isLightGlass ? 'bg-gradient-to-b from-black/5 via-transparent to-black/10' : 'bg-gradient-to-b from-black/22 via-transparent to-black/32'
        }`}
      />

      {/* Top Meniq Notch / Dynamic Island */}
      <div
        className={`absolute left-1/2 z-30 -translate-x-1/2 transition-all duration-300 ${
          spec.Notch.Shape === 1 ? 'top-0 rounded-b-2xl' : 'top-[2%] rounded-full'
        }`}
        onMouseEnter={() => setNotchExpanded(true)}
        onMouseLeave={() => setNotchExpanded(false)}
      >
        {!notchExpanded ? (
          <div
            onClick={(e) => {
              e.stopPropagation();
              setNotchExpanded(true);
            }}
            className={`flex cursor-pointer items-center gap-2.5 border px-3 py-1 backdrop-blur-2xl transition-all duration-300 ${
              spec.Notch.Shape === 1 ? 'rounded-b-[14px] border-t-0' : 'rounded-full'
            } ${glassCardClass}`}
          >
            <span
              className="h-2 w-2 rounded-full"
              style={{ backgroundColor: accentHex, boxShadow: `0 0 8px ${accentHex}` }}
            />
            <span className="text-[clamp(9px,1.05cqw,12px)] font-medium tracking-tight">Midnight City — M83</span>
            <div className="flex h-2.5 items-end gap-[2px]">
              {[0.55, 0.95, 0.4, 0.8].map((h, i) => (
                <span
                  key={i}
                  className="w-[2px] rounded-full transition-all"
                  style={{
                    height: playing ? `${Math.round(h * 10)}px` : '3px',
                    backgroundColor: accentHex,
                  }}
                />
              ))}
            </div>
          </div>
        ) : (
          <div
            onClick={(e) => e.stopPropagation()}
            className={`w-[clamp(240px,31cqw,330px)] border p-3.5 backdrop-blur-2xl transition-all duration-300 ${
              spec.Notch.Shape === 1 ? 'rounded-b-2xl border-t-0' : 'rounded-2xl'
            } ${glassCardClass}`}
          >
            <div className="mb-2 flex items-center justify-between text-[10px] opacity-65">
              <span className="font-medium uppercase tracking-wide">meniq Media</span>
              <span className="flex items-center gap-1">
                <Wifi className="h-3 w-3" /> Headphones
              </span>
            </div>
            <div className="flex items-center gap-3">
              <div
                className="flex h-11 w-11 shrink-0 items-center justify-center rounded-xl border border-white/15"
                style={{ background: `linear-gradient(135deg, ${accentHex}44, ${secondaryHex || '#090b10'})` }}
              >
                <Disc3 className={`h-5 w-5 ${playing ? 'animate-spin' : ''}`} style={{ animationDuration: '5s' }} />
              </div>
              <div className="min-w-0 flex-1">
                <div className="truncate text-xs font-semibold">Midnight City</div>
                <div className="truncate text-[10px] opacity-65">M83 · Hurry Up, We&apos;re Dreaming</div>
                <div className="mt-1.5 h-1 w-full overflow-hidden rounded-full bg-current/15">
                  <div
                    className="h-full rounded-full transition-all duration-150"
                    style={{ width: `${Math.min(100, 28 + lineProgress * 0.5)}%`, backgroundColor: accentHex }}
                  />
                </div>
              </div>
            </div>
            <div className="mt-2.5 flex items-center justify-between">
              <button
                type="button"
                onClick={() => setPlaying((p) => !p)}
                className="flex items-center gap-1.5 rounded-lg bg-current/10 px-2.5 py-1 text-[10px] font-medium hover:bg-current/15"
              >
                <SkipBack className="h-3 w-3" />
                {playing ? <Pause className="h-3 w-3" /> : <Play className="h-3 w-3" />}
                <SkipForward className="h-3 w-3" />
              </button>
              <div className="flex items-center gap-1.5 text-[10px] opacity-75">
                <Volume2 className="h-3.5 w-3.5" />
                <span>72%</span>
              </div>
            </div>
          </div>
        )}
      </div>

      {/* Desktop Widgets */}
      <div className="absolute inset-0 z-10">{spec.Widgets?.map((w, idx) => renderWidget(w, idx))}</div>

      {/* Borderless Editorial Floating Lyrics Overlay */}
      {spec.Lyrics?.FloatingEnabled && (
        <div
          style={{
            left: `${spec.Lyrics.NormX * 100}%`,
            top: `${spec.Lyrics.NormY * 100}%`,
            width: `${spec.Lyrics.NormW * 100}%`,
            fontFamily: spec.Lyrics.FontFamily || fontFamily,
            textAlign: spec.Lyrics.Align || 'center',
          }}
          className={`pointer-events-none absolute z-20 rounded-xl px-3 py-1.5 transition-all ${
            lyricPreset === 3
              ? 'border border-[#2BE4EA]/30 bg-black/65 font-mono shadow-[0_0_24px_rgba(240,78,152,0.22)]'
              : 'bg-transparent'
          }`}
        >
          <div
            className="mb-0.5 text-[clamp(7px,0.85cqw,10px)] uppercase tracking-[0.2em] drop-shadow-[0_1px_6px_rgba(0,0,0,0.9)]"
            style={{ color: spec.Lyrics.GlowColor || spec.Lyrics.AccentHex || 'rgba(255,255,255,0.68)' }}
          >
            {LYRICS_PRESET_NAMES[lyricPreset] || 'Lyrics Studio'}
          </div>
          <div
            className={`leading-snug transition-all ${
              lyricPreset === 1
                ? 'text-[clamp(12px,1.55cqw,19px)] font-extrabold tracking-tight'
                : lyricPreset === 2
                ? 'text-[clamp(12px,1.45cqw,18px)] font-serif italic'
                : lyricPreset === 5
                ? 'text-[clamp(12px,1.55cqw,19px)] font-black uppercase tracking-wide'
                : 'text-[clamp(11px,1.4cqw,17px)] font-semibold'
            }`}
            style={{
              backgroundImage: `linear-gradient(90deg, #FFFFFF ${lineProgress}%, rgba(255,255,255,0.62) ${lineProgress + 8}%)`,
              WebkitBackgroundClip: 'text',
              WebkitTextFillColor: 'transparent',
              filter: `drop-shadow(0 2px 10px ${spec.Lyrics.GlowColor || accentHex}88)`,
            }}
          >
            {SAMPLE_LYRICS[activeLineIdx]}
          </div>
        </div>
      )}

      {/* Bottom Magnified Liquid Glass Taskbar */}
      {spec.Taskbar?.Enabled && (
        <div
          onMouseMove={(e) => {
            const rect = e.currentTarget.getBoundingClientRect();
            setHoverDockX(e.clientX - rect.left);
          }}
          onMouseLeave={() => setHoverDockX(null)}
          className={`absolute bottom-[2.2%] left-1/2 z-30 flex -translate-x-1/2 items-center gap-[clamp(4px,0.75cqw,10px)] rounded-2xl border px-[clamp(8px,1.1cqw,14px)] py-[clamp(4px,0.6cqw,8px)] backdrop-blur-2xl ${glassCardClass}`}
        >
          {DOCK_APPS.map((app, i) => {
            const Icon = app.icon;
            let mag = 1;
            if (spec.Taskbar.DockMagnification && hoverDockX !== null) {
              const center = 18 + i * 36;
              const dist = Math.abs(hoverDockX - center);
              mag = dist < 44 ? 1 + 0.34 * Math.cos((dist / 44) * (Math.PI / 2)) : 1;
            }
            return (
              <div
                key={app.id}
                style={{ transform: `scale(${mag}) translateY(${-(mag - 1) * 8}px)` }}
                className="flex flex-col items-center transition-transform duration-75"
              >
                <div
                  className="flex h-[clamp(22px,2.5cqw,32px)] w-[clamp(22px,2.5cqw,32px)] items-center justify-center rounded-lg border border-white/15"
                  style={{ background: `${app.tint}22`, color: app.tint }}
                >
                  <Icon className="h-[clamp(11px,1.25cqw,16px)] w-[clamp(11px,1.25cqw,16px)]" />
                </div>
                {i < 3 && (
                  <span
                    className="mt-0.5 h-1 w-1 rounded-full"
                    style={{ backgroundColor: i === 0 ? accentHex : 'currentColor', opacity: i === 0 ? 1 : 0.45 }}
                  />
                )}
              </div>
            );
          })}
          <div className="ml-1.5 border-l border-current/15 pl-2.5 text-right leading-tight">
            <div className="text-[clamp(8px,0.95cqw,11px)] font-semibold">10:42 PM</div>
            <div className="text-[clamp(7px,0.8cqw,10px)] opacity-65">86% · AC</div>
          </div>
        </div>
      )}
    </div>
  );
};

function renderArchetypeClockInner(
  arch: string,
  w: TemplateWidgetSpec,
  accentHex: string,
  secondaryHex: string | undefined,
  lightText: boolean,
  fontFamily: string,
) {
  const inkCol = lightText ? '#0f172a' : '#ffffff';
  const mutedCls = lightText ? 'text-zinc-600' : 'text-zinc-300/85';
  const label = (w.Label || 'MON 14 DEC').toUpperCase();
  const align = w.Align || 'left';
  const flexAlign = align === 'center' ? 'items-center text-center' : align === 'right' ? 'items-end text-right' : 'items-start text-left';

  switch (arch) {
    case 'giant-hero-serif':
      return (
        <div className={`flex flex-col px-3 py-1 ${flexAlign}`} style={{ fontFamily }}>
          <div className="text-[clamp(7px,0.85cqw,10px)] font-semibold uppercase tracking-[0.28em]" style={{ color: accentHex }}>
            {label}
          </div>
          <div
            className="mt-0.5 text-[clamp(26px,4.8cqw,62px)] font-semibold italic leading-none tracking-tight"
            style={{ color: inkCol, textShadow: lightText ? 'none' : '0 4px 20px rgba(0,0,0,0.65)' }}
          >
            22<span style={{ color: accentHex }}>:</span>42
          </div>
          <div className="my-1.5 h-[1.5px] w-[clamp(36px,6cqw,72px)] rounded-full" style={{ backgroundColor: accentHex }} />
          <div className={`text-[clamp(8px,0.9cqw,11px)] tracking-[0.16em] uppercase ${mutedCls}`}>December 14 · Tranquility</div>
        </div>
      );

    case 'vertical-stacked-neon':
      return (
        <div
          className={`flex flex-col px-3 py-2 ${flexAlign} ${align === 'right' ? 'border-r-[3px]' : 'border-l-[3px]'}`}
          style={{ fontFamily, borderColor: accentHex }}
        >
          <div
            className="text-[clamp(24px,3.8cqw,48px)] font-black leading-[0.86] tracking-tighter"
            style={{ color: inkCol, textShadow: lightText ? 'none' : '0 4px 18px rgba(0,0,0,0.75)' }}
          >
            22
          </div>
          <div
            className="text-[clamp(24px,3.8cqw,48px)] font-black leading-[0.86] tracking-tighter"
            style={{ color: accentHex, textShadow: `0 0 18px ${accentHex}66` }}
          >
            42
          </div>
          <div className="mt-1.5 text-[clamp(7px,0.75cqw,9.5px)] font-bold uppercase tracking-[0.22em]" style={{ color: accentHex }}>
            {label}
          </div>
          <div className={`text-[clamp(7.5px,0.8cqw,10px)] ${mutedCls}`}>MON 14 DEC</div>
        </div>
      );

    case 'split-poster-condensed':
      return (
        <div
          className={`flex flex-col px-3 py-1.5 ${flexAlign} ${align === 'right' ? 'border-r-[3.5px]' : 'border-l-[3.5px]'}`}
          style={{ fontFamily, borderColor: accentHex }}
        >
          <div className="text-[clamp(7px,0.8cqw,10px)] font-bold uppercase tracking-[0.26em]" style={{ color: accentHex }}>
            {label}
          </div>
          <div
            className="mt-0.5 text-[clamp(26px,4.5cqw,56px)] font-extrabold leading-[0.9] tracking-tight uppercase"
            style={{ color: inkCol, textShadow: lightText ? 'none' : '0 4px 22px rgba(0,0,0,0.85)' }}
          >
            22<span style={{ color: secondaryHex || accentHex }}>:</span>42
          </div>
          <div className={`mt-1 text-[clamp(7.5px,0.85cqw,10px)] uppercase tracking-[0.2em] ${mutedCls}`}>MON · DEC 14</div>
        </div>
      );

    case 'orbital-ring-minimal':
      return (
        <div className="flex items-center gap-3 px-3 py-2" style={{ fontFamily }}>
          <div
            className="relative flex h-[clamp(36px,4.2cqw,54px)] w-[clamp(36px,4.2cqw,54px)] shrink-0 items-center justify-center rounded-full border-2"
            style={{ borderColor: `${accentHex}55`, boxShadow: `inset 0 0 12px ${accentHex}33` }}
          >
            <span
              className="absolute -top-0.5 h-2 w-2 rounded-full"
              style={{ backgroundColor: accentHex, boxShadow: `0 0 10px ${accentHex}` }}
            />
            <Moon className="h-[clamp(14px,1.6cqw,20px)] w-[clamp(14px,1.6cqw,20px)]" style={{ color: accentHex }} />
          </div>
          <div className="text-left">
            <div className="text-[clamp(7px,0.78cqw,9.5px)] font-semibold uppercase tracking-[0.24em]" style={{ color: accentHex }}>
              {label}
            </div>
            <div className="text-[clamp(18px,2.8cqw,34px)] font-light leading-tight tracking-tight" style={{ color: inkCol }}>
              22<span className="opacity-45">:</span>42
            </div>
            <div className={`text-[clamp(7px,0.8cqw,9.5px)] ${mutedCls}`}>Waxing Gibbous · 78%</div>
          </div>
        </div>
      );

    case 'pitwall-telemetry-hud':
      return (
        <div className="px-3.5 py-2 text-left" style={{ fontFamily, borderTop: `2px solid ${accentHex}` }}>
          <div className="flex items-center justify-between gap-3 text-[clamp(7px,0.75cqw,9px)] font-mono uppercase tracking-[0.2em]">
            <span style={{ color: accentHex }}>{label}</span>
            <span className={mutedCls}>SYNC LOCK</span>
          </div>
          <div className="mt-0.5 font-mono text-[clamp(18px,2.7cqw,32px)] font-bold tracking-tight" style={{ color: inkCol }}>
            22:42:08
          </div>
          <div className={`mt-1 flex items-center gap-3 font-mono text-[clamp(7.5px,0.8cqw,10px)] ${mutedCls}`}>
            <span>CPU 14%</span>
            <span>RAM 41%</span>
            <span style={{ color: accentHex }}>BAT 86%</span>
          </div>
        </div>
      );

    case 'broadcast-scoreboard':
      return (
        <div
          className="flex items-center justify-between gap-4 border-l-4 px-3.5 py-2 text-left"
          style={{ fontFamily, borderLeftColor: accentHex }}
        >
          <div>
            <div className="text-[clamp(7px,0.78cqw,9.5px)] font-bold uppercase tracking-[0.22em]" style={{ color: accentHex }}>
              {label}
            </div>
            <div className="text-[clamp(20px,2.9cqw,36px)] font-bold leading-none" style={{ color: inkCol }}>
              22:42
            </div>
          </div>
          <div className="text-right">
            <div className="text-[clamp(8px,0.9cqw,11px)] font-bold uppercase tracking-wider" style={{ color: inkCol }}>
              MON 14 DEC
            </div>
            <div className={`text-[clamp(7.5px,0.82cqw,10px)] ${mutedCls}`}>14°C · 86%</div>
          </div>
        </div>
      );

    case 'minimal-bar-clock':
      return (
        <div className="flex items-center gap-2.5 px-3.5 py-1.5 text-left whitespace-nowrap" style={{ fontFamily }}>
          <span className="h-2 w-2 rounded-full" style={{ backgroundColor: accentHex }} />
          <span className="text-[clamp(12px,1.5cqw,18px)] font-bold" style={{ color: inkCol }}>
            22:42
          </span>
          <span className={`text-[clamp(8px,0.9cqw,11px)] ${mutedCls}`}>|</span>
          <span className={`text-[clamp(8px,0.9cqw,11px)] font-medium ${mutedCls}`}>{label}</span>
          <span className={`text-[clamp(8px,0.9cqw,11px)] ${mutedCls}`}>|</span>
          <span className="text-[clamp(8px,0.9cqw,11px)] font-semibold" style={{ color: accentHex }}>
            14°C
          </span>
        </div>
      );

    case 'bottom-left-editorial':
    default:
      return (
        <div className={`flex flex-col px-3 py-1.5 ${flexAlign}`} style={{ fontFamily }}>
          <div
            className="text-[clamp(22px,3.6cqw,46px)] font-bold leading-none tracking-tight"
            style={{ color: inkCol, textShadow: lightText ? 'none' : '0 3px 16px rgba(0,0,0,0.82)' }}
          >
            22:42
          </div>
          <div className="my-1.5 h-[2px] w-12 rounded-full" style={{ backgroundColor: accentHex }} />
          <div className="text-[clamp(7.5px,0.85cqw,10px)] font-bold uppercase tracking-[0.22em]" style={{ color: accentHex }}>
            {label}
          </div>
          <div className={`text-[clamp(7.5px,0.85cqw,10px)] ${mutedCls}`}>Monday, December 14</div>
        </div>
      );
  }
}

function renderWidgetInner(
  w: TemplateWidgetSpec,
  accentHex: string,
  secondaryHex: string | undefined,
  lightText: boolean,
  clockVariant: string,
  fontFamily: string,
) {
  const muted = lightText ? 'text-zinc-600' : 'text-zinc-300/85';
  const arch = (w.Archetype || '').trim().toLowerCase();

  if (w.Type < 24 && arch && (w.Type === 0 || w.Type === 20 || arch.includes('clock') || arch.includes('serif') || arch.includes('neon') || arch.includes('condensed') || arch.includes('orbital') || arch.includes('pitwall') || arch.includes('scoreboard') || arch.includes('editorial'))) {
    return renderArchetypeClockInner(arch, w, accentHex, secondaryHex, lightText, fontFamily);
  }

  if (arch === 'astronomy-moon' || (w.Type === 12 && arch.includes('moon'))) {
    return (
      <div className="flex items-center gap-2.5 px-3 py-2 text-left" style={{ fontFamily }}>
        <div
          className="flex h-[clamp(26px,2.8cqw,36px)] w-[clamp(26px,2.8cqw,36px)] items-center justify-center rounded-full border"
          style={{ borderColor: `${accentHex}88`, backgroundColor: `${accentHex}22` }}
        >
          <Moon className="h-[clamp(12px,1.3cqw,16px)] w-[clamp(12px,1.3cqw,16px)]" style={{ color: accentHex }} />
        </div>
        <div>
          <div className="text-[clamp(7px,0.78cqw,9.5px)] font-bold uppercase tracking-[0.18em]" style={{ color: accentHex }}>
            {w.Label || 'LUNAR TELEMETRY'}
          </div>
          <div className="text-[clamp(9px,1.05cqw,12px)] font-semibold">Waxing Gibbous · 78%</div>
        </div>
      </div>
    );
  }

  if (arch === 'matchday-badge' || arch === 'accent-stripe' || w.Type === 12) {
    return (
      <div className="border-l-[3px] px-3 py-2 text-left" style={{ fontFamily, borderLeftColor: accentHex }}>
        <div className="text-[clamp(7px,0.8cqw,9.5px)] font-bold uppercase tracking-[0.2em]" style={{ color: accentHex }}>
          {w.Label || 'MENIQ LIVE'}
        </div>
        <div className="mt-0.5 text-[clamp(9.5px,1.1cqw,13px)] font-bold">14°C · Clear Night</div>
        <div className={`text-[clamp(7.5px,0.8cqw,10px)] ${muted}`}>BAT 86% · CPU 14%</div>
      </div>
    );
  }

  const bigDigits = 'text-[clamp(20px,3.6cqw,46px)] leading-none';

  switch (w.Type) {
    case 24: {
      const small = w.SizeClass === 'small';
      const items = [
        { name: 'Laptop', pct: 92, color: '#34C759' },
        { name: 'iPhone', pct: 87, color: '#30D158' },
        { name: 'AirPods', pct: 64, color: '#34C759' },
        ...(small ? [] : [{ name: 'Mouse', pct: 78, color: '#34C759' }]),
      ];
      return (
        <div className="p-2.5">
          {!small && <div className={`mb-1.5 text-[clamp(6.5px,0.72cqw,8.5px)] font-bold uppercase tracking-[0.18em] ${muted}`}>BATTERIES</div>}
          <div className={small ? 'grid grid-cols-2 gap-1.5' : 'grid grid-cols-4 gap-2'}>
            {items.map((it) => (
              <div key={it.name} className="flex flex-col items-center">
                <div
                  className="flex h-[clamp(24px,2.5cqw,36px)] w-[clamp(24px,2.5cqw,36px)] items-center justify-center rounded-full"
                  style={{
                    background: `conic-gradient(${it.color} ${it.pct * 3.6}deg, rgba(255,255,255,0.12) 0deg)`,
                    padding: '3px',
                  }}
                >
                  <div className="flex h-full w-full items-center justify-center rounded-full bg-[#0c0e14] text-[clamp(7px,0.72cqw,9px)] font-bold tabular-nums">
                    {it.pct}
                  </div>
                </div>
                {!small && <div className={`mt-1 truncate text-[clamp(6.5px,0.68cqw,8px)] ${muted}`}>{it.name}</div>}
              </div>
            ))}
          </div>
        </div>
      );
    }
    case 25: {
      return (
        <div className="relative overflow-hidden p-2.5" style={{ background: 'linear-gradient(155deg, rgba(26,84,152,0.88), rgba(66,132,198,0.88))' }}>
          <div className="flex items-start justify-between pr-3 text-white">
            <div>
              <div className="text-[clamp(7px,0.75cqw,9px)] font-semibold">Cupertino</div>
              <div className="text-[clamp(16px,2.1cqw,26px)] font-light leading-none tabular-nums">22°</div>
            </div>
            <div className="text-right text-[clamp(7px,0.72cqw,8.5px)] text-blue-100">
              <div>Mostly Clear</div>
              <div className="tabular-nums">H:25° L:14°</div>
            </div>
          </div>
          <div className="mt-2 grid grid-cols-5 gap-1 border-t border-white/20 pt-1.5 text-center text-[clamp(6.5px,0.68cqw,8px)] text-white/90">
            {['14', '15', '16', '17', '18'].map((h, idx) => (
              <div key={h}>
                <div className="text-white/70">{h}</div>
                <div className="font-semibold">{22 - idx}°</div>
              </div>
            ))}
          </div>
          <div className="absolute right-1.5 top-1/2 flex -translate-y-1/2 flex-col gap-1 rounded-full bg-black/30 px-1 py-1.5">
            {[0, 1, 2, 3].map((dot) => (
              <span key={dot} className={`h-1 w-1 rounded-full ${dot === 0 ? 'bg-white' : 'bg-white/35'}`} />
            ))}
          </div>
        </div>
      );
    }
    case 26: {
      const small = w.SizeClass === 'small';
      return (
        <div className="p-2.5 text-white" style={{ background: 'linear-gradient(160deg, rgba(26,84,152,0.9), rgba(66,132,198,0.9))' }}>
          <div className="flex items-start justify-between">
            <div>
              <div className="text-[clamp(7px,0.8cqw,9.5px)] font-semibold">New Delhi</div>
              <div className="text-[clamp(16px,2.2cqw,28px)] font-light leading-tight tabular-nums">24°</div>
            </div>
            {!small && (
              <div className="text-right text-[clamp(6.5px,0.72cqw,8.5px)] text-blue-100">
                <div>Sunny · UV 4</div>
                <div className="tabular-nums">H:27° L:15°</div>
              </div>
            )}
          </div>
          {!small ? (
            <div className="mt-1.5 grid grid-cols-5 gap-1 border-t border-white/20 pt-1 text-center text-[clamp(6.5px,0.68cqw,8px)]">
              {['14', '15', '16', '17', '18'].map((h, i) => (
                <div key={h}>
                  <div className="text-white/70">{h}</div>
                  <div className="font-semibold">{24 - i}°</div>
                </div>
              ))}
            </div>
          ) : (
            <div className="mt-1 text-[clamp(6.5px,0.7cqw,8.5px)] text-blue-100">Sunny · H:27° L:15°</div>
          )}
        </div>
      );
    }
    case 27: {
      const small = w.SizeClass === 'small';
      return (
        <div className={`flex items-center gap-2.5 p-2.5 ${small ? 'flex-col justify-center' : ''}`}>
          <div className="relative flex h-[clamp(42px,4.5cqw,62px)] w-[clamp(42px,4.5cqw,62px)] shrink-0 items-center justify-center rounded-full border-[4px] border-[#FF2D55]">
            <div className="flex h-[74%] w-[74%] items-center justify-center rounded-full border-[4px] border-[#32D74B]">
              <div className="h-[66%] w-[66%] rounded-full border-[4px] border-[#00D4FF]" />
            </div>
          </div>
          {!small ? (
            <div className="space-y-0.5 text-[clamp(7px,0.78cqw,9px)]">
              <div className="font-semibold text-[#FF2D55]">CPU · 18%</div>
              <div className="font-semibold text-[#32D74B]">RAM · 42%</div>
              <div className="font-semibold text-[#00D4FF]">GPU · 29%</div>
            </div>
          ) : (
            <div className="text-[clamp(6.5px,0.7cqw,8px)] font-semibold tabular-nums">CPU 18% · RAM 42%</div>
          )}
        </div>
      );
    }
    case 28: {
      const small = w.SizeClass === 'small';
      return (
        <div className="p-2.5">
          {small ? (
            <>
              <div className="text-[clamp(6.5px,0.72cqw,8.5px)] font-bold uppercase tracking-wider text-[#FF3B30]">MONDAY</div>
              <div className="text-[clamp(18px,2.5cqw,32px)] font-bold leading-none">14</div>
              <div className="mt-1.5 rounded-lg bg-white/10 px-2 py-1 text-[clamp(6.5px,0.72cqw,8.5px)]">
                <span className="font-semibold">Weekend</span> · <span className={muted}>in 4d</span>
              </div>
            </>
          ) : (
            <div className="grid grid-cols-2 gap-2.5">
              <div>
                <div className="text-[clamp(6.5px,0.7cqw,8px)] font-bold uppercase text-[#FF3B30]">DEC 2026</div>
                <div className="mt-1 grid grid-cols-7 gap-0.5 text-center text-[clamp(5.5px,0.58cqw,7px)] tabular-nums">
                  {Array.from({ length: 21 }, (_, idx) => (
                    <span key={idx} className={idx === 13 ? 'rounded-full bg-[#FF3B30] font-bold text-white' : 'text-white/75'}>
                      {idx + 1}
                    </span>
                  ))}
                </div>
              </div>
              <div className="space-y-1 border-l border-white/10 pl-2 text-[clamp(6.5px,0.72cqw,8.5px)]">
                <div className="rounded bg-[#0A84FF]/20 px-1.5 py-0.5 font-semibold text-[#38BDF8]">Milestone · 4d</div>
                <div className="truncate text-white/80">• Polish release</div>
                <div className="truncate text-white/55">✓ Ship hub</div>
              </div>
            </div>
          )}
        </div>
      );
    }
    case 29: {
      const small = w.SizeClass === 'small';
      const zones = small ? [{ c: 'LOCAL', t: '22:42', dark: true }] : [
        { c: 'DEL', t: '22:42', dark: true },
        { c: 'LON', t: '17:12', dark: false },
        { c: 'NYC', t: '12:12', dark: false },
        { c: 'TYO', t: '02:12', dark: true },
      ];
      return (
        <div className={`grid p-2.5 ${small ? 'grid-cols-1 place-items-center' : 'grid-cols-4 gap-1.5 text-center'}`}>
          {zones.map((z) => (
            <div key={z.c} className="flex flex-col items-center">
              <div className={`relative flex h-[clamp(24px,2.4cqw,34px)] w-[clamp(24px,2.4cqw,34px)] items-center justify-center rounded-full border border-white/25 ${z.dark ? 'bg-[#16171C]' : 'bg-[#F4F5F8]'}`}>
                <span className="h-2.5 w-0.5 -translate-y-1 rounded-full bg-[#FF9500]" />
              </div>
              <div className="mt-1 text-[clamp(6.5px,0.72cqw,8.5px)] font-bold">{z.c}</div>
              <div className={`text-[clamp(6px,0.65cqw,7.5px)] tabular-nums ${muted}`}>{z.t}</div>
            </div>
          ))}
        </div>
      );
    }
    case 30: {
      return (
        <div className="relative h-24 w-full overflow-hidden rounded-[22px] bg-gradient-to-br from-indigo-500/70 via-sky-500/60 to-emerald-500/70 p-2.5">
          <div className="absolute inset-x-0 bottom-0 bg-gradient-to-t from-black/75 to-transparent p-2 text-[clamp(7px,0.78cqw,9.5px)] font-semibold text-white">
            Featured Memory
          </div>
        </div>
      );
    }
    case 31: {
      return (
        <div className="p-2.5">
          <div className="flex items-center gap-2.5">
            <div
              className="h-[clamp(32px,3.6cqw,50px)] w-[clamp(32px,3.6cqw,50px)] shrink-0 rounded-xl border border-white/20"
              style={{ background: `linear-gradient(135deg, ${accentHex}, ${secondaryHex || '#1e293b'})` }}
            />
            <div className="min-w-0 flex-1">
              <div className="truncate text-[clamp(8.5px,1cqw,12px)] font-semibold">Midnight City</div>
              <div className={`truncate text-[clamp(7px,0.78cqw,9.5px)] ${muted}`}>M83 · Lossless</div>
              <div className="mt-1 flex items-center gap-2 text-[clamp(7.5px,0.85cqw,10px)] font-bold">
                <span>⏮</span><span>⏸</span><span>⏭</span>
              </div>
            </div>
          </div>
          <div className="mt-2 h-1 w-full overflow-hidden rounded-full bg-white/15">
            <div className="h-full w-3/5 rounded-full" style={{ backgroundColor: accentHex }} />
          </div>
        </div>
      );
    }
    case 0:
      return (
        <div className="px-3 py-1.5 text-left" style={{ fontFamily }}>
          <div className={`flex items-center gap-1.5 text-[clamp(7px,0.85cqw,10px)] font-medium uppercase tracking-[0.2em] ${muted}`}>
            <Moon className="h-2.5 w-2.5" style={{ color: accentHex }} />
            <span>{clockVariant.includes('serif') || clockVariant.includes('gold') ? 'Monday · Blue Hour' : 'Waxing Gibbous'}</span>
          </div>
          <div
            className={`${bigDigits} mt-1 ${
              clockVariant.includes('serif') || clockVariant.includes('gold') || clockVariant.includes('alpenglow')
                ? 'font-semibold italic tracking-normal'
                : clockVariant === 'horizon-wide'
                ? 'font-light tracking-[0.2em]'
                : 'font-bold tracking-tight'
            } text-white drop-shadow-[0_2px_14px_rgba(0,0,0,0.65)]`}
            style={lightText ? { color: '#111827', textShadow: 'none' } : undefined}
          >
            22
            {secondaryHex ? <span style={{ color: accentHex }}>:</span> : ':'}
            42
          </div>
          <div className={`mt-1 text-[clamp(8px,0.9cqw,11px)] font-medium ${muted}`}>December 14, 2026</div>
        </div>
      );
    case 20:
      return (
        <div className="px-3 py-1.5 text-left" style={{ fontFamily }}>
          {clockVariant === 'orbital-corner' ? (
            <>
              <div className="text-[clamp(7px,0.85cqw,10px)] uppercase tracking-[0.26em] opacity-80" style={{ color: accentHex }}>
                CASSINI · ORBIT
              </div>
              <div className={`${bigDigits} mt-0.5 font-light tracking-[-0.04em] text-white drop-shadow-[0_2px_12px_rgba(0,0,0,0.7)]`}>
                22<span className="opacity-45">:</span>42
              </div>
            </>
          ) : clockVariant === 'messi-editorial' ? (
            <>
              <div className="text-[clamp(7px,0.85cqw,10px)] uppercase tracking-[0.28em]" style={{ color: accentHex }}>
                NO. 10 · CAMPEÓN
              </div>
              <div className={`${bigDigits} mt-0.5 tracking-wide text-white drop-shadow-[0_3px_16px_rgba(0,0,0,0.85)]`}>
                22<span style={{ color: secondaryHex || accentHex }}>:</span>42
              </div>
            </>
          ) : clockVariant === 'cr7-nocturne' ? (
            <>
              <div className="text-[clamp(7px,0.85cqw,10px)] uppercase tracking-[0.26em]" style={{ color: accentHex }}>
                CR7 · LEGACY
              </div>
              <div className={`${bigDigits} mt-0.5 font-bold tracking-wider text-white drop-shadow-[0_3px_14px_rgba(0,0,0,0.85)]`}>
                22:42
              </div>
            </>
          ) : clockVariant === 'neymar-joga' ? (
            <>
              <div className="text-[clamp(7px,0.85cqw,10px)] uppercase tracking-[0.22em]" style={{ color: accentHex }}>
                JOGA BONITO · 10
              </div>
              <div className={`${bigDigits} mt-0.5 font-bold italic text-white drop-shadow-[0_3px_14px_rgba(0,0,0,0.85)]`}>
                22:42
              </div>
            </>
          ) : (
            <>
              <div
                className={`${bigDigits} font-bold tracking-tight drop-shadow-[0_2px_14px_rgba(0,0,0,0.8)]`}
                style={{ color: lightText ? '#09090b' : '#ffffff' }}
              >
                22<span style={{ color: accentHex }}>.</span>42
              </div>
              <div className="mt-0.5 text-[clamp(7px,0.85cqw,10px)] font-semibold uppercase tracking-[0.22em]" style={{ color: accentHex }}>
                {clockVariant === 'scoreboard-mono' ? 'MATCHDAY · FLOODLIT' : 'MON 14 DEC'}
              </div>
            </>
          )}
        </div>
      );
    case 9:
      return (
        <div className="min-w-[clamp(108px,12cqw,150px)] px-3 py-2">
          <div className={`mb-1 text-[clamp(7px,0.8cqw,9.5px)] font-semibold uppercase tracking-widest ${muted}`}>
            {clockVariant === 'pit-telemetry' ? 'Pit Telemetry' : 'Telemetry'}
          </div>
          <div className="grid grid-cols-3 gap-2 text-center">
            {[
              { label: 'CPU', val: '14%' },
              { label: 'RAM', val: '41%' },
              { label: 'BAT', val: '86%' },
            ].map((m) => (
              <div key={m.label}>
                <div className="text-[clamp(10px,1.1cqw,13px)] font-bold" style={{ color: accentHex }}>
                  {m.val}
                </div>
                <div className={`text-[clamp(7px,0.75cqw,9px)] ${muted}`}>{m.label}</div>
              </div>
            ))}
          </div>
        </div>
      );
    case 8:
      return (
        <div className="min-w-[clamp(105px,11.5cqw,142px)] px-3 py-2">
          <div className={`text-[clamp(7px,0.8cqw,9.5px)] uppercase tracking-widest ${muted}`}>Focus · Rain</div>
          <div className="mt-0.5 text-[clamp(14px,1.75cqw,22px)] font-bold tabular-nums">24:18</div>
          <div className="mt-1 h-1 w-full overflow-hidden rounded-full bg-current/15">
            <div className="h-full w-2/3 rounded-full" style={{ backgroundColor: accentHex }} />
          </div>
        </div>
      );
    case 21:
      return (
        <div className="flex items-center gap-2.5 px-3 py-2">
          <div
            className="flex h-[clamp(28px,3cqw,40px)] w-[clamp(28px,3cqw,40px)] items-center justify-center rounded-full border border-white/20"
            style={{ background: `radial-gradient(circle, ${accentHex} 18%, #14171f 22%, #08090c 72%)` }}
          >
            <div className="h-1.5 w-1.5 rounded-full bg-white" />
          </div>
          <div>
            <div className="text-[clamp(9px,1.05cqw,12px)] font-semibold leading-tight">Midnight City</div>
            <div className={`text-[clamp(8px,0.85cqw,10px)] ${muted}`}>M83 · Vinyl</div>
          </div>
        </div>
      );
    case 14:
    case 22:
      return (
        <div className="flex items-center gap-2.5 px-3 py-2">
          <div
            className="h-[clamp(26px,2.8cqw,36px)] w-[clamp(26px,2.8cqw,36px)] rounded-lg border border-white/15"
            style={{ background: `linear-gradient(135deg, ${accentHex}, ${secondaryHex || '#1e293b'})` }}
          />
          <div>
            <div className="text-[clamp(9px,1.05cqw,12px)] font-semibold leading-tight">Midnight City</div>
            <div className={`text-[clamp(8px,0.85cqw,10px)] ${muted}`}>Synced · Lossless</div>
          </div>
        </div>
      );
    case 3:
      return (
        <div className="px-3 py-2">
          <div className="text-[clamp(13px,1.5cqw,18px)] font-bold">14°C</div>
          <div className={`text-[clamp(8px,0.85cqw,10px)] ${muted}`}>Clear Night Sky</div>
        </div>
      );
    case 4:
    default:
      return (
        <div className="px-3 py-2">
          <div className="text-[clamp(8px,0.9cqw,10px)] font-semibold uppercase tracking-wider" style={{ color: accentHex }}>
            Dec 2026
          </div>
          <div className={`mt-0.5 text-[clamp(9px,1.05cqw,12px)] font-medium ${muted}`}>Mon 14 · 3 events</div>
        </div>
      );
  }
}
