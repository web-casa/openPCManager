# WinGet 清单模板（`WebCasa.openPCManager`）

此目录保存正式发版时用于提交到 `microsoft/winget-pkgs` 的清单模板（Schema `1.9.0`）。**当前仅作模板保存在仓库中，尚未对外提交。**

## 发版时填写步骤

1. 运行 `tools/publish.ps1 -AppVersion 0.4.0 -IncludeInstallerStage -IncludeFrameworkDependent -PackageRelease` 生成安装包与 `artifacts/release/SHA256SUMS.txt`。
2. 用 `SHA256SUMS.txt` 中的真实 SHA-256（大写 64 位十六进制）替换 [WebCasa.openPCManager.installer.yaml](WebCasa.openPCManager.installer.yaml) 里的两个占位符：
   - `REPLACE_WITH_SHA256_WIN_X64_SETUP` ← `openPCManager-0.4.0-win-x64-setup.exe`
   - `REPLACE_WITH_SHA256_WIN_ARM64_SETUP` ← `openPCManager-0.4.0-win-arm64-setup.exe`
3. 确认 GitHub Release 标签 `v0.4.0` 已上传对应安装包后，在本地执行校验：

```powershell
winget validate --manifest packaging\winget
```

4. 如启用代码签名，请同时确认安装包发布者与清单元数据一致。
