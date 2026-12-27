# openPCManager 只读 MCP 服务（`pcctl mcp`）

`pcctl mcp` 基于官方 C# SDK [`ModelContextProtocol.Core`](https://github.com/modelcontextprotocol/csharp-sdk)（Apache-2.0），通过本地 **stdio** 传输为 AI 客户端（如 Claude Desktop、VS Code、Cursor）提供只读诊断与清理建议计划生成能力。

## 安全边界

- **纯只读、零监听端口**：仅支持标准输入/输出（`stdio`），传任何额外参数（如 `--port`、`--approve`）均以退出码 `2` 拒绝。
- **零修改 / 零删除 / 零提权 / 零审批**：服务层不引用 `ApprovalGate`、`IFileCleaner`、`IRecycleBinMover`、`IStartupWriter`、`IUninstallLauncher` 或 `IHelperTransport`。所有清理计划必须保存为 JSON 文件，由用户在 openPCManager 桌面窗口中复核并一次性审批。
- **默认脱敏**：
  - 所有文本字段与错误消息自动将当前用户名替换为 `<user>`，IO 错误仅返回异常类型名。
  - `inspect_clean_candidate` 默认返回 `path: null`；显式传入 `includePaths: true` 时也仅返回已知目录占位符（如 `%LocalAppData%`）并替换用户名。
  - `list_startup_items` 不输出命令行、注册表路径或计划任务路径。
  - `list_installed_apps` 不输出安装目录、卸载命令、静默卸载命令、帮助链接或图标路径。
- **协议元数据**：全部 8 个工具均标记 `readOnlyHint: true`、`destructiveHint: false`、`openWorldHint: false`。

## 客户端配置示例

在支持 stdio MCP 的客户端配置中加入以下条目（将路径替换为实际 `pcctl.exe` 位置）：

```json
{
  "mcpServers": {
    "openpcmanager": {
      "command": "C:\\Program Files\\openPCManager\\pcctl.exe",
      "args": ["mcp"]
    }
  }
}
```

## 可用工具（共 8 个）

| 工具名 | 说明 | 主要参数 |
|---|---|---|
| `get_system_health` | 读取安全检查项与 CPU/内存/磁盘/网络占用 | 无 |
| `list_clean_rules` | 列出当前启用的内置清理规则与目录占位符 | 无 |
| `list_recent_scans` | 按时间倒序查询当前用户的有效扫描快照 | `limit`（1–50，默认 10） |
| `run_clean_scan` | 执行一次只读清理扫描并保存本地快照 | 无 |
| `inspect_clean_candidate` | 查看某次扫描中单个候选项的文件列表 | `scanId`、`candidateId`、`includePaths`（默认 `false`）、`limit`（0–500） |
| `propose_clean_plan` | 基于本地快照生成符合 `pcctl.schema.json` 的清理建议 JSON | `scanId`、`freeGb`、`includeCandidateIds`、`offline` |
| `list_startup_items` | 列出启动项状态（不含命令行/路径） | `scope`（`all` / `currentUser` / `machine`）、`limit`（1–500） |
| `list_installed_apps` | 列出已安装软件（不含安装路径/卸载命令） | `query`、`limit`（1–500） |

## 建议计划使用流程

1. AI 调用 `run_clean_scan`（或 `list_recent_scans`）获取 `scanId` 与候选项 ID。
2. 需要核对时调用 `inspect_clean_candidate`（默认不暴露路径）。
3. 调用 `propose_clean_plan` 生成计划 JSON。
4. 用户将 JSON 保存到 `.plan.json` 文件，在 openPCManager 桌面端的“方案对比”页打开，由程序对照本机快照重新校验并交由用户确认。
