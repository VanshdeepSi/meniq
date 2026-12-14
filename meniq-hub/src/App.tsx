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
  'Astronomy',
  'Sports & Editorial',
  'Minimal & Glass',
  'Music & Shaders',
  'Template Builder',
  'How to Install',
];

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
        item.shaderHint.toLowerCase().includes(q)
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
      {/* Top Navigation & Obsidian Glass Header */}
      <header className="sticky top-0 z-40 border-b border-white/10 bg-[#06070A]/80 backdrop-blur-2xl">
        <div className="mx-auto flex max-w-7xl items-center justify-between gap-4 px-5 py-3.5">
          <div className="flex items-center gap-3">
            <img src="/meniq-icon.png" alt="meniq" className="h-8 w-8 rounded-xl border border-white/15 object-cover" />
            <div>
              <div className="flex items-center gap-2">
                <span className="text-sm font-semibold tracking-tight text-white">meniq Hub</span>
                <span className="text-[11px] font-medium text-[#2BE4EA]">v1.0</span>
              </div>
              <p className="text-[11px] text-zinc-400">Curated Windows Desktop Templates &amp; Glass Presets</p>
            </div>
          </div>

          <div className="flex items-center gap-3">
            <div className="relative hidden sm:block">
              <Search className="pointer-events-none absolute left-3 top-1/2 h-3.5 w-3.5 -translate-y-1/2 text-zinc-500" />
              <input
                type="search"
                value={query}
                onChange={(e) => setQuery(e.target.value)}
                placeholder="Search templates or shaders..."
                className="w-56 rounded-xl border border-white/10 bg-white/[0.04] py-1.5 pl-8 pr-3 text-xs text-white placeholder-zinc-500 outline-none transition focus:w-64 focus:border-[#2BE4EA]/60"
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

      {/* Main Content */}
      <main className="mx-auto max-w-7xl px-5 py-10">
        {/* Hero */}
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
                Desktop Composition Studio
              </span>
            </motion.div>
            <h1 className="text-3xl font-semibold tracking-tight text-white sm:text-4xl lg:text-[42px] lg:leading-[1.12]">
              Complete Windows workspaces built with refraction, typography, and real imagery.
            </h1>
            <p className="mt-3 text-sm leading-relaxed text-zinc-400">
              Preview any Astronomy, Matchday, or Obsidian shader setup interactively in your browser, customize widget coordinates in the Builder, or apply straight into meniq in one click.
            </p>
          </div>

          <div className="flex items-center gap-6 border-l border-white/10 pl-6 text-xs text-zinc-400">
            <div>
              <div className="text-xl font-semibold text-white">9</div>
              <div>Curated Packs</div>
            </div>
            <div>
              <div className="text-xl font-semibold text-white">0.0–1.0</div>
              <div>Scaled Layouts</div>
            </div>
            <div>
              <div className="text-xl font-semibold text-[#2BE4EA]">meniq://</div>
              <div>Direct Install</div>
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
                className="group flex cursor-pointer flex-col overflow-hidden rounded-2xl border border-white/10 bg-[#0A0C12] transition hover:border-white/25 hover:shadow-[0_20px_50px_rgba(0,0,0,0.6)]"
              >
                {/* Preview Canvas */}
                <div className="relative aspect-[16/10] w-full overflow-hidden border-b border-white/10 bg-black">
                  <img
                    src={item.wallpaperPreview}
                    alt={item.name}
                    className="h-full w-full object-cover transition duration-500 group-hover:scale-[1.03]"
                    loading="lazy"
                  />
                  <div className="pointer-events-none absolute inset-0 bg-gradient-to-t from-[#0A0C12]/70 via-transparent to-black/15" />

                  {/* Mini Notch Indicator */}
                  <div className="absolute left-1/2 top-2.5 flex -translate-x-1/2 items-center gap-2 rounded-full border border-white/15 bg-black/75 px-3 py-1 backdrop-blur-md">
                    <span
                      className="h-1.5 w-1.5 rounded-full"
                      style={{ backgroundColor: item.accentHex }}
                    />
                    <span className="text-[10px] font-medium text-zinc-200">{item.shaderHint}</span>
                  </div>

                  {/* Mini Widget Silhouettes */}
                  <div className="absolute bottom-3 left-3 right-3 flex items-end justify-between">
                    <div className="rounded-lg border border-white/15 bg-black/55 px-2.5 py-1 backdrop-blur-md">
                      <div className="text-xs font-semibold text-white">10:42</div>
                      <div className="text-[9px] text-zinc-400">{item.spec.Widgets.length} widgets</div>
                    </div>
                    <span className="inline-flex items-center gap-1 rounded-lg border border-white/15 bg-black/60 px-2.5 py-1 text-[10px] font-medium text-zinc-200 opacity-0 backdrop-blur-md transition group-hover:opacity-100">
                      <Eye className="h-3 w-3 text-[#2BE4EA]" />
                      Simulate
                    </span>
                  </div>
                </div>

                {/* Details */}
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
                      {appliedId === item.id ? 'Sent to meniq' : 'Apply in meniq'}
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

      {/* Footer with Clean NASA/ESA Credits */}
      <footer className="mt-16 border-t border-white/10 bg-black/30">
        <div className="mx-auto flex max-w-7xl flex-wrap items-center justify-between gap-4 px-5 py-6 text-xs text-zinc-500">
          <div className="flex items-center gap-2">
            <Sparkles className="h-3.5 w-3.5 text-[#2BE4EA]" />
            <span>meniq Hub · Obsidian Liquid Glass Desktop Suite</span>
          </div>
          <div>
            Astronomy pack inspired by &amp; credited to{' '}
            <a
              href="https://science.nasa.gov/mission/webb/"
              target="_blank"
              rel="noreferrer"
              className="text-zinc-400 underline decoration-white/20 underline-offset-4 hover:text-white"
            >
              NASA, ESA, CSA, STScI (JWST Public Domain / CC BY 4.0)
            </a>
            .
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
