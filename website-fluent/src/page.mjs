// The homepage, rendered once per language by build.mjs.
import { THINGS } from './data.mjs';
import { REPO, STORE, VERSION, TESTS, esc,svg, renderHead, renderHeader, renderFooter } from './layout.mjs';
import { HERO_TO_FEATURE, BENTO_TO_FEATURE, FIX_TO_FEATURE } from './features/index.mjs';
import { homeSchema } from './schema.mjs';

export { REPO, VERSION };

// The first screen: the app's own icons down both sides, wired into the monitor, and four things to drag.
const NODES = {
  l: ['startup', 'uninstall', 'systemclean', 'duplicates', 'web'],
  r: ['hardware', 'popups', 'history', 'services', 'contextmenu'],
};
const PLACES = [[566, 200], [486, 302], [590, 414], [496, 522], [560, 632]];
const TOYS = ['broom', 'shield', 'lens', 'rocket'];

// The small drawings on the feature cards. Plain HTML and CSS, decorative.
function visual(key, t) {
  const [ok, ask, never] = t.can.verdicts;
  const rows = [['%Temp%', ok, 'clean'], ['…\\Chrome\\…\\Cache', ok, 'clean'], ['npm-cache', ask, 'ask'], ['…\\Login Data', never, 'never'], ['…\\Bookmarks', never, 'never']];
  switch (key) {
    case 'plan': return `<div class="v-plan">${rows.map(([path, word, tone], i) => `<div style="--i:${i}"><code>${path}</code><i></i><b class="${tone}">${word}</b></div>`).join('')}</div>`;
    case 'space': return '<div class="v-map"><i></i><i></i><i></i><i></i><i></i><i></i></div>';
    case 'boot': return `<div class="v-bars">${[88, 82, 90, 74, 60, 56, 48].map((h, i) => `<i style="--h:${h}%;--i:${i}"></i>`).join('')}</div>`;
    case 'defender': return '<div class="v-shield"><span><svg width="28" height="28" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 3l7 3v5c0 4.5-3 8.5-7 10-4-1.5-7-5.5-7-10V6z"/><path d="m9 12 2 2 4-4"/></svg></span><ul><li>Defender</li><li>ASR</li><li>CFA</li></ul></div>';
    case 'recovery': return '<div class="v-ring"><svg viewBox="0 0 80 80" width="96" height="96"><circle cx="40" cy="40" r="33"/><circle class="arc" cx="40" cy="40" r="33" pathLength="100"/></svg><b>30<small>d</small></b></div>';
    case 'update': return '<div class="v-ver"><s>1.2.0</s><i></i><b>1.3.0</b></div>';
    case 'wizard': return `<div class="v-pills">${t.fix.cards.slice(0, 7).map(([name], i) => `<span style="--i:${i}">${esc(name)}</span>`).join('')}</div>`;
    case 'dev': return '<div class="v-term"><code><span>$</span> wsl ext4.vhdx</code><code><span>$</span> nuget · npm · cargo</code></div>';
    case 'cli': return '<div class="v-term"><code><span>$</span> pcctl scan</code><code><span>$</span> pcctl mcp</code><code class="no">approve</code></div>';
    case 'themes': return `<div class="v-swatch">${['#1769d2', '#f6a85c', '#f3f4f6', '#b23a2b', '#3b5dc9', '#b0136f', '#4f46e5', '#3e6b3a', '#ff4f64'].map((c, i) => `<i style="--c:${c};--i:${i}"></i>`).join('')}</div>`;
    case 'network': return '<div class="v-layers"><i>NIC</i><i>DNS</i><i>Proxy</i><i>Hosts</i></div>';
    case 'hardware': return '<div class="v-battery"><span><i></i></span></div>';
    default: return '';
  }
}

const CARDS = [['plan', 'hero'], ['space', 'wide'], ['boot', 'wide'], ['defender', 'half'], ['recovery', 'half'], ['update', 'third'], ['wizard', 'third'], ['dev', 'third'], ['cli', 'quarter'], ['themes', 'quarter'], ['network', 'quarter'], ['hardware', 'quarter']];

