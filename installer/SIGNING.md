# 正式发布与 Windows 签名

## 本地开发包

运行 `powershell -NoProfile -ExecutionPolicy Bypass -File .\installer\Build-Installer.ps1 -LocalSigned`。脚本在当前用户的个人证书存储创建或复用 MusicBar 本地开发证书，使用 SHA-256 签署暂存的主程序、卸载程序和安装包。便携包、安装包、公开证书与校验值在 `dist\local`。首次生成的私钥不可导出。自签名开发证书没有公共信任或 SmartScreen 下载信誉。

双击 `MusicBar-Install-版本号.exe` 即可开始安装。首次使用时，Windows 会弹出证书导入向导，由用户确认是否信任当前账户的 MusicBar 自签名证书。取消会结束安装。用户确认后，启动器验证安装包的 SHA-256 和 Authenticode 签名，再自动打开 MusicBar 安装向导。已信任该证书的电脑会直接进入安装。SmartScreen 仍可能在启动器或安装向导打开前提示。

为自签名版提供软件内升级时，使用 `dist\local\update\MusicBar-Setup-版本号.exe` 上传到 GitHub 发行页和更新镜像。更新清单的文件名和 SHA-256 以这个证书优先启动器为准。启动器会将旧版更新器传入的 `/DIR` 交给安装向导，以便在原目录升级。

沿用同一个发布版本号时，递增 `AssemblyInfo.cs` 中两处四段版本号的最后一段。更新清单的整数 `build` 和 GitHub 上 `MusicBar-Setup-版本号.exe` 的资产标签 `build:数字` 都使用这一段。下载后仍按更新清单中的 SHA-256 校验文件。

直接运行自签名安装包时，向导也提供「签名证书」页面，可打开内置证书或跳过。检测到同一证书已导入根证书存储时和静默安装时会略过此页。

`Build-Installer.ps1` 默认构建未签名的开发包。对外发布请加 `-Signed`：暂存区的 `MusicBar.exe` 先签名并验签，再由 Inno Setup 自身调用同一工具签名卸载程序和外层安装程序。最后验证安装程序，并从最终文件生成 ZIP、更新清单和 SHA-256。打包不改原始编译输出；如需已签名的主程序，请从正式便携包获取。未配置签名、发行者不符或没有时间戳会中止正式发布。

## GitHub Actions（不需要上传私钥）

1. 在 Azure Artifact Signing 完成身份验证、创建 **Public Trust** 证书配置文件。仅为发布身份授予所需配置文件的签名权限。
2. 在 GitHub 建立 `release` 环境，限制允许发布的标签并配置审批。在 Microsoft Entra ID 为该环境的发布身份配置 GitHub OIDC 联合凭据（主题 `repo:OWNER/REPO:environment:release`）。
3. 在此环境设置变量 `AZURE_CLIENT_ID`、`AZURE_TENANT_ID`、`AZURE_SUBSCRIPTION_ID`、`SIGNING_ENDPOINT`（Azure 提供的区域签名服务地址）、`SIGNING_ACCOUNT`、`SIGNING_PROFILE`。`SIGNING_PUBLISHER` 填已审核证书的**完整 Subject**，须与 Windows 的 `(Get-AuthenticodeSignature 文件路径).SignerCertificate.Subject` 输出一致；不是 GitHub 用户名。
4. 修改版本后由维护者推送新的 `vX.Y.Z` 标签。流程使用 Windows SDK x64 SignTool、锁定哈希的签名客户端和 RFC 3161 SHA-256 时间戳。不要覆盖旧标签或把本地未签名包上传到正式发布页。手动同步镜像也会验签。

## 发版顺序

v1.0.29 由维护者批准手动发布未签名版本；签名自动发布流程不会处理该标签。后续自动发布仍须按以下步骤完成签名。

- 先在 `release-prep/*` 分支提交候选源码。「Check release candidate」验证构建、回归检查和打包，不上传安装包，也不需要签名凭据。
- 候选检查通过后，确认 `release` 环境、云端证书配置与受信任的发行者名称，再合并候选源码。确认待发版本尚未使用后，由维护者为已验证的提交推送新标签；不要靠推送正式标签来测试签名配置。
- 正式发布后确认 Release 的两个包与校验值均可下载、更新清单已同步，并将网站首页的「正在准备发布」说明改为新版本简介。

## 已有公开受信任的代码签名证书

在装有 Windows SDK（`signtool.exe` 已加入 PATH）与 Inno Setup 的 Windows 签名机上，将证书通过提供商支持的方式关联到当前用户的 `My` 证书存储，令牌/HSM 保留私钥。设置 `SIGNING_THUMBPRINT` 为该证书的 40 位指纹，`SIGNING_PUBLISHER` 为完整 Subject，然后运行：

```powershell
.\installer\Build-Installer.ps1 -Signed
```

正式发布所需的公共信任由签名服务商提供。签名能验证发布者，但 Windows 仍会评估下载信誉，签名本身不保证新版本没有 SmartScreen 提示。已有 v1.0.27 下载不会因源码更新而改变。
