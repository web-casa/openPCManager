(() => {
  const $ = (s, el = document) => el.querySelector(s);
  const $$ = (s, el = document) => [...el.querySelectorAll(s)];
  const data = JSON.parse($('#data').textContent);
  const root = document.documentElement;
  const calm = matchMedia('(prefers-reduced-motion: reduce)');
  const items = new Map([...data.rules, ...data.never].map((r) => [r.id, r]));
  const icons = new Map(data.things);
  const assets = $('#shot').dataset.base.replace(/shots\/.*$/, '');
  const esc = (s) => String(s).replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));

  /* ---- The lookup ------------------------------------------------------------------------ */
  const input = $('#q'), list = $('#options'), answer = $('#answer');
  const words = data.words;
  let current = null, matches = [], active = -1;

  function render(id, animate) {
    const item = items.get(id);
    if (!item || !answer) return;
    current = id;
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
    $$('.tile').forEach((t) => t.classList.toggle('on', t.dataset.id === id));
    board.signal(id);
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
    list.hidden = true;
    input.setAttribute('aria-expanded', 'false');
    input.removeAttribute('aria-activedescendant');
  }
  function open() {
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
    input.value = items.get(id).name;
    close();
    render(id, true);
  }
  if (input) {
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
    const top = chip ? chip.getBoundingClientRect().top + scrollY - (innerWidth >= 1200 ? 220 : 90) : 0;
    scrollTo({ top: Math.max(0, top), behavior: calm.matches ? 'auto' : 'smooth' });
  };
  const focusLookup = () => { goToLookup(); input?.focus({ preventScroll: true }); };
  $('[data-find]').addEventListener('click', focusLookup);
  addEventListener('keydown', (e) => {
    const typing = e.target.closest('input, textarea');
    if ((e.key.toLowerCase() === 'k' && (e.ctrlKey || e.metaKey)) || (e.key === '/' && !typing)) { e.preventDefault(); focusLookup(); }
  });
  $$('.tile').forEach((t) => t.addEventListener('click', () => { input.value = ''; render(t.dataset.id, true); }));
  $$('.thing').forEach((t) => t.addEventListener('click', () => { input.value = ''; render(t.dataset.id, true); goToLookup(); }));

  /* ---- Circuit board: traces from each thing into the field, pulses in its verdict colour --- */
  const board = (() => {
    const hero = $('.hero'), canvas = hero && $('canvas', hero), chip = $('#chip');
    // Other hero layouts have no circuit board.
    if (!canvas || !chip) return { refresh() {}, signal() {} };
    const ctx = canvas.getContext('2d');
    const tiles = $$('.tile', hero);
    let traces = [], w = 0, h = 0, raf = 0, last = 0, visible = true, ink = '0,0,0';
    const tone = {};

    function layout() {
      const box = hero.getBoundingClientRect(), dpr = Math.min(devicePixelRatio || 1, 2);
      w = box.width; h = box.height;
      canvas.width = w * dpr; canvas.height = h * dpr;
      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
      const style = getComputedStyle(root);
      for (const v of ['clean', 'ask', 'never']) tone[v] = style.getPropertyValue(`--${v}`).trim();
      ink = root.dataset.theme === 'dark' ? '255,255,255' : '0,0,0';
      const c = chip.getBoundingClientRect();
      const left = c.left - box.left, right = c.right - box.left, cy = c.top - box.top + c.height / 2;
      traces = [];
      if (innerWidth < 1200) return;
      for (const side of ['l', 'r']) {
        const mine = tiles.filter((t) => t.dataset.side === side).map((t) => {
          const r = t.getBoundingClientRect();
          // offsetWidth ignores the entrance scale, so the route is stable
          const x = r.left + r.width / 2 - box.left + (side === 'l' ? 1 : -1) * t.offsetWidth / 2;
          return { t, x, y: r.top + r.height / 2 - box.top };
        }).sort((a, b) => a.y - b.y);
        const edge = side === 'l' ? left : right, dir = side === 'l' ? -1 : 1;
        mine.forEach((m, i) => {
          const pin = cy + (i - (mine.length - 1) / 2) * 8;
          const rank = m.y < pin ? i : mine.length - 1 - i;
          const rise = Math.abs(m.y - pin), room = Math.abs(m.x - edge);
          const lead = Math.max(8, Math.min(22 + rank * 11, room - rise - 6));
          const run = Math.min(rise, Math.max(0, room - lead));
          const pts = [[m.x, m.y], [edge + dir * (lead + run), m.y], [edge + dir * lead, m.y + Math.sign(pin - m.y) * run], [edge, pin]];
          const at = [0];
          for (let k = 1; k < pts.length; k++) at.push(at[k - 1] + Math.hypot(pts[k][0] - pts[k - 1][0], pts[k][1] - pts[k - 1][1]));
          traces.push({ pts, at, len: at[at.length - 1], tile: m.t, pulses: [], next: performance.now() + 1200 + Math.random() * 6000 });
        });
      }
    }

    const point = (t, d) => {
      const x = Math.max(0, Math.min(t.len, d));
      let k = 1;
      while (k < t.at.length - 1 && x > t.at[k]) k++;
      const f = (x - t.at[k - 1]) / (t.at[k] - t.at[k - 1] || 1);
      return [t.pts[k - 1][0] + (t.pts[k][0] - t.pts[k - 1][0]) * f, t.pts[k - 1][1] + (t.pts[k][1] - t.pts[k - 1][1]) * f];
    };

    function draw(now) {
      const dt = Math.min(0.05, (now - last) / 1000 || 0);
      last = now;
      ctx.clearRect(0, 0, w, h);
      // dot grid, fading away from the field
      const c = chip.getBoundingClientRect(), box = hero.getBoundingClientRect();
      const cy = c.top - box.top + c.height / 2;
      for (let y = 11; y < h; y += 22) for (let x = (w / 2) % 22; x < w; x += 22) {
        const k = 1 - Math.hypot(x - w / 2, y - cy) / Math.max(w * 0.55, 420);
        if (k > 0) { ctx.fillStyle = `rgba(${ink},${(0.2 * k).toFixed(3)})`; ctx.fillRect(x - 0.5, y - 0.5, 1, 1); }
      }
      ctx.lineJoin = ctx.lineCap = 'round';
      for (const t of traces) {
        ctx.strokeStyle = `rgba(${ink},${t.tile.classList.contains('on') ? 0.42 : 0.16})`;
        ctx.lineWidth = 1;
        ctx.beginPath();
        t.pts.forEach(([x, y], i) => (i ? ctx.lineTo(x, y) : ctx.moveTo(x, y)));
        ctx.stroke();
        const colour = tone[items.get(t.tile.dataset.id).verdict];
        if (!calm.matches && now > t.next) { t.pulses.push(0); t.next = now + 3500 + Math.random() * 6000; }
        for (let i = t.pulses.length - 1; i >= 0; i--) {
          const head = (t.pulses[i] += 300 * dt);
          ctx.strokeStyle = colour; ctx.lineWidth = 1.6;
          for (let s = 0; s < 5; s++) {
            const a = head - 90 * (1 - s / 5), b = head - 90 * (1 - (s + 1) / 5);
            if (b <= 0 || a >= t.len) continue;
            ctx.globalAlpha = 0.14 + s * 0.17;
            ctx.beginPath();
            ctx.moveTo(...point(t, a));
            t.at.forEach((d, k) => d > a && d < b && ctx.lineTo(...t.pts[k]));
            ctx.lineTo(...point(t, b));
            ctx.stroke();
          }
          ctx.globalAlpha = 1;
          if (head < t.len) { ctx.fillStyle = colour; ctx.beginPath(); ctx.arc(...point(t, head), 2.2, 0, Math.PI * 2); ctx.fill(); }
          if (head - 90 > t.len) t.pulses.splice(i, 1);
        }
      }
    }

    const loop = (now) => { draw(now); raf = requestAnimationFrame(loop); };
    function start() {
      cancelAnimationFrame(raf);
      if (calm.matches || innerWidth < 1200) draw(performance.now());
      else if (visible && !document.hidden) { last = performance.now(); raf = requestAnimationFrame(loop); }
    }
    const refresh = () => { layout(); start(); };
    new ResizeObserver(refresh).observe(hero);
    new IntersectionObserver(([e]) => { visible = e.isIntersecting; start(); }).observe(hero);
    document.addEventListener('visibilitychange', start);
    calm.addEventListener('change', start);
    setTimeout(refresh, 1400); // once the tiles have settled
    tiles.forEach((t) => t.addEventListener('pointerenter', () => api.signal(t.dataset.id)));
    const api = {
      refresh,
      signal(id) {
        const t = traces.find((x) => x.tile.dataset.id === id);
        if (t && !calm.matches && !t.pulses.length) t.pulses.push(0);
      },
    };
    return api;
  })();

  /* ---- Header: reading line, section marker, theme ------------------------------------------ */
  const bar = $('.bar'), nav = $('.bar nav'), mark = $('.ink', nav);
  const links = $$('a', nav), sections = links.map((a) => $(a.hash));
  function spy() {
    bar.style.setProperty('--read', Math.min(1, scrollY / Math.max(1, root.scrollHeight - innerHeight)));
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

  $('#theme').addEventListener('click', () => {
    root.dataset.theme = root.dataset.theme === 'dark' ? 'light' : 'dark';
    try { localStorage.setItem('theme', root.dataset.theme); } catch { /* private window */ }
    board.refresh();
    screen();
  });

  /* ---- Cards: reveal on scroll, pointer light ----------------------------------------------- */
  const reveals = $$('.reveal');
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
  if (matchMedia('(hover: hover) and (pointer: fine)').matches) {
    let lit = [], frame = 0, x = 0, y = 0, target = null;
    const paint = () => {
      frame = 0;
      const group = target?.closest?.('[data-spotlight]');
      const next = group ? $$('.lit', group) : $$('[data-glow]').filter((el) => el.parentElement.contains(target));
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

  /* ---- Filters, screens, download ----------------------------------------------------------- */
  $$('[data-filter]').forEach((button) => button.addEventListener('click', () => {
    $$('[data-filter]').forEach((b) => b.setAttribute('aria-pressed', b === button));
    $$('.thing').forEach((t) => { t.hidden = button.dataset.filter !== 'all' && t.dataset.v !== button.dataset.filter; t.classList.add('in'); });
  }));

  const state = { shell: 'simple', style: 'sky-blue', arch: 'x64', edition: 'setup.exe', runtime: '' };
  const shot = $('#shot');
  function screen() {
    const style = state.style === 'sky-blue' ? '' : `${state.style}-`;
    const src = `${shot.dataset.base}${style}${state.shell}-home-${root.dataset.theme}.webp`;
    if (shot.getAttribute('src') === src) return;
    shot.classList.add('loading');
    shot.src = src;
  }
  shot.addEventListener('load', () => shot.classList.remove('loading'));
  $('.styles button[data-value="sky-blue"]').setAttribute('aria-pressed', 'true');
  screen();

  function file() {
    const link = $('#get-file');
    const name = `${state.arch}-${state.runtime}${state.edition}`;
    link.href = link.dataset.base + name;
    $('code', link).textContent = link.href.split('/').pop();
    $('#get-note').textContent = [state.edition === 'setup.exe' ? data.get.setupNote : data.get.portableNote, state.runtime ? data.get.fdNote : ''].join(' ').trim();
  }
  $$('[data-group]').forEach((group) => group.addEventListener('click', (e) => {
    const button = e.target.closest('button');
    if (!button) return;
    $$('button', group).forEach((b) => b.setAttribute('aria-pressed', b === button));
    const key = group.dataset.group;
    state[key] = button.dataset.value;
    if (key === 'shell' || key === 'style') screen(); else file();
  }));

  // Pick the processor type for this machine; nothing is sent anywhere.
  if (!/Windows NT/.test(navigator.userAgent)) $('#get-away').hidden = false;
  else navigator.userAgentData?.getHighEntropyValues(['architecture', 'bitness']).then((v) => {
    if (v.bitness !== '64') return;
    state.arch = v.architecture === 'arm' ? 'arm64' : 'x64';
    $$('[data-group="arch"] button').forEach((b) => b.setAttribute('aria-pressed', b.dataset.value === state.arch));
    file();
    $('#get-note').textContent = data.get.detected;
  }).catch(() => {});

  render('browser.chrome.cache', false);
})();
