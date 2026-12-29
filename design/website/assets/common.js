// Shared by the six concepts: scroll reveals, a reduced-motion flag and the concept switcher.
(() => {
  const root = document.documentElement;
  root.classList.add('js');
  const calm = matchMedia('(prefers-reduced-motion: reduce)').matches;
  window.site = {
    calm,
    clamp: (v, a = 0, b = 1) => Math.min(b, Math.max(a, v)),
    // 0 when the element's top reaches the top of the window, 1 when its bottom reaches the bottom.
    progress: (el) => {
      const r = el.getBoundingClientRect();
      return window.site.clamp(-r.top / Math.max(1, r.height - innerHeight));
    },
    onScroll: (fn) => {
      let queued = false;
      const run = () => { queued = false; fn(); };
      const ask = () => { if (!queued) { queued = true; requestAnimationFrame(run); } };
      addEventListener('scroll', ask, { passive: true });
      addEventListener('resize', ask);
      fn();
    },
  };

  const reveal = () => {
    const items = document.querySelectorAll('[data-reveal]');
    if (calm || !('IntersectionObserver' in window)) return items.forEach((el) => el.classList.add('in'));
    const io = new IntersectionObserver((entries) => {
      for (const e of entries) if (e.isIntersecting) { e.target.classList.add('in'); io.unobserve(e.target); }
    }, { rootMargin: '0px 0px -8% 0px', threshold: 0.08 });
    items.forEach((el) => io.observe(el));
  };

  const switcher = () => {
    if (new URLSearchParams(location.search).has('clean')) return;
    const names = ['晴空', '明细', '透明机箱', '标本馆', '软陶小屋', '宣言'];
    const files = ['01-sky', '02-ledger', '03-glass', '04-museum', '05-clay', '06-manifesto'];
    const here = files.findIndex((f) => location.pathname.includes(f));
    const bar = document.createElement('nav');
    bar.className = 'concepts';
    bar.setAttribute('aria-label', '切换设计方向');
    bar.innerHTML = `<a href="index.html" title="全部方向">▦</a>` + files.map((f, i) =>
      `<a href="${f}.html" ${i === here ? 'aria-current="page"' : ''}><b>${i + 1}</b><span>${names[i]}</span></a>`).join('');
    document.body.append(bar);
    const css = document.createElement('style');
    css.textContent = `
      .concepts{position:fixed;left:50%;bottom:14px;transform:translateX(-50%);z-index:999;display:flex;gap:2px;
        padding:5px;border-radius:99px;background:rgba(16,18,22,.82);backdrop-filter:blur(14px);
        box-shadow:0 8px 30px rgba(0,0,0,.28);font:500 12px/1 system-ui,"Microsoft YaHei",sans-serif;max-width:calc(100vw - 20px)}
      .concepts a{display:flex;align-items:center;gap:5px;height:30px;min-width:30px;justify-content:center;padding:0 9px;
        border-radius:99px;color:#c9ced6;text-decoration:none;white-space:nowrap;transition:background .2s,color .2s}
      .concepts a:hover{background:rgba(255,255,255,.12);color:#fff}
      .concepts a[aria-current]{background:#fff;color:#101216}
      .concepts b{font-weight:700}
      .concepts span{display:none}
      .concepts a[aria-current] span{display:inline}
      @media (min-width:900px){.concepts span{display:inline}}
      @media print{.concepts{display:none}}`;
    document.head.append(css);
  };

  addEventListener('DOMContentLoaded', () => { reveal(); switcher(); });
})();
