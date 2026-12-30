// Renders the /features/ directory page and all 16 dedicated /features/<slug>/ landing pages.
import { VERSION, esc, svg, renderHead, renderHeader, renderFooter } from './layout.mjs';
import { FEATURES, FEATURE_MAP, FEATURE_GROUPS } from './features/index.mjs';
import { featuresHubSchema, featureSchema } from './schema.mjs';

const fmt = (s) => esc(s).replace(/`([^`]+)`/g, '<code>$1</code>');

function iconSrc(icon, assets) {
  if (icon.startsWith('assets-custom:')) {
    return `${assets}/features/icons/${icon.slice('assets-custom:'.length)}.png`;
  }
  return `${assets}/${icon}`;
}

function resolveSecondaryHref(target, { homeHref, docBase, featBase }) {
  if (target === 'home-things') return `${homeHref}#things`;
  if (target === 'home-top') return homeHref;
  if (target.startsWith('doc:')) return `${docBase}${target.slice(4)}/`;
  if (target.startsWith('feature:')) return `${featBase}${target.slice(8)}/`;
  return `${homeHref}#get`;
}

function renderCliSnippets(t) {
  const cliCmd = `pcctl scan
pcctl clean inspect --scan-id <id> --candidate-id <item>
pcctl plan --scan-id <id> --free-gb 20
pcctl health
pcctl network
pcctl hardware
pcctl audit`;
  const mcpJson = `{
  "mcpServers": {
    "openpcmanager": {
      "command": "C:\\\\Program Files\\\\openPCManager\\\\pcctl.exe",
      "args": ["mcp"]
    }
  }
}`;
  return `<div class="feat-cli-grid">
  <div class="feat-code-card">
    <div class="feat-code-head"><span>PowerShell · pcctl</span><button type="button" class="copy-btn" data-copy="${esc(cliCmd)}" data-copied="${esc(t.feat.copied)}">${esc(t.feat.copy)}</button></div>
    <pre><code>${esc(cliCmd)}</code></pre>
  </div>
  <div class="feat-code-card">
    <div class="feat-code-head"><span>MCP stdio config (16 read-only tools)</span><button type="button" class="copy-btn" data-copy="${esc(mcpJson)}" data-copied="${esc(t.feat.copied)}">${esc(t.feat.copy)}</button></div>
    <pre><code>${esc(mcpJson)}</code></pre>
  </div>
</div>`;
}

