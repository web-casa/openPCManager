# OpenPCManager（开放电脑管家）多波次开发路线图（Wave 1 – Wave 3 & v0.6–v0.7）

最后更新：2026-12-29。上一已推送基线：**`v0.5.0`**（`bd76fa6`）；**`v0.6.0` 核心与生态增强已完成本地开发与验证**（`#03` 产品图标、`OpenPCManager / 开放电脑管家` 品牌升级、**M1 统一恢复中心**、**M2 磁盘空间变化追踪**、**M3 清理规则通俗解释与一键排除**、**中文双分辨率换行走查修复**、**多套主题风格框架［供 Claude Code 扩展］**、**设计稿 `#9` 桌面右下角小面板与可关闭悬浮条**、**「更多」页开源鸣谢与 `openpcmanager.com` / `web.casa`**、**Microsoft Store MSIX 打包基建 `53660AlanM.openpcmanager`**；未推送、未打标签）。

## v0.7.0 故障诊断向导与开发者增强（核心批次均已完成）

- **电脑问题诊断向导 & 脱敏报告导出**：已完成（`640bdbf`）— 7 大故障场景编排 + HTML / Markdown / JSON 脱敏导出（不将未扫描/无权限误判为健康）。
- **开发者与进阶缓存治理**：已完成（`640bdbf`）— 10 种工具链只读探测、WSL / Docker `.vhdx` 虚拟磁盘统计、11 类可重建构建缓存分析。
- **WinGet 更新中心完善 & 全局任务中心**：已完成（`ae93008`）— 忽略指定版本、运行中提示、清单导出与双外壳轻量化任务中心胶囊。
- **开机耗时历史趋势 & 应用空间占用关联**：已完成（本地提交，经 Codex 审查修正 9 条 P1 / 6 条 P2）— `Startup` 页两段切换（严格区分口径与启动类型、标准用户无权限回退与匿名持久化）+ `Space` 页第 6 标签「应用占用」（独立只读路径策略、PFN 解析、纯缓存白名单、全局硬链接去重与任务中心联动）。
- **主题风格扩展**：9 套内置风格已落地（`45e45f3` + `88368a8` 外部包修复），待生图接口恢复后补齐 7 套深色主视觉与 12 枚次要图标。
- **Microsoft Store 上架**：已完成（2026-12-31 确认，<https://apps.microsoft.com/detail/9N115CJ0V05T>，见 [packaging/msix/README.md](../packaging/msix/README.md)）。
- **后续待做**：代码签名与双架构实机终验发版。

本路线图采用 **“契约先行 → 隔离分支多 Subagent 并发开发 → 主控汇合与四语对齐 → 统一多模型交叉审查（Codex + Pi DeepSeek + Pi Kimi）与修复 → 自动化验证”** 模式推进。所有新功能严守既定安全底线：
- **零第三方内核驱动**（绝不捆绑 `WinRing0` 等高危驱动；硬件监控保持免驱动 / 仅检测用户自装官方驱动）。
- **统一批准入口**（所有写操作经 `ApprovalGate` 一次性能力令牌与 `OperationJournal` 留痕；`pcctl`、MCP、AI 永不具备批准或执行权）。
- **透明可逆**（优先禁用/移入回收站/先备份原值再改；绝不裸删 `WinSxS`、绝不从第三方站点下载散装 DLL、绝不引入 PolyForm Shield 许可代码如 `Winhance`、绝不复制无标准开源许可证代码如 `DriverStoreExplorer/RAPR`）。
- **默认纯离线**（在线检查、WinGet 升级检查、规则更新均需用户显式触发或手动开启）。

---

## Wave 0（基线收口，`v0.5 M1`）

- 系统缓存清理（`CleanupHub` 卡片 3：`Windows Update Download` / `Delivery Optimization` / `DISM StartComponentCleanup`，安装版 `HelperOperation.CleanSystemCache = 14`）。
- 空目录与失效快捷方式（`CleanupHub` 卡片 4：仅叶节点空目录、固定盘失效 `.lnk`、不跟随链接、经审批仅移入 Windows 回收站）。
- 精选规则库扩充 **80 → 102**（`ScanRules.Version = "6"`、`BuiltInRevision = 6`，不含 `.m2\repository` 等敏感目录）。
- 托盘低磁盘/周期清理**只读提醒**（默认关闭、24 小时冷却、永不自动删除）。

---

## Wave 1（`v0.5`：核心能力补强，4 路 Subagent 并发）

