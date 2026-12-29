// Six alternative first screens for review. Chinese only; the chosen one gets the English copy.
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { REPO, VERSION } from '../src/page.mjs';

const esc = (s) => String(s).replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
const A = '../public/assets';
const actions = `<div class="h-actions"><a class="btn accent" href="#get">下载 v${VERSION}</a><a class="btn subtle" href="${REPO}">查看源代码</a></div>`;

// ---- 1: the approval dialog ----------------------------------------------------------------
const ROWS = [['Chrome 浏览器缓存', 972, '登录状态保留'], ['Edge 浏览器缓存', 840, '登录状态保留'], ['临时文件', 532, '只处理 1 天前的'], ['DirectX 着色器缓存', 112, '游戏首次启动稍慢'], ['缩略图缓存', 96, '预览图会重新生成']];
const approve = () => `
<section class="h1" id="top">
  <img class="h-wall light" src="${A}/img/mica-light.webp" alt=""><img class="h-wall dark" src="${A}/img/mica-dark.webp" alt="">
  <div class="h1-in">
    <h1>没有你点头，<br>什么都不会动。</h1>
    <div class="dialog" id="dialog" role="group" aria-labelledby="dlg-title">
      <div class="dlg-body">
        <h2 id="dlg-title" aria-live="polite">清理这 5 项，共 2.5 GB？</h2>
        <ul>${ROWS.map(([name, mb, note], i) => `<li style="--i:${i}"><label><input type="checkbox" checked data-mb="${mb}"><span>${name}<small>${note}</small></span><b>${mb} MB</b></label></li>`).join('')}</ul>
        <p class="locked"><span>npm 缓存 792 MB</span><em>需要确认的项目，当前版本只预览</em></p>
      </div>
      <div class="dlg-foot"><button type="button" class="btn accent" id="dlg-yes">批准并清理</button><button type="button" class="btn subtle" id="dlg-no">取消</button></div>
    </div>
    <p class="h-note">演示用的示例数据，不会扫描你的电脑。开放电脑管家是一个开源的 Windows 电脑管家。</p>
    ${actions}
  </div>
</section>`;

// ---- 2: the space map ------------------------------------------------------------------------
export const DRIVE = [
  ['应用', 61, 'used', '装过的软件。卸载在“软件卸载”里做。'],
  ['Windows 系统', 42, 'never', '系统文件。清理规则不会碰。'],
  ['游戏', 37.6, 'used', '游戏本体不动，只有网页缓存和日志在规则里。'],
  ['照片与视频', 34, 'never', '你的文件。规则里没有它们的位置。'],
  ['文档与下载', 22, 'never', '你的文件。找大文件和重复文件要你自己勾选。'],
  ['开发缓存', 11.6, 'ask', '需要确认：清掉要重新下载。当前版本只预览。'],
  ['其他', 18, 'used', '空间地图可以继续往下看。'],
  ['浏览器缓存', 3.2, 'clean', '低风险：打开网页第一次稍慢，登录状态保留。'],
  ['临时文件', 1.5, 'clean', '低风险：只处理 1 天前的。'],
  ['缩略图与着色器', 0.8, 'clean', '低风险：需要时自动重建。'],
  ['剩余', 5.3, 'free', '清理前 C 盘只剩这么多。'],
];
const map = () => `
<section class="h2" id="top">
  <div class="h2-head">
    <div><h1>C 盘都被谁占了？</h1><p>先看清楚，再决定动哪一块。指着方块看说明。</p></div>
    <div class="h2-ctl"><button type="button" class="btn subtle" id="only" aria-pressed="false">只看能清的</button><button type="button" class="btn accent" id="after" aria-pressed="false">看清理后</button></div>
  </div>
  <div class="treemap" id="treemap" role="list" aria-label="C 盘空间构成（示例数据）"></div>
  <div class="h2-foot"><p id="tm-info" aria-live="polite">示例：237 GB 的 C 盘，已用 231.7 GB。其中低风险可清理 5.5 GB。</p>${actions}</div>
  <script type="application/json" id="drive">${JSON.stringify(DRIVE)}</script>
</section>`;

