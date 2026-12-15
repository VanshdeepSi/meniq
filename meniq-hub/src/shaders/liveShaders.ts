export interface LiveShaderPreset {
  id: string;
  name: string;
  accentA: string;
  accentB: string;
  defaultSpeed: number;
  tagline: string;
}

export const LIVE_SHADER_PRESETS: LiveShaderPreset[] = [
  { id: 'gargantua-horizon', name: 'Gargantua Horizon', accentA: '#F59E0B', accentB: '#FDE68A', defaultSpeed: 1.0, tagline: 'Relativistic accretion disk & gravitational lens parallax' },
  { id: 'obsidian-meniscus', name: 'Obsidian Meniscus', accentA: '#60A5FA', accentB: '#818CF8', defaultSpeed: 1.0, tagline: 'Fluid liquid-metal meniscus & chromatic ripples' },
  { id: 'aurora-borealis', name: 'Aurora Borealis', accentA: '#34D399', accentB: '#8B5CF6', defaultSpeed: 0.9, tagline: 'Volumetric emerald curtains & alpine lake shimmer' },
  { id: 'cyber-rain-tokyo', name: 'Neo-Tokyo Rain', accentA: '#2BE4EA', accentB: '#F43F5E', defaultSpeed: 1.1, tagline: 'Diagonal neon rain streaks & wet asphalt reflections' },
  { id: 'prism-audio-nebula', name: 'Prism Audio Nebula', accentA: '#A855F7', accentB: '#22D3EE', defaultSpeed: 1.0, tagline: 'Audio-reactive deep plasma waves & beat caustics' },
  { id: 'saturn-drift', name: 'Saturn Orbital', accentA: '#EAB308', accentB: '#F8FAFC', defaultSpeed: 0.85, tagline: 'Cassini-lit ice rings & drifting cosmic dust' },
  { id: 'matchday-floodlights', name: 'Matchday Lights', accentA: '#A50044', accentB: '#004D98', defaultSpeed: 1.0, tagline: 'Sweeping stadium beams & night pitch mist' },
  { id: 'spider-noir-rain', name: 'Crimson Horizon', accentA: '#EF4444', accentB: '#38BDF8', defaultSpeed: 1.15, tagline: 'Comic-noir skyline silhouettes & lightning rain' },
  { id: 'lofi-rainy-window', name: 'Rainy Window', accentA: '#FBBF24', accentB: '#6366F1', defaultSpeed: 0.95, tagline: 'Cozy city bokeh & sliding raindrops on glass' },
  { id: 'apex-telemetry-grid', name: 'Apex Telemetry Grid', accentA: '#E11D48', accentB: '#38BDF8', defaultSpeed: 1.1, tagline: '3D carbon speed grid toward crimson horizon' },
];

export const LIVE_VERTEX_SHADER = `#version 300 es
in vec2 a_pos;
void main() {
  gl_Position = vec4(a_pos, 0.0, 1.0);
}`;

