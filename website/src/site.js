(() => {
  const $ = (s, el = document) => el.querySelector(s);
  const $$ = (s, el = document) => [...el.querySelectorAll(s)];
  const text = JSON.parse($('#i18n').textContent);
  const calm = matchMedia('(prefers-reduced-motion: reduce)').matches;
  const wait = (ms) => new Promise((r) => setTimeout(r, calm ? 0 : ms));
  document.documentElement.classList.add('js');

  // Reveal on scroll.
  const reveals = $$('[data-reveal]');
  if (calm || !('IntersectionObserver' in window)) reveals.forEach((el) => el.classList.add('in'));
  else {
    const io = new IntersectionObserver((entries) => {
      for (const e of entries) if (e.isIntersecting) { e.target.classList.add('in'); io.unobserve(e.target); }
    }, { rootMargin: '0px 0px -6% 0px', threshold: 0.05 });
    reveals.forEach((el) => io.observe(el));
  }

  // Reading progress in the header.
  const bar = $('.bar');
  let queued = false;
  const progress = () => {
    queued = false;
    bar.style.setProperty('--read', Math.min(1, scrollY / Math.max(1, document.documentElement.scrollHeight - innerHeight)));
  };
  addEventListener('scroll', () => { if (!queued) { queued = true; requestAnimationFrame(progress); } }, { passive: true });
  progress();

  // The desk leans a little toward the pointer.
  const stage = $('.stage');
  if (!calm && matchMedia('(pointer: fine)').matches) {
    const desk = $('.desk', stage);
    stage.addEventListener('pointermove', (e) => {
      const r = stage.getBoundingClientRect();
      desk.style.setProperty('--px', ((e.clientX - r.left) / r.width - 0.5).toFixed(3));
      desk.style.setProperty('--py', ((e.clientY - r.top) / r.height - 0.5).toFixed(3));
    });
    stage.addEventListener('pointerleave', () => { desk.style.setProperty('--px', 0); desk.style.setProperty('--py', 0); });
  }

  // Toys can be dragged and spring back.
  const hint = $('#hint');
  $$('.toy').forEach((toy) => {
    let from = null;
    const drop = () => { from = null; toy.classList.remove('drag'); toy.style.transform = ''; };
    toy.addEventListener('pointerdown', (e) => {
      from = { x: e.clientX, y: e.clientY };
      toy.setPointerCapture(e.pointerId);
      toy.classList.add('drag');
      hint.textContent = toy.dataset.say;
    });
    toy.addEventListener('pointermove', (e) => {
      if (from) toy.style.transform = `translate(${e.clientX - from.x}px,${e.clientY - from.y}px) rotate(${(e.clientX - from.x) / 14}deg)`;
    });
    toy.addEventListener('pointerup', drop);
    toy.addEventListener('pointercancel', drop);
    toy.addEventListener('click', () => (hint.textContent = toy.dataset.say));
  });

  // Scan, show, tick, confirm.
  const board = $('.board'), go = $('#go'), title = $('#board-title');
  const rows = $$('.row', board), steps = $$('.steps li');
  const controls = (on) => rows.forEach((r) => $$('input, button', r).forEach((c) => (c.disabled = !on)));
  const picked = () => rows.filter((r) => $('input', r).checked);
  const size = () => {
    const mb = picked().reduce((sum, r) => sum + Number($('input', r).dataset.mb), 0);
    return mb >= 1000 ? `${(mb / 1024).toFixed(1)} GB` : `${mb} MB`;
  };
  const step = (n) => steps.forEach((s, i) => {
    s.classList.toggle('on', i === n);
    if (i === n) s.setAttribute('aria-current', 'step'); else s.removeAttribute('aria-current');
  });
  const closeWhy = () => $$('.why', board).forEach((b) => { b.setAttribute('aria-expanded', 'false'); document.getElementById(b.getAttribute('aria-controls')).hidden = true; });
  const offer = () => {
    const none = !picked().length;
    title.textContent = none ? text.ask.none : text.ask.ready.replace('{size}', size());
    go.disabled = none;
  };

  board.addEventListener('change', () => board.dataset.state === 'ready' && offer());
  $$('.why', board).forEach((b) => b.addEventListener('click', () => {
    const open = b.getAttribute('aria-expanded') !== 'true';
    closeWhy();
    b.setAttribute('aria-expanded', open);
    document.getElementById(b.getAttribute('aria-controls')).hidden = !open;
  }));

  go.addEventListener('click', async () => {
    const state = board.dataset.state;
    go.disabled = true;
    if (state === 'idle') {
      board.dataset.state = 'scanning';
      title.textContent = text.ask.scanning;
      rows.forEach((r) => r.classList.add('hide'));
      for (const r of rows) { await wait(180); r.classList.remove('hide'); }
      board.dataset.state = 'ready';
      controls(true);
      step(1);
      go.textContent = text.ask.clean;
      offer();
    } else if (state === 'ready') {
      const chosen = picked(), freed = size();
      board.dataset.state = 'cleaning';
      controls(false);
      closeWhy();
      step(2);
      for (const r of chosen) { r.classList.add('gone'); await wait(140); }
      await wait(450);
      board.dataset.state = 'done';
      title.textContent = text.ask.done.replace('{size}', freed);
      go.textContent = text.ask.again;
      go.disabled = false;
    } else {
      rows.forEach((r) => { r.classList.remove('gone'); $('input', r).checked = $('input', r).defaultChecked; });
      board.dataset.state = 'idle';
      step(0);
      title.textContent = text.ask.idle;
      go.textContent = text.ask.scan;
      go.disabled = false;
    }
  });

  // Segmented controls.
  const segment = (name, apply) => {
    const group = $(`.seg[data-group="${name}"]`);
    group.addEventListener('click', (e) => {
      const button = e.target.closest('button');
      if (!button) return;
      $$('button', group).forEach((b) => b.setAttribute('aria-pressed', b === button));
      apply(button.dataset.value);
    });
  };

  const compare = $('#compare');
  $('input', compare).addEventListener('input', (e) => compare.style.setProperty('--cut', `${e.target.value}%`));
  segment('theme', (theme) => $$('img[data-shot]', compare).forEach((img) => (img.src = img.src.replace(/-(light|dark)\.webp$/, `-${theme}.webp`))));
  segment('edition', (edition) => ($('#edition-note').textContent = edition === 'setup' ? text.get.setupNote : text.get.portableNote));

  // Suggest the right build for the visitor's machine. Nothing is sent anywhere.
  const recommend = (arch) => {
    $(`.pick[data-arch="${arch}"] em`).hidden = false;
    $('#get-sub').textContent = arch === 'arm64' ? text.get.subArm : text.get.subX64;
  };
  const windows = /Windows NT/.test(navigator.userAgent);
  if (!windows) $('#away').hidden = false;
  else navigator.userAgentData?.getHighEntropyValues(['architecture', 'bitness'])
    .then((v) => {
      if (v.architecture === 'arm' && v.bitness === '64') recommend('arm64');
      else if (v.architecture === 'x86' && v.bitness === '64') recommend('x64');
    })
    .catch(() => {});

  const copy = $('#copy');
  copy.addEventListener('click', async () => {
    try { await navigator.clipboard.writeText(location.href.split('#')[0]); copy.textContent = text.get.copied; }
    catch { copy.textContent = text.get.copyFail; }
    setTimeout(() => (copy.textContent = text.get.copy), 2000);
  });
})();
