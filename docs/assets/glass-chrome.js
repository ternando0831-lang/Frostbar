/* Frostbar 2.0 Snell's Law Optical Chrome Refraction & Specular Tracking
   Applies physically-curved Snell's Law rim displacement + RGB chromatic dispersion
   via SVG <feDisplacementMap> backdrop-filter on Chromium, with clean frosted fallback
   on Safari/Firefox and automatic opt-out under prefers-reduced-transparency. */

(() => {
  'use strict';

  const SVG_NS = 'http://www.w3.org/2000/svg';
  const reducedMotion = window.matchMedia('(prefers-reduced-motion: reduce)');
  const reducedTransparency = window.matchMedia('(prefers-reduced-transparency: reduce)');
  let defs = null;
  let seq = 0;
  const applied = new WeakMap();

  function isChromium() {
    const brands = navigator.userAgentData?.brands;
    if (brands && brands.some((b) => /Chromium/i.test(b.brand))) return true;
    const ua = navigator.userAgent;
    return /Chrome\/\d+/.test(ua) && !/Firefox|FxiOS|EdgiOS|CriOS/.test(ua);
  }

  function supportsBackdropSvg() {
    if (!isChromium()) return false;
    if (reducedTransparency.matches) return false;
    return Boolean(window.CSS && CSS.supports('backdrop-filter', 'url(#a)'));
  }

  function ensureDefs() {
    if (defs) return defs;
    const svg = document.createElementNS(SVG_NS, 'svg');
    svg.setAttribute('aria-hidden', 'true');
    svg.setAttribute('width', '0');
    svg.setAttribute('height', '0');
    svg.style.cssText = 'position:absolute;width:0;height:0;overflow:hidden;pointer-events:none';
    defs = document.createElementNS(SVG_NS, 'defs');
    svg.appendChild(defs);
    document.body.appendChild(svg);
    return defs;
  }

  function roundedRectField(x, y, hw, hh, r) {
    const ax = Math.abs(x);
    const ay = Math.abs(y);
    const qx = ax - (hw - r);
    const qy = ay - (hh - r);
    const sx = x < 0 ? -1 : 1;
    const sy = y < 0 ? -1 : 1;
    if (qx > 0 && qy > 0) {
      const len = Math.hypot(qx, qy) || 1;
      return { d: len - r, nx: (qx / len) * sx, ny: (qy / len) * sy };
    }
    if (qx > qy) return { d: qx - r, nx: sx, ny: 0 };
    return { d: qy - r, nx: 0, ny: sy };
  }

  // Exact Snell's Law optical bezel curve (matches liquid-glass-studio shader formula)
  function buildSnellDisplacementMap(w, h, radius, bezel, ior) {
    const canvas = document.createElement('canvas');
    canvas.width = w;
    canvas.height = h;
    const ctx = canvas.getContext('2d');
    const img = ctx.createImageData(w, h);
    const data = img.data;
    const hw = w / 2;
    const hh = h / 2;
    const maxEdge = Math.max(0.001, -Math.tan(Math.asin(Math.min(0.99, 1 / ior)) - Math.PI * 0.48));

    for (let py = 0; py < h; py++) {
      for (let px = 0; px < w; px++) {
        const f = roundedRectField(px + 0.5 - hw, py + 0.5 - hh, hw, hh, radius);
        const inside = -f.d;
        let vx = 0;
        let vy = 0;
        if (inside < bezel && inside > -1) {
          const xRatio = Math.max(0, Math.min(0.985, 1 - Math.max(0, inside) / bezel));
          const thetaI = Math.asin(xRatio * xRatio);
          const thetaT = Math.asin(Math.min(0.99, Math.sin(thetaI) / ior));
          const bend = Math.min(1, (-Math.tan(thetaT - thetaI)) / maxEdge);
          vx = -f.nx * bend;
          vy = -f.ny * bend;
        }
        const i = (py * w + px) * 4;
        data[i] = Math.round(128 + Math.max(-1, Math.min(1, vx)) * 127);
        data[i + 1] = Math.round(128 + Math.max(-1, Math.min(1, vy)) * 127);
        data[i + 2] = 128;
        data[i + 3] = 255;
      }
    }
    ctx.putImageData(img, 0, 0);
    return canvas.toDataURL('image/png');
  }

  function readNum(el, attr, fallback) {
    const v = parseFloat(el.getAttribute(attr));
    return Number.isFinite(v) ? v : fallback;
  }

  function clearElement(el) {
    const prev = applied.get(el);
    if (prev) {
      const old = document.getElementById(prev.id);
      if (old) old.remove();
      applied.delete(el);
    }
    el.style.removeProperty('backdrop-filter');
    el.style.removeProperty('-webkit-backdrop-filter');
    el.classList.remove('is-refracting');
  }

  function applyElement(el) {
    if (!supportsBackdropSvg()) {
      clearElement(el);
      return;
    }
    const rect = el.getBoundingClientRect();
    const w = Math.round(rect.width);
    const h = Math.round(rect.height);
    if (w < 16 || h < 16) return;

    const cs = getComputedStyle(el);
    const radius = Math.min(parseFloat(cs.borderTopLeftRadius) || 0, w / 2, h / 2);
    const strength = Math.max(0, Math.min(2, readNum(el, 'data-refract', 1)));
    const bezel = Math.min(readNum(el, 'data-refract-bezel', Math.max(8, Math.min(18, radius * 0.5 || 12))), Math.min(w, h) * 0.34);
    const blur = readNum(el, 'data-refract-blur', el.classList.contains('glass-clear') ? 1.5 : 12);
    const dispersion = Math.max(0, Math.min(0.18, readNum(el, 'data-refract-dispersion', 0.06)));
    const ior = readNum(el, 'data-refract-ior', 1.42);
    const scale = Math.round(bezel * 1.25 * strength);

    const key = [w, h, radius.toFixed(1), bezel.toFixed(1), scale, blur, dispersion, ior].join('|');
    const prev = applied.get(el);
    if (prev && prev.key === key) return;

    const id = prev ? prev.id : `fb-refract-${++seq}`;
    const existing = document.getElementById(id);
    if (existing) existing.remove();

    const filter = document.createElementNS(SVG_NS, 'filter');
    filter.setAttribute('id', id);
    filter.setAttribute('x', '0');
    filter.setAttribute('y', '0');
    filter.setAttribute('width', String(w));
    filter.setAttribute('height', String(h));
    filter.setAttribute('filterUnits', 'userSpaceOnUse');
    filter.setAttribute('color-interpolation-filters', 'sRGB');

    const node = (tag, attrs) => {
      const n = document.createElementNS(SVG_NS, tag);
      for (const [k, v] of Object.entries(attrs)) n.setAttribute(k, String(v));
      filter.appendChild(n);
      return n;
    };

    node('feImage', {
      href: buildSnellDisplacementMap(w, h, radius, bezel, ior),
      x: 0,
      y: 0,
      width: w,
      height: h,
      preserveAspectRatio: 'none',
      result: 'raw',
    });
    node('feGaussianBlur', { in: 'raw', stdDeviation: Math.max(1.2, bezel * 0.2).toFixed(1), result: 'map' });

    if (dispersion > 0) {
      const channels = [
        { c: 'r', s: scale * (1 + dispersion), m: '1 0 0 0 0  0 0 0 0 0  0 0 0 0 0  0 0 0 1 0' },
        { c: 'g', s: scale, m: '0 0 0 0 0  0 1 0 0 0  0 0 0 0 0  0 0 0 1 0' },
        { c: 'b', s: scale * (1 - dispersion), m: '0 0 0 0 0  0 0 0 0 0  0 0 1 0 0  0 0 0 1 0' },
      ];
      for (const ch of channels) {
        node('feDisplacementMap', {
          in: 'SourceGraphic',
          in2: 'map',
          scale: ch.s.toFixed(2),
          xChannelSelector: 'R',
          yChannelSelector: 'G',
          result: `d${ch.c}`,
        });
        node('feColorMatrix', { in: `d${ch.c}`, type: 'matrix', values: ch.m, result: ch.c });
      }
      node('feComposite', { in: 'r', in2: 'g', operator: 'arithmetic', k1: 0, k2: 1, k3: 1, k4: 0, result: 'rg' });
      node('feComposite', { in: 'rg', in2: 'b', operator: 'arithmetic', k1: 0, k2: 1, k3: 1, k4: 0 });
    } else {
      node('feDisplacementMap', {
        in: 'SourceGraphic',
        in2: 'map',
        scale: String(scale),
        xChannelSelector: 'R',
        yChannelSelector: 'G',
      });
    }

    ensureDefs().appendChild(filter);
    const val = `url(#${id}) blur(${blur}px) saturate(175%)`;
    el.style.setProperty('backdrop-filter', val);
    el.style.setProperty('-webkit-backdrop-filter', val);
    el.classList.add('is-refracting');
    applied.set(el, { id, key });
  }

  function initChrome() {
    const refractEls = [...document.querySelectorAll('[data-refract]')];
    if ('ResizeObserver' in window) {
      const ro = new ResizeObserver((entries) => {
        for (const entry of entries) applyElement(entry.target);
      });
      for (const el of refractEls) {
        applyElement(el);
        ro.observe(el);
      }
    } else {
      for (const el of refractEls) applyElement(el);
    }

    // Pointer-following specular sheen across optical chrome
    for (const el of document.querySelectorAll('.lg-chrome')) {
      el.addEventListener(
        'pointermove',
        (e) => {
          if (reducedMotion.matches) return;
          const r = el.getBoundingClientRect();
          el.style.setProperty('--mx', `${(e.clientX - r.left).toFixed(1)}px`);
          el.style.setProperty('--my', `${(e.clientY - r.top).toFixed(1)}px`);
        },
        { passive: true }
      );
    }

    reducedTransparency.addEventListener('change', () => {
      for (const el of refractEls) applyElement(el);
    });
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', initChrome, { once: true });
  } else {
    initChrome();
  }
})();
