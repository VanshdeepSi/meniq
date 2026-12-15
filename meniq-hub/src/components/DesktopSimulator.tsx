import React, { useMemo, useState } from 'react';
import { motion } from 'framer-motion';
import {
  Check,
  Download,
  ExternalLink,
  Maximize2,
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
} from '../types';
import { DesktopStage } from './DesktopStage';

interface DesktopSimulatorProps {
  item: HubTemplateItem;
  onClose: () => void;
}

export const DesktopSimulator: React.FC<DesktopSimulatorProps> = ({ item, onClose }) => {
  const [aspect, setAspect] = useState<'16:9' | '21:9'>('16:9');
  const [surfaceMode, setSurfaceMode] = useState<'dark' | 'light'>(item.surfaceMode);
  const [lyricsPreset, setLyricsPreset] = useState<number>(item.spec.Lyrics?.Preset ?? 0);
  const [blurPx, setBlurPx] = useState<number>(Math.round(item.spec.Notch?.GlassBlurRadius ?? 20));
  const [opacityPct, setOpacityPct] = useState<number>(92);
  const [appliedFlash, setAppliedFlash] = useState(false);

  const previewSpec: DesktopTemplateSpec = useMemo(() => {
    return {
      ...item.spec,
      Notch: {
        ...item.spec.Notch,
        GlassBlurRadius: blurPx,
        Theme: surfaceMode === 'light' ? 6 : item.spec.Notch.Theme === 6 ? 0 : item.spec.Notch.Theme,
      },
      Widgets: item.spec.Widgets.map((w) => ({
        ...w,
        OpacityPercent: w.StyleMode === 3 ? w.OpacityPercent : opacityPct,
        GlassBlurOverride: w.StyleMode === 3 ? 0 : blurPx,
        StyleMode: surfaceMode === 'light' ? 2 : w.StyleMode === 2 ? 0 : w.StyleMode,
      })),
      Lyrics: {
        ...item.spec.Lyrics,
        Preset: lyricsPreset as 0 | 1 | 2 | 3 | 4 | 5 | 6,
      },
    };
  }, [blurPx, item.spec, lyricsPreset, opacityPct, surfaceMode]);

  const handleApplyUri = () => {
    const absTemplateUrl = `${window.location.origin}${item.templateUrl}`;
    const uri = `meniq://install-template?id=${encodeURIComponent(item.id)}&url=${encodeURIComponent(absTemplateUrl)}`;
    window.location.href = uri;
    setAppliedFlash(true);
    setTimeout(() => setAppliedFlash(false), 2600);
  };

  return (
    <motion.div
      initial={{ opacity: 0 }}
      animate={{ opacity: 1 }}
      exit={{ opacity: 0 }}
      className="fixed inset-0 z-50 flex items-center justify-center bg-black/80 p-4 backdrop-blur-xl"
      onClick={onClose}
    >
      <motion.div
        initial={{ opacity: 0, scale: 0.96, y: 12 }}
        animate={{ opacity: 1, scale: 1, y: 0 }}
        exit={{ opacity: 0, scale: 0.96, y: 12 }}
        transition={{ type: 'spring', damping: 28, stiffness: 320 }}
        onClick={(e) => e.stopPropagation()}
        className="w-full max-w-6xl overflow-hidden rounded-3xl border border-white/12 bg-[#080A0F]/95 shadow-[0_32px_100px_rgba(0,0,0,0.8)]"
      >
        {/* Modal Header */}
        <div className="flex flex-wrap items-center justify-between gap-4 border-b border-white/10 px-6 py-4">
          <div>
            <div className="flex items-center gap-2.5">
              <span
                className="h-2.5 w-2.5 rounded-full"
                style={{ backgroundColor: item.accentHex, boxShadow: `0 0 10px ${item.accentHex}` }}
              />
              <h2 className="text-lg font-semibold tracking-tight text-white">{item.name}</h2>
              <span className="text-xs text-zinc-400">· {item.category}</span>
            </div>
            <p className="mt-0.5 text-xs text-zinc-400">{item.tagline}</p>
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
                  <Maximize2 className="h-3 w-3" />
                  {a}
                </button>
              ))}
            </div>

            {/* Dark/Light Glass Switch */}
            <button
              type="button"
              onClick={() => setSurfaceMode((m) => (m === 'dark' ? 'light' : 'dark'))}
              className="flex items-center gap-1.5 rounded-xl border border-white/10 bg-white/[0.04] px-3 py-1.5 text-xs font-medium text-zinc-200 transition hover:bg-white/10"
            >
              {surfaceMode === 'dark' ? <Moon className="h-3.5 w-3.5 text-[#2BE4EA]" /> : <Sun className="h-3.5 w-3.5 text-amber-300" />}
              {surfaceMode === 'dark' ? 'Obsidian Glass' : 'Light Glass'}
            </button>

            {/* Lyrics Preset Cycle */}
            <label className="flex items-center gap-1.5 rounded-xl border border-white/10 bg-white/[0.04] px-2.5 py-1 text-xs text-zinc-300">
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

            <button
              type="button"
              onClick={onClose}
              aria-label="Close simulator"
              className="rounded-xl border border-white/10 bg-white/[0.04] p-2 text-zinc-400 transition hover:bg-white/10 hover:text-white"
            >
              <X className="h-4 w-4" />
            </button>
          </div>
        </div>

        {/* Live Desktop Simulator Stage */}
        <div className="bg-[#050609] p-5">
          <div className="mx-auto max-w-5xl">
            <DesktopStage
              spec={previewSpec}
              wallpaperUrl={item.wallpaperPreview}
              accentHex={item.accentHex}
              surfaceMode={surfaceMode}
              fontFamily={item.fontFamily}
              clockVariant={item.clockVariant}
              blurPxOverride={blurPx}
              opacityPctOverride={opacityPct}
              aspect={aspect}
            />
          </div>
          <div className="mx-auto mt-3 flex max-w-5xl flex-wrap items-center justify-between gap-4 text-xs text-zinc-400">
            <div className="flex flex-wrap items-center gap-4">
              <label className="flex items-center gap-2 text-[11px] text-zinc-300">
                <span>Glass Blur ({blurPx}px)</span>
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
                <span>Glass Opacity ({opacityPct}%)</span>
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
                className="inline-flex items-center gap-1 text-zinc-300 hover:text-[#2BE4EA]"
              >
                <span>{item.credit}</span>
                <ExternalLink className="h-3 w-3" />
              </a>
            ) : (
              <span>{item.credit}</span>
            )}
          </div>
        </div>

        {/* Footer Actions */}
        <div className="flex flex-wrap items-center justify-between gap-3 border-t border-white/10 px-6 py-4">
          <div className="text-xs text-zinc-400">
            Includes {previewSpec.Widgets.length} positioned widgets, {previewSpec.Notch.Shape === 1 ? 'Notch' : 'Dynamic Island'} physics, and {LYRICS_PRESET_NAMES[lyricsPreset]} preset.
          </div>
          <div className="flex flex-wrap items-center gap-2.5">
            <button
              type="button"
              onClick={() => downloadMeniqTemplate(previewSpec, item.id)}
              className="flex items-center gap-2 rounded-xl border border-white/14 bg-white/[0.05] px-4 py-2 text-xs font-semibold text-white transition hover:bg-white/12"
            >
              <Download className="h-3.5 w-3.5" />
              Download .meniqtemplate
            </button>
            <button
              type="button"
              onClick={handleApplyUri}
              className="flex items-center gap-2 rounded-xl bg-[#2BE4EA] px-4 py-2 text-xs font-semibold text-[#06070A] shadow-[0_0_24px_rgba(43,228,234,0.35)] transition hover:brightness-110"
            >
              {appliedFlash ? <Check className="h-3.5 w-3.5" /> : <Zap className="h-3.5 w-3.5" />}
              {appliedFlash ? 'Sent to meniq' : 'Apply Directly in meniq'}
            </button>
          </div>
        </div>
      </motion.div>
    </motion.div>
  );
};
