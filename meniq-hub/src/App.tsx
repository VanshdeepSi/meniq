import React, { useMemo, useState } from 'react';
import { AnimatePresence, motion } from 'framer-motion';
import { Download, Eye, Search, Sparkles, Zap } from 'lucide-react';
import { HUB_TEMPLATES } from './data/templates';
import { HubCategory, HubTemplateItem, downloadMeniqTemplate } from './types';
import { DesktopSimulator } from './components/DesktopSimulator';
import { TemplateBuilder } from './components/TemplateBuilder';
import { InstallGuide } from './components/InstallGuide';

const TABS: HubCategory[] = [
  'Discover',
  'Space & Cosmos',
  'Sports & Matchday',
  'Monuments & Heritage',
  'Epic Landscapes',
  'Template Builder',
  'How to Install',
];

function renderUniqueCardComposition(item: HubTemplateItem) {
  const mainW = item.spec.Widgets[0];
  const secW = item.spec.Widgets[1];
  const clockX = mainW ? `${Math.min(72, Math.max(4, Math.round(mainW.NormX * 100)))}%` : '6%';
  const clockY = mainW ? `${Math.min(62, Math.max(10, Math.round(mainW.NormY * 100)))}%` : '10%';
  const isItalicSerif =
    item.clockVariant.includes('serif') ||
    item.clockVariant.includes('gold') ||
    item.clockVariant.includes('alpenglow');
  const isCondensed =
    item.clockVariant === 'scoreboard-mono' || item.clockVariant === 'poster-sky';
  const isLight = item.surfaceMode === 'light';

  return (
    <>
      {/* Unique Hero Time Overlay positioned to match that template's exact composition */}
      <div
        style={{
          left: clockX,
          top: clockY,
          fontFamily: item.fontFamily,
          color: isLight ? '#0f172a' : '#ffffff',
        }}
        className={`pointer-events-none absolute leading-none ${
          isLight
            ? 'rounded-lg bg-white/75 px-2 py-1 backdrop-blur-md'
            : 'drop-shadow-[0_2px_10px_rgba(0,0,0,0.85)]'
        }`}
      >
        <div
          className={`${
            isItalicSerif
              ? 'text-lg font-semibold italic'
              : isCondensed
              ? 'text-xl font-bold tracking-tight'
              : 'text-base font-semibold tracking-tight'
          }`}
        >
          {item.clockVariant === 'horizon-wide' ? '2 2 : 4 2' : '22:42'}
        </div>
        <div
          className="mt-0.5 text-[7px] font-semibold uppercase tracking-[0.18em]"
          style={{ color: isLight ? '#1e40af' : item.accentHex }}
        >
          {item.clockVariant === 'orbital-corner'
            ? 'ORBIT · SATURN'
            : item.clockVariant === 'gold-serif'
            ? 'DUSK · SAROVAR'
            : item.clockVariant === 'scoreboard-mono'
            ? 'MATCHDAY XI'
            : item.category}
        </div>
      </div>

      {/* Distinct secondary widget silhouette */}
      {secW && (
        <div
          style={{
            left: `${Math.min(70, Math.max(5, Math.round(secW.NormX * 100)))}%`,
            top: `${Math.min(72, Math.max(12, Math.round(secW.NormY * 100)))}%`,
          }}
          className={`pointer-events-none absolute rounded-lg border px-2 py-1 text-[8px] font-medium backdrop-blur-md ${
            isLight
              ? 'border-black/10 bg-white/75 text-zinc-900'
              : 'border-white/15 bg-black/55 text-zinc-200'
          }`}
        >
          {secW.Type === 9 ? 'CPU 14% · RAM 41%' : secW.Type === 21 ? 'Vinyl · M83' : secW.Type === 3 ? 'Clear Sky 14°' : 'Widget'}
        </div>
      )}

      {/* Subtle mini lyrics pill silhouette if floating lyrics enabled */}
      {item.spec.Lyrics?.FloatingEnabled && (
        <div
          style={{
            left: `${Math.round(item.spec.Lyrics.NormX * 100)}%`,
            width: `${Math.round(item.spec.Lyrics.NormW * 100)}%`,
          }}
          className="pointer-events-none absolute bottom-3 truncate rounded-full border border-white/12 bg-black/50 px-2.5 py-0.5 text-center text-[8px] text-white/85 backdrop-blur-md"
        >
          Light bends along the obsidian glass
        </div>
      )}
    </>
  );
}