| Subagent | 范围 | 核心交付与安全边界 |
| :--- | :--- | :--- |
| **W1：安全与 Defender 增强** | Defender 排除项 + ASR + CFA + 安全档位 + 底层基线 + 隐私/SMBv1 加固 | • **Defender 排除项风险审计**（`MSFT_MpPreference` 只读，标黄宽泛路径/高危扩展名）<br>• **精选 6–8 条家用 ASR 规则**（关闭/审核/阻止三态 + 原值备份回滚）<br>• **受控文件夹访问（CFA 防勒索护盾）**完整闭环（审核/阻止开关 + 受保护目录与放行白名单管理）<br>• **云保护等级**（默认/高/高+）与 **场景化安全档位预设**（默认/推荐家用/严格防勒索，全量先备份原值）<br>• **底层基线只读体检扩展**（VBS/HVCI、BitLocker、LSA 凭据保护，附微软官方文档依据链接）<br>• **可逆加固扩展**：广告跟踪 ID、剪贴板云同步、SMBv1 禁用、禁用 LLMNR / 远程协助 |
| **W2：清理、右键与弹窗补强** | 用户排除清单 + 系统大项评估 + 右键菜单深化 + 弹窗准星 | • **用户清理排除清单**（支持排除目录/规则/扩展名，扫描与执行双层生效）<br>• **`Windows.old` / 旧驱动包（`pnputil /enum-drivers`） / 回收站大小**只读评估与官方引导<br>• **右键菜单补齐**：`shellex\ContextMenuHandlers` COM 扩展只读/禁用、`SendTo`/`ShellNew` 管理、**Win11 新版/经典完整右键菜单一键可逆切换**<br>• **弹窗准星点选定位器**：拖动/点击弹窗窗口直接锁定进程/类名生成拦截规则 |
| **W3：软件与服务管理** | 卸载三段标签 + 僵尸项 + 还原点 + 第三方服务 | • **卸载中心升级为三段标签**：`桌面程序 \| 商店应用 (MSIX/AppX) \| 软件更新 (WinGet)`<br>• **桌面程序增强**：僵尸卸载项排查与可备份清理、数字签名/体积/安装日期筛选排序、卸载前可选创建系统还原点<br>• **MSIX/AppX 管理**：仅列非框架非核心用户应用，经 `ApprovalGate` 卸载<br>• **WinGet 更新**：默认纯离线，用户显式点击检查后展示待更新列表并逐项确认升级<br>• **`More` 新增“服务与持久项”**：仅列非微软服务与持久化计划任务，系统核心服务硬锁；安装版 `HelperOperation 15/16` 仅禁用 + 原启动类型备份 + 一键恢复 |
| **W4：驾驶舱进阶与 MCP** | 悬浮小窗 + 硬件基线 + 防火墙审计 + MCP | • **可选轻量桌面悬浮状态小窗**（默认关闭，沿用 `TrayFlyoutWindow` 透明置顶架构，显示 CPU/内存/网速/磁盘健康灯，记忆贴边位置，双击回主界面）<br>• **硬件健康历史基线**（本地最多 90 条快照，电池衰减与 SSD 损耗趋势）与 **脱敏 Markdown/JSON 报告导出**<br>• **网络页第 4 标签“防火墙规则”**：基于 `HNetCfg.FwPolicy2` 审计第三方入站/出站放行规则（高亮全端口/公用网络/失效路径），支持可逆开关（经 `ApprovalGate`）<br>• **只读 `pcctl mcp` `10 → 12` 工具**：新增 `get_defender_exclusions` 与 `get_firewall_summary`（静态反射锁死只读） |

---

## Wave 2（`v0.6`：深度系统诊断与空间媒体，4 路 Subagent 并发）