export default function page(t, data, { root, siteUrl, path }) {
  const a = `${root}assets`;
  const counts = { clean: data.rules.filter((r) => r.verdict === 'clean').length, ask: data.rules.filter((r) => r.verdict === 'ask').length };
  const byId = new Map([...data.rules, ...data.never].map((r) => [r.id, r]));
  const things = THINGS.map((thing) => ({ ...thing, item: byId.get(thing.rule ?? thing.never) }));
  const nodes = ['l', 'r'].flatMap((side) => NODES[side].map((id, i) => {
    const [name, say] = t.hero.nodes[id];
    const target = `features/${HERO_TO_FEATURE[id]}/`;
    return `<a class="node" href="${target}" data-side="${side}" data-say="${esc(say)}" style="--x:${PLACES[i][0]};--y:${PLACES[i][1]};--i:${i * 2 + (side === 'r')}" aria-label="${esc(say)}"><img src="${a}/img/app-${id}.webp" alt="" width="160" height="160"><span class="led"></span><span class="tip">${esc(name)} ↗</span></a>`;
  }));
  const toys = TOYS.map((id) => {
    const [name, say] = t.hero.toys[id];
    return `<button type="button" class="toy toy-${id}" data-say="${esc(say)}" aria-label="${esc(t.hero.drag.replace('{name}', name))}"><img src="${a}/img/toy-${id}.webp" alt="" width="480" height="480" draggable="false"></button>`;
  });
  const [before, after, underlined, end] = t.hero.title;
  const tally = (v) => things.filter((x) => x.item.verdict === v).length;
  const payload = { rules: data.rules, never: data.never.map((n) => ({ ...n, never: [] })), words: t.verdict, none: t.hero.none, things: THINGS.map((x) => [x.rule ?? x.never, x.icon]), get: t.get, faces: { alt: t.faces.alt } };
  const release = `${REPO}/releases/download/v${VERSION}`;
  const label = (s) => `<p class="label">${esc(s)}</p>`;

  return `<!doctype html>
<html lang="${t.lang}">
${renderHead({
  lang: t.lang,
  key: t.key,
  title: t.title,
  description: t.description,
  root,
  assets: a,
  siteUrl,
  path,
  zhPath: '/',
  enPath: '/en/',
  jsonLd: homeSchema({ t, siteUrl, path }),
})}
<body>
<a class="skip" href="#main">${esc(t.skip)}</a>
${renderHeader({ t, assets: a, homeHref: '#top', otherHref: t.other.href, isHome: true })}

<main id="main">
<section class="hero" id="top">
  <canvas aria-hidden="true"></canvas>
  ${nodes.join('\n  ')}
  <a class="pill" href="changelog/"><i></i><b>${esc(t.hero.pill)}</b><span>${esc(t.hero.pillMore)}</span></a>
  <h1>${esc(before)}<br>${esc(after)}${t.key === 'en' ? ' ' : ''}<span class="u">${esc(underlined)}<svg viewBox="0 0 300 20" preserveAspectRatio="none" aria-hidden="true"><defs><linearGradient id="swoosh" gradientUnits="userSpaceOnUse" x1="0" x2="300" y1="0" y2="0"><stop offset="0" class="from"/><stop offset="1" class="to"/></linearGradient></defs><path d="M4 14 C 80 3, 180 3, 296 12"/></svg></span>${esc(end)}</h1>
  <p class="sub">${esc(t.hero.sub)}</p>
  <div class="actions">
    <a class="btn accent" href="#get">${esc(t.hero.download)}</a>
    <a class="btn subtle" href="#things">${esc(t.hero.try)}</a>
  </div>
  <div class="stage3d" id="scene">
    <div class="scene">
      <img class="desk" src="${a}/img/desk.webp" alt="${esc(t.hero.scene)}" width="1400" height="933" fetchpriority="high">
      ${toys.join('\n      ')}
    </div>
  </div>
  <p class="toy-hint" id="toy-hint" aria-live="polite">${esc(t.hero.hint)}</p>
  <ul class="chips">${t.hero.chips.map((c) => `<li class="card">${esc(c)}</li>`).join('')}</ul>
</section>

<section class="shell block" id="can">
  <div class="head can-head-row">
    <div>${label(t.can.label)}<h2>${esc(t.can.title)}</h2><p>${esc(t.can.sub)}</p></div>
    <a class="doc-link" href="features/">${esc(t.feat.allFeatures)} ↗</a>
  </div>
  <div class="bento" data-spotlight>
    ${CARDS.map(([key, size], i) => `<a class="card lit feature reveal" data-size="${size}" href="features/${BENTO_TO_FEATURE[key]}/"><span class="index">${String(i + 1).padStart(2, '0')}</span><span class="go" aria-hidden="true">↗</span><div class="visual" aria-hidden="true">${visual(key, t)}</div><div class="meta"><h3>${esc(t.can.cards[key][0])}</h3><p>${esc(t.can.cards[key][1])}</p></div></a>`).join('\n    ')}
  </div>
</section>

<section class="shell block" id="things">
  <div class="head mid">${label(t.things.label)}<h2>${esc(t.things.title)}</h2><p>${esc(t.things.sub)}</p></div>
  <div class="lookup">
    <div class="chip" id="chip">${svg('search', 18)}
      <input id="q" type="text" role="combobox" aria-expanded="false" aria-controls="options" aria-autocomplete="list" autocomplete="off" spellcheck="false" placeholder="${esc(t.things.placeholder)}" aria-label="${esc(t.things.title)}">
      <kbd>/</kbd>
    </div>
    <ul id="options" role="listbox" aria-label="${esc(t.things.results)}" hidden></ul>
    <p class="hint">${esc(t.things.hint)}</p>
  </div>
  <article class="card answer" id="answer" aria-live="polite"></article>
  <div class="filters" role="group" aria-label="${esc(t.things.title)}">
    ${[['all', t.things.all, things.length], ['clean', t.verdict.clean, tally('clean')], ['ask', t.verdict.ask, tally('ask')], ['never', t.verdict.never, tally('never')]].map(([id, name, n], i) => `<button type="button" class="btn subtle ${id}" data-filter="${id}" aria-pressed="${i === 0}">${esc(name)} <code>${n}</code></button>`).join('')}
  </div>
  <div class="grid16" data-spotlight>
    ${things.map((x) => `<button type="button" class="card lit thing reveal" data-id="${esc(x.item.id)}" data-v="${x.item.verdict}"><img src="${a}/img/thing-${x.icon}.webp" alt="" width="128" height="128" loading="lazy"><b>${esc(x.item.name)}</b><span class="badge ${x.item.verdict}">${esc(t.verdict[x.item.verdict])}</span></button>`).join('\n    ')}
  </div>
  <div class="card plate">
    <dl>${[[data.rules.length, t.stats.rules], [counts.clean, t.stats.low], [counts.ask, t.stats.ask], [TESTS, t.stats.tests]].map(([n, name]) => `<div><dt>${esc(name)}</dt><dd>${n}</dd></div>`).join('')}</dl>
    <div class="mix">
      <div aria-hidden="true"><span class="clean" style="--w:${counts.clean}"></span><span class="ask" style="--w:${counts.ask}"></span></div>
      <ul><li class="clean">${esc(t.stats.mixClean)} <code>${Math.round((counts.clean / data.rules.length) * 100)}%</code></li><li class="ask">${esc(t.stats.mixAsk)} <code>${Math.round((counts.ask / data.rules.length) * 100)}%</code></li><li class="never">${esc(t.stats.mixNever)}</li></ul>
    </div>
  </div>
</section>

<section class="shell block" id="flow">
  ${label(t.flow.label)}
  <div class="pair">
    <div class="card list reveal"><h2>${esc(t.flow.stepsTitle)}</h2><ol>${t.flow.steps.map(([name, note]) => `<li><b>${esc(name)}</b><span>${esc(note)}</span></li>`).join('')}</ol></div>
    <div class="card list reveal"><h2>${esc(t.flow.newTitle)}</h2><ul>${t.flow.news.map(([name, note]) => `<li><b>${esc(name)}</b><span>${esc(note)}</span></li>`).join('')}</ul><a class="more" href="changelog/">${esc(t.flow.all)}</a></div>
  </div>
</section>

<section class="shell block" id="faces">
  <div class="head">${label(t.faces.label)}<h2>${esc(t.faces.title)}</h2><p>${esc(t.faces.sub)}</p></div>
  <div class="stage card">
    <img class="wall light" src="${a}/img/mica-light.webp" alt="" loading="lazy" width="1920" height="1080">
    <img class="wall dark" src="${a}/img/mica-dark.webp" alt="" loading="lazy" width="1920" height="1080">
    <div class="window"><img id="shot" src="${a}/shots/${t.shot}-simple-home-light.webp" alt="${esc(t.faces.alt)}" width="2560" height="1640" loading="lazy" data-base="${a}/shots/${t.shot}-"></div>
    <div class="controls">
      <div class="seg" role="group" aria-label="${esc(t.faces.shell)}" data-group="shell">${t.faces.shells.map(([v, name], i) => `<button type="button" data-value="${v}" aria-pressed="${i === 0}">${esc(name)}</button>`).join('')}</div>
    </div>
  </div>
  <div class="styles" role="group" aria-label="${esc(t.faces.style)}" data-group="style">${t.faces.styles.map(([id, name]) => `<button type="button" class="btn subtle" data-value="${id}" aria-pressed="false">${esc(name)}</button>`).join('')}</div>
</section>

<section class="shell block" id="fix">
  <div class="head">${label(t.fix.label)}<h2>${esc(t.fix.title)}</h2><p>${esc(t.fix.sub)}</p></div>
  <div class="fixes" data-spotlight>
    ${t.fix.cards.map(([name, note], i) => `<a class="card lit fix reveal" href="features/${FIX_TO_FEATURE[i]}/"><span class="go" aria-hidden="true">↗</span><img src="${a}/img/scene-${i}.webp" alt="" width="160" height="160" loading="lazy"><h3>${esc(name)}</h3><p>${esc(note)}</p></a>`).join('\n    ')}
  </div>
</section>

<section class="shell block" id="compare">
  <div class="head mid">${label(t.compare.label)}<h2>${esc(t.compare.title)}</h2><p class="geo-summary">${esc(t.compare.summary)}</p></div>
  <div class="card compare-card">
    <div class="table-wrap">
      <table class="doc-table compare-table">
        <caption class="sr-only">${esc(t.compare.caption)}</caption>
        <thead><tr>${t.compare.columns.map((c) => `<th scope="col">${esc(c)}</th>`).join('')}</tr></thead>
        <tbody>${t.compare.rows.map((r) => `<tr>${r.map((cell, i) => (i === 0 ? `<th scope="row">${esc(cell)}</th>` : `<td${i === 1 ? ' class="col-us"' : ''}>${esc(cell)}</td>`)).join('')}</tr>`).join('')}</tbody>
      </table>
    </div>
  </div>
</section>

<section class="block narrow" id="faq">
  <div class="head mid">${label(t.faq.label)}<h2>${esc(t.faq.title)}</h2></div>
  ${t.faq.items.map(([q, answer], i) => `<details class="card qa"${i ? '' : ' open'}><summary>${esc(q)}${svg('chevron', 14)}</summary><p>${esc(answer)}</p></details>`).join('\n  ')}
</section>

<section class="shell block" id="get">
  <div class="card download">
    <div class="get-head"><h2>${esc(t.get.title)}</h2><p>${esc(t.get.sub)}</p></div>
    <div class="choices">
      ${[['arch', t.get.arch, [['x64', t.get.x64], ['arm64', t.get.arm64]]], ['edition', t.get.edition, [['setup.exe', t.get.setup], ['portable.zip', t.get.portable]]], ['runtime', t.get.runtime, [['', t.get.full], ['fd-', t.get.fd]]]]
        .map(([group, name, options]) => `<fieldset><legend>${esc(name)}</legend><div class="seg" data-group="${group}">${options.map(([v, text], i) => `<button type="button" data-value="${v}" aria-pressed="${i === 0}">${esc(text)}</button>`).join('')}</div></fieldset>`).join('\n      ')}
    </div>
    <p class="get-note" id="get-note" aria-live="polite">${esc(t.get.setupNote)}</p>
    <a class="btn accent big" id="get-file" href="${release}/openPCManager-${VERSION}-win-x64-setup.exe" data-base="${release}/openPCManager-${VERSION}-win-">${esc(t.get.button)} <code>openPCManager-${VERSION}-win-x64-setup.exe</code></a>
    <p class="get-links"><a href="${release}/SHA256SUMS.txt">${esc(t.get.sums)}</a><a href="${REPO}/releases/tag/v${VERSION}">${esc(t.get.all)}</a></p>
    <p class="get-small" id="get-away" hidden>${esc(t.get.notWindows)}</p>
    <p class="get-small">${esc(t.get.warn)}</p>
    <div class="get-store">
      <a class="btn subtle" href="${STORE}">${esc(t.get.store)} ↗</a>
      <p class="get-small">${esc(t.get.storeNote)}</p>
    </div>
  </div>
</section>
</main>

${renderFooter({ t, assets: a, homeHref: '#top', isHome: true, docBase: '', featBase: 'features/' })}

<script type="application/json" id="data">${JSON.stringify(payload).replace(/</g, '\\u003c')}</script>
<script src="${a}/site.js" defer></script>
</body>
</html>
`;
}