function renderDiagram(kind, t) {
  const zh = t.key === 'zh';
  switch (kind) {
    case 'duplicates':
      return `<div class="diag-flow">
  <div class="diag-step"><span>01</span><b>${zh ? '大小分组 + 硬链接过滤' : 'Size & hard-link filter'}</b><small>${zh ? '剔除唯一大小与共享硬链接' : 'Drops unique sizes & hard links'}</small></div>
  <i class="diag-arrow" aria-hidden="true">→</i>
  <div class="diag-step"><span>02</span><b>${zh ? 'XxHash3 首尾指纹' : 'XxHash3 edge hash'}</b><small>${zh ? '高速初筛，不读全文' : 'Fast partial chunk check'}</small></div>
  <i class="diag-arrow" aria-hidden="true">→</i>
  <div class="diag-step"><span>03</span><b>${zh ? '流式 SHA-256 确认' : 'Streaming SHA-256'}</b><small>${zh ? '精确比对，低内存峰值' : 'Exact byte-safe match'}</small></div>
  <i class="diag-arrow" aria-hidden="true">→</i>
  <div class="diag-step safe"><span>04</span><b>${zh ? '每组留 ≥ 1 份 · 进回收站' : 'Keep ≥ 1 copy · Recycle Bin'}</b><small>${zh ? '默认 0 勾选，随时可还原' : 'Nothing pre-ticked'}</small></div>
</div>`;

    case 'apps':
      return `<div class="diag-tabs-box">
  <div class="diag-tab-bar">
    <span class="active">${zh ? '已安装软件' : 'Installed apps'}</span>
    <span>${zh ? 'WinGet 更新' : 'WinGet updates'}</span>
    <span>${zh ? '官方运行库' : 'Official runtimes'}</span>
  </div>
  <div class="diag-rows">
    <div><b>Microsoft Edge</b><code>${zh ? '真实图标 · 清单导出' : 'Real icon · export'}</code><span class="doc-badge ok">${zh ? '普通权限卸载' : 'Standard uninstall'}</span></div>
    <div><b>Git for Windows</b><code>2.48 → 2.49</code><span class="doc-badge muted">${zh ? '可忽略此版本' : 'Ignorable'}</span></div>
    <div><b>VC++ 2015–2022 Redist</b><code>${zh ? '微软官方源' : 'Microsoft official'}</code><span class="doc-badge ok">${zh ? '零散装 DLL' : 'No loose DLLs'}</span></div>
  </div>
</div>`;

    case 'cli-mcp':
      return renderCliSnippets(t);

    case 'network':
      return `<div class="diag-layers">
  <div class="diag-layer"><i>L1</i><b>${zh ? '网卡与链路（NIC）' : 'Adapter & link (NIC)'}</b><span class="doc-badge muted">${zh ? '离线只读' : 'Offline'}</span></div>
  <div class="diag-layer"><i>L2</i><b>${zh ? '本地 Hosts 与 DNS 配置' : 'Hosts & DNS config'}</b><span class="doc-badge muted">${zh ? '离线只读' : 'Offline'}</span></div>
  <div class="diag-layer"><i>L3</i><b>${zh ? '系统代理 5 字段检查' : '5-field proxy check'}</b><span class="doc-badge ok">${zh ? '冲突检测' : 'Conflict guard'}</span></div>
  <div class="diag-layer"><i>L4</i><b>${zh ? '进程与端口映射' : 'Port-to-process map'}</b><span class="doc-badge muted">${zh ? '离线只读' : 'Offline'}</span></div>
  <div class="diag-layer"><i>L5</i><b>${zh ? '系统 DNS vs 对照 DNS' : 'System vs ref DNS'}</b><span class="doc-badge accent">${zh ? '按需点击' : 'On demand'}</span></div>
  <div class="diag-layer"><i>L6</i><b>${zh ? 'TCP / ICMP / Wi-Fi / 路由' : 'TCP / ICMP / Wi-Fi / route'}</b><span class="doc-badge accent">${zh ? '按需点击' : 'On demand'}</span></div>
</div>`;

    case 'hardware':
      return `<div class="diag-sensors">
  <div class="diag-sensor"><b>CPU / RAM / GPU</b><span>${zh ? 'Hardware.Info 免驱动' : 'Driverless via Hardware.Info'}</span><small class="ok">${zh ? '用户态只读' : 'User-mode read'}</small></div>
  <div class="diag-sensor"><b>${zh ? '电池与电源趋势' : 'Battery & power'}</b><span>${zh ? '设计 vs 满充容量' : 'Design vs full capacity'}</span><small class="ok">${zh ? '原生 API' : 'Native API'}</small></div>
  <div class="diag-sensor"><b>S.M.A.R.T. / NVMe</b><span>${zh ? '温度 · 健康度 · 磨损' : 'Temp · health · wear'}</span><small class="ok">${zh ? '安装版只读' : 'Installer read-only'}</small></div>
  <div class="diag-sensor muted"><b>WinRing0 / MSR</b><span>${zh ? '高危第三方内核驱动' : 'Risky kernel driver'}</span><small class="off">${zh ? '故意不加载' : 'Intentionally omitted'}</small></div>
</div>`;

    case 'popups':
      return `<div class="diag-flow">
  <div class="diag-step"><span>01</span><b>${zh ? '用户态窗口观察' : 'User-mode watch'}</b><small>${zh ? '默认仅记录，零误关' : 'Log-only by default'}</small></div>
  <i class="diag-arrow" aria-hidden="true">→</i>
  <div class="diag-step"><span>02</span><b>${zh ? '归属进程定位' : 'Process attribution'}</b><small>${zh ? '查出哪个 EXE 在弹窗' : 'Pinpoints owning EXE'}</small></div>
  <i class="diag-arrow" aria-hidden="true">→</i>
  <div class="diag-step safe"><span>03</span><b>${zh ? '按需添加关闭规则' : 'Opt-in close rule'}</b><small>${zh ? '零注入，随时可删除' : 'No injection, reversible'}</small></div>
</div>`;

    case 'services':
      return `<div class="diag-tabs-box">
  <div class="diag-tab-bar">
    <span class="active">${zh ? '非微软第三方服务' : 'Non-Microsoft services'}</span>
    <span>${zh ? '微软核心服务（已硬锁）' : 'Core Windows (locked)'}</span>
  </div>
  <div class="diag-rows">
    <div><b>${zh ? '某第三方后台更新服务' : 'Third-party updater service'}</b><code>${zh ? '备份原类型：自动 → 禁用' : 'Backup: Auto → Disabled'}</code><span class="doc-badge ok">${zh ? '1 键还原' : '1-click restore'}</span></div>
    <div><b>WinDefend / wuauserv</b><code>${zh ? '核心系统与安全服务' : 'Critical OS & security'}</code><span class="doc-badge muted">${zh ? '硬锁禁止' : 'Hard-locked'}</span></div>
  </div>
</div>`;

    case 'contextmenu':
      return `<div class="diag-tabs-box">
  <div class="diag-tab-bar">
    <span class="active">${zh ? '5 类资源管理器位置' : '5 Explorer locations'}</span>
    <span>LegacyDisable</span>
  </div>
  <div class="diag-rows">
    <div><b>${zh ? '文件 / 所有对象 / 文件夹 / 背景 / 桌面' : 'Files / All / Folders / Background / Desktop'}</b><code>HKCR / HKLM</code><span class="doc-badge ok">${zh ? '保留原键' : 'Key preserved'}</span></div>
    <div><b>${zh ? '多余第三方右键项' : 'Unused third-party entry'}</b><code>LegacyDisable = ""</code><span class="doc-badge ok">${zh ? '随时恢复' : 'Instant restore'}</span></div>
  </div>
</div>`;

    default:
      return '';
  }
}