// ---- 3: the desktop ---------------------------------------------------------------------------
const STYLES = [['sky-blue', '晴空蔚蓝', '#1769d2'], ['clay', '软陶小屋', '#f6a85c'], ['flat', '纯色极简', '#9aa4b2'], ['ink', '水墨丹青', '#b23a2b'], ['pixel', '像素时光', '#38b764'], ['neon', '霓虹夜行', '#e0249a'], ['aurora', '极光玻璃', '#7c6cff'], ['botanical', '植物手札', '#4f7a4a'], ['riso', '孔版海报', '#ff4f64']];
const desktop = () => `
<section class="h3" id="top">
  <img class="h-wall light" src="${A}/img/mica-light.webp" alt=""><img class="h-wall dark" src="${A}/img/mica-dark.webp" alt="">
  <div class="tint" id="tint"></div>
  <div class="h3-copy">
    <h1>一个管家，<br>九种样子。</h1>
    <p>开源的 Windows 电脑管家。清理前先列清单，你批准才动手。右边这个窗口可以拖着走，下面的任务栏换主题。</p>
    ${actions}
  </div>
  <figure class="win" id="win"><div class="grip" title="拖动窗口，双击归位"></div><img id="h3-shot" src="${A}/shots/zh-Hans-classic-home-light.webp" alt="开放电脑管家经典界面" width="1280" height="820"></figure>
  <div class="taskbar">
    <div class="seg" id="h3-shell"><button type="button" data-v="classic" aria-pressed="true">经典</button><button type="button" data-v="simple" aria-pressed="false">简约</button></div>
    <div class="apps" id="h3-styles">${STYLES.map(([id, name, c], i) => `<button type="button" data-v="${id}" data-c="${c}" aria-pressed="${i === 0}" style="--c:${c}"><i></i><span>${name}</span></button>`).join('')}</div>
    <span class="clock">真实界面<br>示例数据</span>
  </div>
</section>`;

// ---- 4: the wall of paths -------------------------------------------------------------------
function paths(data) {
  const rows = data.rules.flatMap((r) => r.where.slice(0, 1).map((w) => [w, r.verdict, r.name]));
  const safe = [['%UserProfile%\\Documents', '文档与下载'], ['%UserProfile%\\Pictures', '照片与视频'], ['…\\User Data\\Default\\Login Data', '已保存的密码'], ['…\\User Data\\Default\\Bookmarks', '收藏夹与书签'], ['…\\User Data\\Default\\History', '浏览历史记录'], ['项目里的 .git 目录', 'Git 仓库与提交记录']].map(([w, n]) => [w, 'never', n]);
  const lines = Array.from({ length: 8 }, () => []);
  rows.forEach((row, i) => lines[i % 8].push(row));
  lines.forEach((line, i) => line.splice(2 + (i % 3), 0, safe[i % safe.length]));
  return lines;
}
const wall = (data) => `
<section class="h4" id="top">
  <div class="rows" aria-hidden="true">${paths(data).map((line, i) => `<div class="row" style="--d:${110 + (i % 4) * 26}s;--dir:${i % 2 ? 'reverse' : 'normal'}">${[0, 1].map(() => `<div>${line.map(([w, v, n]) => `<span class="${v}" data-n="${esc(n)}">${esc(w)}</span>`).join('')}</div>`).join('')}</div>`).join('')}</div>
  <div class="slab">
    <h1>删之前，先问。</h1>
    <p>后面流过的是程序里真实的扫描位置。指着哪一条，就告诉你它会怎么对待。</p>
    ${actions}
    <p class="verdict-line" id="h4-info" aria-live="polite"><span class="badge clean">可以清理</span><span class="badge ask">需要你确认</span><span class="badge never">绝不触碰</span></p>
  </div>
</section>`;

