# 规则包生产密钥生成、保管与轮换指南

本文档面向维护者，说明如何使用仓库内置的离线签名工具 [`tools/rulepack-sign.cs`](../tools/rulepack-sign.cs)（及包装脚本 [`tools/rulepack-sign.ps1`](../tools/rulepack-sign.ps1)）为 **ECDSA-P256-SHA256** 签名规则包管理生产密钥。

> **安全底线**：私钥**永远不得**提交到 Git 仓库、CI 环境变量、构建日志、发布包或共享网盘。`tools/rulepack-sign.cs` 与客户端 `RulePackVerifier` 均遵循 fail-closed 设计。

## 1. 离线生成生产 ECDSA P-256 密钥对

在可信的离线管理机（建议 BitLocker 加密卷）上执行。`keygen` 会自动拒绝将私钥写入仓库目录、拒绝覆盖已有文件，并在 Windows 上移除继承权限、仅保留当前用户 / `LOCAL SYSTEM` / `Administrators` 的完全控制权限。

```powershell
# 示例：将私钥保存到仓库外的加密目录，仅将公钥导出到临时位置用于复制
$keyDir  = "D:\SecureKeys\openPCManager-rules"   # 必须在仓库外
$privPem = "$keyDir\prod-v2-private.pem"
$pubPem  = "$keyDir\prod-v2-public.pem"

# 方式 A：通过 PowerShell 包装脚本
.\tools\rulepack-sign.ps1 -Action KeyGen -PrivateKey $privPem -PublicKey $pubPem

# 方式 B：直接调用 .NET 11 文件级应用
dotnet run tools/rulepack-sign.cs -- keygen $privPem $pubPem (Get-Location).Path
```

输出中**不会**打印私钥内容。生成后请立即核对并强化 ACL，并做离线备份（如加密 U 盘 + 保险柜）：

```powershell
# 核对私钥文件 ACL（确认无 Everyone / Users / Authenticated Users 权限）
icacls $privPem

# 如需进一步收紧为仅当前用户完全控制（可选）
icacls $privPem /inheritance:r /grant:r "$($env:USERDOMAIN)\$($env:USERNAME):F"
```

## 2. 将生产公钥写入 `RulePackPolicy`

在 `src/OpenPCManager.Core/Scan/RulePackModels.cs` 中，仓库只保存 **SPKI 公钥 PEM**。

当前关键字段：

- `RulePackPolicy.DefaultKeyId`：当前默认签名密钥 ID（例如 `openpcmanager-rules-v1`）。
- `RulePackPolicy.DefaultPublicKeyPem`：对应默认公钥的 SPKI PEM。
- `RulePackPolicy.DefaultTrustedKeys`：客户端信任的 `{ keyId -> publicKeyPem }` 字典。
- `RulePackPolicy.BuiltInRevision`：当前内置规则修订号（当前为 `6`，签名规则包的 `revision` 必须严格大于该值）。

首次切换生产公钥时，将 `$pubPem` 的内容原样填入 `DefaultPublicKeyPem`，并确保 `DefaultKeyId` 与签包时使用的 `keyId` 一致：

```csharp
public const string DefaultKeyId = "openpcmanager-rules-v1";
public const string DefaultPublicKeyPem = """
    -----BEGIN PUBLIC KEY-----
    <替换为生产公钥 SPKI PEM 内容>
    -----END PUBLIC KEY-----
    """;
```

确认无误后再提交公钥变更（**再次检查 `git status` / `git diff` 绝不含 `BEGIN PRIVATE KEY`**）。

## 3. 兼容旧客户端的密钥轮换流程

为避免轮换期间老版本客户端验签失败（`UntrustedKey`），请按三阶段推进：

1. **并行信任期（推荐 1–2 个版本周期）**
   - 保留旧 `keyId` 与旧公钥在 `DefaultTrustedKeys` 中，同时新增新 `keyId` 与新公钥：
     ```csharp
     public static IReadOnlyDictionary<string, string> DefaultTrustedKeys { get; } =
         new Dictionary<string, string>(StringComparer.Ordinal)
         {
             ["openpcmanager-rules-v1"] = OldPublicKeyPem,
             ["openpcmanager-rules-v2"] = NewPublicKeyPem,
         };
     ```
   - 在仍有大量旧客户端未升级时，继续使用旧私钥签发新 `revision`（或按需发布双通道包）。
2. **切换签名密钥**
   - 确认目标用户群体已升级到信任 `v2` 的客户端版本后，改用 `prod-v2-private.pem` 与 `keyId = openpcmanager-rules-v2` 签发后续规则包，并将 `DefaultKeyId` 更新为 `openpcmanager-rules-v2`。
3. **吊销与移除旧公钥**
   - 当旧密钥达到生命周期终点或疑似泄露时，在新版本客户端中从 `DefaultTrustedKeys` 移除 `openpcmanager-rules-v1`，并安全销毁或离线封存旧私钥（若为泄露场景，应立即发版移除并提升 `revision` 重新签发）。

## 4. 离线签发与端到端验证

签名规则包时，载荷采用域分离前缀 `openPCManager-rule-pack-v1\n` 与 64 字节 IEEE P1363 签名格式，客户端会拒绝过期、未来签发（> 5 分钟）、修订号回滚、含敏感目录或违反严格 Winapp2 白名单的整包内容。

```powershell
$rev     = 7                       # 必须 > RulePackPolicy.BuiltInRevision (当前为 6)
$ver     = "7.0"
$keyId   = "openpcmanager-rules-v2"
$choices = ".\path\to\choices.json"
$ini     = ".\path\to\pack.ini"
$outPack = ".\out\rule-pack.opcm-rules.json"

# 1. 离线签名（默认有效期 90 天；可选指定 -MinAppVersion）
.\tools\rulepack-sign.ps1 `
    -Action Sign `
    -PrivateKey $privPem `
    -KeyId $keyId `
    -Revision $rev `
    -RulesVersion $ver `
    -ChoicesJson $choices `
    -IniPath $ini `
    -OutPack $outPack `
    -ValidDays 90 `
    -MinAppVersion "0.7.0"

# 2. 使用工具校验签名与有效期
.\tools\rulepack-sign.ps1 -Action Verify -PackPath $outPack -PublicKey $pubPem

# 3. 计算规则包 SHA-256（用于发布记录/核对）
Get-FileHash -Algorithm SHA256 $outPack
```

发布前请额外运行客户端单元测试，确保规则包验证与更新检查链路通过（全部测试使用内存临时密钥与离线 mock，不触碰生产私钥或外网）：

```powershell
dotnet build -c Release --no-restore
dotnet test -c Release --no-build --filter "FullyQualifiedName~Wave3TrustReleaseTests"
```

## 5. 发布前自查清单

- [ ] 私钥位于仓库外的加密介质中，且 ACL 仅授权必要账户。
- [ ] `git status` / `git diff` 不包含任何 `.pem` 私钥文件或 `BEGIN PRIVATE KEY` 内容。
- [ ] `revision` 严格高于 `RulePackPolicy.BuiltInRevision` 与上一个已发布规则包。
- [ ] `tools/rulepack-sign.ps1 -Action Verify` 输出 `VALID` 且过期时间符合预期。
- [ ] 密钥轮换已按“并行信任 → 切换签发 → 移除旧钥”执行，未误伤旧客户端。
