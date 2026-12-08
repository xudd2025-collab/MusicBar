# 参与开发

欢迎提交问题和 Pull Request。请附 Windows 和播放器版本，以及暂停、拖动、切歌时的表现。截图请先遮盖账号和个人信息。

## 本地构建

Windows 10 / 11，.NET Framework 4.8：

```powershell
.\build.ps1 -Check
.\checks\Run-OverlayChecks.ps1 -RenderOnly
.\installer\Build-Installer.ps1
```

首次构建会校验并从微软官方 NuGet 源还原固定版本的 WebView2 SDK；已有 SDK 校验通过后直接复用。安装包构建另需官方 Inno Setup 6 或 7。

生产程序编入 `build.ps1` 明确列出的 C# 文件，开发检查输出至 `checks/.build/`，仅编入各检查必需的组件。`-Check` 当前验证设置、缓存和网易云接入；独立 QQ 匹配、时间轴和更新检查因安全软件事件暂停生成和执行，构建会明确提示。源码保留用于审查，不能改名重建或添加杀毒排除来绕过检测。状态见 `SECURITY.md`，不能把当前 `-Check` 结果当作这三项检查通过。

修改接入时验证暂停、恢复、拖动、倍速和切歌；匹配保留版本、歌手、专辑和时长校验。翻译逐句对应，长句原文和译文分别滚动，每句只滚动一次，字形与阴影留在任务栏边界内。

提交前检查差异，避免提交缓存、凭据、本机截图和日志。请勿把禁用安全软件或添加排除项作为解决方案。

更新同一版本的发布说明时，保留已有条目的相对顺序，分别在「新增功能」和「Bug 修复」各自末尾追加条目。

## 构建与打包细节

使用 Windows 自带 .NET Framework C# 编译器和 WinRT 元数据。首次构建会从微软官方 NuGet 源还原固定版本的 WebView2 SDK `1.0.2903.40`，需要联网，无需另装 NuGet 工具：

```powershell
.\build.ps1 -Check
.\checks\Run-OverlayChecks.ps1 -RenderOnly
```

还原脚本 `Restore-WebView2.ps1` 核对包的 SHA256（`EF128016DD1E51C59178C827ED5B8AA3322C57AFA8675D930F8109505542AD74`），仅提取构建所需的两个托管 DLL、三种架构的加载器及许可文件，并逐个核对文件哈希；校验失败即停止。已有 SDK 文件校验通过后直接复用，不替换文件，也无需联网。SDK 保存在忽略提交的 `.tools/webview2/`，它不包含 Edge WebView2 浏览器运行时。

正式程序为 `release/MusicBar.exe`，须同时保留生成的配置文件、WebView2 DLL、`runtimes/` 和 `third-party/` 文件。生产源码使用明确清单，开发检查输出至 `checks/.build/`，检查入口不编入正式应用。被安全软件拦截的独立检查继续暂停，详情见 `SECURITY.md`；`-Check` 会明确提示这一限制。

安装包需要官方 Inno Setup 6 或 7（含简体中文语言文件）：

```powershell
.\installer\Build-Installer.ps1 -CompilerPath 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
```

输出 `dist/` 的安装向导、干净便携 ZIP、更新清单与 `SHA256SUMS.txt`。打包脚本只复制明确列出的运行文件，不复制 `data/`。

维护者更新版本后推送 `v版本号` 标签，GitHub Actions 会构建、检查、发布资产并同步备用分支和更新清单。手动发布后也可运行 `installer/Publish-Update.ps1 -Repository owner/MusicBar` 同步备用线路。脚本需要对该公开仓库有写权限的 GitHub CLI 登录。

正式发布的身份配置与时间戳要求见 [签名发布](installer/SIGNING.md)。