// ---- 5: two views of one plan ----------------------------------------------------------------
const JSON_SAMPLE = `{
  "schemaVersion": 1,
  "kind": "scan",
  "status": "complete",
  "candidates": [
    { "ruleId": "browser.chrome.cache",
      "risk": "low", "files": 36,
      "bytes": 1019215872 },
    { "ruleId": "browser.edge.cache",
      "risk": "low", "files": 40,
      "bytes": 880803840 },
    { "ruleId": "windows.temp",
      "risk": "low", "files": 14,
      "bytes": 557842432 },
    { "ruleId": "dev.npm.cache",
      "risk": "review", "files": 24,
      "bytes": 830472192 }
  ]
}`;
const two = () => `
<section class="h5" id="top">
  <h1>给你看清单，给 AI 看 JSON。</h1>
  <p class="h5-sub">同一次扫描，两种读法。AI 和脚本拿到的是脱敏数据，只能读；批准按钮只在你这一边。</p>
  <div class="split" id="split">
    <div class="pane machine" aria-label="pcctl 输出的示例">
      <div class="pane-head"><code>pcctl scan</code><span>只读 · 示例输出</span></div>
      <pre>${esc(JSON_SAMPLE)}</pre>
    </div>
    <div class="pane human">
      <div class="pane-head"><b>清理方案</b><span>示例数据</span></div>
      <ul>${[['Chrome 浏览器缓存', '972 MB', 'clean'], ['Edge 浏览器缓存', '840 MB', 'clean'], ['临时文件', '532 MB', 'clean'], ['npm 缓存', '792 MB', 'ask']].map(([n, s, v]) => `<li><span>${n}</span><b>${s}</b><em class="badge ${v}">${v === 'clean' ? '可以清理' : '仅预览'}</em></li>`).join('')}</ul>
      <div class="pane-foot"><span>已选 3 项，2.3 GB</span><span class="btn accent" aria-hidden="true">批准</span></div>
    </div>
    <span class="handle" aria-hidden="true"></span>
    <input type="range" min="8" max="92" value="50" aria-label="拖动对比给人看的清单和给 AI 看的 JSON">
  </div>
  ${actions}
</section>`;

// ---- 6: start from the symptom ---------------------------------------------------------------
export const CASES = [
  ['开机很慢', ['当前用户和系统的启动项', '开机耗时历史（系统事件记录）', '后台程序占用'], '启动项 → 开机耗时趋势', '禁用启动项是可逆的，随时能再打开。'],
  ['C 盘满了', ['102 条清理规则能腾出多少', '空间地图里最大的目录', '开发缓存和虚拟磁盘'], '清理与空间', '用户文件只移入回收站，且要你自己勾选。'],
  ['连不上网', ['网卡与 IP 配置', '系统代理和 Hosts', '逐层连通性'], '网络 → 连通性排查', '默认不发任何数据包，点了才测。'],
  ['软件打不开', ['依赖的 DLL 和导入表', '位数是否匹配', '缺哪个微软运行库'], '工具箱 → DLL / PE 分析', '只从官方来源安装，绝不下载散装 DLL。'],
  ['文件删不掉', ['哪个进程占着它', '进程的签名和路径'], '工具箱 → 文件占用', '可以温和关闭占用的程序，不强杀系统进程。'],
  ['突然很卡', ['后台进程与内存占用', '端口占用', '磁盘健康'], '加速', '优雅关闭，不做“释放内存”。'],
  ['掉电很快', ['电池设计容量与当前容量', '电源计划', '上次唤醒原因'], '硬件 → 电源诊断', '用系统原生接口，不装内核驱动。'],
  ['说不准', ['从现象开始问几个问题', '把结论整理成脱敏报告'], '更多 → 问题诊断向导', '报告可导出 HTML、Markdown 或 JSON。'],
];
const doctor = () => `
<section class="h6" id="top">
  <div class="h6-in">
    <h1>电脑怎么了？</h1>
    <p class="h6-sub">点一个最像的。看看开放电脑管家会检查什么。诊断只读，改不改由你定。</p>
    <div class="cases" id="cases">${CASES.map(([name], i) => `<button type="button" class="card" data-i="${i}" aria-pressed="false"><img src="${A}/img/scene-${i}.webp" alt="" width="160" height="160"><span>${name}</span></button>`).join('')}</div>
    <div class="card report" id="report" hidden aria-live="polite">
      <button type="button" class="back" id="back">← 换一个</button>
      <h2 id="r-title"></h2>
      <ol id="r-checks"></ol>
      <p class="r-where">在程序里打开：<b id="r-where"></b></p>
      <p class="r-note" id="r-note"></p>
    </div>
    ${actions}
  </div>
  <script type="application/json" id="cases-data">${JSON.stringify(CASES)}</script>
</section>`;

