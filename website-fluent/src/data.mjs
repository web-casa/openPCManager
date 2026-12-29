// What the site says about each thing comes from the app itself: rules.json is the output of
// `pcctl mcp` list_clean_rules, and every name, impact and explanation is read from the app's .resx.
import { readFile } from 'node:fs/promises';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const resources = join(here, '..', '..', 'src', 'OpenPCManager.App', 'Resources');

async function strings(file) {
  const xml = await readFile(join(resources, file), 'utf8');
  const decode = (s) => s.replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&quot;/g, '"').replace(/&apos;/g, "'").replace(/&amp;/g, '&');
  return new Map([...xml.matchAll(/<data name="([^"]+)"[^>]*>\s*<value>([\s\S]*?)<\/value>/g)].map((m) => [m[1], decode(m[2])]));
}

// The same choice RuleExplanationCatalog.cs makes.
function explain(rule) {
  const id = rule.ruleId;
  const recovery = rule.action === 'quarantine' ? 'Explain_Recovery_Quarantine'
    : rule.needsNetwork ? 'Explain_Recovery_Redownload' : 'Explain_Recovery_Regenerate';
  const pick = (why, ...never) => ({ why, recovery, never });
  if (id.startsWith('browser.')) return pick('Explain_Why_BrowserCache', 'Bookmarks', 'Passwords', 'History', 'SignIns');
  if (id === 'windows.temp') return pick('Explain_Why_WindowsTemp', 'PersonalFiles', 'InstalledApps', 'SystemSettings');
  if (id === 'windows.thumbnails') return pick('Explain_Why_Thumbnails', 'Originals', 'PersonalFiles', 'SystemSettings');
  if (id === 'windows.crashdumps' || id.startsWith('app.windows.wer.')) return pick('Explain_Why_CrashReports', 'PersonalFiles', 'InstalledApps', 'SystemSettings');
  if (id.startsWith('dev.')) return pick(rule.needsNetwork ? 'Explain_Why_DevPackageCache' : 'Explain_Why_DevToolCache', 'SourceCode', 'GitRepos', 'AppSettings');
  if (id.startsWith('app.') && id.endsWith('.logs')) return pick('Explain_Why_AppLogs', 'ChatHistory', 'SignIns', 'PersonalFiles');
  if (id.startsWith('app.')) return pick('Explain_Why_AppCache', 'UserData', 'SignIns', 'AppSettings');
  return pick('Explain_Why_GenericCache', 'PersonalFiles', 'SignIns', 'InstalledApps');
}

// Things no rule touches, with the words people are likely to type.
export const NEVER = [
  { id: 'chat', icon: 'chat', key: 'ChatHistory', words: '聊天记录 微信 QQ 钉钉 chat wechat messages' },
  { id: 'bookmarks', icon: 'bookmark', key: 'Bookmarks', words: '书签 收藏夹 bookmarks favorites' },
  { id: 'passwords', icon: 'key', key: 'Passwords', words: '密码 password' },
  { id: 'history', icon: null, key: 'History', words: '浏览历史 history' },
  { id: 'signins', icon: 'user', key: 'SignIns', words: '登录状态 账号 cookie login sign in' },
  { id: 'photos', icon: 'photo', key: 'Originals', words: '照片 视频 相册 photos videos pictures' },
  { id: 'files', icon: 'folder', key: 'PersonalFiles', words: '文档 下载 桌面 文件 documents downloads' },
  { id: 'code', icon: 'code', key: 'SourceCode', words: '源代码 代码 项目 source code' },
  { id: 'git', icon: null, key: 'GitRepos', words: 'git 仓库 提交 repository' },
  { id: 'settings', icon: null, key: 'AppSettings', words: '设置 配置 扩展 settings config extensions' },
  { id: 'apps', icon: null, key: 'InstalledApps', words: '已安装的软件 程序 programs' },
  { id: 'winset', icon: null, key: 'SystemSettings', words: '系统设置 注册表 registry windows settings' },
];

// The pictured things: the lookup grid. `rule` points at a real rule, `never` at the list above.
export const THINGS = [
  { icon: 'globe', rule: 'browser.chrome.cache' },
  { icon: 'temp', rule: 'windows.temp' },
  { icon: 'thumbs', rule: 'windows.thumbnails' },
  { icon: 'gpu', rule: 'windows.shadercache' },
  { icon: 'appcache', rule: 'app.discord.cache' },
  { icon: 'packages', rule: 'dev.npm.cache' },
  { icon: 'dump', rule: 'windows.crashdumps' },
  { icon: 'logs', rule: 'app.wechat.logs' },
  { icon: 'chat', never: 'chat' },
  { icon: 'bookmark', never: 'bookmarks' },
  { icon: 'key', never: 'passwords' },
  { icon: 'photo', never: 'photos' },
  { icon: 'folder', never: 'files' },
  { icon: 'code', never: 'code' },
  { icon: 'user', never: 'signins' },
  { icon: 'game', rule: 'game.steam.cache' },
];

export async function load(lang) {
  const map = await strings(lang === 'zh' ? 'Strings.zh-Hans.resx' : 'Strings.resx');
  const s = (key) => {
    const value = map.get(key);
    if (value === undefined) throw new Error(`missing string ${key} (${lang})`);
    return value;
  };
  const snapshot = JSON.parse(await readFile(join(here, 'rules.json'), 'utf8'));
  const rules = snapshot.rules.map((r) => {
    const e = explain(r);
    return {
      id: r.ruleId,
      verdict: r.risk === 'low' ? 'clean' : 'ask',
      name: s(`Item_${r.ruleId}`),
      impact: map.get(`Impact_${r.ruleId}`) ?? '',
      why: s(e.why),
      recovery: s(e.recovery),
      never: e.never.map((k) => s(`Explain_Prot_${k}`)),
      where: r.locations,
      days: r.minAgeDays,
    };
  });
  const never = NEVER.map((n) => ({ id: n.id, verdict: 'never', name: s(`Explain_Prot_${n.key}`), words: n.words }));
  for (const t of THINGS) {
    if (t.rule && !rules.some((r) => r.id === t.rule)) throw new Error(`unknown rule ${t.rule}`);
  }
  return { rules, never, version: snapshot.rulesVersion };
}
