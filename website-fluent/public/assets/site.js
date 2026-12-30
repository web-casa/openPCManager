(() => {
  const $ = (s, el = document) => el.querySelector(s);
  const $$ = (s, el = document) => [...el.querySelectorAll(s)];
  const root = document.documentElement;
  const calm = matchMedia('(prefers-reduced-motion: reduce)');
  const esc = (s) => String(s).replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));

  /* ---- Header: reading line, section marker, theme ------------------------------------------ */
  const bar = $('.bar');
  const nav = $('.bar nav');
  const mark = nav ? $('.ink', nav) : null;
  const links = nav ? $$('a', nav) : [];
  const sections = links.map((a) => (a.hash && a.pathname === location.pathname ? $(a.hash) : null));
  const hasSpy = sections.length > 0 && sections.every(Boolean) && mark;

  function spy() {
    if (bar) bar.style.setProperty('--read', Math.min(1, scrollY / Math.max(1, root.scrollHeight - innerHeight)));
    if (!hasSpy) return;
    let here = -1;
    sections.forEach((s, i) => { if (s.getBoundingClientRect().top < innerHeight * 0.4) here = i; });
    links.forEach((a, i) => (i === here ? a.setAttribute('aria-current', 'true') : a.removeAttribute('aria-current')));
    mark.style.opacity = here < 0 ? 0 : 1;
    if (here >= 0) mark.style.transform = `translateX(${links[here].offsetLeft + links[here].offsetWidth / 2 - 8}px)`;
  }

  let queued = false;
  addEventListener('scroll', () => { if (!queued) { queued = true; requestAnimationFrame(() => { queued = false; spy(); }); } }, { passive: true });
  addEventListener('resize', spy);
  spy();

  let boardRefresh = null;
  let screenRefresh = null;
  const shot = $('#shot');
  const state = { shell: 'simple', style: 'sky-blue', arch: 'x64', edition: 'setup.exe', runtime: '' };

  if (shot) {
    const screen = () => {
      const style = state.style === 'sky-blue' ? '' : `${state.style}-`;
      const src = `${shot.dataset.base}${style}${state.shell}-home-${root.dataset.theme}.webp`;
      if (shot.getAttribute('src') === src) return;
      shot.classList.add('loading');
      shot.src = src;
    };
    shot.addEventListener('load', () => shot.classList.remove('loading'));
    shot.addEventListener('error', () => shot.classList.remove('loading'));
    $('.styles button[data-value="sky-blue"]')?.setAttribute('aria-pressed', 'true');
    screen();
    screenRefresh = screen;
  }

  /* ---- Copy-to-clipboard buttons (CLI / MCP snippets) --------------------------------------- */
  $$('[data-copy]').forEach((btn) => btn.addEventListener('click', () => {
    const text = btn.dataset.copy;
    const orig = btn.textContent;
    const done = () => {
      btn.textContent = btn.dataset.copied || 'Copied';
      setTimeout(() => { btn.textContent = orig; }, 1600);
    };
    if (navigator.clipboard?.writeText) {
      navigator.clipboard.writeText(text).then(done).catch(() => {});
    } else {
      const ta = document.createElement('textarea');
      ta.value = text;
      ta.style.position = 'fixed';
      ta.style.opacity = '0';
      document.body.appendChild(ta);
      ta.select();
      try { document.execCommand('copy'); done(); } catch { /* ignore */ }
      ta.remove();
    }
  }));

  /* ---- Shared shell/style switcher groups (works on homepage and /features/themes/) --------- */
  let onDownloadGroup = null;
  $$('[data-group]').forEach((group) => group.addEventListener('click', (e) => {
    const button = e.target.closest('button');
    if (!button) return;
    $$('button', group).forEach((b) => b.setAttribute('aria-pressed', b === button));
    const key = group.dataset.group;
    state[key] = button.dataset.value;
    if (key === 'shell' || key === 'style') screenRefresh?.();
    else onDownloadGroup?.(key);
  }));

  $('#theme')?.addEventListener('click', () => {
    root.dataset.theme = root.dataset.theme === 'dark' ? 'light' : 'dark';
    try { localStorage.setItem('theme', root.dataset.theme); } catch { /* private window */ }
    boardRefresh?.();
    screenRefresh?.();
  });

  /* ---- Cards: reveal on scroll, pointer light ----------------------------------------------- */
  const reveals = $$('.reveal');
  if (reveals.length) {
    if (calm.matches || !('IntersectionObserver' in window)) reveals.forEach((el) => el.classList.add('in'));
    else {
      const io = new IntersectionObserver((entries) => {
        let i = 0;
        for (const e of entries) if (e.isIntersecting) {
          const el = e.target;
          el.style.transitionDelay = `${Math.min(i++, 7) * 55}ms`;
          el.classList.add('in');
          setTimeout(() => (el.style.transitionDelay = ''), 900);
          io.unobserve(el);
        }
      }, { rootMargin: '0px 0px -6% 0px' });
      reveals.forEach((el) => io.observe(el));
    }
  }

  if (matchMedia('(hover: hover) and (pointer: fine)').matches) {
    let lit = [], frame = 0, x = 0, y = 0, target = null;
    const paint = () => {
      frame = 0;
      const elTarget = target instanceof Element ? target : null;
      const nodeTarget = target instanceof Node ? target : null;
      const group = elTarget?.closest?.('[data-spotlight]');
      const next = group ? $$('.lit', group) : (nodeTarget ? $$('[data-glow]').filter((el) => el.parentElement?.contains(nodeTarget)) : []);
      lit.filter((el) => !next.includes(el)).forEach((el) => el.style.setProperty('--spot', 0));
      for (const el of next) {
        const r = el.getBoundingClientRect();
        el.style.setProperty('--mx', `${x - r.left}px`);
        el.style.setProperty('--my', `${y - r.top}px`);
        el.style.setProperty('--spot', 1);
      }
      lit = next;
    };
    addEventListener('pointermove', (e) => { x = e.clientX; y = e.clientY; target = e.target; frame ||= requestAnimationFrame(paint); }, { passive: true });
  }

  /* ---- Global Ctrl K / "/" shortcut --------------------------------------------------------- */
  const dataEl = $('#data');
  const findLink = $('[data-find-link]');
  if (!dataEl) {
    addEventListener('keydown', (e) => {
      const typing = e.target instanceof Element && e.target.closest('input, textarea, [contenteditable]');
      if ((e.key.toLowerCase() === 'k' && (e.ctrlKey || e.metaKey)) || (e.key === '/' && !typing)) {
        const href = findLink?.getAttribute('href');
        if (href) { e.preventDefault(); location.href = href; }
      }
    });
    return;
  }

  /* ---- Homepage-only interactive logic ------------------------------------------------------ */
  const data = JSON.parse(dataEl.textContent);
  const items = new Map([...data.rules, ...data.never].map((r) => [r.id, r]));
  const icons = new Map(data.things);
  const assets = shot ? shot.dataset.base.replace(/shots\/.*$/, '') : './assets/';

  /* ---- The lookup ------------------------------------------------------------------------ */
  const input = $('#q'), list = $('#options'), answer = $('#answer');
  const words = data.words;
  let matches = [], active = -1;

  function render(id, animate) {
    const item = items.get(id);
    if (!item || !answer) return;
    const icon = icons.has(id) ? `<img src="${assets}img/thing-${icons.get(id)}.webp" alt="" width="34" height="34">` : '';
    const row = (name, value) => (value ? `<dt>${esc(name)}</dt><dd>${value}</dd>` : '');
    const note = item.verdict === 'clean' ? words.cleanNote : item.verdict === 'ask' ? words.askNote : words.neverNote;
    answer.innerHTML = `<header>${icon}<h2>${esc(item.name)}</h2><span class="badge ${item.verdict}">${esc(words[item.verdict])}</span></header>
      <p class="note">${esc(note)}</p>` + (item.verdict === 'never' ? '' : `<dl>${[
        row(words.why, esc(item.why)),
        row(words.impact, esc(item.impact)),
        row(words.recovery, esc(item.recovery)),
        row(words.safe, esc(item.never.join(' · '))),
        row(words.where, item.where.slice(0, 3).map((w) => `<code>${esc(w)}</code>`).join('') + (item.where.length > 3 ? '<code>…</code>' : '')),
        row(words.rule, `<code>${esc(item.id)}</code>${item.days ? esc(words.age.replace('{n}', item.days)) : ''}`),
      ].join('')}</dl>`);
    if (animate) { answer.classList.remove('swap'); void answer.offsetWidth; answer.classList.add('swap'); }
  }

  function search(query) {
    const q = query.trim().toLowerCase();
    if (!q) return [];
    const score = (item) => {
      const name = item.name.toLowerCase(), extra = `${item.id} ${item.words ?? ''}`.toLowerCase();
      if (name.startsWith(q)) return 3;
      if (name.includes(q)) return 2;
      return extra.includes(q) ? 1 : 0;
    };
    return [...data.never, ...data.rules].map((item) => [score(item), item]).filter(([s]) => s).sort((a, b) => b[0] - a[0]).slice(0, 8).map(([, item]) => item);
  }

  function close() {
    if (!list || !input) return;
    list.hidden = true;
    input.setAttribute('aria-expanded', 'false');
    input.removeAttribute('aria-activedescendant');
  }
  function open() {
    if (!list || !input) return;
    matches = search(input.value);
    active = matches.length ? 0 : -1;
    if (!input.value.trim()) return close();
    list.innerHTML = matches.length
      ? matches.map((m, i) => `<li role="option" id="opt-${i}" data-id="${esc(m.id)}" aria-selected="${i === 0}"><span>${esc(m.name)}</span><span class="badge ${m.verdict}">${esc(words[m.verdict])}</span></li>`).join('')
      : `<li class="empty">${esc(data.none)}</li>`;
    list.hidden = false;
    input.setAttribute('aria-expanded', 'true');
    if (matches.length) input.setAttribute('aria-activedescendant', 'opt-0');
  }
  function choose(id) {
    if (!input) return;
    input.value = items.get(id).name;
    close();
    render(id, true);
  }
  if (input && list) {
    input.addEventListener('input', open);
    input.addEventListener('focus', () => input.select());
    input.addEventListener('keydown', (e) => {
      if (e.key === 'Escape') { close(); return; }
      if (list.hidden || !matches.length) return;
      if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
        e.preventDefault();
        active = (active + (e.key === 'ArrowDown' ? 1 : -1) + matches.length) % matches.length;
        $$('li', list).forEach((li, i) => li.setAttribute('aria-selected', i === active));
        input.setAttribute('aria-activedescendant', `opt-${active}`);
        $$('li', list)[active].scrollIntoView({ block: 'nearest' });
      } else if (e.key === 'Enter') {
        e.preventDefault();
        choose(matches[active].id);
      }
    });
    list.addEventListener('pointerdown', (e) => {
      const li = e.target.closest('li[data-id]');
      if (li) { e.preventDefault(); choose(li.dataset.id); }
    });
    input.addEventListener('blur', close);
  }

  const goToLookup = () => {
    const chip = $('#chip');
    const top = chip ? chip.getBoundingClientRect().top + scrollY - 90 : 0;
    scrollTo({ top: Math.max(0, top), behavior: calm.matches ? 'auto' : 'smooth' });
  };
  const focusLookup = () => { goToLookup(); input?.focus({ preventScroll: true }); };
  $('[data-find]')?.addEventListener('click', focusLookup);
  addEventListener('keydown', (e) => {
    const typing = e.target instanceof Element && e.target.closest('input, textarea, [contenteditable]');
    if ((e.key.toLowerCase() === 'k' && (e.ctrlKey || e.metaKey)) || (e.key === '/' && !typing)) { e.preventDefault(); focusLookup(); }
  });
  $$('.thing').forEach((t) => t.addEventListener('click', () => { if (input) input.value = ''; render(t.dataset.id, true); goToLookup(); }));

  /* ---- First screen: the icons wired into the monitor, and the things on the desk ------------- */
  const hero = $('.hero');
  if (hero) {
    const canvas = $('canvas', hero), scene = $('#scene'), desk = scene ? $('.desk', scene) : null, hint = $('#toy-hint');
    if (canvas && scene && desk) {
      const ctx = canvas.getContext('2d');
      const nodes = $$('.node', hero);
      let traces = [], w = 0, h = 0, centre = [0, 0], accent = '', ink = '', frame = 0, last = 0, visible = true;

      function layout() {
        const box = hero.getBoundingClientRect(), dpr = Math.min(devicePixelRatio || 1, 2);
        w = box.width; h = box.height;
        canvas.width = w * dpr; canvas.height = h * dpr;
        ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
        accent = getComputedStyle(root).getPropertyValue('--accent').trim();
        ink = root.dataset.theme === 'dark' ? '255,255,255' : '0,0,0';
        const d = desk.getBoundingClientRect();
        const x = (f) => d.left - box.left + d.width * f, y = (f) => d.top - box.top + d.height * f;
        centre = [w / 2, y(0.36)];
        traces = [];
        for (const side of ['l', 'r']) {
          const dir = side === 'l' ? -1 : 1, edge = x(side === 'l' ? 0.262 : 0.713), inside = edge - dir * d.width * 0.05;
          const mine = nodes.filter((n) => n.dataset.side === side && n.offsetWidth);
          mine.forEach((node, i) => {
            const nx = node.offsetLeft - dir * node.offsetWidth / 2, ny = node.offsetTop;
            const pin = y(0.22 + i * 0.07);
            const rank = ny < pin ? i : mine.length - 1 - i;
            const rise = Math.abs(ny - pin), room = Math.abs(nx - edge);
            const lead = Math.max(8, Math.min(20 + rank * 12, room - rise - 6));
            const run = Math.min(rise, Math.max(0, room - lead));
            const points = [[nx, ny], [edge + dir * (lead + run), ny], [edge + dir * lead, ny + Math.sign(pin - ny) * run], [edge + dir * lead, pin], [inside, pin]];
            const at = [0];
            for (let k = 1; k < points.length; k++) at.push(at[k - 1] + Math.hypot(points[k][0] - points[k - 1][0], points[k][1] - points[k - 1][1]));
            traces.push({ points, at, length: at[at.length - 1], node, pulses: [], next: performance.now() + 900 + Math.random() * 6000 });
          });
        }
      }

      const point = (t, distance) => {
        const d = Math.max(0, Math.min(t.length, distance));
        let k = 1;
        while (k < t.at.length - 1 && d > t.at[k]) k++;
        const f = (d - t.at[k - 1]) / (t.at[k] - t.at[k - 1] || 1);
        return [0, 1].map((a) => t.points[k - 1][a] + (t.points[k][a] - t.points[k - 1][a]) * f);
      };

      function draw(now) {
        const step = Math.min(0.05, (now - last) / 1000 || 0);
        last = now;
        ctx.clearRect(0, 0, w, h);
        for (let gy = 11; gy < h; gy += 22) for (let gx = (w / 2) % 22; gx < w; gx += 22) {
          const k = 1 - Math.hypot(gx - centre[0], gy - centre[1]) / Math.max(w * 0.55, 420);
          if (k > 0) { ctx.fillStyle = `rgba(${ink},${(0.2 * k).toFixed(3)})`; ctx.fillRect(gx - 0.5, gy - 0.5, 1, 1); }
        }
        ctx.lineJoin = ctx.lineCap = 'round';
        for (const t of traces) {
          const lit = t.node.matches(':hover,:focus-visible,.on');
          ctx.strokeStyle = lit ? accent : `rgba(${ink},0.16)`;
          ctx.lineWidth = lit ? 1.5 : 1;
          ctx.beginPath();
          t.points.forEach(([px, py], i) => (i ? ctx.lineTo(px, py) : ctx.moveTo(px, py)));
          ctx.stroke();
          if (!calm.matches && now > t.next) { t.pulses.push(0); t.next = now + 3500 + Math.random() * 6000; }
          ctx.strokeStyle = accent;
          ctx.lineWidth = 1.6;
          for (let i = t.pulses.length - 1; i >= 0; i--) {
            const head = (t.pulses[i] += 300 * step);
            for (let s = 0; s < 5; s++) {
              const from = head - 34 + s * 7;
              if (from + 7 < 0 || from > t.length) continue;
              ctx.globalAlpha = (s + 1) / 5;
              ctx.beginPath(); ctx.moveTo(...point(t, from)); ctx.lineTo(...point(t, from + 7)); ctx.stroke();
            }
            ctx.globalAlpha = 1;
            if (head - 34 > t.length) t.pulses.splice(i, 1);
          }
        }
      }

      const loop = (now) => { draw(now); frame = requestAnimationFrame(loop); };
      function start() {
        cancelAnimationFrame(frame);
        if (calm.matches || innerWidth < 1200) draw(performance.now());
        else if (visible && !document.hidden) { last = performance.now(); frame = requestAnimationFrame(loop); }
      }
      const refresh = () => { layout(); start(); };
      new ResizeObserver(refresh).observe(hero);
      desk.addEventListener('load', refresh);
      new IntersectionObserver(([e]) => { visible = e.isIntersecting; start(); }).observe(hero);
      document.addEventListener('visibilitychange', start);
      calm.addEventListener('change', start);

      nodes.forEach((node) => {
        const show = () => { if (hint) hint.textContent = node.dataset.say; if (calm.matches) draw(performance.now()); };
        node.addEventListener('pointerenter', show);
        node.addEventListener('focus', show);
        node.addEventListener('click', () => { nodes.forEach((n) => n.classList.toggle('on', n === node)); show(); });
      });

      if (!calm.matches && matchMedia('(pointer: fine)').matches) {
        const lean = (x, y) => { desk.style.setProperty('--px', x); desk.style.setProperty('--py', y); };
        scene.addEventListener('pointermove', (e) => {
          const r = scene.getBoundingClientRect();
          lean(((e.clientX - r.left) / r.width - 0.5).toFixed(3), ((e.clientY - r.top) / r.height - 0.5).toFixed(3));
        });
        scene.addEventListener('pointerleave', () => lean(0, 0));
      }
      $$('.toy', scene).forEach((toy) => {
        let from = null;
        const drop = () => { from = null; toy.classList.remove('drag'); toy.style.transform = ''; };
        toy.addEventListener('pointerdown', (e) => {
          from = { x: e.clientX, y: e.clientY };
          toy.setPointerCapture(e.pointerId);
          toy.classList.add('drag');
          if (hint) hint.textContent = toy.dataset.say;
        });
        toy.addEventListener('pointermove', (e) => {
          if (from) toy.style.transform = `translate(${e.clientX - from.x}px,${e.clientY - from.y}px) rotate(${(e.clientX - from.x) / 14}deg)`;
        });
        toy.addEventListener('pointerup', drop);
        toy.addEventListener('pointercancel', drop);
        toy.addEventListener('click', () => { if (hint) hint.textContent = toy.dataset.say; });
      });
      boardRefresh = refresh;
    }
  }

  /* ---- Filters & download ------------------------------------------------------------------- */
  $$('[data-filter]').forEach((button) => button.addEventListener('click', () => {
    $$('[data-filter]').forEach((b) => b.setAttribute('aria-pressed', b === button));
    $$('.thing').forEach((t) => { t.hidden = button.dataset.filter !== 'all' && t.dataset.v !== button.dataset.filter; t.classList.add('in'); });
  }));

  let detectedArch = false;
  function file() {
    const link = $('#get-file');
    if (!link) return;
    const name = `${state.arch}-${state.runtime}${state.edition}`;
    link.href = link.dataset.base + name;
    $('code', link).textContent = link.href.split('/').pop();
    const parts = [
      state.edition === 'setup.exe' ? data.get.setupNote : data.get.portableNote,
      state.runtime ? data.get.fdNote : '',
      detectedArch ? data.get.detected : '',
    ].filter(Boolean);
    const noteEl = $('#get-note');
    if (noteEl) noteEl.textContent = parts.join(' ').trim();
  }
  onDownloadGroup = (key) => {
    if (key === 'arch') detectedArch = false;
    file();
  };

  // Pick the processor type for this machine; nothing is sent anywhere.
  const away = $('#get-away');
  if (away && !/Windows NT/.test(navigator.userAgent)) away.hidden = false;
  else navigator.userAgentData?.getHighEntropyValues(['architecture', 'bitness']).then((v) => {
    if (v.bitness !== '64') return;
    state.arch = v.architecture === 'arm' ? 'arm64' : 'x64';
    detectedArch = true;
    $$('[data-group="arch"] button').forEach((b) => b.setAttribute('aria-pressed', b.dataset.value === state.arch));
    file();
  }).catch(() => {});

  render('browser.chrome.cache', false);
})();
