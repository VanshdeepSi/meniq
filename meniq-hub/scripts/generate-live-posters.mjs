import { execFileSync, spawn } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const HUB_DIR = path.resolve(__dirname, '..');
const POSTERS_DIR = path.join(HUB_DIR, 'public', 'wallpapers', 'posters');
const TMP_DIR = path.join(HUB_DIR, '.tmp_posters');

fs.mkdirSync(POSTERS_DIR, { recursive: true });
fs.mkdirSync(TMP_DIR, { recursive: true });

// Import shared GLSL shader definitions directly via regex/eval-safe bundle from src/shaders/liveShaders.ts
const tsSrc = fs.readFileSync(path.join(HUB_DIR, 'src', 'shaders', 'liveShaders.ts'), 'utf8');
const jsClean = tsSrc
  .replace(/export interface LiveShaderPreset\s*\{[\s\S]*?\}\s*/m, '')
  .replace(/export const LIVE_SHADER_PRESETS:\s*LiveShaderPreset\[\]\s*=/, 'const LIVE_SHADER_PRESETS =')
  .replace(/export const LIVE_VERTEX_SHADER\s*=/, 'const LIVE_VERTEX_SHADER =')
  .replace(/export function buildWebGl2FragmentShader\(shaderId: string\): string \{/, 'function buildWebGl2FragmentShader(shaderId) {')
  .replace(/const bodies:\s*Record<string,\s*string>\s*=/, 'const bodies =');

const modFn = new Function(`${jsClean}; return { LIVE_SHADER_PRESETS, LIVE_VERTEX_SHADER, buildWebGl2FragmentShader };`);
const { LIVE_SHADER_PRESETS, LIVE_VERTEX_SHADER, buildWebGl2FragmentShader } = modFn();

function hexToRgb01(hex) {
  const c = hex.replace('#', '');
  return [parseInt(c.slice(0, 2), 16) / 255, parseInt(c.slice(2, 4), 16) / 255, parseInt(c.slice(4, 6), 16) / 255];
}

async function sleep(ms) { return new Promise((r) => setTimeout(r, ms)); }

async function main() {
  const htmlPath = path.join(TMP_DIR, 'render.html');
  fs.writeFileSync(htmlPath, `<!DOCTYPE html><html><body style="margin:0;background:#000"><canvas id="c" width="1920" height="1080"></canvas></body></html>`, 'utf8');

  const chromePath = 'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe';
  const ud = path.join(TMP_DIR, 'prof');
  fs.mkdirSync(ud, { recursive: true });

  const proc = spawn(chromePath, [
    '--headless=new',
    '--enable-webgl',
    '--use-angle=d3d11',
    `--user-data-dir=${ud}`,
    '--remote-debugging-port=9241',
    '--window-size=1920,1080',
    `file:///${htmlPath.replace(/\\/g, '/')}`,
  ]);

  try {
    let wsUrl = '';
    for (let i = 0; i < 30; i++) {
      try {
        const list = await (await fetch('http://127.0.0.1:9241/json/list')).json();
        const page = list.find((t) => t.type === 'page');
        if (page?.webSocketDebuggerUrl) { wsUrl = page.webSocketDebuggerUrl; break; }
      } catch {}
      await sleep(250);
    }
    if (!wsUrl) throw new Error('Chrome CDP unavailable for WebGL2 poster capture');

    const ws = new WebSocket(wsUrl);
    await new Promise((res, rej) => { ws.onopen = res; ws.onerror = rej; });

    let msgId = 1;
    const call = (method, params = {}) => new Promise((resolve) => {
      const id = msgId++;
      const handler = (ev) => {
        const data = JSON.parse(ev.data);
        if (data.id === id) { ws.removeEventListener('message', handler); resolve(data.result); }
      };
      ws.addEventListener('message', handler);
      ws.send(JSON.stringify({ id, method, params }));
    });

    for (const p of LIVE_SHADER_PRESETS) {
      const outJpg = path.join(POSTERS_DIR, `${p.id}-4k.jpg`);
      const outWebp = path.join(POSTERS_DIR, `${p.id}-preview.webp`);
      const frag = buildWebGl2FragmentShader(p.id);
      const colA = hexToRgb01(p.accentA);
      const colB = hexToRgb01(p.accentB);

      const res = await call('Runtime.evaluate', {
        returnByValue: true,
        expression: `(() => {
          const canvas = document.getElementById('c');
          const gl = canvas.getContext('webgl2', { preserveDrawingBuffer: true });
          if (!gl) return 'NO_WEBGL2';
          const compile = (t, s) => {
            const sh = gl.createShader(t);
            gl.shaderSource(sh, s);
            gl.compileShader(sh);
            if (!gl.getShaderParameter(sh, gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(sh));
            return sh;
          };
          const vs = compile(gl.VERTEX_SHADER, ${JSON.stringify(LIVE_VERTEX_SHADER)});
          const fs = compile(gl.FRAGMENT_SHADER, ${JSON.stringify(frag)});
          const prog = gl.createProgram();
          gl.attachShader(prog, vs); gl.attachShader(prog, fs); gl.linkProgram(prog);
          const vbo = gl.createBuffer();
          gl.bindBuffer(gl.ARRAY_BUFFER, vbo);
          gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1,-1, 1,-1, -1,1, 1,1]), gl.STATIC_DRAW);
          gl.viewport(0, 0, 1920, 1080);
          gl.useProgram(prog);
          const loc = gl.getAttribLocation(prog, 'a_pos');
          gl.enableVertexAttribArray(loc);
          gl.vertexAttribPointer(loc, 2, gl.FLOAT, false, 0, 0);
          gl.uniform1f(gl.getUniformLocation(prog, 'u_time'), 2.4);
          gl.uniform2f(gl.getUniformLocation(prog, 'u_resolution'), 1920, 1080);
          gl.uniform2f(gl.getUniformLocation(prog, 'u_mouse'), 0.48, 0.42);
          gl.uniform1f(gl.getUniformLocation(prog, 'u_audioEnergy'), 0.42);
          gl.uniform3f(gl.getUniformLocation(prog, 'u_accentA'), ${colA[0]}, ${colA[1]}, ${colA[2]});
          gl.uniform3f(gl.getUniformLocation(prog, 'u_accentB'), ${colB[0]}, ${colB[1]}, ${colB[2]});
          gl.uniform1f(gl.getUniformLocation(prog, 'u_intensity'), 1.0);
          gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
          gl.finish();
          return canvas.toDataURL('image/png');
        })()`,
      });

      const dataUrl = res?.result?.value;
      if (!dataUrl || !dataUrl.startsWith('data:image/png;base64,')) {
        throw new Error(`Failed rendering WebGL2 poster for ${p.id}: ${JSON.stringify(res)}`);
      }
      const pngPath = path.join(TMP_DIR, `${p.id}.png`);
      fs.writeFileSync(pngPath, Buffer.from(dataUrl.slice('data:image/png;base64,'.length), 'base64'));
      execFileSync('ffmpeg', ['-y', '-v', 'error', '-i', pngPath, '-q:v', '2', outJpg]);
      execFileSync('ffmpeg', ['-y', '-v', 'error', '-i', pngPath, '-vf', 'scale=1280:720:flags=lanczos', '-c:v', 'libwebp', '-quality', '88', outWebp]);
      console.log(`[poster] ${p.id} -> 1920x1080 jpg (${Math.round(fs.statSync(outJpg).size / 1024)} KB) + webp`);
    }
    ws.close();
  } finally {
    proc.kill();
    try { fs.rmSync(TMP_DIR, { recursive: true, force: true, maxRetries: 10, retryDelay: 250 }); } catch {}
  }
}

main().catch((err) => {
  console.error(err);
  process.exit(1);
});