// ---- 7: the queue at the door ---------------------------------------------------------------
const APPS = ['网盘同步', '输入法更新', '游戏平台', '聊天软件', '打印助手', '音乐播放器', '天气小组件', '软件更新器'];
const queue = () => `
<section class="h7" id="top">
  <h1>开机时，都有谁挤在门口？</h1>
  <p class="h7-sub">点一个请它回家，下次开机就少一个。想它了，随时叫回来。</p>
  <p class="h7-count" aria-live="polite">开机时一起启动 <b id="q-count">8</b> 个</p>
  <div class="door-row">
    <ul class="queue" id="queue">${APPS.map((name, i) => `<li><button type="button" data-i="${i}" style="--i:${i}"><img src="img/startup-${i}.webp" alt="" width="128" height="128"><span>${name}</span></button></li>`).join('')}</ul>
    <div class="door" aria-hidden="true"><svg viewBox="0 0 24 24" width="44" height="44" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M12 3v9"/><path d="M6.500 7a8 8 0 1 0 11 0"/></svg><span>开机</span></div>
  </div>
  <div class="bench"><p>回家休息</p><ul id="bench"></ul><em id="bench-empty">还没有。点上面任意一个试试。</em></div>
  <p class="h-small">示例程序。快多少因电脑而异，我们不给百分比；全机启动项需要安装版。</p>
  ${actions}
</section>`;

// ---- 8: what can be taken back --------------------------------------------------------------
const HISTORY = [
  ['今天 09:42', '禁用了启动项“游戏平台”', '撤销', '已恢复，下次开机照常启动'],
  ['今天 09:40', '关掉了一个右键菜单项', '撤销', '已恢复到右键菜单里'],
  ['昨天 21:15', '改了 Hosts 文件（改前已备份）', '还原备份', '已还原成修改前的内容'],
  ['昨天 20:58', '移走了 3 张重复照片', '从回收站找回', '已找回，仍在原来的文件夹'],
  ['周一 18:30', '清理了浏览器缓存 972 MB', '', '直接删除，不能撤销；浏览器会自己重新缓存'],
  ['周一 18:02', '卸载了一个软件', '', '不能撤销，需要重新安装'],
];
const undo = () => `
<section class="h8" id="top">
  <div class="h8-copy">
    <h1>点过的，<br>能撤回吗？</h1>
    <p>能撤的给你按钮，不能撤的事先说清楚。每一步都记在操作记录里。</p>
    ${actions}
  </div>
  <div class="card log">
    <div class="log-head"><b>操作记录</b><span>示例，<em id="u-left">4</em> 条还能撤</span></div>
    <ol>${HISTORY.map(([when, what, label, after]) => `<li class="${label ? 'can' : 'cannot'}"><time>${when}</time><div><b>${what}</b><span>${label ? '可以撤销' : after}</span></div>${label ? `<button type="button" class="btn subtle" data-after="${after}">${label}</button>` : ''}</li>`).join('')}</ol>
    <p class="log-foot">回收站里的文件，清空之前都能找回。</p>
  </div>
</section>`;

