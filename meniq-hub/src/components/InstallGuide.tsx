import React from 'react';
import { ArrowDownToLine, FolderOpen, Terminal, Zap } from 'lucide-react';

export const InstallGuide: React.FC = () => {
  return (
    <div className="mx-auto max-w-4xl space-y-6">
      <div className="rounded-2xl border border-white/10 bg-white/[0.03] p-6 backdrop-blur-xl">
        <h2 className="text-xl font-semibold tracking-tight text-white">Installing Templates in meniq</h2>
        <p className="mt-1.5 text-sm text-zinc-400">
          Every template in meniq Hub uses the lightweight <code className="rounded bg-white/10 px-1.5 py-0.5 text-xs text-[#2BE4EA]">.meniqtemplate</code> JSON format with resolution-independent normalized coordinates (1080p, 1440p, and 4K).
        </p>

        <div className="mt-6 grid gap-4 md:grid-cols-3">
          <div className="rounded-xl border border-white/10 bg-black/30 p-4">
            <div className="flex items-center gap-2 text-sm font-medium text-white">
              <Zap className="h-4 w-4 text-[#2BE4EA]" />
              <span>1-Click URI Apply</span>
            </div>
            <p className="mt-2 text-xs leading-relaxed text-zinc-400">
              Click <strong className="text-zinc-200">Apply Directly in meniq</strong> on any preset card. Windows routes the <code className="text-zinc-300">meniq://</code> link directly to your running app, downloads the wallpaper safely inside Downloads, and switches layout immediately.
            </p>
          </div>

          <div className="rounded-xl border border-white/10 bg-black/30 p-4">
            <div className="flex items-center gap-2 text-sm font-medium text-white">
              <ArrowDownToLine className="h-4 w-4 text-[#2BE4EA]" />
              <span>Manual .meniqtemplate File</span>
            </div>
            <p className="mt-2 text-xs leading-relaxed text-zinc-400">
              Download any <code className="text-zinc-300">.meniqtemplate</code> file, open <strong className="text-zinc-200">Settings -&gt; Desktop Templates -&gt; Import Template</strong>, and select the file. You can revert anytime with <strong className="text-zinc-200">Undo Previous Layout</strong>.
            </p>
          </div>

          <div className="rounded-xl border border-white/10 bg-black/30 p-4">
            <div className="flex items-center gap-2 text-sm font-medium text-white">
              <FolderOpen className="h-4 w-4 text-[#2BE4EA]" />
              <span>Safe Unprotected Folders</span>
            </div>
            <p className="mt-2 text-xs leading-relaxed text-zinc-400">
              Templates and wallpapers save to <code className="text-zinc-300">%USERPROFILE%\Downloads\meniq\Templates</code> (or your custom folder in Settings) so Windows Controlled Folder Access never triggers prompts.
            </p>
          </div>
        </div>
      </div>

      <div className="rounded-2xl border border-white/10 bg-white/[0.03] p-6 backdrop-blur-xl">
        <div className="flex items-center gap-2 text-sm font-semibold text-white">
          <Terminal className="h-4 w-4 text-[#2BE4EA]" />
          <span>Hosting Your Own Public meniq Hub (Vercel / GitHub Pages)</span>
        </div>
        <p className="mt-1.5 text-xs text-zinc-400">
          This entire site is a static React + Vite bundle inside <code className="text-zinc-300">meniq-hub/</code>. Deploy it anywhere or run it locally:
        </p>
        <pre className="mt-3 overflow-x-auto rounded-xl border border-white/10 bg-[#050608] p-4 text-xs leading-relaxed text-zinc-300">
{`cd meniq-hub
npm install
npm run dev      # local preview at http://localhost:5173
npm run build    # static production bundle in dist/`}
        </pre>
      </div>
    </div>
  );
};