const SHARED_HEADER = `#version 300 es
precision highp float;
uniform float u_time;
uniform vec2 u_resolution;
uniform vec2 u_mouse;
uniform float u_audioEnergy;
uniform vec3 u_accentA;
uniform vec3 u_accentB;
uniform float u_intensity;
out vec4 outColor;

float hash21(vec2 p) {
  p = fract(p * vec2(123.34, 456.21));
  p += dot(p, p + 45.32);
  return fract(p.x * p.y);
}

float vnoise(vec2 p) {
  vec2 i = floor(p);
  vec2 f = fract(p);
  vec2 u = f * f * (3.0 - 2.0 * f);
  return mix(mix(hash21(i), hash21(i + vec2(1.0, 0.0)), u.x),
             mix(hash21(i + vec2(0.0, 1.0)), hash21(i + vec2(1.0, 1.0)), u.x), u.y);
}

float fbm(vec2 p) {
  float v = 0.0;
  float a = 0.5;
  vec2 shift = vec2(19.3, 41.7);
  for (int i = 0; i < 4; i++) {
    v += a * vnoise(p);
    p = p * 2.02 + shift;
    a *= 0.5;
  }
  return v;
}

float starLayer(vec2 fragCoord, float yMaxFrac) {
  vec2 uv = fragCoord / max(u_resolution, vec2(1.0));
  if (uv.y > yMaxFrac) return 0.0;
  vec2 gv = floor(fragCoord / 28.0);
  vec2 lv = fract(fragCoord / 28.0) - 0.5;
  float h = hash21(gv);
  if (h < 0.87) return 0.0;
  vec2 off = vec2(hash21(gv + 7.1) - 0.5, hash21(gv + 13.7) - 0.5) * 0.58;
  float d = length(lv - off);
  float tw = 0.45 + 0.55 * sin(u_time * (1.2 + fract(h * 19.0) * 2.0) + h * 40.0);
  return smoothstep(0.085, 0.015, d) * tw;
}

float rainStreaks(vec2 fragCoord, vec2 res, float speedMult) {
  vec2 p = vec2(fragCoord.x + fragCoord.y * 0.16, fragCoord.y);
  vec2 grid = vec2(p.x / 18.0, p.y / 64.0);
  vec2 id = floor(grid);
  float r = hash21(id * 3.17);
  if (r < 0.65) return 0.0;
  float prog = fract(grid.y - u_time * (2.6 * speedMult + fract(r * 9.0) * 1.6) + r * 5.0);
  float lx = abs(fract(grid.x) - 0.5);
  float streak = smoothstep(0.075, 0.0, lx) * smoothstep(0.0, 0.45, prog) * smoothstep(1.0, 0.45, prog);
  return streak * 0.42;
}
`;