// ---- 9: the rule itself, read from the source file ------------------------------------------
const source = readFileSync(fileURLToPath(new URL('../../src/OpenPCManager.Core/Scan/ScanRules.cs', import.meta.url)), 'utf8').split(/\r?\n/);
const line = (needle) => {
  const found = source.find((l) => l.includes(needle));
  if (!found) throw new Error(`ScanRules.cs no longer has ${needle}`);
  return found.trim();
};
const NOTES = {
  temp: ['临时文件', 'MinAgeDays: 1 表示只动 1 天前的文件，今天刚写的可能还有程序在用。低风险。'],
  browser: ['浏览器缓存', '只进每个用户配置里的 Cache、Code Cache、GPUCache。登录状态、历史、网站存的数据都不在里面。低风险。'],
  dump: ['崩溃转储', '只认 *.dmp，不进子目录。需要确认，处理方式是先进隔离区。当前版本只预览。'],
  npm: ['npm 缓存', 'Risk.Review 表示需要你确认；后面的 true 表示删了要重新联网下载。当前版本只预览。'],
};
const rule = () => {
  const lines = [['temp', line('"windows.temp"')], ['browser', line('Browser("browser.chrome.cache"')], ['dump', line('"windows.crashdumps"')], ['npm', line('"dev.npm.cache"')]];
  const helper = [line('private static ScanRule Browser'), `    ${line('id, Risk.Low, false,')}`, `    ${line('[new(userData +')}`].join('\n');
  return `
<section class="h9" id="top">
  <div class="h9-head"><h1>凭什么说能删？看规则。</h1><p>下面是清理规则的源代码原文。指着一条，看它的意思。</p></div>
  <div class="h9-grid">
    <div class="code"><div class="code-head"><span>ScanRules.cs</span><a href="${REPO}/blob/main/src/OpenPCManager.Core/Scan/ScanRules.cs">在 GitHub 上看完整文件</a></div>
      ${lines.map(([key, text], i) => `<button type="button" data-k="${key}" aria-pressed="${i === 0}"><code>${esc(text)}</code></button>`).join('')}
      <pre>${esc(helper)}</pre>
    </div>
    <div class="card note" aria-live="polite"><h2 id="n-title">${NOTES.temp[0]}</h2><p id="n-text">${NOTES.temp[1]}</p><p class="note-foot">全部 102 条规则都公开。一条里有一行读不懂，整条停用。</p></div>
  </div>
  ${actions}
  <script type="application/json" id="notes">${JSON.stringify(NOTES)}</script>
</section>`;
};

// ---- 10: a quiz --------------------------------------------------------------------------------
const QUIZ = [
  ['globe', 'Chrome 浏览器缓存', 'clean', '网页的临时副本。清掉后首次打开稍慢，登录状态保留。'],
  ['chat', '聊天记录与接收文件', 'never', '别人发给你的东西。没有任何清理规则覆盖它。'],
  ['packages', 'npm 缓存', 'ask', '能腾出不少空间，但要重新下载。当前版本只预览。'],
  ['bookmark', '收藏夹与书签', 'never', '清浏览器缓存不会碰书签。'],
  ['thumbs', '缩略图缓存', 'clean', '文件夹预览图，需要时自动重建。'],
  ['dump', '崩溃转储', 'ask', '排查问题也许用得上，所以要你确认。'],
  ['key', '已保存的密码', 'never', '清理规则里没有它。'],
  ['temp', '临时文件', 'clean', '只处理 1 天前的。'],
];
const quiz = () => `
<section class="h10" id="top">
  <h1>考考你：这个能删吗？</h1>
  <p class="h10-sub">八道题。键盘按 1、2、3 也行。</p>
  <ol class="dots" id="dots" aria-hidden="true">${QUIZ.map(() => '<li></li>').join('')}</ol>
  <div class="card quiz" id="quiz">
    <img id="z-icon" src="${A}/img/thing-${QUIZ[0][0]}.webp" alt="" width="128" height="128">
    <h2 id="z-name">${QUIZ[0][1]}</h2>
    <p id="z-why" aria-live="polite">你觉得开放电脑管家会怎么对待它？</p>
    <div class="answers" id="answers">${[['clean', '可以清理'], ['ask', '需要确认'], ['never', '绝不触碰']].map(([v, name], i) => `<button type="button" class="btn subtle" data-v="${v}"><kbd>${i + 1}</kbd>${name}</button>`).join('')}</div>
    <button type="button" class="btn accent" id="z-next" hidden>下一题</button>
  </div>
  ${actions}
  <script type="application/json" id="quiz-data">${JSON.stringify(QUIZ)}</script>
</section>`;

