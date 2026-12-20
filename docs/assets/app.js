(() => {
  'use strict';

  const STORAGE_KEY = 'color-scheme';
  const metaScheme = document.querySelector('meta[name="color-scheme"]');
  const darkQuery = window.matchMedia('(prefers-color-scheme: dark)');
  const reducedMotion = window.matchMedia('(prefers-reduced-motion: reduce)');
  const glControllers = [];

  // 1. Two-state Theme Toggle (Modern Web Guidance: reverts cleanly to system preference)
  function getStoredScheme() {
    try {
      const v = localStorage.getItem(STORAGE_KEY);
      return v === 'light' || v === 'dark' ? v : null;
    } catch {
      return null;
    }
  }

  function getRenderedScheme() {
    const stored = getStoredScheme();
    if (stored) return stored;
    const metaVal = metaScheme?.content;
    if (metaVal === 'light' || metaVal === 'dark') return metaVal;
    return darkQuery.matches ? 'dark' : 'light';
  }

  function refreshAllGlass() {
    for (const ctrl of glControllers) ctrl.refreshTheme();
  }

  function applyScheme(stored) {
    if (metaScheme) {
      metaScheme.content = stored ?? 'light dark';
    }
    syncHeroVideos();
    updateThemeButtons();
    refreshAllGlass();
  }

  function updateThemeButtons() {
    const current = getRenderedScheme();
    const label = current === 'dark' ? 'Switch to light theme' : 'Switch to dark theme';
    for (const btn of document.querySelectorAll('[data-theme-toggle]')) {
      btn.setAttribute('aria-label', label);
      btn.setAttribute('title', label);
    }
  }

  for (const btn of document.querySelectorAll('[data-theme-toggle]')) {
    btn.addEventListener('click', () => {
      const current = getRenderedScheme();
      const target = current === 'dark' ? 'light' : 'dark';
      const system = darkQuery.matches ? 'dark' : 'light';
      try {
        if (target === system) {
          localStorage.removeItem(STORAGE_KEY);
          applyScheme(null);
        } else {
          localStorage.setItem(STORAGE_KEY, target);
          applyScheme(target);
        }
      } catch {
        applyScheme(target);
      }
    });
  }

  window.addEventListener('storage', (e) => {
    if (e.key === STORAGE_KEY) applyScheme(getStoredScheme());
  });

  darkQuery.addEventListener('change', () => {
    if (!getStoredScheme()) {
      syncHeroVideos();
      updateThemeButtons();
      refreshAllGlass();
    }
  });

  // 2. Floating WebGL2 Optical Glass Navbar + Scroll Separation + Top Scroll Edge Veil
  const header = document.querySelector('.site-header');
  const navBar = document.querySelector('.nav-bar');
  const navLinks = [...document.querySelectorAll('.nav-links a')];
  let navGlassCtrl = null;
  if (navBar && window.FrostbarLiquidGlassUI) {
    navGlassCtrl = window.FrostbarLiquidGlassUI.attach(navBar, {
      items: navLinks,
      getActive: () => navLinks.find((a) => a.getAttribute('aria-current') === 'page') || navLinks[0] || null,
      drawLabels: false,
      draggable: false,
      hoverTracks: true,
      outerShellVisible: () =>
        Boolean(header?.classList.contains('is-scrolled') || document.body.classList.contains('page-docs')),
    });
    if (navGlassCtrl) glControllers.push(navGlassCtrl);
  }

  if (header && !document.body.classList.contains('page-docs')) {
    const syncHeader = () => {
      const scrolled = window.scrollY > 24;
      const changed = header.classList.contains('is-scrolled') !== scrolled;
      header.classList.toggle('is-scrolled', scrolled);
      document.body.classList.toggle('has-scrolled', scrolled);
      if (changed && navGlassCtrl) navGlassCtrl.sync(false);
    };
    window.addEventListener('scroll', syncHeader, { passive: true });
    syncHeader();
  }

  // Mobile Menu Drawer
  const menuBtn = document.querySelector('[data-menu-toggle]');
  const drawer = document.querySelector('[data-mobile-drawer]');
  if (menuBtn && drawer) {
    menuBtn.addEventListener('click', () => {
      const open = drawer.classList.toggle('is-open');
      menuBtn.setAttribute('aria-expanded', String(open));
    });
    for (const link of drawer.querySelectorAll('a')) {
      link.addEventListener('click', () => {
        drawer.classList.remove('is-open');
        menuBtn.setAttribute('aria-expanded', 'false');
      });
    }
    document.addEventListener('keydown', (e) => {
      if (e.key === 'Escape' && drawer.classList.contains('is-open')) {
        drawer.classList.remove('is-open');
        menuBtn.setAttribute('aria-expanded', 'false');
        menuBtn.focus();
      }
    });
  }

  // 3. Video Playback, Lazy Loading Fallback, Reduced Motion & WCAG 2.2.2 Pause/Play Buttons
  const userPaused = new WeakSet();

  function updateVideoButton(video) {
    const frame = video.closest('.media-frame');
    const btn = frame?.querySelector('.video-toggle');
    if (!btn) return;
    const paused = video.paused;
    btn.dataset.paused = String(paused);
    btn.setAttribute('aria-label', paused ? 'Play video' : 'Pause video');
    btn.setAttribute('title', paused ? 'Play' : 'Pause');
  }

  function hydrateVideo(video) {
    if (video.dataset.hydrated) return;
    let changed = false;
    for (const source of video.querySelectorAll('source[data-src]')) {
      source.src = source.dataset.src;
      delete source.dataset.src;
      changed = true;
    }
    if (changed) {
      video.preload = 'auto';
      video.load();
    }
    video.dataset.hydrated = '1';
  }

  function isElementVisible(el) {
    return el.offsetParent !== null && !el.closest('[hidden]');
  }

  function playIfAllowed(video) {
    if (reducedMotion.matches || userPaused.has(video) || !isElementVisible(video)) return;
    hydrateVideo(video);
    const p = video.play();
    if (p && typeof p.catch === 'function') {
      p.catch(() => updateVideoButton(video));
    }
  }

  function syncHeroVideos() {
    const scheme = getRenderedScheme();
    const lightV = document.querySelector('.hero-media-light video');
    const darkV = document.querySelector('.hero-media-dark video');
    if (lightV && darkV) {
      if (scheme === 'dark') {
        lightV.pause();
        playIfAllowed(darkV);
      } else {
        darkV.pause();
        playIfAllowed(lightV);
      }
      updateVideoButton(lightV);
      updateVideoButton(darkV);
    }
  }

  const allVideos = [...document.querySelectorAll('video[data-stage-video]')];
  for (const video of allVideos) {
    const frame = video.closest('.media-frame');
    const btn = frame?.querySelector('.video-toggle');
    if (btn) {
      btn.addEventListener('click', () => {
        if (video.paused) {
          userPaused.delete(video);
          hydrateVideo(video);
          const p = video.play();
          if (p && typeof p.catch === 'function') {
            p.catch(() => updateVideoButton(video));
          }
        } else {
          userPaused.add(video);
          video.pause();
        }
        updateVideoButton(video);
      });
    }
    video.addEventListener('play', () => updateVideoButton(video));
    video.addEventListener('pause', () => updateVideoButton(video));
    updateVideoButton(video);
  }

  if (allVideos.length > 0 && 'IntersectionObserver' in window) {
    const videoObserver = new IntersectionObserver(
      (entries) => {
        for (const entry of entries) {
          const video = entry.target;
          if (entry.isIntersecting) {
            hydrateVideo(video);
            playIfAllowed(video);
          } else {
            video.pause();
          }
          updateVideoButton(video);
        }
      },
      { rootMargin: '200px 0px', threshold: 0.15 }
    );
    for (const v of allVideos) videoObserver.observe(v);
  }

  // Fallback CSS Physics Spring Pill when WebGL2 is unavailable
  function attachFallbackSpring(container, getActiveBtn) {
    const pill = document.createElement('span');
    pill.className = 'seg-indicator';
    pill.setAttribute('aria-hidden', 'true');
    container.prepend(pill);
    container.classList.add('has-indicator');

    let x = 0, vx = 0, tx = 0, w = 0, vw = 0, tw = 0, raf = 0, lastT = 0;

    function snap(btn) {
      if (!btn) return;
      x = tx = btn.offsetLeft;
      w = tw = btn.offsetWidth;
      vx = vw = 0;
      pill.style.transform = `translate3d(${x.toFixed(2)}px, 0, 0)`;
      pill.style.width = `${w.toFixed(2)}px`;
    }

    function step(now) {
      const dt = Math.min(0.032, (now - lastT) / 1000 || 0.016);
      lastT = now;
      vx += ((tx - x) * 340 - vx * 32) * dt;
      x += vx * dt;
      vw += ((tw - w) * 340 - vw * 32) * dt;
      w += vw * dt;
      const speed = Math.min(1, Math.abs(vx) / 1350);
      pill.style.transform = `translate3d(${x.toFixed(2)}px, 0, 0) scale(${(1 + speed * 0.05).toFixed(4)}, ${(1 - speed * 0.032).toFixed(4)})`;
      pill.style.width = `${Math.max(20, w).toFixed(2)}px`;
      if (Math.abs(tx - x) < 0.15 && Math.abs(vx) < 0.5 && Math.abs(tw - w) < 0.15 && Math.abs(vw) < 0.5) {
        snap(getActiveBtn());
        raf = 0;
        return;
      }
      raf = requestAnimationFrame(step);
    }

    function moveTo(btn) {
      if (!btn) return;
      if (reducedMotion.matches) { snap(btn); return; }
      tx = btn.offsetLeft;
      tw = btn.offsetWidth;
      if (!raf) { lastT = performance.now(); raf = requestAnimationFrame(step); }
    }

    requestAnimationFrame(() => snap(getActiveBtn()));
    window.addEventListener('resize', () => snap(getActiveBtn()), { passive: true });
    if (document.fonts) document.fonts.ready.then(() => snap(getActiveBtn()));
    return { sync: () => moveTo(getActiveBtn()) };
  }

  // 4. Stage 1: Optical Glass Switcher (WebGL2 Draggable Snell-Refracting Pill)
  const glassGroup = document.querySelector('#glass .glass-segments');
  const glassBtns = [...document.querySelectorAll('[data-glass-mode]')];
  const glassPanels = [...document.querySelectorAll('[data-glass-panel]')];
  if (glassGroup && glassBtns.length > 0) {
    let prevGlassIdx = 0;
    let glassCtrl = null;

    const selectGlass = (mode) => {
      const nextIdx = glassBtns.findIndex((b) => b.dataset.glassMode === mode);
      if (nextIdx < 0) return;
      const dir = nextIdx >= prevGlassIdx ? 'panel-anim-right' : 'panel-anim-left';
      prevGlassIdx = nextIdx;
      for (const btn of glassBtns) {
        btn.setAttribute('aria-pressed', String(btn.dataset.glassMode === mode));
      }
      if (glassCtrl) glassCtrl.sync(true);
      for (const panel of glassPanels) {
        const active = panel.dataset.glassPanel === mode;
        panel.hidden = !active;
        panel.classList.remove('panel-anim-right', 'panel-anim-left');
        const v = panel.querySelector('video');
        if (v) {
          if (active) {
            if (!reducedMotion.matches) {
              void panel.offsetWidth;
              panel.classList.add(dir);
            }
            hydrateVideo(v);
            v.currentTime = 0;
            playIfAllowed(v);
          } else {
            v.pause();
          }
          updateVideoButton(v);
        }
      }
    };

    if (window.FrostbarLiquidGlassUI) {
      glassCtrl = window.FrostbarLiquidGlassUI.attach(glassGroup, {
        items: glassBtns,
        getActive: () => glassBtns.find((b) => b.getAttribute('aria-pressed') === 'true') || glassBtns[0],
        onSelect: (btn) => selectGlass(btn.dataset.glassMode),
        drawLabels: true,
        draggable: true,
        hoverTracks: false,
      });
      if (glassCtrl) glControllers.push(glassCtrl);
    }
    if (!glassCtrl) {
      glassCtrl = attachFallbackSpring(
        glassGroup,
        () => glassBtns.find((b) => b.getAttribute('aria-pressed') === 'true') || glassBtns[0]
      );
    }

    for (const btn of glassBtns) {
      btn.addEventListener('click', () => selectGlass(btn.dataset.glassMode));
    }
  }

  // 5. Stage 4: Accessible 5-Feature Glass Tabs (WebGL2 Draggable Snell-Refracting Tab Bar)
  const tablists = [...document.querySelectorAll('[role="tablist"]')];
  for (const tablist of tablists) {
    const tabs = [...tablist.querySelectorAll('[role="tab"]')];
    const panels = tabs
      .map((tab) => document.querySelector(`[role="tabpanel"][aria-labelledby="${tab.id}"]`))
      .filter(Boolean);
    let prevIdx = 0;
    let tabCtrl = null;

    function activateTab(selected, focus = false) {
      const nextIdx = tabs.indexOf(selected);
      if (nextIdx < 0) return;
      const dir = nextIdx >= prevIdx ? 'panel-anim-right' : 'panel-anim-left';
      prevIdx = nextIdx;

      for (let i = 0; i < tabs.length; i++) {
        const tab = tabs[i];
        const panel = panels[i];
        const isCurrent = tab === selected;
        tab.setAttribute('aria-selected', String(isCurrent));
        tab.tabIndex = isCurrent ? 0 : -1;
        tab.toggleAttribute('focusgroupstart', isCurrent);
        if (panel) {
          panel.hidden = !isCurrent;
          panel.classList.remove('panel-anim-right', 'panel-anim-left');
          const v = panel.querySelector('video');
          if (v) {
            if (isCurrent) {
              if (!reducedMotion.matches) {
                void panel.offsetWidth;
                panel.classList.add(dir);
              }
              hydrateVideo(v);
              v.currentTime = 0;
              playIfAllowed(v);
            } else {
              v.pause();
            }
            updateVideoButton(v);
          }
        }
      }
      if (tabCtrl) tabCtrl.sync(true);
      if (focus) selected.focus();
      selected.scrollIntoView({
        block: 'nearest',
        inline: 'center',
        behavior: reducedMotion.matches ? 'instant' : 'smooth',
      });
    }

    if (window.FrostbarLiquidGlassUI) {
      tabCtrl = window.FrostbarLiquidGlassUI.attach(tablist, {
        items: tabs,
        getActive: () => tabs.find((t) => t.getAttribute('aria-selected') === 'true') || tabs[0],
        onSelect: (tab) => activateTab(tab, false),
        drawLabels: true,
        draggable: true,
        hoverTracks: false,
      });
      if (tabCtrl) glControllers.push(tabCtrl);
    }
    if (!tabCtrl) {
      tabCtrl = attachFallbackSpring(
        tablist,
        () => tabs.find((t) => t.getAttribute('aria-selected') === 'true') || tabs[0]
      );
    }

    for (const tab of tabs) {
      tab.addEventListener('click', () => activateTab(tab, false));
      tab.addEventListener('keydown', (e) => {
        const idx = tabs.indexOf(tab);
        let next = -1;
        if (e.key === 'ArrowRight') next = (idx + 1) % tabs.length;
        else if (e.key === 'ArrowLeft') next = (idx - 1 + tabs.length) % tabs.length;
        else if (e.key === 'Home') next = 0;
        else if (e.key === 'End') next = tabs.length - 1;
        if (next >= 0) {
          e.preventDefault();
          activateTab(tabs[next], true);
        }
      });
    }
  }

  // 6. Reduced Motion
  function handleReducedMotion(matches) {
    for (const video of allVideos) {
      if (matches) {
        video.removeAttribute('autoplay');
        video.pause();
      } else {
        const rect = video.getBoundingClientRect();
        if (rect.top < window.innerHeight && rect.bottom > 0) playIfAllowed(video);
      }
      updateVideoButton(video);
    }
  }

  reducedMotion.addEventListener('change', (e) => handleReducedMotion(e.matches));
  if (reducedMotion.matches) handleReducedMotion(true);

  // 7. Progressive GSAP 3.13 Choreography on Landing Page
  const hasGsap = typeof window.gsap !== 'undefined' && typeof window.ScrollTrigger !== 'undefined';
  if (hasGsap && !document.body.classList.contains('page-docs')) {
    const plugins = [window.ScrollTrigger];
    if (typeof window.SplitText !== 'undefined') plugins.push(window.SplitText);
    window.gsap.registerPlugin(...plugins);

    const initGsap = () => {
      document.documentElement.classList.add('gsap-ready');
      const mm = window.gsap.matchMedia();
      mm.add('(prefers-reduced-motion: no-preference)', () => {
        const splits = [];
        const makeSplit = (sel) => {
          if (typeof window.SplitText === 'undefined') return null;
          const el = document.querySelector(sel);
          if (!el) return null;
          const sp = window.SplitText.create(el, { type: 'lines,words', mask: 'lines' });
          splits.push(sp);
          return sp;
        };

        const heroSplit = makeSplit('.hero-copy h1');
        const heroTl = window.gsap.timeline({ defaults: { ease: 'power3.out' } });
        if (heroSplit) {
          heroTl.from(heroSplit.words, { yPercent: 108, opacity: 0, duration: 0.72, stagger: 0.042 });
        } else {
          heroTl.from('.hero-copy h1', { y: 18, opacity: 0, duration: 0.65 });
        }
        heroTl
          .from('.hero-lead', { y: 14, opacity: 0, duration: 0.54 }, '-=0.42')
          .from('.hero-cta', { y: 10, opacity: 0, duration: 0.48 }, '-=0.38')
          .from('.hero-stage', { y: 28, scale: 0.96, opacity: 0, duration: 0.8, ease: 'expo.out', clearProps: 'transform' }, '-=0.38');

        window.gsap.to('.hero-copy', {
          y: -30,
          opacity: 0.3,
          ease: 'none',
          scrollTrigger: { trigger: '.hero', start: 'top top', end: '52% top', scrub: 0.5 },
        });

        const glassSplit = makeSplit('#glass h2');
        if (glassSplit) {
          window.gsap.from(glassSplit.words, {
            yPercent: 112,
            opacity: 0,
            duration: 0.68,
            stagger: 0.038,
            ease: 'power3.out',
            scrollTrigger: { trigger: '#glass .section-header', start: 'top 86%', once: true },
          });
        }
        if (document.querySelector('#glass .spotlight-glow')) {
          window.gsap.fromTo(
            '#glass .spotlight-glow',
            { opacity: 0.18, scale: 0.82 },
            {
              opacity: 1,
              scale: 1.08,
              ease: 'none',
              scrollTrigger: { trigger: '#glass', start: 'top bottom', end: 'center center', scrub: 0.7 },
            }
          );
        }
        window.gsap.fromTo(
          '#glass .scroll-stage',
          { y: 46, scale: 0.94, rotateX: 4, opacity: 0.72 },
          {
            y: 0,
            scale: 1,
            rotateX: 0,
            opacity: 1,
            ease: 'none',
            scrollTrigger: { trigger: '#glass .scroll-stage', start: 'top 95%', end: 'top 52%', scrub: 0.45 },
          }
        );

        const dockSplit = makeSplit('#dock h2');
        if (dockSplit) {
          window.gsap.from(dockSplit.words, {
            yPercent: 112,
            opacity: 0,
            duration: 0.66,
            stagger: 0.04,
            ease: 'power3.out',
            scrollTrigger: { trigger: '#dock', start: 'top 82%', once: true },
          });
        }
        window.gsap.fromTo(
          '#dock .feature-facts li',
          { opacity: 0, y: 16, '--line-p': 0 },
          {
            opacity: 1,
            y: 0,
            '--line-p': 1,
            duration: 0.58,
            stagger: 0.1,
            ease: 'power3.out',
            scrollTrigger: { trigger: '#dock .feature-facts', start: 'top 85%', once: true },
          }
        );
        window.gsap.fromTo(
          '#dock .scroll-stage',
          { y: 34, scale: 0.96, opacity: 0.78 },
          {
            y: 0,
            scale: 1,
            opacity: 1,
            ease: 'none',
            scrollTrigger: { trigger: '#dock .scroll-stage', start: 'top 95%', end: 'top 52%', scrub: 0.5 },
          }
        );

        for (const id of ['#spaces', '#features']) {
          const sp = makeSplit(`${id} h2`);
          if (sp) {
            window.gsap.from(sp.words, {
              yPercent: 112,
              opacity: 0,
              duration: 0.66,
              stagger: 0.04,
              ease: 'power3.out',
              scrollTrigger: { trigger: `${id} .section-header`, start: 'top 86%', once: true },
            });
          }
          window.gsap.fromTo(
            `${id} .scroll-stage`,
            { y: 40, scale: 0.95, opacity: 0.74 },
            {
              y: 0,
              scale: 1,
              opacity: 1,
              ease: 'none',
              scrollTrigger: { trigger: `${id} .scroll-stage`, start: 'top 95%', end: 'top 52%', scrub: 0.5 },
            }
          );
        }

        return () => {
          for (const sp of splits) sp.revert();
        };
      });
    };

    if (document.fonts) document.fonts.ready.then(initGsap);
    else initGsap();
  } else if (
    !CSS.supports('(animation-timeline: view()) and (animation-range: entry)') &&
    !reducedMotion.matches &&
    'IntersectionObserver' in window
  ) {
    const stages = [...document.querySelectorAll('.scroll-stage')];
    for (const el of stages) el.classList.add('is-pending');
    const stageObserver = new IntersectionObserver(
      (entries, obs) => {
        for (const entry of entries) {
          if (entry.isIntersecting) {
            entry.target.classList.remove('is-pending');
            entry.target.classList.add('is-visible');
            obs.unobserve(entry.target);
          }
        }
      },
      { threshold: 0.08 }
    );
    for (const el of stages) stageObserver.observe(el);
  }

  updateThemeButtons();
  syncHeroVideos();
})();
