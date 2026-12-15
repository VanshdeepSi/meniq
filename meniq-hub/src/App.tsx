import React, { useEffect, useMemo, useState } from 'react';
import { AnimatePresence, motion } from 'framer-motion';
import { ArrowRight, Check, Cloud, Download, Eye, Heart, Search, Sparkles, Zap } from 'lucide-react';
import { HUB_TEMPLATES } from './data/templates';
import { fetchLiveTemplates, incrementTemplateStat, isSupabaseConfigured } from './lib/supabase';
import { HubCategory, HubTemplateItem, downloadMeniqTemplate } from './types';
import { DesktopSimulator } from './components/DesktopSimulator';
import { LiveWallpaperCanvas } from './components/LiveWallpaperCanvas';
import { TemplateBuilder } from './components/TemplateBuilder';
import { InstallGuide } from './components/InstallGuide';
import { MeniqPingResult, applyTemplateToDesktop, pingMeniqDesktop } from './utils/desktopBridge';

const TABS: HubCategory[] = [
  'All',
  'Live Wallpapers',
  'Football',
  'Cinema & Heroes',
  'Sports & Speed',
  'Cosmos',
  'Heritage',
  'Anime & Cyber',
  'Landscapes',
  'Gaming & Minimal',
  'Template Builder',
  'How to Install',
];

const SPOTLIGHT_IDS = [
  'live-obsidian-meniscus',
  'live-gargantua-horizon',
  'messi-goat-10',
  'spiderman-neon-rain',
  'interstellar-beyond',
  'porsche-gt3rs-carbon',
];