function renderVisual(feature, t, assets) {
  const v = feature.visual;
  if (v.type === 'screenshot') {
    return `<figure class="feat-stage card">
  <img class="wall light" src="${assets}/img/mica-light.webp" alt="" loading="lazy" width="1920" height="1080">
  <img class="wall dark" src="${assets}/img/mica-dark.webp" alt="" loading="lazy" width="1920" height="1080">
  <div class="feat-shot-frame"><img src="${assets}/${v.src}" alt="${esc(v.alt[t.key])}" width="${v.width}" height="${v.height}" loading="eager" fetchpriority="high"></div>
  <figcaption class="feat-stage-caption">${esc(v.caption[t.key])}</figcaption>
</figure>`;
  }

  if (v.type === 'screenshots') {
    return `<div class="feat-shots-stack">${v.items.map((item, i) => `<figure class="feat-stage card">
  <img class="wall light" src="${assets}/img/mica-light.webp" alt="" loading="lazy" width="1920" height="1080">
  <img class="wall dark" src="${assets}/img/mica-dark.webp" alt="" loading="lazy" width="1920" height="1080">
  <div class="feat-shot-frame"><img src="${assets}/${item.src}" alt="${esc(item.alt[t.key])}" width="${item.width}" height="${item.height}" loading="${i === 0 ? 'eager' : 'lazy'}"${i === 0 ? ' fetchpriority="high"' : ''}></div>
  <figcaption class="feat-stage-caption">${esc(item.caption[t.key])}</figcaption>
</figure>`).join('\n')}</div>`;
  }

  if (v.type === 'themes-live') {
    return `<div class="feat-themes-wrap">
  <div class="stage card">
    <img class="wall light" src="${assets}/img/mica-light.webp" alt="" loading="lazy" width="1920" height="1080">
    <img class="wall dark" src="${assets}/img/mica-dark.webp" alt="" loading="lazy" width="1920" height="1080">
    <div class="window"><img id="shot" src="${assets}/shots/${t.shot}-simple-home-light.webp" alt="${esc(t.faces.alt)}" width="2560" height="1640" loading="eager" data-base="${assets}/shots/${t.shot}-"></div>
    <div class="controls">
      <div class="seg" role="group" aria-label="${esc(t.faces.shell)}" data-group="shell">${t.faces.shells.map(([val, name], i) => `<button type="button" data-value="${val}" aria-pressed="${i === 0}">${esc(name)}</button>`).join('')}</div>
    </div>
  </div>
  <div class="styles" role="group" aria-label="${esc(t.faces.style)}" data-group="style">${t.faces.styles.map(([id, name]) => `<button type="button" class="btn subtle" data-value="${id}" aria-pressed="false">${esc(name)}</button>`).join('')}</div>
  <div class="feat-shots-pair">
    <figure class="feat-stage card">
      <div class="feat-shot-frame"><img src="${assets}/${v.secondary.src}" alt="${esc(v.secondary.alt[t.key])}" width="${v.secondary.width}" height="${v.secondary.height}" loading="lazy"></div>
      <figcaption class="feat-stage-caption">${esc(v.secondary.caption[t.key])}</figcaption>
    </figure>
    <figure class="feat-stage card">
      <div class="feat-shot-frame"><img src="${assets}/${v.showcase.src}" alt="${esc(v.showcase.alt[t.key])}" width="${v.showcase.width}" height="${v.showcase.height}" loading="lazy"></div>
      <figcaption class="feat-stage-caption">${esc(v.showcase.caption[t.key])}</figcaption>
    </figure>
  </div>
</div>`;
  }

  return `<figure class="feat-stage feat-stage-diagram card">
  ${renderDiagram(v.kind, t)}
  <figcaption class="feat-stage-caption">${esc(v.caption[t.key])}</figcaption>
</figure>`;
}