// ---- 11: the corner -----------------------------------------------------------------------------
const MODES = [['memory', '内存'], ['network', '网速'], ['game', '游戏'], ['overview', '综合']];
const corner = () => `
<section class="h11" id="top">
  <div class="h11-copy">
    <h1>平时，它只占<br>这么一点。</h1>
    <p>右下角一个 56 像素的悬浮球，默认关闭，需要才开。点它换模式，滚轮也行。</p>
    <dl><div><dt>托盘 + 悬浮球实测内存</dt><dd>21.1 MB</dd></div><div><dt>自带运行时的安装包（x64）</dt><dd>57 MB</dd></div></dl>
    <p class="h-small">内存为 Windows 10 2004 x64 上的专用工作集，不同电脑会不一样。</p>
    ${actions}
  </div>
  <div class="corner">
    <img id="tray" class="tray" src="img/tray-light.webp" alt="托盘快捷面板的上半部分：体检按钮和六个快捷操作" width="368" height="214" hidden>
    <button type="button" id="orb" class="orb" aria-label="悬浮球，当前显示内存，点击换模式"><img src="img/orb-memory-light.webp" alt="" width="68" height="68"></button>
    <p class="orb-name" id="orb-name" aria-live="polite">内存模式</p>
    <div class="shelf"><button type="button" id="tray-btn" class="ctl" aria-expanded="false" aria-controls="tray">打开托盘面板</button><span>真实界面</span></div>
  </div>
  <script type="application/json" id="modes">${JSON.stringify(MODES)}</script>
</section>`;

// ---- 12: the large-print report -----------------------------------------------------------------
const REPORT = [
  ['清理临时文件和旧缓存', '不会删除照片、文档和聊天记录', '3.6 GB', true],
  ['清理浏览器缓存', '网站登录状态会保留', '1.6 GB', true],
  ['处理 3 项软件残留', '原软件已经卸载，处理前自动备份', '3 项', true],
  ['关闭 4 个开机启动软件', '看看有没有您常用的，以后可以重新打开', '4 个', false],
];
const report = () => `
<section class="h12" id="top">
  <div class="h12-copy">
    <h1>字大一点，<br>话直一点。</h1>
    <p>给长辈用的大字体检报告：每一项一句话说清楚，勾好了再一起处理。</p>
    <div class="size" role="group" aria-label="报告字号"><button type="button" class="btn subtle" data-z="1" aria-pressed="true">字号正常</button><button type="button" class="btn subtle" data-z="1.25" aria-pressed="false">再大一点</button></div>
    <img class="glasses" src="img/glasses.webp" alt="" width="560" height="360">
  </div>
  <div class="paper" id="paper">
    <p class="paper-kicker">体检报告（示例）</p>
    <h2 id="p-title">检查完成，有 4 项建议处理</h2>
    <ul>${REPORT.map(([name, note, size, on]) => `<li><label><input type="checkbox"${on ? ' checked' : ''}><span>${name}<small>${note}</small></span><b>${size}</b></label></li>`).join('')}</ul>
    <button type="button" class="btn accent" id="p-go">处理已勾选的 3 项</button>
    ${actions}
  </div>
</section>`;

