// Complete bilingual content for the four in-site project & policy pages:
//   changelog, privacy, security, notices
// Content faithfully mirrors CHANGELOG.md, PRIVACY.md, SECURITY.md, and THIRD-PARTY-NOTICES.md.

export const DOC_SLUGS = ['changelog', 'privacy', 'security', 'notices'];

const FLUENT_CLEANER_MIT = `MIT License

Copyright (c) 2026 A Belim app creation

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.`;

const COMBINED_MIT = `MIT License

Copyright (c) 2021-present Leszek Pomianowski (WPF-UI)
Copyright (c) Microsoft Corporation (Fluent UI System Icons, .NET Runtime, WPF, System.Management, System.IO.Hashing)
Copyright (c) .NET Foundation and Contributors (CommunityToolkit.Mvvm)
Copyright (c) Jinjinov (Hardware.Info)

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.`;

export const DOCS = {
  zh: {
    changelog: {
      slug: 'changelog',
      sourceFile: 'CHANGELOG.md',
      label: '01 — 更新日志',
      title: '更新日志',
      pageTitle: '更新日志 — 开放电脑管家 OpenPCManager',
      description: '开放电脑管家 OpenPCManager 的历次版本更新记录，含 v0.6.0 新功能、安全性与可靠性改进及实机验证结果。',
      updated: '最新：v0.6.0 · 2026-12-29',
      lead: '开放电脑管家（OpenPCManager）的所有重要变更均在此记录。',
      sections: [
        {
          type: 'release',
          version: 'v0.6.0',
          date: '2026-12-29',
          latest: true,
          releaseUrl: 'https://github.com/web-casa/openPCManager/releases/tag/v0.6.0',
          releaseLabel: '查看 GitHub Release',
          groups: [
            {
              heading: '主要亮点',
              items: [
                { title: '安全中心重做（六卡片 Bento 总览）', text: '以统一状态横幅与 6 张对称下钻卡片取代旧布局（病毒与威胁扫描、实时防护与防火墙、系统与硬件基线、家用电脑加固、Defender 高级策略、安全审计与弹窗守护）；新增 ASR 规则、受控文件夹访问（CFA）、排除项风险审计、30 天 Defender 事件、IFEO / 根证书 / 浏览器扩展持久化审计，以及默认关闭的多引擎只读查杀选项。' },
                { title: '统一恢复中心', text: '将隔离区条目、用户 / 系统 PATH 备份、Hosts 备份、代理备份、软件残留 / 右键菜单备份与操作日志整合进同一可恢复看板，支持指标概览与分类筛选。' },
                { title: '磁盘空间变化追踪与清理规则透明化', text: '新增可选择基准的磁盘快照对比（上限 30 份快照 / 5 MB），定位变大或缩小的目录；为每条规则提供通俗解释（清理内容、恢复方式、绝不触碰范围）并支持一键排除。' },
                { title: '问题诊断向导与开发者环境中心', text: '新增 7 类常见故障诊断向导（支持导出脱敏 HTML / Markdown / JSON 报告）和只读开发者中心，覆盖 10 种工具链、WSL / Docker `.vhdx` 虚拟磁盘与 11 类构建缓存。' },
                { title: '开机耗时趋势与应用空间占用', text: '启动项下新增开机耗时历史（读取事件 100/101，非提权环境下自动回退 System / Winlogon，区分指标与类型，磁盘不保存慢启动应用名）；空间分析下新增只读应用空间关联（安装本体 / 纯缓存 / 用户数据，含全局硬链接去重）。' },
                { title: 'WinGet、运行库与全局任务中心', text: '软件管理升级为 3 个标签页（已安装软件、WinGet 更新含忽略版本 / 运行中提示 / 清单导出、微软官方运行库），双外壳底部新增轻量全局任务状态胶囊。' },
                { title: '9 套内置主题与外部主题包框架', text: '新增晴空蔚蓝、软陶小屋、纯色极简、水墨丹青、像素时光、霓虹夜行、极光玻璃、植物手札、孔版海报 9 套完整插画主题与安全外部主题包加载框架。' },
                { title: '托盘悬浮面板与 56 像素多模式悬浮球', text: '补齐右下角托盘小面板（3×2 快捷操作、实时指标、检查按钮）与 56px 圆形桌面悬浮球，支持内存、网络、游戏、概览 4 种模式及滚轮切换。' },
                { title: '内存占用深度优化', text: '实现页面可视化树按需挂载、位图按显示尺寸解码与缓存上限、最小化到托盘时真正销毁 `MainWindow`（`MemoryTrimmer`）、16 个次级 ViewModel 懒加载与 GC 节流调优（`ConserveMemory=7`、`RetainVM=false`）。Windows 10 2004 x64 实测：经典首页空闲 `76.7 MB` `WorkingSetPrivate`；托盘 + 悬浮球 `21.1 MB` `WorkingSetPrivate`。' },
                { title: 'Windows 10 2004 基线与微软商店 MSIX 渠道', text: '最低系统版本下调至 Windows 10 2004（`10.0.19041.0`）；新增纯用户态 MSIX 打包（`53660AlanM.openpcmanager` / Store ID `9N115CJ0V05T`，商店版隐藏外部更新检查）；统一品牌为「开放电脑管家（OpenPCManager）」与 #03 产品图标，并补充开源鸣谢与 `web.casa` / `openpcmanager.com` 署名。' },
                { title: '静态官网与自动化发布', text: '新增 `openpcmanager.com` 中英双语静态官网与设计稿；GitHub Actions 升级至原生 Node 24 actions，接入 MSIX 自动附加至 GitHub Release，并串行化 `rulepack-sign` 测试以消除 CI 竞态抖动。' },
              ],
            },
            {
              heading: '可靠性、安全与本地化修复',
              items: [
                { title: 'PATH 与代理恢复加固', text: '区分无权限、网络不可用、磁盘未挂载与变量未展开等 PATH 状态，引入 50 份备份轮换与写入后回读校验；代理恢复新增 5 字段外部修改冲突检测。' },
                { title: '架构拆分与跨模型审查', text: '拆分臃肿的 `ListPages` 与 `OverlayViewModel` 提升可维护性，修复 Codex / Pi DeepSeek / Pi Kimi 发版前交叉审查发现的全部问题。' },
                { title: '多语言与单复数语法完善', text: '补齐 `en`、`zh-Hans`、`zh-Hant`、`de` 四语硬编码文案（`.resx` 键 100% 对齐），修复首页与开机趋势中的单复数语法。' },
                { title: '全量测试与双系统实机验收', text: '通过 `1,186 / 1,186` 项单元测试，并在 Windows 11 LTSC 2024（`26100`）与 Windows 10 Pro `2004`（`19041.264`）上完成 x64 实机验收（静默安装 / 卸载、`--scan-root` 发布门禁、5 条 `pcctl` 命令、16 个只读 MCP 工具、9/9 提权 `qa-probe` 检查、便携版零 Helper 校验、GUI 截图与零残留卸载）。' },
              ],
            },
          ],
        },
        {
          type: 'release',
          version: 'v0.5.0',
          date: '2026-12-28',
          groups: [
            {
              items: [
                { text: '完成 Wave 1–3 多模块开发：扩展诊断工具箱、PE 依赖与数字签名检查器、Restart Manager 文件占用定位、流式哈希校验、自备 API Key（DPAPI 加密）信誉查询、第三方服务管理、Wi-Fi / 路由跟踪诊断、防火墙规则审计、相似图片去重，以及更完整的 WinGet 与 Defender 集成。' },
              ],
            },
          ],
        },
        {
          type: 'release',
          version: 'v0.4.0',
          date: '2026-12-28',
          groups: [
            {
              items: [
                { text: '新增默认离线网络诊断、免驱动硬件健康监控（`Hardware.Info` + 原生电池与存储 API）、离线 ECDSA P-256 签名规则包（`tools/rulepack-sign.ps1`）、只读 `pcctl mcp` 服务器与交叉审查回归加固。' },
              ],
            },
          ],
        },
        {
          type: 'release',
          version: 'v0.3.0',
          date: '2026-12-28',
          groups: [
            {
              items: [
                { text: '新增空间地图（Treemap）、大文件清理、三级流水线重复文件查找（`XxHash3` + `SHA-256`，仅移入回收站且每组强制保留一份）、双架构 CI `ui-smoke` 验证与发布检查清单。' },
              ],
            },
          ],
        },
        {
          type: 'release',
          version: 'v0.2.0',
          date: '2026-12-27',
          groups: [
            {
              items: [
                { text: '新增独立提权组件 `OpenPCManager.Helper.exe` 处理系统级操作，上线弹窗守护、右键菜单管理、家用电脑加固清单、卸载残留快照对比与真实应用图标提取。' },
              ],
            },
          ],
        },
      ],
    },

    privacy: {
      slug: 'privacy',
      sourceFile: 'PRIVACY.md',
      label: '02 — 隐私政策',
      title: '隐私政策',
      pageTitle: '隐私政策 — 开放电脑管家 OpenPCManager',
      description: '开放电脑管家坚持默认离线、零遥测、无广告、无账号登录，全部数据仅存本机。',
      updated: '最后更新：2026-12-29',
      lead: '开放电脑管家（OpenPCManager）是由 WebCasa 出品的开源 Windows 工具，坚持默认离线、透明、无广告。',
      callout: {
        title: '核心承诺',
        text: '零遥测、无账号登录、不自动上传本机文件。所有默认操作均在你的电脑本地完成，绝不悄悄发起后台联网请求。',
      },
      sections: [
        {
          type: 'card',
          heading: '1. 数据收集',
          items: [
            { title: '零遥测', text: '不收集使用分析、操作统计、崩溃遥测、广告标识符或个人画像。' },
            { title: '无需账号或登录', text: '所有功能均可直接使用，不要求注册账号。' },
            { title: '不自动上传文件', text: '清理、重复文件查找、空间分析、PE 检查与 Defender 扫描均在本地设备处理，不会自动上传任何文件。' },
          ],
        },
        {
          type: 'table',
          heading: '2. 可选联网功能（需你主动开启或触发）',
          intro: '开放电脑管家默认不发起任何后台外联请求，仅在你明确开启或点击以下功能时才会联网：',
          columns: ['功能', '目标地址', '发送数据'],
          rows: [
            ['手动检查更新（微软商店 MSIX 版已隐藏）', '`api.github.com`', '标准 HTTPS 请求，用于查询最新发布版本'],
            ['签名规则包检查（默认关闭）', '`raw.githubusercontent.com`', '标准 HTTPS 请求，用于拉取签名规则包元数据'],
            ['网络连通性探测（手动点击）', '用户配置的探测目标 / DNS', '由你主动发起的标准 DNS / TCP / ICMP 诊断请求'],
            ['文件哈希信誉查询（默认关闭，BYOK）', '用户配置的第三方 API', '仅发送你选择查询的 SHA-256 哈希，并使用你自己的 DPAPI 加密 API Key'],
            ['WinGet 软件安装 / 更新（需手动确认）', '已配置的 WinGet / Microsoft 源', '经你确认后执行的标准 `winget` CLI 请求'],
          ],
        },
        {
          type: 'card',
          heading: '3. 保存在你电脑上的本地数据',
          intro: '所有运行期数据均仅留在你的设备本地：',
          items: [
            { text: '设置、扫描快照、磁盘空间变化历史、开机耗时历史（磁盘上不保存慢启动应用名称）及操作日志位于 `%LocalAppData%\\openPCManager`（便携版为你所选配置目录）。' },
            { text: '隔离区文件与用户级备份位于 `%LocalAppData%\\openPCManager`。' },
            { text: '系统级备份（仅安装版）位于 `%ProgramData%\\openPCManager`，仅允许管理员与 `SYSTEM` 写入。' },
            { text: '`pcctl` 命令行与只读 MCP 服务器默认对用户名及完整用户路径脱敏，且仅通过本地 stdio 通信。' },
          ],
          note: '你可以在程序的「恢复中心 / 操作记录」中直接恢复备份、清空历史或删除隔离区文件，也可以在卸载时移除上述目录。',
        },
        {
          type: 'card',
          heading: '4. 微软商店（MSIX）版本',
          body: '微软商店版（`53660AlanM.openpcmanager`）严格运行在用户态，不包含提权组件 `OpenPCManager.Helper.exe`，且隐藏内置的 GitHub Release 更新检查；应用更新由 Microsoft Store 统一管理。',
        },
        {
          type: 'card',
          heading: '5. 联系与反馈',
          body: '如对隐私政策有疑问或发现问题，请前往 GitHub Issues 提交反馈，或访问官网 openpcmanager.com。',
          links: [
            { label: 'GitHub Issues', href: 'https://github.com/web-casa/openPCManager/issues' },
            { label: 'openpcmanager.com', href: 'https://openpcmanager.com' },
            { label: 'WebCasa', href: 'https://web.casa' },
          ],
        },
      ],
    },

    security: {
      slug: 'security',
      sourceFile: 'SECURITY.md',
      label: '03 — 安全策略',
      title: '安全策略',
      pageTitle: '安全策略 — 开放电脑管家 OpenPCManager',
      description: '开放电脑管家的受支持版本、私密漏洞报告渠道以及核心安全架构保障。',
      updated: '当前支持分支：0.6.x',
      lead: '了解如何负责任地报告漏洞，以及开放电脑管家如何在设计上保护你的系统安全。',
      callout: {
        title: '请勿在公开 Issue 中披露未修复的漏洞',
        text: '如果你发现了提权、清理绕过、规则包校验或 IPC 相关漏洞，请通过 GitHub Security Advisories 私密提交报告。',
        link: { label: '提交安全报告（GitHub Security Advisories）', href: 'https://github.com/web-casa/openPCManager/security/advisories/new' },
      },
      sections: [
        {
          type: 'table',
          heading: '受支持版本',
          columns: ['版本', '支持状态'],
          rows: [
            ['`0.6.x`', { badge: '支持中', tone: 'ok' }],
            ['`< 0.6.0`', { badge: '不再支持（请升级至最新版本）', tone: 'muted' }],
          ],
        },
        {
          type: 'card',
          heading: '报告漏洞时建议提供',
          intro: '前往 GitHub Security Advisories 私密提交时，如条件允许请附上以下信息：',
          ordered: true,
          items: [
            { text: '受影响的版本号、发行形态（安装版 / 便携版 / 微软商店 MSIX）、架构（`x64` / `ARM64`）与 Windows 构建版本。' },
            { text: '清晰的复现步骤或最小概念验证（PoC）。' },
            { text: '预期行为、实际行为以及影响评估。' },
          ],
        },
        {
          type: 'card',
          heading: '安全设计保障',
          items: [
            { title: '无第三方内核驱动', text: '硬件健康监控仅依赖 Windows 原生 API 与用户态库（`Hardware.Info`）。' },
            { title: '隔离式按需提权', text: '便携版与微软商店 MSIX 版从不包含 `OpenPCManager.Helper.exe`。安装版仅从 `Program Files\\openPCManager` 启动提权组件，通过带身份校验的命名管道通信，并对调用方与参数实行 fail-closed 严格校验。' },
            { title: 'fail-closed 清理安全闸门', text: '扫描、生成方案、一次性批准（`ApprovalGate`）与执行彼此分离；删除前通过同一文件句柄复核身份，拒绝重解析点与云端占位文件，重复文件清理强制每组至少保留一份。' },
            { title: '离线签名规则包', text: '外部规则包使用固定在 `RulePackPolicy` 中的 ECDSA P-256（`SHA-256`）公钥离线验签；签名私钥绝不存放在代码仓库或 CI 中。' },
            { title: '只读 CLI 与 MCP', text: '`pcctl` 与 `pcctl mcp` 严格只读，无法执行批准、修改系统设置或删除文件等操作。' },
            { title: '发布包完整性校验', text: '每次 GitHub Release 均附带 `SHA256SUMS.txt`。未签名直装包请在运行前核对 SHA-256；微软商店 MSIX 包由 Microsoft 签名分发。' },
          ],
        },
      ],
    },

    notices: {
      slug: 'notices',
      sourceFile: 'THIRD-PARTY-NOTICES.md',
      label: '04 — 第三方组件与鸣谢',
      title: '第三方组件与鸣谢',
      pageTitle: '第三方组件与鸣谢 — 开放电脑管家 OpenPCManager',
      description: '开放电脑管家 OpenPCManager 出品信息、依赖组件清单、引用数据与开源项目设计鸣谢及许可证文本。',
      updated: '出品：WebCasa · 许可：GPL-3.0-or-later',
      lead: '开放电脑管家（OpenPCManager）是 WebCasa（web.casa）出品的开源项目，官网 openpcmanager.com。衷心感谢以下开源项目与社区。',
      callout: {
        title: '产品与开源归属',
        text: 'OpenPCManager（开放电脑管家）由 WebCasa 出品，基于 GPL-3.0-or-later 开源。以下按实际分发与参考关系逐项列明所有组件与致谢项目。',
        links: [
          { label: 'WebCasa（web.casa）', href: 'https://web.casa' },
          { label: '官网 openpcmanager.com', href: 'https://openpcmanager.com' },
          { label: 'GitHub 源代码', href: 'https://github.com/web-casa/openPCManager' },
        ],
      },
      sections: [
        {
          type: 'table',
          heading: '随应用或测试使用的依赖组件',
          columns: ['组件', '版本', '许可证', '用途'],
          rows: [
            [{ link: 'WPF-UI', href: 'https://github.com/lepoco/wpfui' }, '4.3.0', 'MIT', '随应用分发'],
            [{ link: 'Fluent UI System Icons', href: 'https://github.com/microsoft/fluentui-system-icons' }, '随 WPF-UI 4.3.0', 'MIT', '图标字体（由 WPF-UI 打包），随应用分发'],
            [{ link: 'CommunityToolkit.Mvvm', href: 'https://github.com/CommunityToolkit/dotnet' }, '8.4.2', 'MIT', '随应用分发'],
            [{ link: 'System.Management', href: 'https://github.com/dotnet/runtime' }, '11.0.1', 'MIT', '读取 Defender 状态（WMI），随应用分发'],
            [{ link: 'System.IO.Hashing', href: 'https://github.com/dotnet/runtime' }, '11.0.1', 'MIT', '重复文件 `XxHash3` 局部指纹，随应用分发'],
            [{ link: 'DnsClient', href: 'https://github.com/MichaCo/DnsClient.NET' }, '1.8.0', 'Apache-2.0', 'v0.4 M1 网络诊断 DNS 解析（系统 DNS 与自定义对照 DNS），随应用分发'],
            [{ link: 'Hardware.Info', href: 'https://github.com/Jinjinov/Hardware.Info' }, '110.0.0.1', 'MIT', 'v0.4 M2 免驱动读取 CPU / 内存 / 显卡 / 主板与 BIOS 基础硬件信息，随应用分发'],
            [{ link: 'ModelContextProtocol.Core', href: 'https://github.com/modelcontextprotocol/csharp-sdk' }, '2.5.0', 'Apache-2.0', '`pcctl mcp` 本地 stdio 只读 MCP 服务器，仅随 `pcctl` 分发'],
            [{ link: '.NET 运行时与 WPF', href: 'https://github.com/dotnet/runtime' }, '11.0', 'MIT', '自带运行时版本分发'],
            [{ link: 'xunit.v3', href: 'https://github.com/xunit/xunit' }, '4.0.4', 'Apache-2.0', '仅测试'],
          ],
        },
        {
          type: 'table',
          heading: '引用的源码和数据',
          columns: ['来源', '版本', '许可证', '使用了什么'],
          rows: [
            [{ link: 'FluentCleaner', href: 'https://github.com/builtbybel/FluentCleaner' }, '提交 `b2220019fd681494ca05236287ffc86a050e2abd`', 'MIT', '`FluentCleaner.Core` 中读取 Winapp2 格式的 5 个源文件（未修改）；其清理代码不编译进本程序'],
            [{ link: 'Winapp2', href: 'https://github.com/MoscaDotTo/Winapp2' }, '随上述提交附带的 `Winapp2.ini`（`261208-custom`）', { link: 'CC-BY-SA-4.0', href: 'https://creativecommons.org/licenses/by-sa/4.0/' }, '精选 57 个条目（部分仅取其中几行），改编为 `winapp2-reviewed.ini`，审核记录见仓库 `docs/rules.md`'],
          ],
          note: '`winapp2-reviewed.ini` 是 Winapp2 的改编内容，按 CC-BY-SA-4.0 分发，以资源形式嵌入 `openPCManager.Windows.dll`；原文可在上方链接获取。',
        },
        {
          type: 'table',
          heading: '功能设计与交互借鉴（未直接复制源码）',
          intro: '以下项目仅在功能设计、数据结构与交互范式上提供参考，对应模块均为本项目独立编写（且未引用任何 PolyForm Shield 许可项目如 `Winhance` 的代码）：',
          columns: ['项目', '许可证', '借鉴内容'],
          rows: [
            ['WinDirStat / MangoDisk', 'GPL / GPL-3.0', '只读空间地图（Treemap）与清理规则覆盖面'],
            [{ link: 'PopupBlocker', href: 'https://github.com/yinhang/PopupBlocker' }, 'MIT', '用户态弹窗观察与进程级关闭策略'],
            [{ link: 'ContextMenuManager', href: 'https://github.com/BluePointLilac/ContextMenuManager' }, 'GPL-3.0', '5 类资源管理器右键菜单位置分类与 `LegacyDisable` 非破坏禁用'],
            [{ link: 'Harden Windows Security', href: 'https://github.com/HotCakeX/Harden-Windows-Security' }, 'MIT', '面向家用电脑的精选加固项与可回滚思路'],
            ['Bulk Crap Uninstaller / RogueCleaner', 'Apache-2.0 / MIT', '卸载前后快照差异对比与只读孤儿目录审查'],
            ['Czkawka / fclones', 'MIT / Apache-2.0', 'v0.3 重复文件三级流水线（大小分组 → 硬链接去重 → 首尾指纹 → 流式 SHA-256）'],
            ['NETworkManager / System Informer', 'GPL-3.0 / MIT', 'v0.4 M1 网络分层连通性排查思路与 `GetExtendedTcpTable` / `GetExtendedUdpTable` 进程-端口映射'],
            [{ link: 'CrystalDiskInfo', href: 'https://github.com/hiyohiyo/CrystalDiskInfo' }, 'MIT', 'v0.4 M2 S.M.A.R.T. / NVMe 健康度与温度 / 磨损度指标设计参考（独立实现，零内核驱动）'],
          ],
        },
        {
          type: 'licenses',
          heading: '许可证文本',
          items: [
            { title: 'FluentCleaner — MIT License', text: FLUENT_CLEANER_MIT },
            { title: 'WPF-UI / Microsoft / .NET Foundation / Hardware.Info — MIT License', text: COMBINED_MIT },
            {
              title: 'Apache License 2.0（ModelContextProtocol.Core / DnsClient）',
              note: '`pcctl` 引用官方 `ModelContextProtocol.Core`（2.5.0），`OpenPCManager.Windows` 引用 `DnsClient`（1.8.0），均遵循 Apache License 2.0，按原样使用，未修改其源码。',
              link: { label: '阅读 Apache License 2.0 原文', href: 'https://www.apache.org/licenses/LICENSE-2.0' },
            },
            {
              title: 'Winapp2 — CC-BY-SA-4.0',
              note: '`src/OpenPCManager.Windows/Rules/winapp2-reviewed.ini` 改编自 MoscaDotTo/Winapp2（`261208-custom`），保留逐项审核记录（见 `docs/rules.md`），并以 Creative Commons Attribution-ShareAlike 4.0 International (CC-BY-SA-4.0) 许可分发与嵌入。',
              link: { label: '阅读 CC-BY-SA-4.0 原文', href: 'https://creativecommons.org/licenses/by-sa/4.0/' },
            },
          ],
        },
        {
          type: 'card',
          heading: '图片素材说明',
          body: '程序内置的 `Assets/Sky`、`Assets/Steps` 与 `Assets/Icons` 及官网插画、底图均由 AI 为本项目生成；产品图标 `AppIcon.ico`（#03 方案）转换为多分辨率图标。未使用第三方图片。AI 生成内容的版权保护在各国规定不同，公开发布前请留意当地规定。',
        },
      ],
    },
  },

  en: {
    changelog: {
      slug: 'changelog',
      sourceFile: 'CHANGELOG.md',
      label: '01 — CHANGELOG',
      title: 'Changelog',
      pageTitle: 'Changelog — OpenPCManager',
      description: 'Notable changes across OpenPCManager releases, including v0.6.0 highlights, reliability fixes, and real-machine verification.',
      updated: 'Latest: v0.6.0 · 2026-12-29',
      lead: 'All notable changes to OpenPCManager are documented here.',
      sections: [
        {
          type: 'release',
          version: 'v0.6.0',
          date: '2026-12-29',
          latest: true,
          releaseUrl: 'https://github.com/web-casa/openPCManager/releases/tag/v0.6.0',
          releaseLabel: 'View GitHub Release',
          groups: [
            {
              heading: 'Highlights',
              items: [
                { title: 'Security Center Redesign (6-Card Bento Hub)', text: 'Replaced the legacy security layout with a unified status banner and 6 symmetrical drill-down cards (Virus & Threat Scan, Real-Time Protection & Firewall, System & Hardware Baseline, Home PC Hardening, Defender Advanced Policy, and Security Audit & Popup Guard). Added ASR rules, Controlled Folder Access (CFA), exclusion risk audit, 30-day Defender events, IFEO / Root CA / browser extension persistence audit, and optional disabled-by-default multi-engine read-only scanning.' },
                { title: 'Unified Recovery Center', text: 'Consolidated quarantine items, user / machine PATH backups, Hosts backups, proxy backups, leftover / context-menu backups, and operation logs into a single recoverable dashboard with KPI summaries and category filters.' },
                { title: 'Disk Space Change Tracking & Transparent Cleanup Rules', text: 'Added baseline-selectable disk snapshot diffs (capped at 30 snapshots / 5 MB) to pinpoint which folders grew or shrank, plus plain-language cleanup explanations (what will be removed, recovery path, what is never touched) and one-click rule exclusions.' },
                { title: 'Diagnostic Wizard & Developer Environment Center', text: 'Added a 7-scenario PC problem diagnostic wizard (with sanitized HTML / Markdown / JSON report export) and a read-only developer center inspecting 10 toolchains, WSL / Docker `.vhdx` disks, and 11 build-cache categories.' },
                { title: 'Boot Time Trend & App Storage Footprint', text: 'Added boot duration history under Startup (Event 100/101 with non-elevated System / Winlogon fallback, keeping metric / kind separated and never persisting slow-app names) and read-only App Storage association under Space Analysis (app install / pure cache / user data with global hard-link deduplication).' },
                { title: 'WinGet, Runtimes & Global Task Center', text: 'Expanded software management into 3 tabs (Installed Apps, WinGet Updates with ignore-version / running-app warnings & list export, and official Microsoft Runtimes), plus a lightweight bottom global task status pill in both shells.' },
                { title: '9 Built-in Theme Styles & External Theme Pack Framework', text: 'Added Sky Blue, Clay House, Plain Colour, Ink Wash, Pixel Days, Neon Night, Aurora Glass, Botanical, and Riso Poster themes with full artwork and safe external theme-pack loading.' },
                { title: 'Desktop Tray Flyout & 56px Multi-Mode Floating Orb', text: 'Completed the corner flyout panel (3×2 quick actions, live meters, check button) and a crisp 56px circular desktop orb supporting Memory, Network, Game, and Overview modes with mouse-wheel mode switching.' },
                { title: 'Memory Optimization', text: 'Implemented lazy page visual-tree hosting, bitmap decode resizing with cache cap, real `MainWindow` teardown on minimize-to-tray (`MemoryTrimmer`), 16 lazy secondary ViewModels, and GC conservation tuning (`ConserveMemory=7`, `RetainVM=false`). Measured on Windows 10 2004 x64: Classic Home idle `76.7 MB` `WorkingSetPrivate`; Tray + Floating Orb `21.1 MB` `WorkingSetPrivate`.' },
                { title: 'Windows 10 2004 Baseline & Microsoft Store MSIX Channel', text: 'Lowered minimum supported OS to Windows 10 2004 (`10.0.19041.0`), added user-mode-only MSIX packaging (`53660AlanM.openpcmanager` / Store ID `9N115CJ0V05T`, hiding external update checks inside Store builds), updated branding to OpenPCManager with product icon #03, and added open-source credits with `web.casa` / `openpcmanager.com` attribution.' },
                { title: 'Static Official Website & Release Automation', text: 'Added the bilingual static website for `openpcmanager.com`, upgraded GitHub Actions workflows to native Node 24 actions, added automated MSIX bundle & GitHub Release publishing, and serialized `rulepack-sign` test runs to eliminate CI flakiness.' },
              ],
            },
            {
              heading: 'Reliability, Security & Localization Fixes',
              items: [
                { title: 'PATH & proxy restore hardening', text: 'Distinguished inaccessible, network, unmounted, and unexpanded PATH entries with 50-backup rotation and post-write read-back verification, and added 5-field conflict detection to proxy restore.' },
                { title: 'Architecture cleanup & cross-model review', text: 'Split oversized `ListPages` and `OverlayViewModel` files for maintainability and resolved all Codex / Pi DeepSeek / Pi Kimi pre-release cross-review findings.' },
                { title: 'Localization & grammar polish', text: 'Localized remaining hardcoded strings across `en`, `zh-Hans`, `zh-Hant`, and `de` (100% `.resx` key parity) and fixed singular / plural grammar in Home and Boot Trend views.' },
                { title: 'Verification', text: 'Verified with `1,186 / 1,186` unit tests and real-machine x64 acceptance testing on both Windows 11 LTSC 2024 (`26100`) and Windows 10 Pro `2004` (`19041.264`): silent install / uninstall, `--scan-root` release gate, 5 `pcctl` CLI commands, 16 read-only MCP tools, 9/9 elevated `qa-probe` checks, portable zero-Helper check, GUI screenshots, and zero-residue uninstall.' },
              ],
            },
          ],
        },
        {
          type: 'release',
          version: 'v0.5.0',
          date: '2026-12-28',
          groups: [
            {
              items: [
                { text: 'Completed multi-wave Wave 1–3 development including extended diagnostic toolbox, PE dependency & signature inspector, restart-manager file-lock finder, streaming hash verifier, BYOK DPAPI reputation lookup, third-party services management, Wi-Fi / traceroute diagnostics, firewall auditing, similar-image deduplication, and expanded WinGet / Defender integration.' },
              ],
            },
          ],
        },
        {
          type: 'release',
          version: 'v0.4.0',
          date: '2026-12-28',
          groups: [
            {
              items: [
                { text: 'Added default-offline network diagnostics, driverless hardware health monitoring (`Hardware.Info` + native battery / storage APIs), offline ECDSA P-256 signed rule packs (`tools/rulepack-sign.ps1`), read-only `pcctl mcp` server, and cross-review regression hardening.' },
              ],
            },
          ],
        },
        {
          type: 'release',
          version: 'v0.3.0',
          date: '2026-12-28',
          groups: [
            {
              items: [
                { text: 'Added Treemap space analysis, large-file cleanup, 3-stage duplicate file finder (`XxHash3` + `SHA-256`, recycle-bin only with guaranteed kept copy), dual-arch CI `ui-smoke` verification, and release checklist.' },
              ],
            },
          ],
        },
        {
          type: 'release',
          version: 'v0.2.0',
          date: '2026-12-27',
          groups: [
            {
              items: [
                { text: 'Added isolated elevated Helper (`OpenPCManager.Helper.exe`) for machine-level actions, popup guard, context-menu manager, home PC hardening checklist, uninstall leftover diff, and real application icon extraction.' },
              ],
            },
          ],
        },
      ],
    },

    privacy: {
      slug: 'privacy',
      sourceFile: 'PRIVACY.md',
      label: '02 — PRIVACY POLICY',
      title: 'Privacy Policy',
      pageTitle: 'Privacy Policy — OpenPCManager',
      description: 'OpenPCManager is offline-first, transparent, and ad-free: zero telemetry, no accounts, and no automatic file uploads.',
      updated: 'Last updated: 2026-12-29',
      lead: 'OpenPCManager is an open-source Windows utility published by WebCasa (openpcmanager.com). It is designed to be offline-first, transparent, and ad-free.',
      callout: {
        title: 'At a glance',
        text: 'Zero telemetry, no accounts or logins, and no automatic file uploads. Everything runs locally on your PC unless you explicitly opt in to a network action.',
      },
      sections: [
        {
          type: 'card',
          heading: '1. Data Collection',
          items: [
            { title: 'Zero telemetry', text: 'OpenPCManager does not collect analytics, usage statistics, crash telemetry, advertising identifiers, or personal profiles.' },
            { title: 'No accounts or logins', text: 'No account registration is required.' },
            { title: 'No automatic file uploads', text: 'Files scanned during cleanup, duplicate detection, space analysis, PE inspection, or Defender scans are processed locally on your device and are never uploaded automatically.' },
          ],
        },
        {
          type: 'table',
          heading: '2. Optional Network Features (Explicit Opt-In)',
          intro: 'OpenPCManager makes no background outbound requests by default. Network access happens only when you explicitly enable or trigger a feature:',
          columns: ['Feature', 'Destination', 'Data Sent'],
          rows: [
            ['Manual update check (hidden in Microsoft Store MSIX builds)', '`api.github.com`', 'Standard HTTPS request to check the latest release version'],
            ['Signed rule-pack check (off by default)', '`raw.githubusercontent.com`', 'Standard HTTPS request to fetch signed rule-pack metadata'],
            ['Network connectivity probe (manual click)', 'User-configured probe targets / DNS', 'Standard DNS / TCP / ICMP diagnostic checks initiated by you'],
            ['File hash reputation lookup (off by default, BYOK)', 'User-configured provider API', 'Only the SHA-256 hash you choose to query, using your own DPAPI-protected API key'],
            ['WinGet package install / update (manual approval)', 'Configured WinGet / Microsoft sources', 'Standard `winget` CLI requests after your explicit confirmation'],
          ],
        },
        {
          type: 'card',
          heading: '3. Local Data Stored on Your PC',
          intro: 'All runtime data stays on your device:',
          items: [
            { text: 'Settings, scan snapshots, disk-space history, boot-duration history (without storing slow-app names on disk), and operation journals under `%LocalAppData%\\openPCManager` (or your chosen portable settings path).' },
            { text: 'Quarantined files and user-scope backups under `%LocalAppData%\\openPCManager`.' },
            { text: 'Machine-scope backups (installed edition only) under `%ProgramData%\\openPCManager`, writable only by Administrators / `SYSTEM`.' },
            { text: '`pcctl` CLI and read-only MCP server mask usernames and full user paths by default and run strictly over local stdio.' },
          ],
          note: 'You can restore backups, clear history, or delete quarantine items directly from the app’s Recovery Center / Operation History, or remove the folders above when uninstalling.',
        },
        {
          type: 'card',
          heading: '4. Microsoft Store (MSIX) Edition',
          body: 'The Microsoft Store edition (`53660AlanM.openpcmanager`) runs strictly in user mode without `OpenPCManager.Helper.exe` and disables the built-in GitHub Release update checker; updates are managed by the Microsoft Store.',
        },
        {
          type: 'card',
          heading: '5. Contact',
          body: 'For privacy questions or issues, please open an issue on GitHub or visit openpcmanager.com.',
          links: [
            { label: 'GitHub Issues', href: 'https://github.com/web-casa/openPCManager/issues' },
            { label: 'openpcmanager.com', href: 'https://openpcmanager.com' },
            { label: 'WebCasa', href: 'https://web.casa' },
          ],
        },
      ],
    },

    security: {
      slug: 'security',
      sourceFile: 'SECURITY.md',
      label: '03 — SECURITY POLICY',
      title: 'Security Policy',
      pageTitle: 'Security Policy — OpenPCManager',
      description: 'Supported versions, private vulnerability reporting via GitHub Security Advisories, and OpenPCManager security design guarantees.',
      updated: 'Supported branch: 0.6.x',
      lead: 'How to report vulnerabilities responsibly and how OpenPCManager is engineered to keep your system safe.',
      callout: {
        title: 'Do not disclose unpatched vulnerabilities in public issues',
        text: 'If you discover a vulnerability (including privilege-escalation risks in OpenPCManager.Helper.exe, cleanup bypasses, rule-pack verification flaws, or IPC issues), report it privately through GitHub Security Advisories.',
        link: { label: 'Open a private Security Advisory', href: 'https://github.com/web-casa/openPCManager/security/advisories/new' },
      },
      sections: [
        {
          type: 'table',
          heading: 'Supported Versions',
          columns: ['Version', 'Supported'],
          rows: [
            ['`0.6.x`', { badge: 'Yes', tone: 'ok' }],
            ['`< 0.6.0`', { badge: 'No (please upgrade to the latest release)', tone: 'muted' }],
          ],
        },
        {
          type: 'card',
          heading: 'What to Include in a Report',
          intro: 'When submitting a private report via GitHub Security Advisories, please include where possible:',
          ordered: true,
          items: [
            { text: 'Affected version, edition (Installer / Portable / Microsoft Store MSIX), architecture (`x64` / `ARM64`), and Windows build.' },
            { text: 'Clear reproduction steps or a minimal proof of concept.' },
            { text: 'Expected vs. actual behavior and impact assessment.' },
          ],
        },
        {
          type: 'card',
          heading: 'Security Design Guarantees',
          items: [
            { title: 'No third-party kernel drivers', text: 'Hardware health monitoring relies strictly on native Windows APIs and user-mode libraries (`Hardware.Info`).' },
            { title: 'Isolated elevation', text: 'Portable and MSIX editions never ship `OpenPCManager.Helper.exe`. The installed edition launches the Helper strictly from `Program Files\\openPCManager` over an authenticated named pipe with fail-closed argument and caller checks.' },
            { title: 'Fail-closed cleanup safety', text: 'Scan, plan, one-time approval (`ApprovalGate`), and execution are separated, with file-handle identity verification, reparse-point / cloud-placeholder rejection, and mandatory keep-one-copy guards for duplicates.' },
            { title: 'Signed rule packs', text: 'External rule packs are verified offline using ECDSA P-256 (`SHA-256`) public keys pinned in `RulePackPolicy`. Signing private keys are never stored in this repository or CI.' },
            { title: 'Read-only CLI / MCP', text: '`pcctl` and `pcctl mcp` are strictly read-only and cannot approve, modify settings, or delete files.' },
            { title: 'Release integrity', text: 'Every GitHub Release includes `SHA256SUMS.txt`. Unsigned direct-download builds should be verified against `SHA256SUMS.txt` before execution; Microsoft Store MSIX packages are signed by Microsoft.' },
          ],
        },
      ],
    },

    notices: {
      slug: 'notices',
      sourceFile: 'THIRD-PARTY-NOTICES.md',
      label: '04 — NOTICES & CREDITS',
      title: 'Third-Party Notices & Credits',
      pageTitle: 'Third-Party Notices & Credits — OpenPCManager',
      description: 'Open-source dependencies, cited rule data, design acknowledgements, and license texts for OpenPCManager by WebCasa.',
      updated: 'By WebCasa · License: GPL-3.0-or-later',
      lead: 'OpenPCManager is an open-source project published by WebCasa (web.casa) at openpcmanager.com. Thank you to every project and contributor below.',
      callout: {
        title: 'Product & open-source attribution',
        text: 'OpenPCManager is built by WebCasa and released under GPL-3.0-or-later. All bundled components, cited datasets, and design inspirations are listed below.',
        links: [
          { label: 'WebCasa (web.casa)', href: 'https://web.casa' },
          { label: 'openpcmanager.com', href: 'https://openpcmanager.com' },
          { label: 'Source on GitHub', href: 'https://github.com/web-casa/openPCManager' },
        ],
      },
      sections: [
        {
          type: 'table',
          heading: 'Dependencies',
          columns: ['Component', 'Version', 'License', 'Usage'],
          rows: [
            [{ link: 'WPF-UI', href: 'https://github.com/lepoco/wpfui' }, '4.3.0', 'MIT', 'Bundled with the app'],
            [{ link: 'Fluent UI System Icons', href: 'https://github.com/microsoft/fluentui-system-icons' }, 'With WPF-UI 4.3.0', 'MIT', 'Icon font packaged by WPF-UI, bundled'],
            [{ link: 'CommunityToolkit.Mvvm', href: 'https://github.com/CommunityToolkit/dotnet' }, '8.4.2', 'MIT', 'Bundled with the app'],
            [{ link: 'System.Management', href: 'https://github.com/dotnet/runtime' }, '11.0.1', 'MIT', 'Reads Defender status (WMI), bundled'],
            [{ link: 'System.IO.Hashing', href: 'https://github.com/dotnet/runtime' }, '11.0.1', 'MIT', 'Partial `XxHash3` fingerprinting for duplicates, bundled'],
            [{ link: 'DnsClient', href: 'https://github.com/MichaCo/DnsClient.NET' }, '1.8.0', 'Apache-2.0', 'v0.4 M1 network DNS diagnostics (system and custom DNS), bundled'],
            [{ link: 'Hardware.Info', href: 'https://github.com/Jinjinov/Hardware.Info' }, '110.0.0.1', 'MIT', 'v0.4 M2 driverless CPU / RAM / GPU / board & BIOS readout, bundled'],
            [{ link: 'ModelContextProtocol.Core', href: 'https://github.com/modelcontextprotocol/csharp-sdk' }, '2.5.0', 'Apache-2.0', 'Read-only local stdio MCP server, shipped only with `pcctl`'],
            [{ link: '.NET Runtime & WPF', href: 'https://github.com/dotnet/runtime' }, '11.0', 'MIT', 'Bundled in self-contained builds'],
            [{ link: 'xunit.v3', href: 'https://github.com/xunit/xunit' }, '4.0.4', 'Apache-2.0', 'Tests only'],
          ],
        },
        {
          type: 'table',
          heading: 'Cited Source & Data',
          columns: ['Source', 'Version', 'License', 'What was used'],
          rows: [
            [{ link: 'FluentCleaner', href: 'https://github.com/builtbybel/FluentCleaner' }, 'Commit `b2220019fd681494ca05236287ffc86a050e2abd`', 'MIT', '5 unmodified Winapp2-parsing files from `FluentCleaner.Core`; its cleanup code is not compiled into this app'],
            [{ link: 'Winapp2', href: 'https://github.com/MoscaDotTo/Winapp2' }, '`Winapp2.ini` from the commit above (`261208-custom`)', { link: 'CC-BY-SA-4.0', href: 'https://creativecommons.org/licenses/by-sa/4.0/' }, '57 reviewed entries (some partial), adapted into `winapp2-reviewed.ini`; review log in `docs/rules.md`'],
          ],
          note: '`winapp2-reviewed.ini` is an adaptation of Winapp2 distributed under CC-BY-SA-4.0 and embedded in `openPCManager.Windows.dll`; the original is available via the link above.',
        },
        {
          type: 'table',
          heading: 'Design & Interaction Acknowledgements (No Source Copied)',
          intro: 'These projects inspired feature design, data structures, or UX patterns. Corresponding modules in OpenPCManager are independently written, and no PolyForm Shield code (e.g., `Winhance`) is used:',
          columns: ['Project', 'License', 'What inspired us'],
          rows: [
            ['WinDirStat / MangoDisk', 'GPL / GPL-3.0', 'Read-only space map (Treemap) and cleanup rule coverage'],
            [{ link: 'PopupBlocker', href: 'https://github.com/yinhang/PopupBlocker' }, 'MIT', 'User-mode popup observation and process-level close policies'],
            [{ link: 'ContextMenuManager', href: 'https://github.com/BluePointLilac/ContextMenuManager' }, 'GPL-3.0', '5 Explorer context-menu locations and non-destructive `LegacyDisable`'],
            [{ link: 'Harden Windows Security', href: 'https://github.com/HotCakeX/Harden-Windows-Security' }, 'MIT', 'Curated home-PC hardening items with rollback support'],
            ['Bulk Crap Uninstaller / RogueCleaner', 'Apache-2.0 / MIT', 'Before / after uninstall snapshot diffs and read-only orphan review'],
            ['Czkawka / fclones', 'MIT / Apache-2.0', 'v0.3 3-stage duplicate pipeline (size → hard-link dedupe → edge hash → streaming SHA-256)'],
            ['NETworkManager / System Informer', 'GPL-3.0 / MIT', 'v0.4 M1 layered connectivity checks and `GetExtendedTcpTable` / `GetExtendedUdpTable` mapping'],
            [{ link: 'CrystalDiskInfo', href: 'https://github.com/hiyohiyo/CrystalDiskInfo' }, 'MIT', 'v0.4 M2 S.M.A.R.T. / NVMe health, temperature & wear metrics (independent, driverless)'],
          ],
        },
        {
          type: 'licenses',
          heading: 'License Texts',
          items: [
            { title: 'FluentCleaner — MIT License', text: FLUENT_CLEANER_MIT },
            { title: 'WPF-UI / Microsoft / .NET Foundation / Hardware.Info — MIT License', text: COMBINED_MIT },
            {
              title: 'Apache License 2.0 (ModelContextProtocol.Core / DnsClient)',
              note: '`pcctl` references `ModelContextProtocol.Core` (2.5.0) and `OpenPCManager.Windows` references `DnsClient` (1.8.0), both used unmodified under Apache License 2.0.',
              link: { label: 'Read Apache License 2.0', href: 'https://www.apache.org/licenses/LICENSE-2.0' },
            },
            {
              title: 'Winapp2 — CC-BY-SA-4.0',
              note: '`src/OpenPCManager.Windows/Rules/winapp2-reviewed.ini` is adapted from MoscaDotTo/Winapp2 (`261208-custom`) with per-entry review records in `docs/rules.md`, distributed under Creative Commons Attribution-ShareAlike 4.0 International (CC-BY-SA-4.0).',
              link: { label: 'Read CC-BY-SA-4.0', href: 'https://creativecommons.org/licenses/by-sa/4.0/' },
            },
          ],
        },
        {
          type: 'card',
          heading: 'Artwork & Icons',
          body: 'In-app `Assets/Sky`, `Assets/Steps`, and `Assets/Icons`, along with website illustrations and wallpapers, were AI-generated for this project. Product icon `AppIcon.ico` (#03) is packaged across multiple resolutions. No third-party stock images are used.',
        },
      ],
    },
  },
};
