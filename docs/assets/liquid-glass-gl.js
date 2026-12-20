/* Frostbar 2.0 WebGL2 Optical Glass UI Engine
   Direct WebGL2 port of Frostbar's own desktop D3D11 optical glass shader
   (LensGpu.cs / Lens.cs / GlassShape.cs / KnobStretch: high-order bevel fold BevelExponent=3.8,
   convex core magnification, subtle chroma-gated prism dispersion, 3D convex dome shading,
   tight 2.8px Fresnel caustic bounce, 4x RGSS razor-thin 0.74px corner-biased diagonal specular
   ribbon fading to a 0.09 hairline along flat sides, Contact=0, bright-bg whisper, LiquidJoin smin,
   LightTurn key-light rotation, and 1:1 pointer drag across segments). */

(() => {
  'use strict';

  const VERT_SRC = `#version 300 es
in vec2 a_pos;
out vec2 v_uv;
void main() {
  v_uv = a_pos * 0.5 + 0.5;
  gl_Position = vec4(a_pos, 0.0, 1.0);
}`;

  const SDF_LIB = `
// Exact rounded rectangle SDF matching Frostbar LensGpu.cs rounded()
float sdRounded(vec2 p, vec2 halfSize, float radius) {
  float r = min(radius, min(halfSize.x, halfSize.y));
  vec2 q = abs(p) - halfSize + vec2(r);
  return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
}

// Exact smooth minimum matching Frostbar LiquidJoin.Smin (Lens.cs:648)
float smin(float a, float b, float blend) {
  if (blend <= 0.0001) return min(a, b);
  float h = max(blend - abs(a - b), 0.0) / blend;
  return min(a, b) - h * h * blend * 0.25;
}`;

  const BG_FRAG = `#version 300 es
precision highp float;
in vec2 v_uv;
out vec4 fragColor;

uniform sampler2D u_tex;
uniform vec2 u_cssSize;
uniform vec2 u_thumbCenter;
uniform vec2 u_thumbHalf;
uniform float u_thumbRadius;
uniform vec2 u_wakeCenter;
uniform vec2 u_wakeHalf;
uniform float u_mergeK;
uniform float u_hasWake;
uniform float u_hasThumb;
uniform float u_shadowAlpha;

${SDF_LIB}

void main() {
  vec2 p = vec2(v_uv.x, 1.0 - v_uv.y) * u_cssSize;
  vec4 base = texture(u_tex, vec2(v_uv.x, 1.0 - v_uv.y));

  // Faint, wide Frostbar GlassShape piece shadow (avoids heavy dark button rim)
  if (u_hasThumb > 0.5) {
    vec2 shP = p - vec2(0.0, 1.8);
    float dThumb = sdRounded(shP - u_thumbCenter, u_thumbHalf, u_thumbRadius);
    float d = dThumb;
    if (u_hasWake > 0.5) {
      float dWake = sdRounded(shP - u_wakeCenter, u_wakeHalf, min(u_wakeHalf.x, u_wakeHalf.y));
      d = smin(dThumb, dWake, u_mergeK);
    }
    float sh = exp(-max(d, 0.0) * 0.20) * smoothstep(-0.5, 2.5, d) * u_shadowAlpha;
    base.rgb = max(base.rgb - vec3(sh), 0.0);
  }
  fragColor = base;
}`;

  const BLUR_FRAG = `#version 300 es
precision highp float;
#define MAX_R 18
in vec2 v_uv;
out vec4 fragColor;

uniform sampler2D u_prev;
uniform vec2 u_texSize;
uniform vec2 u_dir;
uniform int u_radius;

void main() {
  if (u_radius <= 0) {
    fragColor = texture(u_prev, v_uv);
    return;
  }
  vec2 stepUv = u_dir / u_texSize;
  int r = min(MAX_R, u_radius);
  float sigma = max(float(r) * 0.45, 0.5);
  vec4 sum = texture(u_prev, v_uv);
  float wSum = 1.0;
  for (int i = 1; i <= MAX_R; ++i) {
    if (i > r) break;
    float d = float(i) / sigma;
    float w = exp(-0.5 * d * d);
    vec2 off = stepUv * float(i);
    sum += (texture(u_prev, v_uv + off) + texture(u_prev, v_uv - off)) * w;
    wSum += 2.0 * w;
  }
  fragColor = sum / wSum;
}`;

  const MAIN_FRAG = `#version 300 es
precision highp float;

const vec3 LUMA = vec3(0.2126, 0.7152, 0.0722);
const vec2 RIM_SAMPLES[4] = vec2[4](
  vec2(0.125, 0.375),
  vec2(-0.375, 0.125),
  vec2(-0.125, -0.375),
  vec2(0.375, -0.125)
);

in vec2 v_uv;
out vec4 fragColor;

uniform sampler2D u_bg;
uniform sampler2D u_blur;
uniform vec2 u_cssSize;
uniform vec2 u_outerCenter;
uniform vec2 u_outerHalf;
uniform float u_outerRadius;
uniform vec2 u_thumbCenter;
uniform vec2 u_thumbHalf;
uniform float u_thumbRadius;
uniform vec2 u_wakeCenter;
uniform vec2 u_wakeHalf;
uniform float u_mergeK;
uniform float u_hasWake;
uniform float u_hasThumb;
uniform float u_isDark;
uniform float u_press;
uniform float u_lightTurn;
uniform float u_outerVisible;
uniform float u_outerOpacity;
uniform float u_hasLabels;

${SDF_LIB}

// Exact Frostbar LensGpu.cs feathered ~1px specular ribbon (LinePx = 0.74, c0 = 1.387px)
float ridgeAt(float depth, float w, float c0) {
  float q = (depth - c0) / (0.58 * w);
  return depth < c0 ? exp(-q * q) : exp(-(depth - c0) / (0.82 * w));
}

float evalOuter(vec2 p) {
  return sdRounded(p - u_outerCenter, u_outerHalf, u_outerRadius);
}

float evalThumb(vec2 p) {
  float d = sdRounded(p - u_thumbCenter, u_thumbHalf, u_thumbRadius);
  if (u_hasWake > 0.5) {
    float dw = sdRounded(p - u_wakeCenter, u_wakeHalf, min(u_wakeHalf.x, u_wakeHalf.y));
    d = smin(d, dw, u_mergeK);
  }
  return d;
}

vec2 pxToUv(vec2 px) {
  return clamp(vec2(px.x / u_cssSize.x, 1.0 - px.y / u_cssSize.y), vec2(0.002), vec2(0.998));
}

vec3 sampleGlass(vec2 atPx, vec2 dispPx, float dispersion, float frostMix) {
  vec2 baseUv = pxToUv(atPx + dispPx);
  vec2 chromaVec = dispPx * dispersion;
  float chromaWeight = smoothstep(0.10, 0.34, length(chromaVec));
  if (chromaWeight > 0.001) {
    vec2 cw = chromaVec * chromaWeight;
    vec2 uvR = pxToUv(atPx + dispPx + cw);
    vec2 uvB = pxToUv(atPx + dispPx - cw);
    float r = mix(texture(u_bg, uvR).r, texture(u_blur, uvR).r, frostMix);
    float g = mix(texture(u_bg, baseUv).g, texture(u_blur, baseUv).g, frostMix);
    float b = mix(texture(u_bg, uvB).b, texture(u_blur, uvB).b, frostMix);
    return vec3(r, g, b);
  }
  return mix(texture(u_bg, baseUv).rgb, texture(u_blur, baseUv).rgb, frostMix);
}

// Frostbar LensGpu.cs optical surface shading:
// high-order bevel fold (BevelExponent=3.8) + convex dome core + subtle dispersion +
// crystalline 3D dome shading + tight 2.8px Fresnel caustic + 4x RGSS 0.74px corner-biased specular rim (Contact=0)
vec3 shadeFrostbarGlass(
  vec2 p,
  vec2 center,
  vec2 halfSize,
  float rad,
  float d,
  vec2 g,
  float ds0, float ds1, float ds2, float ds3,
  float rimWidth,
  float rimBend,
  float magnify,
  float dispersion,
  float frostAmt,
  float fresnelAmt,
  float specAmtMax,
  float bodyTintAmt,
  vec3 bodyTintCol,
  float isJoined
) {
  float depth = max(0.0, -d);
  vec2 lp = p - center;
  float minHalf = max(min(halfSize.x, halfSize.y), 1.0);
  float W = max(rimWidth, 1.0);
  float pExp = 3.8; // Lens.cs BevelExponent
  float edgeT = clamp(1.0 - depth / W, 0.0, 1.0);
  float gLen = length(g);
  vec2 n = g / max(gLen, 1e-4);
  vec2 softN = g * inversesqrt(dot(g, g) + 0.14);
  float gradWeight = smoothstep(0.05, 0.72, gLen);
  vec2 effN = isJoined > 0.5 ? softN : n;
  float effGrad = isJoined > 0.5 ? gradWeight : 1.0;

  // 1. High-order bevel fold refraction (LensGpu.cs:214-249)
  vec2 foldOffs = vec2(0.0);
  if (rimBend > 0.0 && rimWidth > 0.0) {
    if (isJoined > 0.5) {
      foldOffs = -softN * (rimBend * pow(edgeT, pExp) * gradWeight);
    } else {
      vec2 axis = max(halfSize - vec2(rad), 0.0);
      vec2 v = lp - clamp(lp, -axis, axis);
      float vLen = length(v);
      vec2 capDir = vLen > 1e-3 ? (-v / vLen) : -n;
      float rounded = smoothstep(0.28, 1.0, rad / minHalf);
      float capFalloff = pow(edgeT, pExp + 0.35 * rounded);
      foldOffs = capDir * (rimBend * mix(1.0, 0.76, rounded) * capFalloff);
    }
  }

  // 2. Subtle convex lens core magnification fading cleanly to 0 at rim (LensGpu.cs:251-258)
  vec2 coreOffs = vec2(0.0);
  if (magnify > 1.0 && isJoined < 0.5) {
    float edgeFade = 1.0 - edgeT * edgeT * edgeT;
    coreOffs = -lp * ((1.0 - 1.0 / magnify) * edgeFade);
  }
  vec2 dispVec = foldOffs + coreOffs;

  // 3. Tight 3-5px edge-clarified optical chamfer + subtle chroma-gated RGB dispersion (LensGpu.cs:260-278)
  float bevelClear = smoothstep(0.74, 0.93, edgeT);
  float localFrost = frostAmt * (1.0 - bevelClear * 0.85);
  vec3 col = sampleGlass(p, dispVec, dispersion, localFrost);

  // Subtle saturation lift strictly in outer chamfer (LensGpu.cs:282-285)
  float bevelChroma = smoothstep(0.76, 0.95, edgeT);
  float colLuma = dot(col, LUMA);
  // Preserve dark ink strokes in Light mode so typography stays >9:1 WCAG AAA crisp
  float inkKeep = u_isDark > 0.5 ? 1.0 : smoothstep(0.28, 0.76, colLuma);
  col = max(vec3(0.0), mix(vec3(colLuma), col, 1.0 + (0.08 + 0.18 * bevelChroma) * inkKeep));

  // Subtle glass body tint (differentiates floating lens cleanly without milky washout)
  col = mix(col, bodyTintCol, bodyTintAmt * inkKeep);

  // Rotated diagonal key light matching LensGpu.cs:311-316 (-0.622, -0.783)
  float turnS = sin(u_lightTurn);
  float turnC = cos(u_lightTurn);
  vec2 baseA = vec2(-0.622, -0.783);
  vec2 rotA = vec2(baseA.x * turnC - baseA.y * turnS, baseA.x * turnS + baseA.y * turnC);
  vec2 rotB = -rotA;

  // 4. Crystalline cool optical body, smooth thickness absorption & 3D convex dome shading (LensGpu.cs:318-344)
  float edgeDecay = exp(-depth / (2.8 * 1.15));
  float innerFade = smoothstep(0.0, 1.5, depth);
  if (u_isDark < 0.5) {
    float brightBody = smoothstep(0.76, 0.94, dot(col, LUMA));
    col = mix(col, col * vec3(0.955, 0.980, 1.0), brightBody * 0.45 * inkKeep);
  }
  float veil = (u_isDark > 0.5 ? (0.008 + 0.012 * edgeDecay) : (0.014 + 0.012 * edgeDecay));
  col = mix(col, vec3(0.94, 0.975, 1.0), veil * inkKeep);
  float absorb = (u_isDark > 0.5 ? 0.022 : 0.020) * edgeDecay * innerFade;
  col *= (1.0 - absorb);

  if (isJoined < 0.5) {
    vec2 np = lp / max(halfSize, vec2(1.0));
    float sheenProj = np.x * (-rotA.x) + np.y * (-rotA.y);
    float topSheen = smoothstep(0.32, -0.92, sheenProj) * (1.0 - edgeT * 0.45);
    col = mix(col, vec3(0.995, 0.998, 1.0), topSheen * (u_isDark > 0.5 ? 0.048 : 0.14) * inkKeep);
    float lowDepth = smoothstep(-0.15, 0.88, sheenProj) * (1.0 - pow(edgeT, 3.0)) * innerFade;
    col = mix(col, col * vec3(0.92, 0.95, 0.992), lowDepth * (u_isDark > 0.5 ? 0.22 : 0.42) * inkKeep);
  }

  // Outer environment sample 2px beyond rim (LensGpu.cs:350-356)
  vec3 env = texture(u_blur, pxToUv(p + effN * 2.0)).rgb;
  float envLuma = dot(env, LUMA);
  float envMax = max(max(env.r, env.g), env.b);

  // 5. Tight 2.8px optical caustic bounce inside top-left & bottom-right rims (LensGpu.cs:358-369)
  float ndA = clamp(dot(effN, rotA), 0.0, 1.0);
  float ndB = clamp(dot(effN, rotB), 0.0, 1.0);
  if (fresnelAmt > 0.0) {
    float dirA = pow(ndA, 2.4);
    float dirB = pow(ndB, 2.6) * 0.80;
    float band = exp(-max(0.0, depth - 1.35) / 2.8) * smoothstep(0.30, 1.35, depth);
    vec3 causticCol = mix(env * 1.24, u_isDark > 0.5 ? vec3(0.92, 0.97, 1.0) : vec3(0.90, 0.97, 1.0), u_isDark > 0.5 ? 0.28 : 0.52);
    float envGain = mix(0.28, 1.0, smoothstep(0.03, 0.35, envMax));
    col += causticCol * (fresnelAmt * envGain * effGrad * band * (dirA + dirB));
  }

  // 6. Razor-crisp ~1px feathered diagonal-corner specular ribbon (LensGpu.cs:371-415, LinePx=0.74, Contact=0)
  float w = 0.74;
  float c0 = 1.18 + 0.28 * w;
  float gNorm = max(gLen, 0.5);
  float invG = isJoined > 0.5 ? (1.0 / gNorm) : 1.0;
  float ridge = ridgeAt(ds0 * invG, w, c0)
              + ridgeAt(ds1 * invG, w, c0)
              + ridgeAt(ds2 * invG, w, c0)
              + ridgeAt(ds3 * invG, w, c0);
  float ridgeStraight = ridgeAt(c0 + RIM_SAMPLES[0].y, w, c0)
                      + ridgeAt(c0 + RIM_SAMPLES[1].y, w, c0)
                      + ridgeAt(c0 + RIM_SAMPLES[2].y, w, c0)
                      + ridgeAt(c0 + RIM_SAMPLES[3].y, w, c0);
  float rimMask = min(1.0, ridge / max(ridgeStraight, 1e-4));

  // Light-mode bright-background cool crystal whisper (LensGpu.cs:391-397: crisp edge without dark outline)
  if (u_isDark < 0.5) {
    float brightBg = smoothstep(0.65, 0.94, max(envLuma, 0.84));
    float shadowSide = 1.0 - clamp(ndA * 1.15 + ndB * 0.65, 0.0, 1.0);
    float whisper = brightBg * (0.05 + 0.16 * shadowSide) * rimMask * effGrad;
    col = mix(col, col * vec3(0.80, 0.86, 0.94), whisper);
  }

  if (specAmtMax > 0.0) {
    float angWeight = pow(ndA, 3.0) + 0.70 * pow(ndB, 3.4);
    float cornerBias = 1.0;
    if (isJoined < 0.5) {
      vec2 np = lp / max(halfSize, vec2(1.0));
      float diag = abs(dot(np, rotA * 0.72));
      cornerBias = 0.28 + 0.72 * smoothstep(0.06, 0.84, diag);
    }
    // Whisper-thin 0.09 hairline along flat sides, crisp specular gleam strictly on opposite diagonal corners!
    float lit = 0.09 + 0.91 * angWeight * cornerBias;
    float localBright = max(dot(col, LUMA), envLuma);
    float adapt = u_isDark > 0.5 ? mix(0.72, 1.0, smoothstep(0.04, 0.45, localBright)) : 1.0;
    float specAmt = clamp(specAmtMax * lit * adapt * rimMask * effGrad, 0.0, 1.0);
    vec3 envTint = envMax > 0.04 ? (env / envMax) : vec3(0.94, 0.97, 1.0);
    vec3 specCol = mix(vec3(1.0), envTint, 0.10);
    col = col + (specCol - col) * specAmt;
  }

  // Interleaved gradient noise dither (LensGpu.cs:422): zero 8-bit banding on dark glass
  col += (fract(52.9829189 * fract(dot(p, vec2(0.06711056, 0.00583715)))) - 0.5) / 255.0;
  return clamp(col, 0.0, 1.0);
}

void main() {
  if (u_outerVisible < 0.5 && u_hasThumb < 0.5) {
    fragColor = vec4(0.0);
    return;
  }

  vec2 p = vec2(v_uv.x, 1.0 - v_uv.y) * u_cssSize;
  float dOuter = u_outerVisible > 0.5 ? evalOuter(p) : 1000.0;
  float dThumb = u_hasThumb > 0.5 ? evalThumb(p) : 1000.0;

  // Faint, wide Frostbar GlassShape drop shadow (GlassShape.cs:52, 69, 75)
  float shD = 1000.0;
  if (u_outerVisible > 0.5) {
    shD = min(shD, sdRounded(p - vec2(0.0, 3.0) - u_outerCenter, u_outerHalf, u_outerRadius));
  }
  if (u_hasThumb > 0.5) {
    shD = min(shD, evalThumb(p - vec2(0.0, 2.5)));
  }
  float dropAlpha = shD < 900.0 ? exp(-max(shD, 0.0) * 0.14) * (u_isDark > 0.5 ? 0.24 : 0.09) : 0.0;

  vec4 outCol = vec4(0.0, 0.0, 0.0, dropAlpha);

  // 1. Outer Frostbar Optical Glass Capsule Shell (calm, understated razor ~1px corner specular)
  if (u_outerVisible > 0.5 && dOuter < 2.0) {
    float o0 = -evalOuter(p + RIM_SAMPLES[0]);
    float o1 = -evalOuter(p + RIM_SAMPLES[1]);
    float o2 = -evalOuter(p + RIM_SAMPLES[2]);
    float o3 = -evalOuter(p + RIM_SAMPLES[3]);
    float outerCov = 0.25 * (
      smoothstep(-0.58, 0.58, o0) +
      smoothstep(-0.58, 0.58, o1) +
      smoothstep(-0.58, 0.58, o2) +
      smoothstep(-0.58, 0.58, o3)
    );
    if (outerCov > 0.001) {
      vec2 gO = vec2(
        evalOuter(p + vec2(0.5, 0.0)) - evalOuter(p - vec2(0.5, 0.0)),
        evalOuter(p + vec2(0.0, 0.5)) - evalOuter(p - vec2(0.0, 0.5))
      );
      float oMinHalf = min(u_outerHalf.x, u_outerHalf.y);
      float oRimW = min(10.0, oMinHalf * 0.42);
      float oRimB = oRimW * 0.32;
      vec3 shellCol = shadeFrostbarGlass(
        p, u_outerCenter, u_outerHalf, u_outerRadius,
        dOuter, gO, o0, o1, o2, o3,
        oRimW, oRimB, 1.0, 0.036, 0.16,
        u_isDark > 0.5 ? 0.15 : 0.18,
        u_isDark > 0.5 ? 0.54 : 0.64,
        u_isDark > 0.5 ? 0.08 : 0.12,
        u_isDark > 0.5 ? vec3(0.09, 0.12, 0.18) : vec3(0.96, 0.975, 1.0),
        0.0
      );
      float rimSolid = clamp(1.0 - max(-dOuter, 0.0) / 4.0, 0.0, 1.0);
      float oa = outerCov * mix(u_outerOpacity, 1.0, rimSolid * 0.65);
      vec4 outerSrc = vec4(shellCol * oa, oa);
      outCol = outerSrc + outCol * (1.0 - outerSrc.a);
    }
  }

  // 2. Active Floating Optical Glass Thumb (LensGpu.cs Clear/Piece look + GlassKnob press-swell + LiquidJoin wake)
  if (u_hasThumb > 0.5 && dThumb < 2.0) {
    float t0 = -evalThumb(p + RIM_SAMPLES[0]);
    float t1 = -evalThumb(p + RIM_SAMPLES[1]);
    float t2 = -evalThumb(p + RIM_SAMPLES[2]);
    float t3 = -evalThumb(p + RIM_SAMPLES[3]);
    vec2 gT = vec2(
      evalThumb(p + vec2(0.5, 0.0)) - evalThumb(p - vec2(0.5, 0.0)),
      evalThumb(p + vec2(0.0, 0.5)) - evalThumb(p - vec2(0.0, 0.5))
    );
    float gNormT = max(length(gT), 0.5);
    float aaW = 0.58 * (u_hasWake > 0.5 ? gNormT : 1.0);
    float thumbCov = 0.25 * (
      smoothstep(-aaW, aaW, t0) +
      smoothstep(-aaW, aaW, t1) +
      smoothstep(-aaW, aaW, t2) +
      smoothstep(-aaW, aaW, t3)
    );
    if (thumbCov > 0.001) {
      float tMinHalf = min(u_thumbHalf.x, u_thumbHalf.y);
      float tRimW = min(22.0, tMinHalf * 0.76);
      float tRimB = min(16.0, tRimW * 0.727) * mix(0.85, 1.25, u_press);
      float tMag = mix(1.045, 1.13, u_press);
      float tDisp = mix(0.052, 0.095, u_press);
      // Clean Frostbar GlassTints crystal body: subtle luminous lift in Dark, pure crystal white in Light
      vec3 tTintCol = u_isDark > 0.5 ? vec3(0.76, 0.85, 1.0) : vec3(1.0, 1.0, 1.0);
      float tTintAmt = u_isDark > 0.5
        ? mix(0.11, 0.17, u_press)
        : (u_hasLabels > 0.5 ? mix(0.58, 0.66, u_press) : mix(0.48, 0.58, u_press));
      vec3 lensCol = shadeFrostbarGlass(
        p, u_thumbCenter, u_thumbHalf, u_thumbRadius,
        dThumb, gT, t0, t1, t2, t3,
        tRimW, tRimB, tMag, tDisp, 0.18 * u_press,
        u_isDark > 0.5 ? mix(0.24, 0.34, u_press) : mix(0.28, 0.36, u_press),
        mix(0.80, 0.94, u_press),
        tTintAmt, tTintCol,
        u_hasWake
      );
      vec4 thumbSrc = vec4(lensCol * thumbCov, thumbCov);
      outCol = thumbSrc + outCol * (1.0 - thumbSrc.a);
    }
  }

  fragColor = outCol;
}`;

  function compile(gl, type, src) {
    const sh = gl.createShader(type);
    gl.shaderSource(sh, src);
    gl.compileShader(sh);
    if (!gl.getShaderParameter(sh, gl.COMPILE_STATUS)) {
      gl.deleteShader(sh);
      return null;
    }
    return sh;
  }

  function link(gl, vsSrc, fsSrc) {
    const vs = compile(gl, gl.VERTEX_SHADER, vsSrc);
    const fs = compile(gl, gl.FRAGMENT_SHADER, fsSrc);
    if (!vs || !fs) return null;
    const p = gl.createProgram();
    gl.attachShader(p, vs);
    gl.attachShader(p, fs);
    gl.linkProgram(p);
    gl.deleteShader(vs);
    gl.deleteShader(fs);
    if (!gl.getProgramParameter(p, gl.LINK_STATUS)) {
      gl.deleteProgram(p);
      return null;
    }
    return p;
  }

  function createFbo(gl, w, h) {
    const tex = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, tex);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, w, h, 0, gl.RGBA, gl.UNSIGNED_BYTE, null);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
    const fbo = gl.createFramebuffer();
    gl.bindFramebuffer(gl.FRAMEBUFFER, fbo);
    gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, tex, 0);
    gl.bindFramebuffer(gl.FRAMEBUFFER, null);
    return { fbo, tex };
  }

  function roundedRectPath(ctx, x, y, w, h, r) {
    const rad = Math.min(r, w / 2, h / 2);
    ctx.beginPath();
    ctx.moveTo(x + rad, y);
    ctx.arcTo(x + w, y, x + w, y + h, rad);
    ctx.arcTo(x + w, y + h, x, y + h, rad);
    ctx.arcTo(x, y + h, x, y, rad);
    ctx.arcTo(x, y, x + w, y, rad);
    ctx.closePath();
  }

  const PAD = 18;
  const reducedMotion = window.matchMedia('(prefers-reduced-motion: reduce)');
  const reducedTransparency = window.matchMedia('(prefers-reduced-transparency: reduce)');
  const forcedColors = window.matchMedia('(forced-colors: active)');

  function isDarkContext(container) {
    if (container.closest('.spotlight-dark')) return true;
    const meta = document.querySelector('meta[name="color-scheme"]')?.content;
    if (meta === 'dark') return true;
    if (meta === 'light') return false;
    return window.matchMedia('(prefers-color-scheme: dark)').matches;
  }

  /**
   * Attach a true WebGL2 Optical Glass interactive control onto a segmented pill or navbar.
   * options:
   *  - items: Array<HTMLElement> (buttons or links)
   *  - getActive: () => HTMLElement | null
   *  - onSelect?: (el: HTMLElement) => void  (called on drag-release selection)
   *  - drawLabels: boolean (true for segmented controls -> WebGL2 bends real letters!)
   *  - draggable: boolean (true for segmented controls -> 1:1 grab & drag across items!)
   *  - hoverTracks: boolean (true for navbar -> glass lens glides smoothly behind hovered links)
   *  - outerShellVisible?: () => boolean (false while un-scrolled hero navbar is flat)
   */
  function attachGlassControl(container, options) {
    const canvas = document.createElement('canvas');
    canvas.className = 'lg-gl-canvas';
    canvas.setAttribute('aria-hidden', 'true');
    const gl = canvas.getContext('webgl2', {
      alpha: true,
      premultipliedAlpha: true,
      antialias: false,
      powerPreference: 'high-performance',
    });
    if (!gl) return null;

    let pBg = null;
    let pBlur = null;
    let pMain = null;
    let vao = null;
    let buf = null;
    let srcTex = null;
    let uCache = new Map();
    let fboBg = null;
    let fboV = null;
    let fboH = null;
    let contextLost = false;
    let glReady = false;

    const uLoc = (prog, name) => {
      let m = uCache.get(prog);
      if (!m) { m = new Map(); uCache.set(prog, m); }
      if (!m.has(name)) m.set(name, gl.getUniformLocation(prog, name));
      return m.get(name);
    };

    function initGlResources() {
      if (gl.isContextLost()) return false;
      uCache = new Map();
      fboBg = null;
      fboV = null;
      fboH = null;
      pBg = link(gl, VERT_SRC, BG_FRAG);
      pBlur = link(gl, VERT_SRC, BLUR_FRAG);
      pMain = link(gl, VERT_SRC, MAIN_FRAG);
      if (!pBg || !pBlur || !pMain) return false;

      vao = gl.createVertexArray();
      gl.bindVertexArray(vao);
      buf = gl.createBuffer();
      gl.bindBuffer(gl.ARRAY_BUFFER, buf);
      gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 1, -1, -1, 1, -1, 1, 1, -1, 1, 1]), gl.STATIC_DRAW);
      const loc = gl.getAttribLocation(pBg, 'a_pos');
      gl.enableVertexAttribArray(loc);
      gl.vertexAttribPointer(loc, 2, gl.FLOAT, false, 0, 0);
      gl.bindVertexArray(null);

      srcTex = gl.createTexture();
      gl.bindTexture(gl.TEXTURE_2D, srcTex);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
      gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
      glReady = true;
      return true;
    }

    if (!initGlResources()) return null;

    container.prepend(canvas);

    const bgCanvas = document.createElement('canvas');
    const bgCtx = bgCanvas.getContext('2d');

    let cssW = 0;
    let cssH = 0;
    let texW = 0;
    let texH = 0;
    let dpr = Math.max(window.devicePixelRatio || 1, 2);

    // Spring physics state (in canvas CSS coords, including PAD offset)
    let cx = 0, cy = 0, vx = 0, tx = 0;
    let tw = 80, cw = 80, vw = 0;
    let ch = 40;
    let press = 0, tPress = 0, vPress = 0;
    let wakeX = 0, wakeW = 24, wakeAlpha = 0;
    // LightTurn radians (0 = Frostbar rest key-light (-0.622, -0.783))
    let lightTurn = 0.0, tLightTurn = 0.0;
    let dragging = false;
    let dragPointerId = -1;
    let dragCaptured = false;
    let dragStartX = 0;
    let dragMoved = false;
    let dragOffsetX = 0;
    let lastDragX = 0;
    let lastDragT = 0;
    let dragVelX = 0;
    let hoveredItem = null;
    let initialized = false;
    let rafId = 0;
    let lastT = 0;
    let dirtyBackdrop = true;
    let suppressClickUntil = 0;

    function itemBox(el) {
      const cr = container.getBoundingClientRect();
      const ir = el.getBoundingClientRect();
      return {
        cx: ir.left - cr.left + ir.width / 2 + PAD,
        cy: ir.top - cr.top + ir.height / 2 + PAD,
        w: ir.width,
        h: ir.height,
        left: ir.left - cr.left + PAD,
        top: ir.top - cr.top + PAD,
      };
    }

    function measureAndSyncCanvas() {
      const cr = container.getBoundingClientRect();
      if (cr.width < 16 || cr.height < 16) return false;
      dpr = Math.min(Math.max(window.devicePixelRatio || 1, 2), 2.5);
      const nw = Math.round(cr.width + PAD * 2);
      const nh = Math.round(cr.height + PAD * 2);
      const ntw = Math.max(2, Math.round(nw * dpr));
      const nth = Math.max(2, Math.round(nh * dpr));
      if (nw !== cssW || nh !== cssH || ntw !== texW || nth !== texH || !fboBg) {
        cssW = nw;
        cssH = nh;
        texW = ntw;
        texH = nth;
        canvas.width = texW;
        canvas.height = texH;
        bgCanvas.width = texW;
        bgCanvas.height = texH;
        for (const f of [fboBg, fboV, fboH]) {
          if (f) { gl.deleteFramebuffer(f.fbo); gl.deleteTexture(f.tex); }
        }
        fboBg = createFbo(gl, texW, texH);
        fboV = createFbo(gl, texW, texH);
        fboH = createFbo(gl, texW, texH);
        dirtyBackdrop = true;
      }
      return true;
    }

    function isDisabled() {
      return contextLost || !glReady || gl.isContextLost() || reducedTransparency.matches || forcedColors.matches;
    }

    function paintBackdrop() {
      if (!bgCtx || cssW < 16 || isDisabled()) return;
      const dark = isDarkContext(container);
      const inSpotlight = Boolean(container.closest('.spotlight-dark'));
      bgCtx.save();
      bgCtx.setTransform(dpr, 0, 0, dpr, 0, 0);
      bgCtx.clearRect(0, 0, cssW, cssH);

      // Rich subtle optical base gradient inside capsule so Snell's Law refraction has luminous depth to bend!
      const ox = PAD;
      const oy = PAD;
      const ow = cssW - PAD * 2;
      const oh = cssH - PAD * 2;

      roundedRectPath(bgCtx, ox, oy, ow, oh, oh / 2);
      const grad = bgCtx.createLinearGradient(ox, oy, ox + ow, oy + oh);
      if (inSpotlight) {
        grad.addColorStop(0, '#131B2D');
        grad.addColorStop(0.5, '#0F1524');
        grad.addColorStop(1, '#151E32');
      } else if (dark) {
        grad.addColorStop(0, '#141925');
        grad.addColorStop(0.5, '#10141F');
        grad.addColorStop(1, '#151B28');
      } else {
        grad.addColorStop(0, '#EAEFF6');
        grad.addColorStop(0.5, '#F2F5FA');
        grad.addColorStop(1, '#E8EEF5');
      }
      bgCtx.fillStyle = grad;
      bgCtx.fill();

      // Delicate understated studio light gradient matching Frostbar desktop glass panels
      bgCtx.save();
      bgCtx.clip();
      const band1 = bgCtx.createRadialGradient(ox + ow * 0.25, oy - 6, 2, ox + ow * 0.28, oy + oh * 0.5, ow * 0.50);
      band1.addColorStop(0, dark ? 'rgba(110, 172, 255, 0.14)' : 'rgba(140, 172, 224, 0.07)');
      band1.addColorStop(1, 'rgba(0, 0, 0, 0)');
      bgCtx.fillStyle = band1;
      bgCtx.fillRect(ox, oy, ow, oh);

      const band2 = bgCtx.createRadialGradient(ox + ow * 0.78, oy + oh + 6, 2, ox + ow * 0.76, oy + oh * 0.5, ow * 0.46);
      band2.addColorStop(0, dark ? 'rgba(180, 214, 255, 0.10)' : 'rgba(255, 255, 255, 0.78)');
      band2.addColorStop(1, 'rgba(0, 0, 0, 0)');
      bgCtx.fillStyle = band2;
      bgCtx.fillRect(ox, oy, ow, oh);

      // Subtle hairline optical dividers between segments
      const activeEl = options.getActive();
      if (options.drawLabels && options.items.length > 1) {
        bgCtx.strokeStyle = dark ? 'rgba(255, 255, 255, 0.11)' : 'rgba(15, 23, 42, 0.10)';
        bgCtx.lineWidth = 1;
        for (let i = 0; i < options.items.length - 1; i++) {
          const b1 = itemBox(options.items[i]);
          const b2 = itemBox(options.items[i + 1]);
          const sx = Math.round((b1.left + b1.w + b2.left) / 2) + 0.5;
          bgCtx.beginPath();
          bgCtx.moveTo(sx, oy + 12);
          bgCtx.lineTo(sx, oy + oh - 12);
          bgCtx.stroke();
        }
      }

      // Draw crisp HiDPI typography directly into the refractive texture so the WebGL2 glass thumb
      // literally bends, magnifies, and prism-splits the letters underneath its curved bevel!
      if (options.drawLabels) {
        bgCtx.textAlign = 'center';
        bgCtx.textBaseline = 'middle';
        for (const el of options.items) {
          const b = itemBox(el);
          const isActive = el === activeEl;
          const weight = isActive ? 600 : 500;
          bgCtx.font = `${weight} 14px Inter, "Segoe UI", system-ui, sans-serif`;
          if (dark) {
            bgCtx.fillStyle = isActive ? '#FFFFFF' : '#C4CDE0';
          } else {
            bgCtx.fillStyle = isActive ? '#090E1A' : '#262F40';
          }
          bgCtx.fillText(el.textContent.trim(), b.cx, b.cy + 0.5);
        }
      }
      bgCtx.restore();
      bgCtx.restore();

      gl.bindTexture(gl.TEXTURE_2D, srcTex);
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, bgCanvas);
      dirtyBackdrop = false;
    }

    function drawQuad() {
      gl.bindVertexArray(vao);
      gl.drawArrays(gl.TRIANGLES, 0, 6);
    }

    function renderFrame(now) {
      rafId = 0;
      if (isDisabled()) return;
      if (!measureAndSyncCanvas()) return;
      if (dirtyBackdrop) paintBackdrop();

      const dt = Math.min(0.032, Math.max(0.004, (now - lastT) / 1000 || 0.016));
      lastT = now;

      const rawTarget = (options.hoverTracks && hoveredItem) || options.getActive();
      const targetEl = rawTarget && rawTarget.getBoundingClientRect().width > 4 ? rawTarget : null;
      const hasThumb = Boolean(targetEl);
      if (targetEl && !dragging) {
        const b = itemBox(targetEl);
        tx = b.cx;
        cy = b.cy;
        tw = b.w;
        ch = b.h;
        if (!initialized) {
          cx = tx;
          cw = tw;
          wakeX = cx;
          wakeW = cw * 0.45;
          initialized = true;
        }
      }

      let moving = false;
      if (!dragging) {
        if (reducedMotion.matches) {
          cx = tx; cw = tw; vx = vw = 0;
          press = tPress; vPress = 0;
          lightTurn = tLightTurn;
        } else {
          const stiff = 310;
          const damp = 24;
          const ax = (tx - cx) * stiff - vx * damp;
          vx += ax * dt;
          cx += vx * dt;

          const aw = (tw - cw) * 320 - vw * 27;
          vw += aw * dt;
          cw += vw * dt;

          const ap = (tPress - press) * 360 - vPress * 26;
          vPress += ap * dt;
          press += vPress * dt;

          lightTurn += (tLightTurn - lightTurn) * Math.min(1, dt * 10);

          // LiquidJoin wake droplet trails slightly behind fast flight and merges via smin
          wakeX += (cx - wakeX) * Math.min(1, dt * 15);
          const speedNorm = Math.min(1, Math.abs(vx) / 900);
          wakeAlpha += (speedNorm - wakeAlpha) * Math.min(1, dt * 14);
          wakeW = Math.max(22, cw * (0.42 + speedNorm * 0.18));

          if (
            Math.abs(tx - cx) > 0.12 || Math.abs(vx) > 0.6 ||
            Math.abs(tw - cw) > 0.12 || Math.abs(vw) > 0.6 ||
            Math.abs(tPress - press) > 0.005 || Math.abs(vPress) > 0.02 ||
            Math.abs(tLightTurn - lightTurn) > 0.006 ||
            wakeAlpha > 0.02
          ) {
            moving = true;
          } else {
            cx = tx; cw = tw; vx = vw = 0;
            press = tPress; vPress = 0;
            lightTurn = tLightTurn;
            wakeAlpha = 0;
          }
        }
      } else {
        const ap = (tPress - press) * 380 - vPress * 26;
        vPress += ap * dt;
        press += vPress * dt;
        wakeX += (cx - wakeX) * Math.min(1, dt * 16);
        const dragSpeed = Math.min(1, Math.abs(dragVelX) / 850);
        wakeAlpha += (Math.max(0.25, dragSpeed) - wakeAlpha) * Math.min(1, dt * 14);
        lightTurn += (tLightTurn - lightTurn) * Math.min(1, dt * 12);
        moving = true;
      }

      // Frostbar KnobStretch (PerSpeed=0.3, Thins=0.3) + subtle GlassKnob press swell
      const activeVel = dragging ? dragVelX : vx;
      const knobStretch = Math.min(0.24, (Math.abs(activeVel) / 1000) * 0.22);
      const swell = Math.max(0, press);
      const dynW = cw * (1 + knobStretch + swell * 0.08);
      const dynH = ch * (1 - knobStretch * 0.30 + swell * 0.11);
      const dynR = Math.min(dynW, dynH) * 0.5;
      const darkFlag = isDarkContext(container) ? 1.0 : 0.0;
      const outerVis = options.outerShellVisible ? (options.outerShellVisible() ? 1.0 : 0.0) : 1.0;
      const showThumb = hasThumb && outerVis > 0.5;

      gl.viewport(0, 0, texW, texH);

      // Pass 1: Background + Faint Frostbar GlassShape Shadow
      gl.bindFramebuffer(gl.FRAMEBUFFER, fboBg.fbo);
      gl.useProgram(pBg);
      gl.activeTexture(gl.TEXTURE0);
      gl.bindTexture(gl.TEXTURE_2D, srcTex);
      gl.uniform1i(uLoc(pBg, 'u_tex'), 0);
      gl.uniform2f(uLoc(pBg, 'u_cssSize'), cssW, cssH);
      gl.uniform2f(uLoc(pBg, 'u_thumbCenter'), cx, cy);
      gl.uniform2f(uLoc(pBg, 'u_thumbHalf'), dynW * 0.5, dynH * 0.5);
      gl.uniform1f(uLoc(pBg, 'u_thumbRadius'), dynR);
      gl.uniform2f(uLoc(pBg, 'u_wakeCenter'), wakeX, cy);
      gl.uniform2f(uLoc(pBg, 'u_wakeHalf'), wakeW * 0.5, dynH * 0.36);
      gl.uniform1f(uLoc(pBg, 'u_mergeK'), 12.0 * wakeAlpha);
      gl.uniform1f(uLoc(pBg, 'u_hasWake'), wakeAlpha > 0.03 ? 1.0 : 0.0);
      gl.uniform1f(uLoc(pBg, 'u_hasThumb'), showThumb ? 1.0 : 0.0);
      gl.uniform1f(uLoc(pBg, 'u_shadowAlpha'), darkFlag > 0.5 ? 0.12 : 0.06);
      drawQuad();

      // Pass 2 & 3: Separable Gaussian Blur (crisp frost pyramid stand-in)
      const blurR = Math.round((1.4 + swell * 1.4) * dpr);
      gl.bindFramebuffer(gl.FRAMEBUFFER, fboV.fbo);
      gl.useProgram(pBlur);
      gl.activeTexture(gl.TEXTURE0);
      gl.bindTexture(gl.TEXTURE_2D, fboBg.tex);
      gl.uniform1i(uLoc(pBlur, 'u_prev'), 0);
      gl.uniform2f(uLoc(pBlur, 'u_texSize'), texW, texH);
      gl.uniform2f(uLoc(pBlur, 'u_dir'), 0.0, 1.0);
      gl.uniform1i(uLoc(pBlur, 'u_radius'), blurR);
      drawQuad();

      gl.bindFramebuffer(gl.FRAMEBUFFER, fboH.fbo);
      gl.bindTexture(gl.TEXTURE_2D, fboV.tex);
      gl.uniform2f(uLoc(pBlur, 'u_dir'), 1.0, 0.0);
      drawQuad();

      // Pass 4: Frostbar LensGpu Optical Glass Composite
      gl.bindFramebuffer(gl.FRAMEBUFFER, null);
      gl.clearColor(0, 0, 0, 0);
      gl.clear(gl.COLOR_BUFFER_BIT);
      gl.useProgram(pMain);
      gl.activeTexture(gl.TEXTURE0);
      gl.bindTexture(gl.TEXTURE_2D, fboBg.tex);
      gl.uniform1i(uLoc(pMain, 'u_bg'), 0);
      gl.activeTexture(gl.TEXTURE1);
      gl.bindTexture(gl.TEXTURE_2D, fboH.tex);
      gl.uniform1i(uLoc(pMain, 'u_blur'), 1);
      gl.uniform2f(uLoc(pMain, 'u_cssSize'), cssW, cssH);
      gl.uniform2f(uLoc(pMain, 'u_outerCenter'), cssW * 0.5, cssH * 0.5);
      gl.uniform2f(uLoc(pMain, 'u_outerHalf'), (cssW - PAD * 2) * 0.5, (cssH - PAD * 2) * 0.5);
      gl.uniform1f(uLoc(pMain, 'u_outerRadius'), (cssH - PAD * 2) * 0.5);
      gl.uniform2f(uLoc(pMain, 'u_thumbCenter'), cx, cy);
      gl.uniform2f(uLoc(pMain, 'u_thumbHalf'), dynW * 0.5, dynH * 0.5);
      gl.uniform1f(uLoc(pMain, 'u_thumbRadius'), dynR);
      gl.uniform2f(uLoc(pMain, 'u_wakeCenter'), wakeX, cy);
      gl.uniform2f(uLoc(pMain, 'u_wakeHalf'), wakeW * 0.5, dynH * 0.36);
      gl.uniform1f(uLoc(pMain, 'u_mergeK'), 12.0 * wakeAlpha);
      gl.uniform1f(uLoc(pMain, 'u_hasWake'), wakeAlpha > 0.03 ? 1.0 : 0.0);
      gl.uniform1f(uLoc(pMain, 'u_hasThumb'), showThumb ? 1.0 : 0.0);
      gl.uniform1f(uLoc(pMain, 'u_isDark'), darkFlag);
      gl.uniform1f(uLoc(pMain, 'u_press'), Math.max(0, Math.min(1.2, press)));
      gl.uniform1f(uLoc(pMain, 'u_lightTurn'), lightTurn + swell * 0.16);
      gl.uniform1f(uLoc(pMain, 'u_outerVisible'), outerVis);
      gl.uniform1f(uLoc(pMain, 'u_outerOpacity'), options.drawLabels ? 1.0 : 0.86);
      gl.uniform1f(uLoc(pMain, 'u_hasLabels'), options.drawLabels ? 1.0 : 0.0);
      drawQuad();

      if (moving) {
        rafId = requestAnimationFrame(renderFrame);
      }
    }

    function kick(repaint) {
      if (repaint) dirtyBackdrop = true;
      if (isDisabled()) return;
      if (!rafId) {
        lastT = performance.now();
        rafId = requestAnimationFrame(renderFrame);
      }
    }

    // Subtle LightTurn key-light rotation across capsule on pointer motion (Lens.cs:248)
    container.addEventListener(
      'pointermove',
      (e) => {
        if (reducedMotion.matches || isDisabled()) return;
        const r = container.getBoundingClientRect();
        if (r.width <= 0) return;
        const nx = ((e.clientX - r.left) / r.width - 0.5) * 2;
        tLightTurn = nx * 0.34;
        kick(false);
      },
      { passive: true }
    );

    container.addEventListener(
      'pointerleave',
      () => {
        tLightTurn = 0.0;
        if (options.hoverTracks) {
          hoveredItem = null;
        }
        kick(false);
      },
      { passive: true }
    );

    if (options.hoverTracks) {
      for (const el of options.items) {
        el.addEventListener('pointerenter', () => {
          hoveredItem = el;
          kick(false);
        });
      }
    }

    // Direct 1:1 Pointer Grab-and-Drag + Press-Swell on Segmented Controls!
    // Capture pointer ONLY once drag exceeds 6px so ordinary clicks always reach the target <button>.
    if (options.draggable) {
      const onDragMove = (e) => {
        if (!dragging || e.pointerId !== dragPointerId) return;
        if (!dragMoved && Math.abs(e.clientX - dragStartX) > 6) {
          dragMoved = true;
          try {
            container.setPointerCapture(dragPointerId);
            dragCaptured = true;
          } catch {
            dragCaptured = false;
          }
        }
        if (!dragMoved) return;
        const r = container.getBoundingClientRect();
        const minX = itemBox(options.items[0]).cx;
        const maxX = itemBox(options.items[options.items.length - 1]).cx;
        const rawX = e.clientX - r.left + PAD - dragOffsetX;
        // Soft rubber-band resistance past capsule ends
        let clampedX = rawX;
        if (rawX < minX) {
          const over = minX - rawX;
          clampedX = minX - (over * 24 * 0.55) / (24 + 0.55 * over);
        } else if (rawX > maxX) {
          const over = rawX - maxX;
          clampedX = maxX + (over * 24 * 0.55) / (24 + 0.55 * over);
        }
        const now = performance.now();
        const dt = Math.max(4, now - lastDragT) / 1000;
        dragVelX = (clampedX - lastDragX) / dt;
        lastDragX = clampedX;
        lastDragT = now;
        cx = clampedX;

        // Smoothly interpolate thumb width toward nearest segment underneath the lens
        let nearest = options.items[0];
        let bestD = Infinity;
        for (const el of options.items) {
          const b = itemBox(el);
          const d = Math.abs(b.cx - cx);
          if (d < bestD) { bestD = d; nearest = el; }
        }
        const nb = itemBox(nearest);
        cw += (nb.w - cw) * 0.25;
        kick(false);
      };

      const finishDrag = (e) => {
        if (!dragging || e.pointerId !== dragPointerId) return;
        dragging = false;
        tPress = 0;
        window.removeEventListener('pointermove', onDragMove);
        window.removeEventListener('pointerup', finishDrag);
        window.removeEventListener('pointercancel', finishDrag);
        if (dragMoved) {
          // Momentum projection (exponential decay) to pick destination segment
          const projected = cx + (dragVelX / 1000) * 0.99 / (1 - 0.99) * 0.35;
          let best = options.items[0];
          let bestD = Infinity;
          for (const el of options.items) {
            const b = itemBox(el);
            const d = Math.abs(b.cx - projected);
            if (d < bestD) { bestD = d; best = el; }
          }
          vx = dragVelX;
          suppressClickUntil = performance.now() + 260;
          if (options.onSelect) options.onSelect(best);
        }
        if (dragCaptured) {
          try {
            if (container.hasPointerCapture(dragPointerId)) container.releasePointerCapture(dragPointerId);
          } catch {
            // Pointer capture already released
          }
          dragCaptured = false;
        }
        dragPointerId = -1;
        kick(true);
      };

      container.addEventListener('pointerdown', (e) => {
        if (e.button !== 0 || reducedMotion.matches || isDisabled()) return;
        // On touch devices inside a horizontally overflowing scroll track (e.g. 5-tab bar on mobile),
        // yield horizontal swipe to native smooth touch scrolling so off-screen tabs stay reachable.
        if (e.pointerType === 'touch') {
          const scroller = container.closest('.glass-segments-scroll');
          if (scroller && scroller.scrollWidth > scroller.clientWidth + 4) return;
        }
        const r = container.getBoundingClientRect();
        const localX = e.clientX - r.left + PAD;
        tPress = 1.0;
        dragStartX = e.clientX;
        dragPointerId = e.pointerId;
        dragMoved = false;
        dragCaptured = false;
        dragVelX = 0;
        lastDragX = localX;
        lastDragT = performance.now();

        if (Math.abs(localX - cx) <= cw * 0.55) {
          dragOffsetX = localX - cx;
        } else {
          dragOffsetX = 0;
        }
        dragging = true;
        window.addEventListener('pointermove', onDragMove);
        window.addEventListener('pointerup', finishDrag);
        window.addEventListener('pointercancel', finishDrag);
        kick(false);
      });

      container.addEventListener(
        'click',
        (e) => {
          if (performance.now() < suppressClickUntil) {
            e.stopPropagation();
            e.preventDefault();
          }
        },
        true
      );
    }

    const syncVisualState = () => {
      const disabled = isDisabled();
      container.classList.toggle('is-gl-control', !disabled);
      if (options.drawLabels) container.classList.toggle('is-gl-labels', !disabled);
      canvas.hidden = disabled;
      if (disabled) {
        if (rafId) {
          cancelAnimationFrame(rafId);
          rafId = 0;
        }
      } else {
        initialized = false;
        dirtyBackdrop = true;
        kick(true);
      }
    };

    canvas.addEventListener('webglcontextlost', (e) => {
      e.preventDefault();
      contextLost = true;
      glReady = false;
      fboBg = null;
      fboV = null;
      fboH = null;
      syncVisualState();
    });

    canvas.addEventListener('webglcontextrestored', () => {
      contextLost = false;
      if (initGlResources()) {
        syncVisualState();
      } else {
        glReady = false;
        syncVisualState();
      }
    });

    reducedTransparency.addEventListener('change', syncVisualState);
    forcedColors.addEventListener('change', syncVisualState);

    if ('ResizeObserver' in window) {
      const ro = new ResizeObserver(() => {
        initialized = false;
        kick(true);
      });
      ro.observe(container);
    }
    if (document.fonts) {
      document.fonts.ready.then(() => {
        initialized = false;
        kick(true);
      });
    }
    syncVisualState();

    return {
      sync(pulse = false) {
        if (pulse && !reducedMotion.matches) {
          press = Math.max(press, 0.55);
          tPress = 0;
        }
        kick(true);
      },
      refreshTheme() {
        kick(true);
      },
      resetSnap() {
        initialized = false;
        kick(true);
      },
    };
  }

  window.FrostbarLiquidGlassUI = { attach: attachGlassControl };
})();
