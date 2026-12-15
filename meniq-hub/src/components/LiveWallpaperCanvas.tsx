import React, { useEffect, useRef } from 'react';
import { LIVE_VERTEX_SHADER, buildWebGl2FragmentShader } from '../shaders/liveShaders';

interface LiveWallpaperCanvasProps {
  shaderId: string;
  speed?: number;
  accentA?: string;
  accentB?: string;
  intensity?: number;
  mouseReactive?: boolean;
  audioReactive?: boolean;
  simulateAudio?: boolean;
  paused?: boolean;
  posterUrl?: string;
  className?: string;
}

function hexToRgb01(hex: string | undefined, fallback: [number, number, number]): [number, number, number] {
  if (!hex) return fallback;
  const clean = hex.replace('#', '').trim();
  if (clean.length !== 6) return fallback;
  const r = parseInt(clean.slice(0, 2), 16) / 255;
  const g = parseInt(clean.slice(2, 4), 16) / 255;
  const b = parseInt(clean.slice(4, 6), 16) / 255;
  if (Number.isNaN(r) || Number.isNaN(g) || Number.isNaN(b)) return fallback;
  return [r, g, b];
}

export const LiveWallpaperCanvas: React.FC<LiveWallpaperCanvasProps> = ({
  shaderId,
  speed = 1.0,
  accentA = '#60A5FA',
  accentB = '#818CF8',
  intensity = 1.0,
  mouseReactive = true,
  audioReactive = true,
  simulateAudio = false,
  paused = false,
  posterUrl,
  className = '',
}) => {
  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const propsRef = useRef({
    speed,
    accentA,
    accentB,
    intensity,
    mouseReactive,
    audioReactive,
    simulateAudio,
    paused,
  });
  propsRef.current = { speed, accentA, accentB, intensity, mouseReactive, audioReactive, simulateAudio, paused };

  const targetMouseRef = useRef({ x: 0.5, y: 0.5 });
  const smoothMouseRef = useRef({ x: 0.5, y: 0.5 });
  const visibleRef = useRef(true);

  useEffect(() => {
    const canvas = canvasRef.current;
    if (!canvas) return;
    if (paused) return;

    const io = new IntersectionObserver(
      (entries) => {
        visibleRef.current = Boolean(entries[0]?.isIntersecting ?? true);
      },
      { threshold: 0.05 },
    );
    io.observe(canvas);

    const onMove = (ev: PointerEvent) => {
      if (!propsRef.current.mouseReactive) return;
      const rect = canvas.getBoundingClientRect();
      if (rect.width <= 0 || rect.height <= 0) return;
      targetMouseRef.current.x = Math.min(1, Math.max(0, (ev.clientX - rect.left) / rect.width));
      targetMouseRef.current.y = Math.min(1, Math.max(0, (ev.clientY - rect.top) / rect.height));
    };
    window.addEventListener('pointermove', onMove, { passive: true });

    const gl = canvas.getContext('webgl2', { alpha: false, antialias: false, powerPreference: 'low-power' });
    if (!gl) {
      return () => {
        io.disconnect();
        window.removeEventListener('pointermove', onMove);
      };
    }

    const compile = (type: number, src: string): WebGLShader | null => {
      const sh = gl.createShader(type);
      if (!sh) return null;
      gl.shaderSource(sh, src);
      gl.compileShader(sh);
      if (!gl.getShaderParameter(sh, gl.COMPILE_STATUS)) {
        gl.deleteShader(sh);
        return null;
      }
      return sh;
    };

    const vs = compile(gl.VERTEX_SHADER, LIVE_VERTEX_SHADER);
    const fs = compile(gl.FRAGMENT_SHADER, buildWebGl2FragmentShader(shaderId));
    const prog = gl.createProgram();
    if (!vs || !fs || !prog) {
      if (vs) gl.deleteShader(vs);
      if (fs) gl.deleteShader(fs);
      if (prog) gl.deleteProgram(prog);
      return () => {
        io.disconnect();
        window.removeEventListener('pointermove', onMove);
      };
    }

    gl.attachShader(prog, vs);
    gl.attachShader(prog, fs);
    gl.linkProgram(prog);

    const vbo = gl.createBuffer();
    gl.bindBuffer(gl.ARRAY_BUFFER, vbo);
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 1, -1, -1, 1, 1, 1]), gl.STATIC_DRAW);
    const locPos = gl.getAttribLocation(prog, 'a_pos');

    const uTime = gl.getUniformLocation(prog, 'u_time');
    const uRes = gl.getUniformLocation(prog, 'u_resolution');
    const uMouse = gl.getUniformLocation(prog, 'u_mouse');
    const uAudio = gl.getUniformLocation(prog, 'u_audioEnergy');
    const uAccA = gl.getUniformLocation(prog, 'u_accentA');
    const uAccB = gl.getUniformLocation(prog, 'u_accentB');
    const uInt = gl.getUniformLocation(prog, 'u_intensity');

    let rafId = 0;
    let timeAccum = 0;
    let lastMs = performance.now();

    const frame = (nowMs: number) => {
      rafId = requestAnimationFrame(frame);
      if (document.hidden || !visibleRef.current || propsRef.current.paused) {
        lastMs = nowMs;
        return;
      }

      const dt = Math.min(0.06, Math.max(0.004, (nowMs - lastMs) / 1000));
      lastMs = nowMs;
      const cur = propsRef.current;
      timeAccum += dt * Math.min(2.0, Math.max(0.25, cur.speed));

      const rect = canvas.getBoundingClientRect();
      const dpr = Math.min(window.devicePixelRatio || 1, 1.5);
      const targetW = Math.max(64, Math.round(rect.width * dpr));
      const targetH = Math.max(36, Math.round(rect.height * dpr));
      if (canvas.width !== targetW || canvas.height !== targetH) {
        canvas.width = targetW;
        canvas.height = targetH;
      }

      const mx = cur.mouseReactive ? targetMouseRef.current.x : 0.5;
      const my = cur.mouseReactive ? targetMouseRef.current.y : 0.5;
      const mDamp = 1 - Math.exp(-dt * 10);
      smoothMouseRef.current.x += (mx - smoothMouseRef.current.x) * mDamp;
      smoothMouseRef.current.y += (my - smoothMouseRef.current.y) * mDamp;

      let audio = 0;
      if (cur.audioReactive && cur.simulateAudio) {
        const beat = Math.pow(Math.max(0, Math.sin(timeAccum * 4.4)), 4);
        audio = 0.25 + 0.65 * beat;
      }

      const cA = hexToRgb01(cur.accentA, [0.38, 0.65, 0.98]);
      const cB = hexToRgb01(cur.accentB, [0.5, 0.55, 0.97]);

      gl.viewport(0, 0, canvas.width, canvas.height);
      gl.useProgram(prog);
      gl.bindBuffer(gl.ARRAY_BUFFER, vbo);
      gl.enableVertexAttribArray(locPos);
      gl.vertexAttribPointer(locPos, 2, gl.FLOAT, false, 0, 0);

      gl.uniform1f(uTime, timeAccum);
      gl.uniform2f(uRes, canvas.width, canvas.height);
      gl.uniform2f(uMouse, smoothMouseRef.current.x, smoothMouseRef.current.y);
      gl.uniform1f(uAudio, audio);
      gl.uniform3f(uAccA, cA[0], cA[1], cA[2]);
      gl.uniform3f(uAccB, cB[0], cB[1], cB[2]);
      gl.uniform1f(uInt, cur.intensity);
      gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
    };

    rafId = requestAnimationFrame(frame);

    return () => {
      cancelAnimationFrame(rafId);
      io.disconnect();
      window.removeEventListener('pointermove', onMove);
      gl.deleteBuffer(vbo);
      gl.deleteProgram(prog);
      gl.deleteShader(vs);
      gl.deleteShader(fs);
    };
  }, [shaderId, paused]);

  return (
    <div className={`relative overflow-hidden bg-[#06070B] ${className}`}>
      {posterUrl && (
        <img
          src={posterUrl}
          alt=""
          className="pointer-events-none absolute inset-0 h-full w-full object-cover"
          loading="lazy"
        />
      )}
      {!paused && (
        <canvas
          ref={canvasRef}
          className="pointer-events-none absolute inset-0 h-full w-full"
        />
      )}
    </div>
  );
};