| Subagent | 范围 | 核心交付与安全边界 |
| :--- | :--- | :--- |
| **WA：空间与媒体整理** | 扩展名分布 + 相似图片 + 自定义缓存规则 | • **空间地图右侧扩展名占比面板**（借鉴 `WinDirStat` 经典分布视图，点击联动高亮）<br>• **相似图片去重**（借鉴 `Czkawka`，纯托管感知哈希 dHash/aHash 找连拍与相似截图，默认 0 勾选，每组强制保留至少 1 份，仅移入回收站）<br>• **受限自定义纯缓存目录规则**（禁止指向系统/敏感目录，走既有安全校验） |
| **WB：进程与文件占用** | 文件占用定位 + 进程详情 + 端口联动 | • **“文件被谁占用”定位器**（Windows Restart Manager API 只读查询锁定进程，借鉴 PowerToys File Locksmith）<br>• **进程详情抽屉**（Authenticode 数字签名状态、命令行、父子进程树，借鉴 `System Informer`）<br>• **端口占用直接关联进程并温和关闭**（绝不强杀系统关键进程） |
| **WC：深度安全与电源** | 事件日志 + 异常持久化 + 电源与网络追踪 | • **Defender ASR/CFA 拦截与审核事件日志视图**（读取 `Microsoft-Windows-Windows Defender/Operational`，快速定位误拦程序）<br>• **异常持久化只读审计**：IFEO 映像劫持、非微软受信任根证书（Root CA）、浏览器扩展盘点<br>• **电源与续航诊断**：当前电源计划、上次唤醒源、现代待机耗电摘要<br>• **Wi-Fi 信号/信道与路由追踪（Traceroute）可视化** |
| **WD：自动化与生态** | `pcctl` 扩展 + MCP `15+` + 配置迁徙 | • **`pcctl` 新增只读子命令**：`health`、`network`、`hardware`、`audit`<br>• **只读 MCP 扩至 `15+` 工具**并同步 JSON Schema<br>• **应用配置 / 弹窗规则 / 硬件基线一键脱敏导出与导入** |

---

## Wave 3（`v0.7`：更多工具 · 系统修复与排障箱 + 发布收口，4 路 Subagent 并发）

| Subagent | 范围 | 核心交付与安全边界 |
| :--- | :--- | :--- |
| **WX：DLL 缺失与 PE 体检** | 依赖诊断 + 运行库映射 + PE 结构体检 | • 借鉴 `Dependencies`（MIT）+ 纯托管 PE 解析（`AsmResolver.PE` / `PeNet`），支持拖拽/选择 EXE/DLL 分析导入表、Delay-Load、API-Set、`0xc000007b` 位数冲突与 Authenticode 签名<br>• 基于 `abbodi1406/vcredist`（Unlicense）映射知识识别缺失运行库（VC++ 2013/2015–2022、DirectX 2010、.NET Desktop Runtime、WebView2）<br>• **修复红线**：绝不下载散装 `.dll`；经审批一律通过 `winget`/微软官方签名安装包修复，私有 DLL 缺失如实提示重装对应软件 |
| **WY：Windows 疑难修复盒** | 白名单系统修复动作 | • 安装版 Helper 白名单驱动（固定参数、零用户输入拼接）：`DISM /Online /Cleanup-Image /CheckHealth` & `/RestoreHealth`、`sfc /scannow`（结构化状态展示）<br>• **常见顽疾修复**：图标缓存重建、字体缓存重建、打印队列（Print Spooler）重置、Winsock/IP 协议栈重置（需确认与影响提示） |
| **WZ：PowerToys 级排障小工具** | 环境变量 + `.reg` 预览 + 哈希 + Hosts 编辑 | • **环境变量与 PATH 诊断编辑**（检测失效/重复路径，先备份后修改，可一键回滚）<br>• **`.reg` 文件导入前安全预览器**（只读解析树与风险提示，绝不静默导入）<br>• **文件哈希校验与签名核验器**（SHA-256 / SHA-512 / MD5 对比 + Authenticode 真伪验证，借鉴 `OpenHashTab`）<br>• **可视化 Hosts 备份编辑器**（增删改前自动备份快照、防破坏关键域名提醒） |
| **WR：发行与信任基建** | 规则包正式公钥 + 更新检查 + 全链路验收 | • 离线正式规则包 ECDSA P-256 公钥替换指引与端到端验签测试<br>• 手动版本更新检查（默认关闭，仅查 GitHub Release 并展示 SHA-256，不静默下载执行）<br>• 多波次统一交叉 Review（Codex + Pi DeepSeek + Pi Kimi）、四语 `.resx` 全量对齐、双架构 `ui-smoke.ps1`、`VM 720` 全链路实机复验（含 `NetworkRepairManager` 代理冲突保护回归）、8 包发布矩阵与发布核查清单 |

---

## 明确不做的高危/反模式项

- 自研杀毒内核驱动与实时行为拦截（需签名内核驱动与微软 MVI 资质）。
- 一键强力释放内存（清空工作集反而导致后续卡顿）。
- 捆绑 `WinRing0` 等已知漏洞驱动（CVE-2020-14979）。
- 全盘注册表垃圾一键清理、Cookie 清理、从非官方站点下载散装 DLL。
- 企业/军工级 WDAC/Intune 全盘应用白名单锁定（避免误锁个人电脑常用软件）。
