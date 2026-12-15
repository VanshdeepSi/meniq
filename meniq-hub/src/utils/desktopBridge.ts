import { DesktopTemplateSpec } from '../types';

export interface MeniqPingResult {
  connected: boolean;
  pcName?: string;
  port: number;
}

const DEFAULT_PORT = 47821;

export async function pingMeniqDesktop(port = DEFAULT_PORT): Promise<MeniqPingResult> {
  const ctrl = new AbortController();
  const tid = window.setTimeout(() => ctrl.abort(), 950);
  try {
    const res = await fetch(`http://127.0.0.1:${port}/api/ping`, {
      method: 'GET',
      signal: ctrl.signal,
    });
    if (!res.ok) return { connected: false, port };
    const data = await res.json();
    if (data && data.ok) {
      return { connected: true, pcName: data.pcName || 'Windows PC', port };
    }
    return { connected: false, port };
  } catch {
    return { connected: false, port };
  } finally {
    window.clearTimeout(tid);
  }
}

export async function applyTemplateToDesktop(
  spec: DesktopTemplateSpec,
  templateUrlPath?: string,
  port = DEFAULT_PORT,
): Promise<'http' | 'protocol'> {
  const origin = window.location.origin;
  const wpPath = spec.Wallpaper?.CustomWallpaperPath || '';
  const absWp = wpPath.startsWith('/') ? `${origin}${wpPath}` : wpPath;
  const lvPath = spec.Wallpaper?.LiveVideoUrl || '';
  const absLv = lvPath.startsWith('/') ? `${origin}${lvPath}` : lvPath;
  const resolvedSpec: DesktopTemplateSpec = {
    ...spec,
    Wallpaper: {
      ...spec.Wallpaper,
      CustomWallpaperPath: absWp,
      LiveVideoUrl: absLv,
    },
  };

  try {
    const ctrl = new AbortController();
    const tid = window.setTimeout(() => ctrl.abort(), 14000);
    const res = await fetch(`http://127.0.0.1:${port}/api/templates/apply`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ id: spec.Id, template: resolvedSpec }),
      signal: ctrl.signal,
    });
    window.clearTimeout(tid);
    if (res.ok) return 'http';
  } catch {}

  const absTemplateUrl = templateUrlPath ? `${origin}${templateUrlPath}` : '';
  const uri = absTemplateUrl
    ? `meniq://install-template?id=${encodeURIComponent(spec.Id)}&url=${encodeURIComponent(absTemplateUrl)}`
    : `meniq://install-template?id=${encodeURIComponent(spec.Id)}`;
  window.location.href = uri;
  return 'protocol';
}
