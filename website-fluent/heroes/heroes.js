(() => {
  const $ = (s, el = document) => el.querySelector(s);
  const $$ = (s, el = document) => [...el.querySelectorAll(s)];
  const root = document.documentElement;
  const calm = matchMedia('(prefers-reduced-motion: reduce)');
  const press = (group, button) => $$('button', group).forEach((b) => b.setAttribute('aria-pressed', b === button));
  const onTheme = (fn) => new MutationObserver(fn).observe(root, { attributes: true, attributeFilter: ['data-theme'] });

  // 1: approve or cancel.
  const dialog = $('#dialog');
  if (dialog) {
    const title = $('#dlg-title'), yes = $('#dlg-yes'), no = $('#dlg-no'), boxes = $$('input', dialog);
    const picked = () => boxes.filter((b) => b.checked);
    const size = () => { const mb = picked().reduce((s, b) => s + +b.dataset.mb, 0); return mb >= 1000 ? `${(mb / 1024).toFixed(1)} GB` : `${mb} MB`; };
    let state = 'ask';
    const offer = () => { title.textContent = picked().length ? `清理这 ${picked().length} 项，共 ${size()}？` : '一项都没勾，什么也不会动。'; yes.disabled = !picked().length; };
    const reset = () => {
      state = 'ask';
      $$('li', dialog).forEach((li) => li.classList.remove('gone'));
      boxes.forEach((b) => { b.checked = true; b.disabled = false; });
      yes.textContent = '批准并清理'; no.textContent = '取消'; no.hidden = false; offer();
    };
    boxes.forEach((b) => b.addEventListener('change', offer));
    yes.addEventListener('click', () => {
      if (state !== 'ask') return reset();
      state = 'done';
      const total = size();
      picked().forEach((b) => b.closest('li').classList.add('gone'));
      boxes.forEach((b) => (b.disabled = true));
      title.textContent = `已清理 ${total}。这次批准用掉了。`;
      yes.textContent = '重新扫描'; no.hidden = true;
    });
    no.addEventListener('click', () => {
      if (state !== 'ask') return reset();
      state = 'cancelled';
      dialog.classList.remove('no'); void dialog.offsetWidth; dialog.classList.add('no');
      title.textContent = '好，什么都没改。';
      boxes.forEach((b) => (b.disabled = true));
      yes.textContent = '重新看看'; no.hidden = true;
    });
  }

  // 2: a squarified treemap whose blocks glide when the drive is cleaned.
  const tm = $('#treemap');
  if (tm) {
    const drive = JSON.parse($('#drive').textContent), info = $('#tm-info'), rest = info.textContent;
    const blocks = drive.map(([name, size, kind, note]) => {
      const el = document.createElement('div');
      el.className = `block2 ${kind}`;
      el.setAttribute('role', 'listitem');
      el.tabIndex = 0;
      el.innerHTML = '<b></b><span></span>';
      el.firstChild.textContent = name;
      const show = () => (info.textContent = `${name}：${note}`);
      el.addEventListener('pointerenter', show);
      el.addEventListener('focus', show);
      el.addEventListener('pointerleave', () => (info.textContent = rest));
      tm.append(el);
      return { el, name, size, kind };
    });
    // Squarified layout: fill the shorter side with a strip while the worst aspect ratio improves.
    function layout(values, x, y, w, h) {
      const out = [];
      let i = 0;
      const total = values.reduce((s, v) => s + v.value, 0), scale = (w * h) / total;
      const areas = values.map((v) => ({ ...v, area: v.value * scale }));
      const worst = (row, side) => {
        const sum = row.reduce((s, r) => s + r.area, 0);
        return Math.max(...row.map((r) => Math.max((side * side * r.area) / (sum * sum), (sum * sum) / (side * side * r.area))));
      };
      while (i < areas.length) {
        const side = Math.min(w, h);
        const row = [areas[i++]];
        while (i < areas.length && worst([...row, areas[i]], side) <= worst(row, side)) row.push(areas[i++]);
        const sum = row.reduce((s, r) => s + r.area, 0), thick = sum / side;
        let at = 0;
        for (const r of row) {
          const len = r.area / thick;
          out.push(w >= h ? { ...r, x, y: y + at, w: thick, h: len } : { ...r, x: x + at, y, w: len, h: thick });
          at += len;
        }
        if (w >= h) { x += thick; w -= thick; } else { y += thick; h -= thick; }
      }
      return out;
    }
    let after = false;
    function draw() {
      const freed = drive.filter((d) => d[2] === 'clean').reduce((s, d) => s + d[1], 0);
      const values = blocks.map((b) => ({ b, value: after && b.kind === 'clean' ? 0.001 : after && b.kind === 'free' ? b.size + freed : b.size }));
      // Small blocks get a floor so they can still be seen and pointed at.
      const shown = values.map((v) => ({ ...v, value: v.value < 0.01 ? v.value : Math.max(v.value, 4) })).sort((a, b) => b.value - a.value);
      for (const r of layout(shown, 0, 0, tm.clientWidth, tm.clientHeight)) {
        const { el, size, kind } = r.b;
        Object.assign(el.style, { left: `${r.x}px`, top: `${r.y}px`, width: `${r.w}px`, height: `${r.h}px`, opacity: after && kind === 'clean' ? 0 : '' });
        el.classList.toggle('tiny', r.w < 74 || r.h < 46);
        const gb = after && kind === 'free' ? size + freed : size;
        el.lastChild.textContent = `${+gb.toFixed(1)} GB`;
        el.setAttribute('aria-label', `${r.b.name} ${+gb.toFixed(1)} GB`);
      }
    }
    new ResizeObserver(draw).observe(tm);
    $('#after').addEventListener('click', (e) => {
      after = !after;
      e.currentTarget.setAttribute('aria-pressed', after);
      e.currentTarget.textContent = after ? '回到清理前' : '看清理后';
      info.textContent = after ? '清掉低风险的 5.5 GB 之后，剩余变成 10.8 GB。' : rest;
      draw();
    });
    $('#only').addEventListener('click', (e) => e.currentTarget.setAttribute('aria-pressed', tm.classList.toggle('only')));
  }

  // 3: a desktop: switch the look, drag the window.
  const win = $('#win');
  if (win) {
    const shot = $('#h3-shot'), shellGroup = $('#h3-shell'), styles = $('#h3-styles'), tint = $('#tint');
    let shell = 'classic', style = 'sky-blue';
    const update = () => {
      const src = `../public/assets/shots/zh-Hans-${style === 'sky-blue' ? '' : `${style}-`}${shell}-home-${root.dataset.theme}.webp`;
      if (shot.getAttribute('src') === src) return;
      shot.classList.add('loading');
      shot.src = src;
    };
    shot.addEventListener('load', () => shot.classList.remove('loading'));
    shellGroup.addEventListener('click', (e) => { const b = e.target.closest('button'); if (b) { shell = b.dataset.v; press(shellGroup, b); update(); } });
    styles.addEventListener('click', (e) => { const b = e.target.closest('button'); if (b) { style = b.dataset.v; press(styles, b); tint.style.setProperty('--tint', b.dataset.c); update(); } });
    onTheme(update);
    update();
    const grip = $('.grip', win);
    let from = null, at = { x: 0, y: 0 };
    const place = () => (win.style.transform = `translate(${at.x}px,${at.y}px)`);
    grip.addEventListener('pointerdown', (e) => { from = { x: e.clientX - at.x, y: e.clientY - at.y }; grip.setPointerCapture(e.pointerId); win.style.animation = 'none'; win.classList.add('drag'); });
    grip.addEventListener('pointermove', (e) => {
      if (!from) return;
      at = { x: Math.max(-520, Math.min(160, e.clientX - from.x)), y: Math.max(-60, Math.min(220, e.clientY - from.y)) };
      place();
    });
    const drop = () => { from = null; win.classList.remove('drag'); };
    grip.addEventListener('pointerup', drop);
    grip.addEventListener('pointercancel', drop);
    grip.addEventListener('dblclick', () => { at = { x: 0, y: 0 }; place(); });
  }

  // 4: point at a path, hear the verdict.
  const rows = $('.h4 .rows');
  if (rows) {
    const info = $('#h4-info'), rest = info.innerHTML;
    const words = { clean: ['可以清理', '批准后执行'], ask: ['需要你确认', '当前版本只预览'], never: ['绝不触碰', '没有任何规则覆盖它'] };
    const tell = (e) => {
      const span = e.target.closest('span[data-n]');
      if (!span) return;
      const [word, note] = words[span.className];
      info.innerHTML = '<span></span><b></b><em></em>';
      info.children[0].className = `badge ${span.className}`;
      info.children[0].textContent = word;
      info.children[1].textContent = span.dataset.n;
      info.children[2].textContent = note;
      info.children[2].style.cssText = 'font-style:normal;color:var(--dim)';
    };
    rows.addEventListener('pointerover', tell);
    rows.addEventListener('click', tell);
    rows.addEventListener('pointerleave', () => (info.innerHTML = rest));
  }

  // 5: drag between the two readings; sweep once on arrival so the handle is noticed.
  const split = $('#split');
  if (split) {
    const range = $('input', split);
    const set = (v) => split.style.setProperty('--cut', `${v}%`);
    let touched = false;
    // On a phone start with the list in full and pull the JSON out from the left edge.
    const home = innerWidth < 600 ? 8 : 50, swing = innerWidth < 600 ? 0 : 22;
    set(range.value = home);
    range.addEventListener('input', () => { touched = true; set(range.value); });
    if (!calm.matches) {
      const start = performance.now() + 500;
      const sweep = (now) => {
        if (touched) return;
        const p = Math.min(1, Math.max(0, (now - start) / 1800));
        set(home + Math.sin(p * Math.PI * 2) * swing * (1 - p * 0.3));
        if (p < 1) requestAnimationFrame(sweep); else set(home);
      };
      requestAnimationFrame(sweep);
    }
  }

  // 6: pick a symptom.
  const cases = $('#cases');
  if (cases) {
    const list = JSON.parse($('#cases-data').textContent), report = $('#report');
    let last = null;
    cases.addEventListener('click', (e) => {
      const b = e.target.closest('button');
      if (!b) return;
      last = b;
      const [name, checks, where, note] = list[+b.dataset.i];
      const title = $('#r-title');
      title.textContent = name;
      title.prepend(Object.assign(document.createElement('img'), { src: $('img', b).src, alt: '' }));
      $('#r-checks').replaceChildren(...checks.map((c, i) => { const li = document.createElement('li'); li.style.setProperty('--i', i); li.textContent = c; return li; }));
      $('#r-where').textContent = where;
      $('#r-note').textContent = note;
      cases.hidden = true;
      report.hidden = false;
      $('#back').focus({ preventScroll: true });
    });
    $('#back').addEventListener('click', () => { report.hidden = true; cases.hidden = false; last?.focus({ preventScroll: true }); });
  }

  // 7: send startup programs home, or call them back.
  const queue = $('#queue');
  if (queue) {
    const bench = $('#bench'), count = $('#q-count'), empty = $('#bench-empty');
    const move = (e) => {
      const button = e.target.closest('button');
      if (!button) return;
      const from = button.closest('ul'), to = from === queue ? bench : queue;
      const item = button.closest('li');
      to.append(item);
      // Keep the queue in its original order when someone comes back.
      if (to === queue) [...queue.children].sort((a, b) => a.firstElementChild.dataset.i - b.firstElementChild.dataset.i).forEach((li) => queue.append(li));
      count.textContent = queue.children.length;
      empty.hidden = bench.children.length > 0;
      button.focus({ preventScroll: true });
    };
    queue.addEventListener('click', move);
    bench.addEventListener('click', move);
  }

  // 8: undo the lines that can be undone.
  const log = $('.log');
  if (log) {
    log.addEventListener('click', (e) => {
      const button = e.target.closest('button');
      if (!button) return;
      const li = button.closest('li');
      li.classList.add('done');
      $('div span', li).textContent = button.dataset.after;
      button.remove();
      $('#u-left').textContent = $$('button', log).length;
    });
  }

  // 9: what a line of a rule means.
  const code = $('.code');
  if (code) {
    const notes = JSON.parse($('#notes').textContent);
    const tell = (e) => {
      const button = e.target.closest('button');
      if (!button) return;
      press(code, button);
      [$('#n-title').textContent, $('#n-text').textContent] = notes[button.dataset.k];
    };
    for (const type of ['click', 'pointerover', 'focusin']) code.addEventListener(type, tell);
  }

  // 10: the quiz.
  const card = $('#quiz');
  if (card) {
    const questions = JSON.parse($('#quiz-data').textContent), answers = $('#answers'), next = $('#z-next'), dots = $$('#dots li');
    const why = $('#z-why'), name = $('#z-name'), icon = $('#z-icon'), ask = why.textContent;
    let at = 0, score = 0, answered = false;
    const show = () => {
      answered = false;
      const [pic, title] = questions[at];
      icon.src = icon.src.replace(/thing-[a-z]+\.webp/, `thing-${pic}.webp`);
      icon.hidden = false;
      name.textContent = title;
      why.textContent = ask;
      next.hidden = true;
      answers.hidden = false;
      $$('button', answers).forEach((b) => { b.disabled = false; b.classList.remove('right', 'wrong'); });
      dots.forEach((d, i) => d.classList.toggle('now', i === at));
      card.classList.remove('turn'); void card.offsetWidth; card.classList.add('turn');
    };
    const answer = (button) => {
      if (answered || !button) return;
      answered = true;
      const [, , truth, reason] = questions[at], right = button.dataset.v === truth;
      score += right ? 1 : 0;
      $$('button', answers).forEach((b) => { b.disabled = true; if (b.dataset.v === truth) b.classList.add('right'); });
      if (!right) button.classList.add('wrong');
      why.textContent = `${right ? '答对了。' : '不是这个。'}${reason}`;
      dots[at].classList.remove('now');
      dots[at].classList.add(right ? 'ok' : 'bad');
      next.textContent = at === questions.length - 1 ? '看结果' : '下一题';
      next.hidden = false;
      next.focus({ preventScroll: true });
    };
    answers.addEventListener('click', (e) => answer(e.target.closest('button')));
    addEventListener('keydown', (e) => {
      if (e.target.closest('input') || e.ctrlKey || e.metaKey || !['1', '2', '3'].includes(e.key) || answers.hidden) return;
      answer($$('button', answers)[+e.key - 1]);
    });
    next.addEventListener('click', () => {
      if (at >= questions.length) { at = 0; score = 0; dots.forEach((d) => (d.className = '')); return show(); }
      if (++at < questions.length) return show();
      name.textContent = `答对 ${score} / ${questions.length}`;
      why.textContent = '拿不准也没关系：它动手之前会先列给你看。';
      icon.hidden = true;
      answers.hidden = true;
      next.textContent = '再来一次';
    });
    dots[0].classList.add('now');
  }

  // 11: the orb changes mode on click or wheel; the tray panel opens above it.
  const orb = $('#orb');
  if (orb) {
    const modes = JSON.parse($('#modes').textContent), label = $('#orb-name'), tray = $('#tray'), trayButton = $('#tray-btn');
    let mode = 0;
    const paint = () => {
      const [id, title] = modes[mode];
      $('img', orb).src = `img/orb-${id}-${root.dataset.theme}.webp`;
      tray.src = `img/tray-${root.dataset.theme}.webp`;
      label.textContent = `${title}模式`;
      orb.setAttribute('aria-label', `悬浮球，当前显示${title}，点击换模式`);
      orb.classList.remove('turn'); void orb.offsetWidth; orb.classList.add('turn');
    };
    const step = (by) => { mode = (mode + by + modes.length) % modes.length; paint(); };
    orb.addEventListener('click', () => step(1));
    let spun = 0;
    orb.addEventListener('wheel', (e) => { e.preventDefault(); if (e.timeStamp - spun > 220) { spun = e.timeStamp; step(e.deltaY > 0 ? 1 : -1); } }, { passive: false });
    trayButton.addEventListener('click', () => {
      tray.hidden = !tray.hidden;
      trayButton.setAttribute('aria-expanded', !tray.hidden);
      trayButton.textContent = tray.hidden ? '打开托盘面板' : '收起托盘面板';
    });
    onTheme(paint);
    paint();
  }

  // 13: toys that can be dragged and spring back; the desk leans toward the pointer.
  const stage = $('#c-stage');
  if (stage) {
    const hint = $('#c-hint'), deskImage = $('.c-desk', stage);
    if (!calm.matches && matchMedia('(pointer: fine)').matches) {
      stage.addEventListener('pointermove', (e) => {
        const r = stage.getBoundingClientRect();
        deskImage.style.setProperty('--px', ((e.clientX - r.left) / r.width - 0.5).toFixed(3));
        deskImage.style.setProperty('--py', ((e.clientY - r.top) / r.height - 0.5).toFixed(3));
      });
      stage.addEventListener('pointerleave', () => { deskImage.style.setProperty('--px', 0); deskImage.style.setProperty('--py', 0); });
    }
    $$('.toy', stage).forEach((toy) => {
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
  }

  // 13: the app's icons at both sides, each wired into the monitor, as on the current first screen.
  const wires = $('.h13 .wires');
  if (wires && stage) {
    const section = wires.parentElement, ctx = wires.getContext('2d'), deskImage = $('.c-desk', stage), nodeButtons = $$('.node', section);
    let traces = [], w = 0, h = 0, centre = [0, 0], accent = '', ink = '', frame = 0, last = 0, visible = true;

    const layout = () => {
      const box = section.getBoundingClientRect(), dpr = Math.min(devicePixelRatio || 1, 2);
      w = box.width; h = box.height;
      wires.width = w * dpr; wires.height = h * dpr;
      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
      // Where the monitor is inside the desk picture. The wires end a little behind it.
      const d = deskImage.getBoundingClientRect();
      const x = (f) => d.left - box.left + d.width * f, y = (f) => d.top - box.top + d.height * f;
      centre = [w / 2, y(0.36)];
      traces = [];
      for (const side of ['l', 'r']) {
        const dir = side === 'l' ? -1 : 1, edge = x(side === 'l' ? 0.262 : 0.713), inside = edge - dir * d.width * 0.05;
        const mine = nodeButtons.filter((b) => b.dataset.side === side && b.offsetWidth);
        mine.forEach((node, i) => {
          // offsetLeft/Top ignore the entrance scale; the element is centred on that point.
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
    };

    const colours = () => {
      accent = getComputedStyle(document.documentElement).getPropertyValue('--accent').trim();
      ink = document.documentElement.dataset.theme === 'dark' ? '255,255,255' : '0,0,0';
    };

    const point = (t, distance) => {
      const d = Math.max(0, Math.min(t.length, distance));
      let k = 1;
      while (k < t.at.length - 1 && d > t.at[k]) k++;
      const f = (d - t.at[k - 1]) / (t.at[k] - t.at[k - 1] || 1);
      return [0, 1].map((a) => t.points[k - 1][a] + (t.points[k][a] - t.points[k - 1][a]) * f);
    };

    const draw = (now) => {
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
      frame = visible && !calm.matches ? requestAnimationFrame(draw) : 0;
    };

    const refresh = () => { colours(); layout(); if (!frame) draw(performance.now()); };
    new ResizeObserver(refresh).observe(section);
    deskImage.addEventListener('load', refresh);
    onTheme(refresh);
    new IntersectionObserver(([entry]) => { visible = entry.isIntersecting; if (visible && !frame) draw(performance.now()); }).observe(section);
    const hint = $('#c-hint');
    nodeButtons.forEach((node) => {
      const show = () => { hint.textContent = node.dataset.say; if (!frame) draw(performance.now()); };
      node.addEventListener('pointerenter', show);
      node.addEventListener('focus', show);
      node.addEventListener('click', () => { nodeButtons.forEach((n) => n.classList.toggle('on', n === node)); show(); });
    });
  }

  // 12: the report, in two sizes.
  const paper = $('#paper');
  if (paper) {
    const go = $('#p-go'), title = $('#p-title'), boxes = $$('input', paper);
    const count = () => { const n = boxes.filter((b) => b.checked).length; go.textContent = n ? `处理已勾选的 ${n} 项` : '一项都没勾'; go.disabled = !n; };
    boxes.forEach((b) => b.addEventListener('change', count));
    let done = false;
    go.addEventListener('click', () => {
      done = !done;
      if (done) {
        const n = boxes.filter((b) => b.checked).length;
        title.textContent = `好了，处理了 ${n} 项。没勾的原样没动。`;
        boxes.forEach((b) => (b.disabled = true));
        go.textContent = '重新看一遍';
      } else {
        title.textContent = '检查完成，有 4 项建议处理';
        boxes.forEach((b) => (b.disabled = false));
        count();
      }
    });
    const sizes = $('.size');
    sizes.addEventListener('click', (e) => { const b = e.target.closest('button'); if (b) { press(sizes, b); paper.style.setProperty('--z', b.dataset.z); } });
  }
})();