// ---- 13: a little desk, composed like the first screen of website/ in this site's own materials
const TOYS = [['broom', '扫帚', '扫帚：只扫缓存和日志。'], ['shield', '盾牌', '盾牌：靠 Windows 自带的 Defender。'], ['lens', '放大镜', '放大镜：先看清楚，再动手。'], ['rocket', '火箭', '火箭：关掉用不上的开机启动。']];
// The sides, as on the current first screen, with the app's own icons wired into the monitor.
const NODES = {
  l: [['startup', '启动项', '关掉开机用不上的程序'], ['uninstall', '软件卸载', '看清装了什么再卸'], ['systemclean', '系统清理', '先看清占了多少'], ['duplicates', '重复文件', '找出内容相同的文件'], ['web', '网络', '看看哪里不通']],
  r: [['hardware', '硬件', '这台电脑的配置'], ['popups', '弹窗守护', '找出是谁在弹窗'], ['history', '操作记录', '做过什么都能查'], ['services', '服务管理', '后台服务在干什么'], ['contextmenu', '右键菜单', '给右键菜单瘦身']],
};
const PLACES = [[566, 200], [486, 302], [590, 414], [496, 522], [560, 632]];
const nodes = () => ['l', 'r'].flatMap((side) => NODES[side].map(([id, name, say], i) => `<button type="button" class="node" data-side="${side}" data-say="${name}：${say}。" style="--x:${PLACES[i][0]};--y:${PLACES[i][1]};--i:${i * 2 + (side === 'r')}" aria-label="${name}：${say}"><img src="img/app-${id}.webp" alt="" width="160" height="160"><span class="led"></span><span class="tip">${name}</span></button>`)).join('\n  ');
const desk = () => `
<section class="h13" id="top">
  <canvas class="wires" aria-hidden="true"></canvas>
  ${nodes()}
  <a class="pill" href="${REPO}/releases/tag/v${VERSION}"><i></i><b>v${VERSION} 已发布</b><span>看看更新了什么</span></a>
  <h1>装给家里人，<br><span class="u">也放心<svg viewBox="0 0 300 20" preserveAspectRatio="none" aria-hidden="true"><defs><linearGradient id="swoosh" gradientUnits="userSpaceOnUse" x1="0" x2="300" y1="0" y2="0"><stop offset="0" class="from"/><stop offset="1" class="to"/></linearGradient></defs><path d="M4 14 C 80 3, 180 3, 296 12"/></svg></span>。</h1>
  <p class="sub">开放电脑管家是一个看得懂的电脑管家：清理、防护、开机启动、软件卸载，每一步都说人话。</p>
  <div class="h-actions"><a class="btn accent" href="#get">免费下载</a><a class="btn subtle" href="#things">先试试怎么清理</a></div>
  <div class="c-stage" id="c-stage">
    <div class="c-scene">
      <img class="c-desk" src="img/fluent-desk.webp" alt="一张小书桌：显示器、键盘、鼠标、台灯、绿植和一个杯子" width="1400" height="933">
      ${TOYS.map(([id, name, say]) => `<button type="button" class="toy toy-${id}" data-say="${say}" aria-label="${name}，可以拖动"><img src="img/fluent-${id}.webp" alt="" width="480" height="480" draggable="false"></button>`).join('\n      ')}
    </div>
  </div>
  <p class="c-hint" id="c-hint" aria-live="polite">周围的物件可以拖着玩。</p>
  <ul class="c-chips">${['不弹广告', '先问后做', '默认不联网', '代码公开可查'].map((c) => `<li class="card">${c}</li>`).join('')}</ul>
</section>`;

export const VARIANTS = [
  ['批准','一个放大的确认对话框。可以取消勾选、批准或取消。', approve],
  ['空间地图', '铺满首屏的 C 盘方块图，可看“清理后”。', map],
  ['桌面', '可拖动的程序窗口和任务栏，九套主题实时切换。', desktop],
  ['路径墙', '102 条规则的真实路径在背后流动。', wall],
  ['双面', '同一次扫描的清单与 JSON，拖动对比。', two],
  ['问诊', '从八种故障症状开始。', doctor],
  ['排队', '开机时挤在门口的程序，点一下请它回家。', queue],
  ['撤销', '操作记录：哪些能撤回，哪些不能。', undo],
  ['规则原文', '清理规则的源码，指着一行看解释。', rule],
  ['考一考', '八道题：这个能删吗？', quiz],
  ['角落', '大片留白，只有一个悬浮球。', corner],
  ['大字报告', '给长辈的大字体检单。', report],
  ['书桌', '参照软陶版首屏的构图，换成本站的材质：书桌和可拖动的物件。', desk],
];
