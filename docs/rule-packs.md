# 签名规则包更新（v0.3 M4）

openPCManager 支持通过 **ECDSA-P256-SHA256** 签名校验的规则包更新清理规则，并在**默认纯离线**的前提下提供“离线导入”与“手动在线检查”。

## 安全机制

1. **先验签、后解析**：`RulePackVerifier` 在反序列化 `RulePackPayload` 或调用 `third_party/FluentCleaner` 的 `Winapp2Parser` 之前，先对域分离消息 `UTF8("openPCManager-rule-pack-v1\n") || payloadBytes` 执行 ECDSA-P256-SHA256 验签（IEEE P1363 固定 64 字节格式）。
2. **零私钥入库**：仓库仅内置 P-256 SPKI 公钥（`RulePackPolicy.DefaultPublicKeyPem`），正式发布规则包时由维护者在离线环境签名，私钥永不进入仓库。
3. **整包 fail-closed 与防回滚**：
   - 信封体积上限 1 MB，载荷上限 768 KB。
   - 拒绝过期、未来签发（超出 5 分钟时钟偏差）、修订号低于内置版本（`BuiltInRevision = 4`）或低于当前已启用修订号的规则包。
   - 严格复用 `Winapp2Rules.TryReadStrict`：任一节含 `RegKey`、`SpecialDetect`、未知键、重复节名或未引用的多余节时，**整包拒绝**。
   - 禁止覆盖 `ScanRules.Default` 核心规则 ID，禁止 `Risk.Protected`，禁止指向文档、桌面、下载、浏览器登录/Cookie、聊天记录、SSH/GPG、`.git` 或 `openPCManager` 自身目录。
4. **每次启动重验与自动回退**：`RulePackStore.LoadActive()` 每次加载本地 `active-pack.opcm-rules.json` 时都会重新验签与严格解析；若文件被篡改、过期或变成重解析点，自动回退到内置规则并在设置页提示原因。
5. **默认纯离线**：`AppSettings.AllowOnlineRuleCheck` 默认 `false`。即使开启，也仅在用户手动点击“立即检查”时通过 HTTPS（禁重定向、禁 Cookie、15 秒超时、流式大小上限）拉取一次。

## 文件格式（`.opcm-rules.json`）

```json
{
  "schemaVersion": 1,
  "algorithm": "ECDSA-P256-SHA256",
  "keyId": "openpcmanager-rules-v1",
  "payloadBase64": "<UTF-8 JSON of RulePackPayload>",
  "signatureBase64": "<64-byte IEEE P1363 ECDSA signature>"
}
```

`RulePackPayload` 字段：

- `schemaVersion`: `1`
- `revision`: 严格递增整数（必须 `> 4`）
- `rulesVersion`: 版本字符串（`[A-Za-z0-9._-]{1,32}`）
- `issuedAtUtc` / `expiresAtUtc`: ISO-8601 UTC 时间
- `minAppVersion`: 可选最低应用版本说明
- `choices`: `RulePackChoice[]`（`entry`、`id`、`risk`（仅 `low`/`review`）、`needsNetwork`、`action`、`minAgeDays`）
- `winapp2Ini`: 仅包含 `choices` 对应节的 Winapp2 INI 文本

## 密钥轮换说明

在未来版本中新增公钥时，可在 `RulePackPolicy.DefaultTrustedKeys` 中保留旧 `keyId` 一段过渡期并加入新 `keyId`；若需吊销旧公钥，发布新版本客户端将其从 `DefaultTrustedKeys` 中移除即可。