export const App: React.FC = () => {
  const [activeTab, setActiveTab] = useState<HubCategory>('Discover');
  const [query, setQuery] = useState('');
  const [simulatedItem, setSimulatedItem] = useState<HubTemplateItem | null>(null);
  const [appliedId, setAppliedId] = useState<string | null>(null);

  const filteredTemplates = useMemo(() => {
    const q = query.trim().toLowerCase();
    return HUB_TEMPLATES.filter((item) => {
      if (activeTab !== 'Discover' && activeTab !== 'Template Builder' && activeTab !== 'How to Install') {
        if (item.category !== activeTab) return false;
      }
      if (!q) return true;
      return (
        item.name.toLowerCase().includes(q) ||
        item.category.toLowerCase().includes(q) ||
        item.tagline.toLowerCase().includes(q) ||
        item.badgeText.toLowerCase().includes(q)
      );
    });
  }, [activeTab, query]);

  const handleDirectApply = (item: HubTemplateItem, e: React.MouseEvent) => {
    e.stopPropagation();
    const absTemplateUrl = `${window.location.origin}${item.templateUrl}`;
    window.location.href = `meniq://install-template?id=${encodeURIComponent(item.id)}&url=${encodeURIComponent(absTemplateUrl)}`;
    setAppliedId(item.id);
    setTimeout(() => setAppliedId(null), 2400);
  };

  const handleDownload = (item: HubTemplateItem, e: React.MouseEvent) => {
    e.stopPropagation();
    downloadMeniqTemplate(item.spec, item.id);
  };

  return (
    <div className="min-h-screen bg-[#06070A] text-[#F5F7FA]">
      {/* Top Navigation */}
      <header className="sticky top-0 z-40 border-b border-white/10 bg-[#06070A]/82 backdrop-blur-2xl">
        <div className="mx-auto flex max-w-7xl items-center justify-between gap-4 px-5 py-3.5">
          <div className="flex items-center gap-3">
            <img src="/meniq-icon.png" alt="meniq" className="h-8 w-8 rounded-xl border border-white/15 object-cover" />
            <div>
              <div className="flex items-center gap-2">
                <span className="text-sm font-semibold tracking-tight text-white">meniq Hub</span>
                <span className="text-[11px] font-medium text-[#2BE4EA]">v1.0</span>
              </div>
              <p className="text-[11px] text-zinc-400">Real Photography &amp; Custom Windows Desktop Compositions</p>
            </div>
          </div>

          <div className="flex items-center gap-3">
            <div className="relative hidden sm:block">
              <Search className="pointer-events-none absolute left-3 top-1/2 h-3.5 w-3.5 -translate-y-1/2 text-zinc-500" />
              <input
                type="search"
                value={query}
                onChange={(e) => setQuery(e.target.value)}
                placeholder="Search cosmos, stadiums, monuments..."
                className="w-60 rounded-xl border border-white/10 bg-white/[0.04] py-1.5 pl-8 pr-3 text-xs text-white placeholder-zinc-500 outline-none transition focus:w-68 focus:border-[#2BE4EA]/60"
              />
            </div>
            <button
              type="button"
              onClick={() => setActiveTab('Template Builder')}
              className="rounded-xl border border-white/12 bg-white/[0.06] px-3.5 py-1.5 text-xs font-medium text-white transition hover:border-[#2BE4EA]/50 hover:bg-white/10"
            >
              Open Builder
            </button>
          </div>
        </div>
      </header>

      <main className="mx-auto max-w-7xl px-5 py-10">
        {/* Editorial Hero */}
        <section className="mb-10 flex flex-col items-start justify-between gap-8 lg:flex-row lg:items-end">
          <div className="max-w-2xl">
            <motion.div
              initial={{ opacity: 0, y: 10 }}
              animate={{ opacity: 1, y: 0 }}
              transition={{ duration: 0.45 }}
              className="mb-4 flex items-center gap-3"
            >
              <img
                src="/meniq-icon.png"
                alt="meniq mark"
                className="h-12 w-12 rounded-2xl border border-white/15 shadow-[0_0_32px_rgba(43,228,234,0.22)]"
              />
              <span className="text-xs font-medium uppercase tracking-[0.22em] text-[#2BE4EA]">
                Editorial Desktop Library
              </span>
            </motion.div>
            <h1 className="text-3xl font-semibold tracking-tight text-white sm:text-4xl lg:text-[42px] lg:leading-[1.12]">
              Hand-composed Windows workspaces over real NASA, heritage, and landscape photography.
            </h1>
            <p className="mt-3 text-sm leading-relaxed text-zinc-400">
              Each template pairs full-resolution photography with custom clock typography, negative-space widget coordinates, and synced Lyrics Studio styles. Preview interactively or apply straight to meniq.
            </p>
          </div>

          <div className="flex items-center gap-6 border-l border-white/10 pl-6 text-xs text-zinc-400">
            <div>
              <div className="text-xl font-semibold text-white">{HUB_TEMPLATES.length}</div>
              <div>Real Photo Packs</div>
            </div>
            <div>
              <div className="text-xl font-semibold text-white">1080p+</div>
              <div>Local WebP Assets</div>
            </div>
            <div>
              <div className="text-xl font-semibold text-[#2BE4EA]">meniq://</div>
              <div>1-Click Install</div>
            </div>
          </div>
        </section>

        {/* Spring Category Navigation Bar */}
        <nav
          aria-label="Template Categories"
          className="mb-8 flex items-center gap-1 overflow-x-auto rounded-2xl border border-white/10 bg-white/[0.025] p-1.5 backdrop-blur-xl"
        >
          {TABS.map((tab) => {
            const active = activeTab === tab;
            return (
              <button
                key={tab}
                type="button"
                onClick={() => setActiveTab(tab)}
                className={`relative whitespace-nowrap rounded-xl px-4 py-2 text-xs font-medium transition-colors ${
                  active ? 'text-[#06070A]' : 'text-zinc-400 hover:text-zinc-100'
                }`}
              >
                {active && (
                  <motion.span
                    layoutId="hubTabPill"
                    transition={{ type: 'spring', stiffness: 420, damping: 32 }}
                    className="absolute inset-0 rounded-xl bg-[#2BE4EA] shadow-[0_0_20px_rgba(43,228,234,0.35)]"
                  />
                )}
                <span className="relative z-10">{tab}</span>
              </button>
            );
          })}
        </nav>

        {/* Active View */}
        {activeTab === 'Template Builder' ? (
          <TemplateBuilder />
        ) : activeTab === 'How to Install' ? (
          <InstallGuide />
        ) : (
          <section className="grid gap-6 sm:grid-cols-2 lg:grid-cols-3">
            {filteredTemplates.map((item) => (
              <article
                key={item.id}
                onClick={() => setSimulatedItem(item)}
                className="group flex cursor-pointer flex-col overflow-hidden rounded-2xl border border-white/10 bg-[#0A0C12] transition hover:border-white/25 hover:shadow-[0_20px_50px_rgba(0,0,0,0.65)]"
              >
                {/* Full-bleed Real Photo Preview with Unique Per-Template Composition */}
                <div className="relative aspect-video w-full overflow-hidden border-b border-white/10 bg-black">
                  <img
                    src={item.wallpaperPreview}
                    alt={item.name}
                    className="h-full w-full object-cover transition duration-500 group-hover:scale-[1.03]"
                    loading="lazy"
                  />
                  <div className="pointer-events-none absolute inset-0 bg-gradient-to-t from-[#0A0C12]/65 via-transparent to-black/15" />

                  {/* Mini Notch Pill */}
                  <div className="pointer-events-none absolute left-1/2 top-2 flex -translate-x-1/2 items-center gap-1.5 rounded-full border border-white/15 bg-black/70 px-2.5 py-0.5 backdrop-blur-md">
                    <span className="h-1.5 w-1.5 rounded-full" style={{ backgroundColor: item.accentHex }} />
                    <span className="text-[9px] font-medium text-zinc-200">{item.badgeText}</span>
                  </div>

                  {renderUniqueCardComposition(item)}

                  <span className="pointer-events-none absolute right-2.5 top-2 inline-flex items-center gap-1 rounded-lg border border-white/15 bg-black/65 px-2 py-0.5 text-[9px] font-medium text-zinc-100 opacity-0 backdrop-blur-md transition group-hover:opacity-100">
                    <Eye className="h-2.5 w-2.5 text-[#2BE4EA]" />
                    Preview
                  </span>
                </div>

                {/* Metadata & Actions */}
                <div className="flex flex-1 flex-col justify-between p-5">
                  <div>
                    <div className="flex items-center justify-between gap-2">
                      <h2 className="text-base font-semibold tracking-tight text-white">{item.name}</h2>
                      <span className="text-[11px] font-medium text-zinc-400">{item.category}</span>
                    </div>
                    <p className="mt-1.5 text-xs leading-relaxed text-zinc-400">{item.tagline}</p>
                    <p className="mt-2.5 text-[11px] text-zinc-500">{item.credit}</p>
                  </div>

                  <div className="mt-5 flex items-center gap-2 border-t border-white/8 pt-4">
                    <button
                      type="button"
                      onClick={(e) => handleDirectApply(item, e)}
                      className="flex flex-1 items-center justify-center gap-1.5 rounded-xl bg-white/10 px-3 py-2 text-xs font-semibold text-white transition hover:bg-[#2BE4EA] hover:text-[#06070A]"
                    >
                      <Zap className="h-3.5 w-3.5" />
                      {appliedId === item.id ? 'Sent to meniq' : 'Apply to meniq'}
                    </button>
                    <button
                      type="button"
                      onClick={(e) => handleDownload(item, e)}
                      title="Download .meniqtemplate"
                      className="flex items-center justify-center gap-1.5 rounded-xl border border-white/12 bg-white/[0.03] px-3 py-2 text-xs font-medium text-zinc-300 transition hover:bg-white/10 hover:text-white"
                    >
                      <Download className="h-3.5 w-3.5" />
                      <span>Save</span>
                    </button>
                  </div>
                </div>
              </article>
            ))}
          </section>
        )}
      </main>

      {/* Footer */}
      <footer className="mt-16 border-t border-white/10 bg-black/30">
        <div className="mx-auto flex max-w-7xl flex-wrap items-center justify-between gap-4 px-5 py-6 text-xs text-zinc-500">
          <div className="flex items-center gap-2">
            <Sparkles className="h-3.5 w-3.5 text-[#2BE4EA]" />
            <span>meniq Hub · Real Photography &amp; Obsidian Liquid Glass Desktop Suite</span>
          </div>
          <div>
            Space imagery via{' '}
            <a
              href="https://images.nasa.gov/"
              target="_blank"
              rel="noreferrer"
              className="text-zinc-400 underline decoration-white/20 underline-offset-4 hover:text-white"
            >
              NASA/JPL/ESA Public Domain
            </a>{' '}
            &middot; Landmarks &amp; Sports via Wikimedia Commons CC0/CC-BY-SA.
          </div>
        </div>
      </footer>

      {/* Live Desktop Simulator Modal */}
      <AnimatePresence>
        {simulatedItem && <DesktopSimulator item={simulatedItem} onClose={() => setSimulatedItem(null)} />}
      </AnimatePresence>
    </div>
  );
};

export default App;