export function buildWebGl2FragmentShader(shaderId: string): string {
  const bodies: Record<string, string> = {
    'gargantua-horizon': `
void main() {
  vec2 fragCoord = vec2(gl_FragCoord.x, u_resolution.y - gl_FragCoord.y);
  vec2 uv = (fragCoord - 0.5 * u_resolution) / max(u_resolution.y, 1.0);
  vec2 m = (u_mouse - 0.5) * vec2(0.14, 0.09);
  vec2 p = uv - m * 0.35;
  float r = length(p);
  float ang = atan(p.y, p.x);

  vec2 diskUv = vec2(p.x * 0.92, p.y * 4.4 + 0.05 * sin(p.x * 6.0 + u_time * 0.4));
  float diskR = length(diskUv);
  float swirl = fbm(vec2(diskR * 7.5 - u_time * 0.45, cos(ang) * 1.8 + sin(ang) * 1.8 + diskR * 3.5));
  float doppler = clamp(0.75 + 0.38 * (p.x / max(r, 0.08)), 0.45, 1.25);

  float diskBand = exp(-abs(diskR - 0.27) * 20.0) + 0.45 * exp(-abs(diskR - 0.34) * 11.0);
  float haloRing = exp(-abs(r - 0.175) * 32.0) * (0.9 + 0.4 * u_audioEnergy);
  float outerLense = exp(-abs(r - 0.21) * 14.0) * (0.55 + 0.45 * fbm(p * 8.0 + u_time * 0.2));

  float blackCore = smoothstep(0.148, 0.168, r);
  vec3 warmGlow = mix(u_accentA, u_accentB, clamp(swirl * 1.2, 0.0, 1.0));
  vec3 nebBg = u_accentA * (0.045 * exp(-r * 1.6)) + vec3(0.015, 0.014, 0.024);

  vec3 col = nebBg + vec3(0.92, 0.94, 1.0) * (starLayer(fragCoord + m * 90.0, 1.0) * 0.72);
  col += warmGlow * (diskBand * (0.65 + 0.85 * swirl) * doppler) * u_intensity;
  col += mix(u_accentA, vec3(1.0, 0.96, 0.88), 0.55) * (haloRing * 1.25 + outerLense * 0.6) * u_intensity;
  col *= blackCore;
  outColor = vec4(clamp(col, vec3(0.0), vec3(1.0)), 1.0);
}`,
    'obsidian-meniscus': `
void main() {
  vec2 fragCoord = vec2(gl_FragCoord.x, u_resolution.y - gl_FragCoord.y);
  vec2 uv = fragCoord / max(u_resolution, vec2(1.0));
  vec2 p = (fragCoord - 0.5 * u_resolution) / max(u_resolution.y, 1.0);
  float dMouse = length(uv - u_mouse);
  float ripple = sin(dMouse * 22.0 - u_time * 2.6) * exp(-dMouse * 4.2) * 0.06;

  float w1 = fbm(p * 2.4 + vec2(u_time * 0.14, -u_time * 0.09) + ripple);
  float w2 = fbm(p * 3.8 + vec2(-u_time * 0.11, u_time * 0.16) + w1 * 1.4);
  float ridge = pow(clamp(1.0 - abs(w1 - w2) * 3.2, 0.0, 1.0), 3.0);
  float caustic = pow(clamp(w2, 0.0, 1.0), 2.4);

  vec3 baseObsidian = vec3(0.022, 0.026, 0.042);
  vec3 ribbon = mix(u_accentA, u_accentB, clamp(uv.x * 0.7 + w1 * 0.5, 0.0, 1.0));
  float energy = 1.0 + u_audioEnergy * 0.55;
  vec3 col = baseObsidian
           + ribbon * (caustic * 0.36 + ridge * 0.72) * energy * u_intensity
           + u_accentA * (exp(-dMouse * 5.0) * 0.16 * u_intensity);
  outColor = vec4(clamp(col, vec3(0.0), vec3(1.0)), 1.0);
}`,
    'aurora-borealis': `
void main() {
  vec2 fragCoord = vec2(gl_FragCoord.x, u_resolution.y - gl_FragCoord.y);
  vec2 uv = fragCoord / max(u_resolution, vec2(1.0));
  float horizon = 0.68 + 0.03 * sin(uv.x * 5.5) + 0.02 * fbm(vec2(uv.x * 6.0, 1.0));
  float skyMask = smoothstep(horizon + 0.015, horizon - 0.015, uv.y);

  float waveShift = (u_mouse.x - 0.5) * 0.35;
  float curX = uv.x * 3.2 + waveShift + sin(uv.y * 4.0 + u_time * 0.28) * 0.18;
  float curtain = fbm(vec2(curX * 1.8, uv.y * 1.4 - u_time * 0.16));
  float vertBand = smoothstep(0.08, 0.45, uv.y) * smoothstep(horizon, 0.25, uv.y);
  float shimmer = pow(clamp(curtain * 1.35, 0.0, 1.0), 2.2) * vertBand;

  vec3 skyBg = mix(vec3(0.02, 0.035, 0.07), vec3(0.035, 0.065, 0.12), 1.0 - uv.y);
  vec3 auroraCol = mix(u_accentA, u_accentB, clamp(1.0 - uv.y * 1.4 + curtain * 0.35, 0.0, 1.0));
  vec3 sky = skyBg + auroraCol * shimmer * (1.15 + u_audioEnergy * 0.5) * u_intensity
           + vec3(0.92, 0.96, 1.0) * (starLayer(fragCoord, 0.62) * 0.65);

  float lakeMask = smoothstep(horizon + 0.055, horizon + 0.09, uv.y);
  float refWave = vnoise(vec2(uv.x * 38.0, uv.y * 90.0 - u_time * 1.5));
  vec3 refl = (vec3(0.015, 0.025, 0.045) + auroraCol * (0.28 * refWave * (1.0 - uv.y))) * lakeMask;
  vec3 col = mix(mix(vec3(0.012, 0.016, 0.024), refl, lakeMask), sky, skyMask);
  outColor = vec4(clamp(col, vec3(0.0), vec3(1.0)), 1.0);
}`,
    'cyber-rain-tokyo': `
void main() {
  vec2 fragCoord = vec2(gl_FragCoord.x, u_resolution.y - gl_FragCoord.y);
  vec2 uv = fragCoord / max(u_resolution, vec2(1.0));
  float horizon = 0.62;
  float mist = fbm(vec2(uv.x * 3.0 - u_time * 0.06, uv.y * 2.2));
  vec3 bg = mix(vec3(0.025, 0.03, 0.055), vec3(0.05, 0.02, 0.06), uv.y);
  float glowA = exp(-length(uv - vec2(0.28 + (u_mouse.x - 0.5) * 0.08, 0.42)) * 4.2);
  float glowB = exp(-length(uv - vec2(0.74 - (u_mouse.x - 0.5) * 0.08, 0.36)) * 4.0);
  float puddle = smoothstep(horizon, 1.0, uv.y);
  float rip = sin(uv.y * 80.0 - u_time * 4.0 + mist * 6.0) * 0.5 + 0.5;
  float rain = rainStreaks(fragCoord, u_resolution, 1.0);
  vec3 neon = u_accentA * (glowA * 0.72 + puddle * 0.35 * rip * (1.0 - uv.x))
            + u_accentB * (glowB * 0.78 + puddle * 0.38 * rip * uv.x);
  vec3 col = bg + neon * (0.85 + 0.45 * mist + u_audioEnergy * 0.45) * u_intensity
           + mix(u_accentA, u_accentB, uv.x) * rain;
  outColor = vec4(clamp(col, vec3(0.0), vec3(1.0)), 1.0);
}`,
    'prism-audio-nebula': `
void main() {
  vec2 fragCoord = vec2(gl_FragCoord.x, u_resolution.y - gl_FragCoord.y);
  vec2 p = (fragCoord - 0.5 * u_resolution) / max(u_resolution.y, 1.0);
  float pulse = 1.0 + u_audioEnergy * 0.95;
  vec2 m = (u_mouse - 0.5) * 0.16;

  float n1 = fbm((p - m) * 2.5 + vec2(u_time * 0.16, u_time * 0.08));
  float n2 = fbm((p + m) * 4.2 - vec2(u_time * 0.12, u_time * 0.19) + n1 * 1.6);
  float plasma = pow(clamp(sin(n2 * 6.28 + u_time * 0.5) * 0.5 + 0.5, 0.0, 1.0), 2.0);
  float coreBloom = exp(-length(p - m) * 1.9);

  vec3 ribbon = mix(u_accentA, u_accentB, clamp(n1 * 1.25, 0.0, 1.0));
  vec3 col = vec3(0.018, 0.02, 0.036)
           + ribbon * (plasma * 0.58 + coreBloom * 0.42 * n2) * pulse * u_intensity
           + vec3(0.95, 0.96, 1.0) * (starLayer(fragCoord, 1.0) * 0.55);
  outColor = vec4(clamp(col, vec3(0.0), vec3(1.0)), 1.0);
}`,
    'saturn-drift': `
void main() {
  vec2 fragCoord = vec2(gl_FragCoord.x, u_resolution.y - gl_FragCoord.y);
  vec2 uv = (fragCoord - 0.5 * u_resolution) / max(u_resolution.y, 1.0);
  vec2 center = uv - vec2(0.06, 0.04) - (u_mouse - 0.5) * vec2(0.08, 0.05);
  float rP = length(center);

  float ca = 0.93; float sa = -0.36;
  vec2 rot = vec2(center.x * ca - center.y * sa, center.x * sa + center.y * ca);
  float ringD = length(vec2(rot.x, rot.y * 4.3));
  float ringBands = (smoothstep(0.24, 0.255, ringD) * smoothstep(0.62, 0.59, ringD))
                  * (0.55 + 0.45 * sin(ringD * 95.0 - u_time * 0.8));
  float gapCassini = 1.0 - 0.82 * exp(-abs(ringD - 0.44) * 55.0);

  float planetMask = smoothstep(0.185, 0.192, rP);
  float sunRim = exp(-abs(rP - 0.188) * 34.0) * smoothstep(-0.15, 0.18, center.x - center.y * 0.6);
  float frontRing = rot.y > 0.0 ? 1.0 : planetMask;

  vec3 space = vec3(0.012, 0.014, 0.022) + u_accentA * (0.04 * exp(-rP * 1.8))
             + vec3(0.94, 0.96, 1.0) * (starLayer(fragCoord, 1.0) * 0.7);
  vec3 ringCol = mix(u_accentA, u_accentB, clamp((ringD - 0.24) * 2.6, 0.0, 1.0));
  vec3 col = space * planetMask
           + u_accentA * (sunRim * 1.15)
           + ringCol * (ringBands * gapCassini * frontRing * 0.92 * u_intensity);
  outColor = vec4(clamp(col, vec3(0.0), vec3(1.0)), 1.0);
}`,
    'matchday-floodlights': `
void main() {
  vec2 fragCoord = vec2(gl_FragCoord.x, u_resolution.y - gl_FragCoord.y);
  vec2 uv = fragCoord / max(u_resolution, vec2(1.0));
  float sweep = (u_mouse.x - 0.5) * 0.22 + 0.08 * sin(u_time * 0.6);
  vec2 b1 = uv - vec2(0.16, 0.04);
  vec2 b2 = uv - vec2(0.84, 0.04);
  float a1 = exp(-abs((b1.x / max(b1.y + 0.18, 0.1)) - (0.55 + sweep)) * 5.2);
  float a2 = exp(-abs((b2.x / max(b2.y + 0.18, 0.1)) + (0.55 - sweep)) * 5.2);
  float haze = fbm(vec2(uv.x * 3.8 + u_time * 0.18, uv.y * 2.6 - u_time * 0.08));
  float turfGlow = exp(-abs(uv.y - 0.88) * 7.0) * (0.35 + 0.4 * haze);

  vec3 col = vec3(0.02, 0.024, 0.04)
           + u_accentA * (a1 * (0.55 + 0.55 * haze) + turfGlow * 0.4) * u_intensity
           + u_accentB * (a2 * (0.55 + 0.55 * haze) + turfGlow * 0.4) * u_intensity
           + vec3(0.9, 0.94, 1.0) * ((a1 + a2) * 0.22 * (1.0 - uv.y));
  outColor = vec4(clamp(col, vec3(0.0), vec3(1.0)), 1.0);
}`,
    'spider-noir-rain': `
void main() {
  vec2 fragCoord = vec2(gl_FragCoord.x, u_resolution.y - gl_FragCoord.y);
  vec2 uv = fragCoord / max(u_resolution, vec2(1.0));
  float skyLine = 0.58 + 0.12 * floor(vnoise(vec2(floor(uv.x * 16.0), 2.0)) * 4.0) / 4.0;
  float isSky = smoothstep(skyLine + 0.008, skyLine - 0.008, uv.y);

  float flash = pow(clamp(sin(u_time * 1.45) * sin(u_time * 3.7), 0.0, 1.0), 8.0);
  float mist = fbm(vec2(uv.x * 3.4 - u_time * 0.1, uv.y * 3.0));
  float spot = exp(-length(uv - vec2(0.5 + (u_mouse.x - 0.5) * 0.2, 0.32)) * 2.6);

  vec3 sky = vec3(0.03, 0.02, 0.045)
           + u_accentA * (0.48 * spot + 0.28 * mist) * u_intensity
           + u_accentB * (0.65 * flash + 0.18 * (1.0 - uv.y)) * u_intensity;
  vec3 bldg = vec3(0.015, 0.016, 0.024) + u_accentA * (0.08 * exp(-abs(uv.y - skyLine) * 18.0));
  vec3 col = mix(bldg, sky, isSky) + mix(u_accentA, u_accentB, 0.5) * rainStreaks(fragCoord, u_resolution, 1.15);
  outColor = vec4(clamp(col, vec3(0.0), vec3(1.0)), 1.0);
}`,
    'lofi-rainy-window': `
void main() {
  vec2 fragCoord = vec2(gl_FragCoord.x, u_resolution.y - gl_FragCoord.y);
  vec2 uv = fragCoord / max(u_resolution, vec2(1.0));
  vec2 p = uv + (u_mouse - 0.5) * 0.05;

  float b1 = exp(-length(p - vec2(0.26, 0.42)) * 4.2);
  float b2 = exp(-length(p - vec2(0.68, 0.34)) * 3.6);
  float b3 = exp(-length(p - vec2(0.52, 0.64)) * 4.8);
  float b4 = exp(-length(p - vec2(0.82, 0.62)) * 5.2);

  vec2 grid = vec2(uv.x * 26.0, uv.y * 12.0);
  vec2 id = floor(grid);
  float rnd = hash21(id);
  float dropT = fract(u_time * (0.35 + rnd * 0.45) + rnd * 7.0);
  vec2 local = fract(grid) - vec2(0.5, dropT);
  float drop = smoothstep(0.24, 0.05, length(local * vec2(1.0, 0.42)));

  vec3 bg = vec3(0.024, 0.028, 0.052)
          + u_accentA * (b1 * 0.65 + b3 * 0.52) * u_intensity
          + u_accentB * (b2 * 0.58 + b4 * 0.42) * u_intensity;
  vec3 col = bg + mix(u_accentA, vec3(0.85, 0.92, 1.0), 0.5) * (drop * 0.42);
  outColor = vec4(clamp(col, vec3(0.0), vec3(1.0)), 1.0);
}`,
    'apex-telemetry-grid': `
void main() {
  vec2 fragCoord = vec2(gl_FragCoord.x, u_resolution.y - gl_FragCoord.y);
  vec2 uv = fragCoord / max(u_resolution, vec2(1.0));
  float horizonY = 0.44 + (u_mouse.y - 0.5) * 0.06;
  vec2 p = vec2(uv.x - 0.5 - (u_mouse.x - 0.5) * 0.08, uv.y - horizonY);
  float glowLine = exp(-abs(p.y) * 38.0) * (1.0 + u_audioEnergy * 0.65);

  vec3 col = vec3(0.02, 0.022, 0.032) + u_accentA * (glowLine * 0.95) * u_intensity;
  if (p.y > 0.004) {
    float depth = 1.0 / max(p.y, 0.015);
    vec2 gUv = vec2(p.x * depth * 0.72, depth * 0.36 - u_time * 1.9);
    float gx = abs(fract(gUv.x) - 0.5);
    float gy = abs(fract(gUv.y) - 0.5);
    float line = smoothstep(0.055, 0.0, min(gx, gy)) * clamp(1.0 - depth * 0.04, 0.0, 1.0);
    vec3 gridCol = mix(u_accentA, u_accentB, clamp(abs(p.x) * 1.8, 0.0, 1.0));
    col += gridCol * (line * 0.85 * (1.0 + u_audioEnergy * 0.4)) * u_intensity;
  } else {
    float skyGlow = exp(-abs(p.y) * 9.0) * (0.45 + 0.35 * fbm(vec2(uv.x * 4.0, u_time * 0.15)));
    col += mix(u_accentA, u_accentB, 0.35) * skyGlow * 0.45 * u_intensity;
  }
  outColor = vec4(clamp(col, vec3(0.0), vec3(1.0)), 1.0);
}`,
  };
  return SHARED_HEADER + (bodies[shaderId] || bodies['obsidian-meniscus']);
}
