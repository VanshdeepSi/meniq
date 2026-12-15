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

    return (
      <div
        key={`${w.Type}-${idx}`}
        onPointerDown={onDown}
        style={{
          left: `${w.NormX * 100}%`,
          top: `${w.NormY * 100}%`,
          opacity: baseOpacity,
          transform: `scale(${scale})`,
          transformOrigin: 'top left',
          borderRadius: `${w.CornerRadiusDip || 20}px`,
          fontFamily,
          ...blurStyle,
        }}
        className={`absolute select-none border transition-shadow ${containerCls} ${
          interactiveDrag ? 'cursor-grab active:cursor-grabbing hover:ring-1 hover:ring-[#2BE4EA]/70' : ''
        } ${selected ? 'ring-2 ring-[#2BE4EA]' : ''}`}
      >
        {renderWidgetInner(w.Type, accentHex, secondaryHex, isLight && !isBorderless, clockVariant, fontFamily)}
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
      {/* Procedural or Image Wallpaper Backdrop */}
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
          }}
          className={`pointer-events-none absolute z-20 rounded-xl px-3 py-1.5 text-center transition-all ${
            lyricPreset === 3
              ? 'border border-[#2BE4EA]/30 bg-black/65 font-mono shadow-[0_0_24px_rgba(240,78,152,0.22)]'
              : 'bg-transparent'
          }`}
        >
          <div className="mb-0.5 text-[clamp(7px,0.85cqw,10px)] uppercase tracking-[0.2em] text-white/60 drop-shadow-[0_1px_6px_rgba(0,0,0,0.9)]">
            {LYRICS_PRESET_NAMES[lyricPreset] || 'Lyrics Studio'}
          </div>
          <div
            className={`leading-snug transition-all drop-shadow-[0_2px_12px_rgba(0,0,0,0.95)] ${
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

function renderWidgetInner(
  type: WidgetKindId,
  accentHex: string,
  secondaryHex: string | undefined,
  lightText: boolean,
  clockVariant: string,
  fontFamily: string,
) {
  const muted = lightText ? 'text-zinc-600' : 'text-zinc-300/85';
  const bigDigits = 'text-[clamp(20px,3.6cqw,46px)] leading-none';

  switch (type) {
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