export function featureDetailPage(t, slug, { root, siteUrl, path, homeHref, docBase, featBase, otherHref }) {
  const f = FEATURE_MAP.get(slug);
  const c = f[t.key];
  const assets = `${root}assets`;
  const zhPath = `/features/${slug}/`;
  const enPath = `/en/features/${slug}/`;
  const secHref = resolveSecondaryHref(c.secondaryCta.target, { homeHref, docBase, featBase });
  const relatedCards = f.related.map((rs) => {
    const rf = FEATURE_MAP.get(rs);
    const rc = rf[t.key];
    return `<a class="card lit feat-card" href="${esc(`${featBase}${rs}/`)}">
      <span class="go" aria-hidden="true">↗</span>
      <img class="feat-card-icon" src="${iconSrc(rf.icon, assets)}" alt="" width="44" height="44" loading="lazy">
      <h3>${esc(rc.name)}</h3>
      <p>${esc(rc.shortDesc)}</p>
    </a>`;
  }).join('\n    ');

  return `<!doctype html>
<html lang="${t.lang}">
${renderHead({
  lang: t.lang,
  key: t.key,
  title: c.pageTitle,
  description: c.description,
  root,
  assets,
  siteUrl,
  path,
  zhPath,
  enPath,
  jsonLd: featureSchema({ t, siteUrl, path, feature: f, slug }),
})}
<body>
<a class="skip" href="#main">${esc(t.skip)}</a>
${renderHeader({ t, assets, homeHref, otherHref, isHome: false, findHref: `${homeHref}#things` })}

<main id="main" class="shell feat-wrap">
  <nav class="doc-crumb" aria-label="${esc(t.docs.breadcrumb)}">
    <a href="${esc(homeHref)}">${esc(t.docs.home)}</a>
    <span aria-hidden="true">/</span>
    <a href="${esc(featBase)}">${esc(t.feat.hubTitle)}</a>
    <span aria-hidden="true">/</span>
    <span aria-current="page">${esc(c.name)}</span>
  </nav>

  <header class="feat-hero">
    <div class="feat-hero-top">
      <img class="feat-icon" src="${iconSrc(f.icon, assets)}" alt="" width="64" height="64">
      <div>
        <p class="label">${esc(c.eyebrow)}</p>
        <div class="feat-pills">${c.badges.map((b) => `<span class="doc-badge ok">${esc(b)}</span>`).join('')}</div>
      </div>
    </div>
    <h1>${esc(c.title)}</h1>
    <p class="feat-lead">${esc(c.lead)}</p>
    <div class="feat-cta-row">
      <a class="btn accent" href="${esc(`${homeHref}#get`)}">${esc(t.docs.download.replace('{v}', VERSION))}</a>
      <a class="btn subtle" href="${esc(secHref)}">${esc(c.secondaryCta.label)}</a>
    </div>
  </header>

  ${renderVisual(f, t, assets)}

  <section class="card feat-metrics" aria-label="${esc(t.feat.metricsLabel)}">
    <dl>${c.metrics.map(([val, label]) => `<div><dt>${esc(label)}</dt><dd>${esc(val)}</dd></div>`).join('')}</dl>
  </section>

  <section class="feat-section">
    <div class="head"><h2>${esc(t.feat.includes)}</h2></div>
    <div class="feat-grid" data-spotlight>
      ${c.capabilities.map((cap) => `<article class="card lit feat-cap reveal"><h3>${esc(cap.title)}</h3><p>${fmt(cap.desc)}</p></article>`).join('\n      ')}
    </div>
  </section>

  <section class="feat-section">
    <div class="head"><h2>${esc(t.feat.howItWorks)}</h2></div>
    <ol class="feat-flow">${c.steps.map(([title, desc], i) => `<li class="card reveal"><span>${String(i + 1).padStart(2, '0')}</span><h3>${esc(title)}</h3><p>${fmt(desc)}</p></li>`).join('')}</ol>
  </section>

  <section class="card doc-card feat-detail">
    <h2>${esc(c.detail.heading)}</h2>
    <div class="table-wrap">
      <table class="doc-table">
        <thead><tr>${c.detail.columns.map((col) => `<th scope="col">${esc(col)}</th>`).join('')}</tr></thead>
        <tbody>${c.detail.rows.map((row) => `<tr>${row.map((cell) => `<td>${fmt(cell)}</td>`).join('')}</tr>`).join('')}</tbody>
      </table>
    </div>
  </section>

  <section class="feat-section">
    <div class="head"><h2>${esc(t.feat.boundaries)}</h2></div>
    <div class="feat-boundary">
      <article class="card feat-bound-card do">
        <h3>${esc(t.feat.does)}</h3>
        <ul>${c.does.map((item) => `<li>${fmt(item)}</li>`).join('')}</ul>
      </article>
      <article class="card feat-bound-card never">
        <h3>${esc(t.feat.never)}</h3>
        <ul>${c.never.map((item) => `<li>${fmt(item)}</li>`).join('')}</ul>
      </article>
    </div>
  </section>

  <section class="feat-section feat-faq">
    <div class="head"><h2>${esc(t.feat.faq)}</h2></div>
    ${c.faq.map(([q, a], i) => `<details class="card qa"${i === 0 ? ' open' : ''}><summary>${esc(q)}${svg('chevron', 14)}</summary><p>${fmt(a)}</p></details>`).join('\n    ')}
  </section>

  <section class="feat-section">
    <div class="head feat-rel-head">
      <h2>${esc(t.feat.related)}</h2>
      <a class="doc-link" href="${esc(featBase)}">${esc(t.feat.allFeatures)} ↗</a>
    </div>
    <div class="feat-related" data-spotlight>
      ${relatedCards}
    </div>
  </section>

  <div class="doc-foot-cta">
    <a class="btn subtle" href="${esc(featBase)}">${svg('arrowLeft', 15)}${esc(t.feat.allFeatures)}</a>
    <a class="btn accent" href="${esc(`${homeHref}#get`)}">${esc(t.docs.download.replace('{v}', VERSION))}</a>
  </div>
</main>

${renderFooter({ t, assets, homeHref, isHome: false, docBase, featBase })}
<script src="${assets}/site.js" defer></script>
</body>
</html>
`;
}

export function featuresIndexPage(t, { root, siteUrl, path, homeHref, docBase, featBase, otherHref }) {
  const assets = `${root}assets`;
  const zhPath = '/features/';
  const enPath = '/en/features/';

  const groupSections = FEATURE_GROUPS.map((g) => {
    const info = t.feat.groups[g];
    const cards = FEATURES.filter((f) => f.group === g).map((f) => {
      const c = f[t.key];
      return `<a class="card lit feat-card reveal" href="${esc(`${featBase}${f.slug}/`)}">
        <span class="go" aria-hidden="true">↗</span>
        <img class="feat-card-icon" src="${iconSrc(f.icon, assets)}" alt="" width="48" height="48" loading="lazy">
        <h3>${esc(c.name)}</h3>
        <p>${esc(c.shortDesc)}</p>
        <div class="feat-card-badges">${c.badges.slice(0, 2).map((b) => `<span class="doc-badge muted">${esc(b)}</span>`).join('')}</div>
      </a>`;
    }).join('\n      ');
    return `<section class="feat-section">
      <div class="head"><h2>${esc(info.title)}</h2><p>${esc(info.sub)}</p></div>
      <div class="feat-hub-grid" data-spotlight>
        ${cards}
      </div>
    </section>`;
  }).join('\n  ');

  const edRows = t.feat.editions.rows.map((r) => `<tr>${r.map((cell) => `<td>${fmt(cell)}</td>`).join('')}</tr>`).join('');

  return `<!doctype html>
<html lang="${t.lang}">
${renderHead({
  lang: t.lang,
  key: t.key,
  title: t.feat.hubPageTitle,
  description: t.feat.hubDescription,
  root,
  assets,
  siteUrl,
  path,
  zhPath,
  enPath,
  jsonLd: featuresHubSchema({ t, siteUrl, path, features: FEATURES }),
})}
<body>
<a class="skip" href="#main">${esc(t.skip)}</a>
${renderHeader({ t, assets, homeHref, otherHref, isHome: false, findHref: `${homeHref}#things` })}

<main id="main" class="shell feat-wrap">
  <nav class="doc-crumb" aria-label="${esc(t.docs.breadcrumb)}">
    <a href="${esc(homeHref)}">${esc(t.docs.home)}</a>
    <span aria-hidden="true">/</span>
    <span aria-current="page">${esc(t.feat.hubTitle)}</span>
  </nav>

  <header class="doc-header">
    <p class="label">${esc(t.feat.hubLabel)}</p>
    <h1>${esc(t.feat.hubHeading)}</h1>
    <p class="doc-lead">${esc(t.feat.hubLead)}</p>
    <div class="feat-cta-row">
      <a class="btn accent" href="${esc(`${homeHref}#get`)}">${esc(t.docs.download.replace('{v}', VERSION))}</a>
      <a class="btn subtle" href="${esc(`${homeHref}#things`)}">${esc(t.feat.tryLookup)}</a>
    </div>
  </header>

  ${groupSections}

  <section class="card doc-card feat-detail">
    <h2>${esc(t.feat.editions.heading)}</h2>
    <p class="doc-intro">${esc(t.feat.editions.intro)}</p>
    <div class="table-wrap">
      <table class="doc-table">
        <thead><tr>${t.feat.editions.columns.map((col) => `<th scope="col">${esc(col)}</th>`).join('')}</tr></thead>
        <tbody>${edRows}</tbody>
      </table>
    </div>
  </section>

  <div class="doc-foot-cta">
    <a class="btn subtle" href="${esc(homeHref)}">${svg('arrowLeft', 15)}${esc(t.docs.backHome)}</a>
    <a class="btn accent" href="${esc(`${homeHref}#get`)}">${esc(t.docs.download.replace('{v}', VERSION))}</a>
  </div>
</main>

${renderFooter({ t, assets, homeHref, isHome: false, docBase, featBase, activeSlug: 'features' })}
<script src="${assets}/site.js" defer></script>
</body>
</html>
`;
}