function renderUniqueCardComposition(item: HubTemplateItem) {
  const mainW = item.spec.Widgets[0];
  const secW = item.spec.Widgets[1];
  const clockX = mainW ? `${Math.min(72, Math.max(4, Math.round(mainW.NormX * 100)))}%` : '6%';
  const clockY = mainW ? `${Math.min(62, Math.max(8, Math.round(mainW.NormY * 100)))}%` : '10%';
  const arch = (mainW?.Archetype || '').toLowerCase();
  const isLight = item.surfaceMode === 'light';
  const effAccent = mainW?.AccentHex || item.accentHex;
  const effFont = mainW?.FontFamily || item.fontFamily;
  const labelText = (mainW?.Label || item.category).toUpperCase();

  return (
    <>
      <div
        style={{
          left: clockX,
          top: clockY,
          fontFamily: effFont,
          color: isLight ? '#0f172a' : '#ffffff',
        }}
        className={`pointer-events-none absolute leading-none ${
          isLight
            ? 'rounded-lg bg-white/78 px-2 py-1 backdrop-blur-md'
            : 'drop-shadow-[0_2px_12px_rgba(0,0,0,0.92)]'
        }`}
      >
        {arch === 'vertical-stacked-neon' ? (
          <div className="border-l-2 pl-1.5" style={{ borderColor: effAccent }}>
            <div className="text-base font-black leading-[0.88]">22</div>
            <div className="text-base font-black leading-[0.88]" style={{ color: effAccent }}>
              42
            </div>
            <div className="mt-0.5 text-[6.5px] font-bold uppercase tracking-[0.16em]" style={{ color: effAccent }}>
              {labelText}
            </div>
          </div>
        ) : arch === 'orbital-ring-minimal' ? (
          <div className="flex items-center gap-1.5">
            <div className="h-5 w-5 rounded-full border-2" style={{ borderColor: effAccent }} />
            <div>
              <div className="text-[6.5px] font-semibold uppercase tracking-[0.2em]" style={{ color: effAccent }}>
                {labelText}
              </div>
              <div className="text-base font-light">22:42</div>
            </div>
          </div>
        ) : arch === 'pitwall-telemetry-hud' ? (
          <div className="border-t-2 pt-0.5 font-mono" style={{ borderColor: effAccent }}>
            <div className="text-[6.5px] uppercase tracking-[0.18em]" style={{ color: effAccent }}>
              {labelText}
            </div>
            <div className="text-sm font-bold">22:42:08</div>
          </div>
        ) : arch === 'minimal-bar-clock' ? (
          <div className="rounded-full border border-white/15 bg-black/55 px-2 py-0.5 text-[9px] font-semibold backdrop-blur-md">
            22:42 · {labelText}
          </div>
        ) : (
          <div className={arch.includes('condensed') || arch === 'broadcast-scoreboard' ? 'border-l-2 pl-1.5' : ''} style={{ borderColor: effAccent }}>
            <div
              className={
                arch === 'giant-hero-serif'
                  ? 'text-xl font-semibold italic'
                  : arch === 'split-poster-condensed'
                  ? 'text-xl font-extrabold tracking-tight'
                  : 'text-base font-bold tracking-tight'
              }
            >
              22:42
            </div>
            <div
              className="mt-0.5 text-[7px] font-semibold uppercase tracking-[0.18em]"
              style={{ color: isLight ? '#1e40af' : effAccent }}
            >
              {labelText}
            </div>
          </div>
        )}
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
              : 'border-white/15 bg-black/58 text-zinc-200'
          }`}
        >
          {secW.Archetype === 'astronomy-moon'
            ? 'Lunar · 78%'
            : secW.Archetype === 'matchday-badge'
            ? secW.Label || 'Live · 14°C'
            : secW.Type === 9
            ? 'CPU 14% · RAM 41%'
            : secW.Type === 21
            ? 'Vinyl · M83'
            : secW.Type === 3
            ? 'Clear 14°C'
            : 'Telemetry'}
        </div>
      )}

      {/* Clean borderless mini lyrics silhouette */}
      {item.spec.Lyrics?.FloatingEnabled && (
        <div
          style={{
            left: `${Math.round(item.spec.Lyrics.NormX * 100)}%`,
            width: `${Math.round(item.spec.Lyrics.NormW * 100)}%`,
          }}
          className="pointer-events-none absolute bottom-3 truncate text-center text-[8px] font-medium text-white/90 drop-shadow-[0_1px_6px_rgba(0,0,0,0.95)]"
        >
          Light bends along the obsidian glass
        </div>
      )}
    </>
  );
}

export const App: React.FC = () => {
  const [activeTab, setActiveTab] = useState<HubCategory>(() => {
    const t = typeof window !== 'undefined' ? new URLSearchParams(window.location.search).get('tab') : null;
    return t && (TABS as string[]).includes(t) ? (t as HubCategory) : 'All';
  });
  const [query, setQuery] = useState('');
  const [sortBy, setSortBy] = useState<'featured' | 'applies' | 'newest'>('featured');
  const [templates, setTemplates] = useState<HubTemplateItem[]>(HUB_TEMPLATES);
  const [loadingCloud, setLoadingCloud] = useState<boolean>(isSupabaseConfigured());
  const [catalogSource, setCatalogSource] = useState<'supabase' | 'catalog'>('catalog');
  const [likedIds, setLikedIds] = useState<Record<string, boolean>>({});
  const [simulatedItem, setSimulatedItem] = useState<HubTemplateItem | null>(null);
  const [appliedId, setAppliedId] = useState<string | null>(null);
  const [hoveredCardId, setHoveredCardId] = useState<string | null>(null);
  const [desktopConn, setDesktopConn] = useState<MeniqPingResult>({ connected: false, port: 47821 });
  const [heroIdx, setHeroIdx] = useState(0);

  const loadCatalog = async () => {
    const res = await fetchLiveTemplates();
    setTemplates(res.items);
    setCatalogSource(res.source);
    setLoadingCloud(false);
  };

  useEffect(() => {
    void loadCatalog();
  }, []);

  const spotlights = useMemo(
    () => SPOTLIGHT_IDS.map((id) => templates.find((t) => t.id === id)).filter((x): x is HubTemplateItem => !!x),
    [templates],
  );

  useEffect(() => {
    let alive = true;
    const poll = async () => {
      const res = await pingMeniqDesktop();
      if (alive) setDesktopConn(res);
    };
    void poll();
    const pid = window.setInterval(poll, 7000);
    return () => {
      alive = false;
      window.clearInterval(pid);
    };
  }, []);

  useEffect(() => {
    if (spotlights.length <= 1) return;
    const tid = window.setInterval(() => {
      setHeroIdx((i) => (i + 1) % spotlights.length);
    }, 6500);
    return () => window.clearInterval(tid);
  }, [spotlights.length]);

  const filteredTemplates = useMemo(() => {
    const q = query.trim().toLowerCase();
    const list = templates.filter((item) => {
      if (activeTab !== 'All' && activeTab !== 'Template Builder' && activeTab !== 'How to Install') {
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
    if (sortBy === 'applies') {
      return [...list].sort((a, b) => (b.applies_count || 0) - (a.applies_count || 0));
    }
    if (sortBy === 'newest') {
      return [...list].sort((a, b) => (b.created_at || '').localeCompare(a.created_at || ''));
    }
    return [...list].sort((a, b) => Number(Boolean(b.featured)) - Number(Boolean(a.featured)));
  }, [activeTab, query, sortBy, templates]);

  const bumpStat = (id: string, field: 'applies_count' | 'likes_count') => {
    setTemplates((prev) =>
      prev.map((t) => (t.id === id ? { ...t, [field]: (t[field] || 0) + 1 } : t)),
    );
    void incrementTemplateStat(id, field);
  };

  const handleDirectApply = async (item: HubTemplateItem, e: React.MouseEvent) => {
    e.stopPropagation();
    await applyTemplateToDesktop(item.spec, item.templateUrl);
    bumpStat(item.id, 'applies_count');
    setAppliedId(item.id);
    setTimeout(() => setAppliedId(null), 2400);
  };

  const handleLike = (item: HubTemplateItem, e: React.MouseEvent) => {
    e.stopPropagation();
    if (likedIds[item.id]) return;
    setLikedIds((prev) => ({ ...prev, [item.id]: true }));
    bumpStat(item.id, 'likes_count');
  };

  const handleDownload = (item: HubTemplateItem, e: React.MouseEvent) => {
    e.stopPropagation();
    downloadMeniqTemplate(item.spec, item.id);
  };

  const heroItem = spotlights[heroIdx] || templates[0] || HUB_TEMPLATES[0];

  return (
    <div className="min-h-screen bg-[#06070A] text-[#F5F7FA]">
      {/* Sticky Obsidian Glass Navigation */}
      <header className="sticky top-0 z-40 border-b border-white/10 bg-[#06070A]/84 backdrop-blur-2xl">
        <div className="mx-auto flex max-w-7xl items-center justify-between gap-4 px-5 py-3">
          <div className="flex items-center gap-3">
            <img src="/meniq-icon.png" alt="meniq" className="h-8 w-8 rounded-xl border border-white/15 object-cover" />
            <div>
              <div className="flex items-center gap-2">
                <span className="text-sm font-semibold tracking-tight text-white">meniq Hub</span>
                <span className="text-[11px] font-medium text-[#2BE4EA]">4K Studio</span>
              </div>
              <p className="text-[11px] text-zinc-400">Real 3840×2160 Photography &amp; Bespoke Desktop Compositions</p>
            </div>
          </div>

          <div className="flex items-center gap-2.5">
            <div
              className={`hidden items-center gap-2 rounded-full border px-3 py-1 text-[11px] font-medium md:inline-flex ${
                desktopConn.connected
                  ? 'border-emerald-400/30 bg-emerald-500/12 text-emerald-300'
                  : 'border-white/10 bg-white/[0.03] text-zinc-400'
              }`}
            >
              <span
                className={`h-1.5 w-1.5 rounded-full ${
                  desktopConn.connected ? 'bg-emerald-400 shadow-[0_0_8px_#34d399]' : 'bg-zinc-500'
                }`}
              />
              <span>{desktopConn.connected ? `meniq Connected · ${desktopConn.pcName}` : 'Local Desktop Standby'}</span>
            </div>

            <div className="relative hidden sm:block">
              <Search className="pointer-events-none absolute left-3 top-1/2 h-3.5 w-3.5 -translate-y-1/2 text-zinc-500" />
              <input
                type="search"
                value={query}
                onChange={(e) => setQuery(e.target.value)}
                placeholder="Messi, Barca, Saturn, Taj..."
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

      <main className="mx-auto max-w-7xl px-5 py-8">
        {/* Featured 4K Spotlight Hero */}
        {heroItem && activeTab !== 'Template Builder' && activeTab !== 'How to Install' && (
          <section className="mb-9 overflow-hidden rounded-3xl border border-white/12 bg-[#090B10] shadow-[0_24px_80px_rgba(0,0,0,0.65)]">
            <div className="grid items-stretch lg:grid-cols-12">
              <div className="flex flex-col justify-between p-6 sm:p-8 lg:col-span-5">
                <div>
                  <div className="mb-3 flex items-center gap-2 text-[11px] font-semibold uppercase tracking-[0.2em] text-[#2BE4EA]">
                    <span>Featured 4K Setup</span>
                    <span className="text-zinc-600">/</span>
                    <span className="text-zinc-300">{heroItem.category}</span>
                  </div>
                  <h1 className="text-2xl font-semibold tracking-tight text-white sm:text-3xl lg:text-4xl">
                    {heroItem.name}
                  </h1>
                  <p className="mt-3 text-sm leading-relaxed text-zinc-400">{heroItem.tagline}</p>
                </div>

                <div className="mt-6 space-y-4">
                  <div className="flex flex-wrap items-center gap-2.5">
                    <button
                      type="button"
                      onClick={(e) => handleDirectApply(heroItem, e)}
                      className="flex items-center gap-2 rounded-xl bg-[#2BE4EA] px-4 py-2.5 text-xs font-semibold text-[#06070A] shadow-[0_0_24px_rgba(43,228,234,0.3)] transition hover:brightness-110"
                    >
                      {appliedId === heroItem.id ? <Check className="h-3.5 w-3.5" /> : <Zap className="h-3.5 w-3.5" />}
                      <span>{appliedId === heroItem.id ? 'Sent to meniq' : 'Apply Directly'}</span>
                    </button>
                    <button
                      type="button"
                      onClick={() => setSimulatedItem(heroItem)}
                      className="flex items-center gap-1.5 rounded-xl border border-white/14 bg-white/[0.05] px-4 py-2.5 text-xs font-medium text-white transition hover:bg-white/10"
                    >
                      <span>Interactive Simulator</span>
                      <ArrowRight className="h-3.5 w-3.5" />
                    </button>
                  </div>

                  {/* Subtle spotlight dots */}
                  <div className="flex items-center gap-2">
                    {spotlights.map((s, idx) => (
                      <button
                        key={s.id}
                        type="button"
                        onClick={() => setHeroIdx(idx)}
                        aria-label={`Spotlight ${s.name}`}
                        className={`h-1.5 rounded-full transition-all ${
                          idx === heroIdx ? 'w-7 bg-[#2BE4EA]' : 'w-2 bg-white/20 hover:bg-white/40'
                        }`}
                      />
                    ))}
                  </div>
                </div>
              </div>

              <div
                onClick={() => setSimulatedItem(heroItem)}
                className="relative aspect-video cursor-pointer overflow-hidden border-t border-white/10 bg-black lg:col-span-7 lg:aspect-auto lg:min-h-[300px] lg:border-l lg:border-t-0"
              >
                {heroItem.wallpaperType === 'shader' && heroItem.shaderId ? (
                  <LiveWallpaperCanvas
                    shaderId={heroItem.shaderId}
                    speed={heroItem.shaderUniforms?.Speed ?? 1.0}
                    accentA={heroItem.shaderUniforms?.AccentA ?? heroItem.accentHex}
                    accentB={heroItem.shaderUniforms?.AccentB ?? heroItem.secondaryHex ?? '#818CF8'}
                    intensity={heroItem.shaderUniforms?.Intensity ?? 1.0}
                    mouseReactive={heroItem.shaderUniforms?.MouseReactive ?? true}
                    audioReactive={heroItem.shaderUniforms?.AudioReactive ?? true}
                    paused={Boolean(simulatedItem)}
                    posterUrl={heroItem.wallpaperPreview}
                    className="h-full w-full"
                  />
                ) : (
                  <img
                    src={heroItem.wallpaperPreview}
                    alt={heroItem.name}
                    className="h-full w-full object-cover transition duration-700 hover:scale-[1.02]"
                  />
                )}
                <div className="pointer-events-none absolute inset-0 bg-gradient-to-r from-[#090B10]/50 via-transparent to-black/20" />
                {renderUniqueCardComposition(heroItem)}
                <span className="pointer-events-none absolute right-3 top-3 rounded-lg border border-white/15 bg-black/65 px-2.5 py-1 text-[10px] font-semibold tracking-wide text-white backdrop-blur-md">
                  {heroItem.wallpaperType && heroItem.wallpaperType !== 'static' ? 'LIVE · 60FPS SHADER' : '3840 × 2160 UHD'}
                </span>
              </div>
            </div>
          </section>
        )}

        {/* Spring Category Navigation Bar + Sort / Cloud Status */}
        <div className="mb-8 space-y-3">
          <nav
            aria-label="Template Categories"
            className="flex flex-wrap items-center gap-1 rounded-2xl border border-white/10 bg-white/[0.025] p-1.5 backdrop-blur-xl"
          >
            {TABS.map((tab) => {
              const active = activeTab === tab;
              return (
                <button
                  key={tab}
                  type="button"
                  onClick={() => setActiveTab(tab)}
                  className={`relative whitespace-nowrap rounded-xl px-3.5 py-2 text-xs font-medium transition-colors ${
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
                  <span className="relative z-10 inline-flex items-center gap-1.5">
                    {tab === 'Live Wallpapers' && (
                      <span className="relative flex h-2 w-2">
                        <span className="absolute inline-flex h-full w-full animate-ping rounded-full bg-cyan-400 opacity-75" />
                        <span className={`relative inline-flex h-2 w-2 rounded-full ${active ? 'bg-[#06070A]' : 'bg-[#2BE4EA]'}`} />
                      </span>
                    )}
                    {tab}
                  </span>
                </button>
              );
            })}
          </nav>

          {activeTab !== 'Template Builder' && activeTab !== 'How to Install' && (
            <div className="flex flex-wrap items-center justify-between gap-2 text-[11px] text-zinc-400">
              <span>
                Showing <strong className="text-zinc-200">{filteredTemplates.length}</strong> curated 4K setups
              </span>
              <div className="flex items-center gap-2">
                <div className="inline-flex items-center gap-1 rounded-xl border border-white/10 bg-white/[0.03] p-1">
                  {(['featured', 'applies', 'newest'] as const).map((s) => (
                    <button
                      key={s}
                      type="button"
                      onClick={() => setSortBy(s)}
                      className={`rounded-lg px-2.5 py-1 capitalize transition ${
                        sortBy === s ? 'bg-white/14 font-semibold text-white' : 'text-zinc-400 hover:text-white'
                      }`}
                    >
                      {s === 'applies' ? 'Most Applied' : s}
                    </button>
                  ))}
                </div>
                <span
                  title={catalogSource === 'supabase' ? 'Synced live from Supabase Cloud' : 'Serving bundled UHD 4K catalog'}
                  className="inline-flex items-center gap-1.5 rounded-xl border border-white/10 bg-white/[0.02] px-2.5 py-1.5"
                >
                  <Cloud className={`h-3 w-3 ${catalogSource === 'supabase' ? 'text-[#2BE4EA]' : 'text-zinc-500'}`} />
                  <span>{catalogSource === 'supabase' ? 'Supabase CDN' : `${templates.length} UHD 4K`}</span>
                </span>
              </div>
            </div>
          )}
        </div>

        {/* Active View */}
        {activeTab === 'Template Builder' ? (
          <TemplateBuilder onPublished={() => void loadCatalog()} />
        ) : activeTab === 'How to Install' ? (
          <InstallGuide />
        ) : loadingCloud ? (
          <section className="grid gap-6 sm:grid-cols-2 lg:grid-cols-3">
            {Array.from({ length: 6 }).map((_, idx) => (
              <div key={idx} className="overflow-hidden rounded-2xl border border-white/10 bg-[#0A0C12]">
                <div className="aspect-video w-full animate-pulse bg-white/[0.04]" />
                <div className="space-y-3 p-5">
                  <div className="h-4 w-2/3 animate-pulse rounded bg-white/[0.06]" />
                  <div className="h-3 w-full animate-pulse rounded bg-white/[0.04]" />
                  <div className="h-8 w-full animate-pulse rounded-xl bg-white/[0.05]" />
                </div>
              </div>
            ))}
          </section>
        ) : (
          <section className="grid gap-6 sm:grid-cols-2 lg:grid-cols-3">
            {filteredTemplates.map((item) => (
              <article
                key={item.id}
                onClick={() => setSimulatedItem(item)}
                onMouseEnter={() => setHoveredCardId(item.id)}
                onMouseLeave={() => setHoveredCardId((cur) => (cur === item.id ? null : cur))}
                className="group flex cursor-pointer flex-col overflow-hidden rounded-2xl border border-white/10 bg-[#0A0C12] transition hover:border-white/25 hover:shadow-[0_20px_50px_rgba(0,0,0,0.65)]"
              >
                {/* Edge-to-edge 16:9 Preview with Bespoke Composition (Live Shader animates on hover for 0 idle GPU) */}
                <div className="relative aspect-video w-full overflow-hidden border-b border-white/10 bg-black">
                  <img
                    src={item.wallpaperPreview}
                    alt={item.name}
                    className="h-full w-full object-cover transition duration-500 group-hover:scale-[1.03]"
                    loading="lazy"
                  />
                  {hoveredCardId === item.id && item.wallpaperType === 'shader' && item.shaderId && !simulatedItem && (
                    <LiveWallpaperCanvas
                      shaderId={item.shaderId}
                      speed={item.shaderUniforms?.Speed ?? 1.0}
                      accentA={item.shaderUniforms?.AccentA ?? item.accentHex}
                      accentB={item.shaderUniforms?.AccentB ?? item.secondaryHex ?? '#818CF8'}
                      intensity={item.shaderUniforms?.Intensity ?? 1.0}
                      mouseReactive={item.shaderUniforms?.MouseReactive ?? true}
                      audioReactive={item.shaderUniforms?.AudioReactive ?? true}
                      posterUrl={item.wallpaperPreview}
                      className="pointer-events-none absolute inset-0 h-full w-full"
                    />
                  )}
                  <div className="pointer-events-none absolute inset-0 bg-gradient-to-t from-[#0A0C12]/65 via-transparent to-black/15" />

                  <div className="pointer-events-none absolute left-1/2 top-2 flex -translate-x-1/2 items-center gap-1.5 rounded-full border border-white/15 bg-black/72 px-2.5 py-0.5 backdrop-blur-md">
                    <span className="h-1.5 w-1.5 rounded-full" style={{ backgroundColor: item.accentHex }} />
                    <span className="text-[9px] font-medium text-zinc-200">{item.badgeText}</span>
                  </div>

                  {renderUniqueCardComposition(item)}

                  <span className="pointer-events-none absolute right-2.5 top-2 rounded-md border border-white/12 bg-black/65 px-1.5 py-0.5 text-[9px] font-semibold text-zinc-200 backdrop-blur-md group-hover:opacity-0 transition">
                    {item.wallpaperType && item.wallpaperType !== 'static' ? 'LIVE · 60FPS' : '4K UHD'}
                  </span>
                  <span className="pointer-events-none absolute right-2.5 top-2 inline-flex items-center gap-1 rounded-lg border border-white/15 bg-black/72 px-2 py-0.5 text-[9px] font-medium text-zinc-100 opacity-0 backdrop-blur-md transition group-hover:opacity-100">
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
                      {appliedId === item.id ? <Check className="h-3.5 w-3.5" /> : <Zap className="h-3.5 w-3.5" />}
                      <span>{appliedId === item.id ? 'Applied!' : 'Apply'}</span>
                    </button>
                    <button
                      type="button"
                      onClick={(e) => handleLike(item, e)}
                      title="Upvote template"
                      className={`flex items-center justify-center gap-1 rounded-xl border px-2.5 py-2 text-xs font-medium transition ${
                        likedIds[item.id]
                          ? 'border-rose-400/40 bg-rose-500/15 text-rose-300'
                          : 'border-white/12 bg-white/[0.03] text-zinc-300 hover:bg-white/10 hover:text-white'
                      }`}
                    >
                      <Heart className={`h-3.5 w-3.5 ${likedIds[item.id] ? 'fill-rose-400 text-rose-400' : ''}`} />
                      <span>{item.likes_count || 0}</span>
                    </button>
                    <button
                      type="button"
                      onClick={(e) => handleDownload(item, e)}
                      title="Download .meniqtemplate"
                      className="flex items-center justify-center gap-1.5 rounded-xl border border-white/12 bg-white/[0.03] px-2.5 py-2 text-xs font-medium text-zinc-300 transition hover:bg-white/10 hover:text-white"
                    >
                      <Download className="h-3.5 w-3.5" />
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
            <span>meniq Hub · 3840×2160 UHD Wallpapers &amp; Obsidian Liquid Glass Desktop Suite</span>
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
            &middot; Sports &amp; Landmarks curated in 4K UHD.
          </div>
        </div>
      </footer>

      {/* Proportional Live Desktop Simulator Modal */}
      <AnimatePresence>
        {simulatedItem && (
          <DesktopSimulator
            item={simulatedItem}
            onClose={() => setSimulatedItem(null)}
            onApplied={(id) => bumpStat(id, 'applies_count')}
          />
        )}
      </AnimatePresence>
    </div>
  );
};

export default App;
