<p align="center">
  <img src="docs/images/logo.png" width="96" alt="WindowPilot">
</p>

<h1 align="center">WindowPilot</h1>

<p align="center">让新窗口自动居中，为常用应用设置打开时的尺寸</p>

<p align="center">
  <!-- 首版发布后启用
  <a href="https://github.com/March77th/WindowPilot/releases/latest"><img src="https://img.shields.io/github/v/release/March77th/WindowPilot" alt="最新版本"></a>
  <a href="https://github.com/March77th/WindowPilot/releases"><img src="https://img.shields.io/github/downloads/March77th/WindowPilot/total" alt="下载量"></a>
  -->
  <img src="https://img.shields.io/badge/Windows-x64-0078D4" alt="Windows x64">
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-GPL--3.0-39834A" alt="GPL-3.0"></a>
</p>

## 功能特性

WindowPilot 是一款 Windows 窗口管理工具。默认情况下，新打开的普通窗口会在所在屏幕的工作区居中，避开任务栏。之后你可以自由移动窗口、调整大小。

- **自动居中** — 用黑名单排除指定窗口，或切换到白名单，只居中选中的窗口。黑名单模式下还可以按面积过滤小窗口。
- **多显示器支持** — 自动居中时，可选择窗口所在屏幕、主屏幕、鼠标所在屏幕或指定显示器。
- **窗口规则** — 为不同应用指定窗口尺寸或设置最大化，也可以按标题区分同一应用的不同窗口。
- **快捷面板** — 一键套用常用尺寸，或输入宽高并保存为窗口规则。也可以直接将当前窗口加入黑名单或白名单。
- **全局快捷键** — 随时居中当前窗口或打开快捷面板，两组快捷键均可自定义。
- **备份与同步** — 将配置导出到本地文件，或通过 WebDAV 手动备份和恢复。

<details>
<summary>查看截图</summary>

![自动居中](docs/images/centering.png)

![窗口规则](docs/images/rules.png)

<p align="center">
  <img src="docs/images/quick-panel.png" width="375" alt="快捷面板">
</p>

</details>

## 下载与安装

前往 [GitHub Releases](https://github.com/March77th/WindowPilot/releases)，在最新版本的 **Assets** 中下载并运行 `WindowPilot-<版本号>-win-x64-Setup.exe`。

WindowPilot 适用于 **Windows x64**，运行需要 .NET 10 和 Windows App Runtime 2.7。安装包不包含运行库，缺少时程序会在启动时提示。

程序需要管理员权限，请使用当前登录的 Windows 账户授权。

## 快速上手

1. **试试自动居中。** 启动 WindowPilot 后，新开一个普通窗口。默认会跳过黑名单中的窗口，以及面积小于整屏 10% 的窗口。
2. **选择居中范围。** 在「自动居中」中选择目标显示器。若只想让少数应用居中，切换到白名单并点击「添加窗口」。
3. **设置打开时的尺寸。** 在「窗口规则」中点击「添加规则」，选择已打开的窗口，设置宽高或最大化。下次新建匹配的窗口时，规则就会生效。

关闭设置后，WindowPilot 会常驻系统托盘。左键单击托盘图标可重新打开设置，右键单击可退出程序。

| 默认快捷键 | 功能 |
| --- | --- |
| <kbd>Alt</kbd> + <kbd>&#96;</kbd> | 在窗口所在的显示器上居中当前窗口 |
| <kbd>Alt</kbd> + <kbd>1</kbd>（主键盘） | 打开快捷面板 |

## 配置与备份

设置保存在 `%LOCALAPPDATA%\WindowPilot\settings.json`，WebDAV 密码保存在 Windows 凭据管理器中。换机或重装前，可在「备份与同步」中导出配置或上传到 WebDAV。

**卸载前请先备份。** 请将备份另存到其他位置，避免覆盖 `settings.json`。使用同一账户正常卸载会删除本地设置、WebDAV 凭据和全局自启任务，另存的备份和云端备份会保留。

## 构建与开发

<details>
<summary>查看本地构建和打包步骤</summary>

在 Windows x64 上安装 .NET 10 SDK，进入仓库根目录执行以下命令。首次构建会自动还原 NuGet 依赖。

```powershell
dotnet build WindowPilot.slnx -c Debug -m:1
```

制作安装包还需 PowerShell 7 和 Inno Setup 7（含简体中文语言文件）。将 Inno Setup 安装到默认路径，或将 `ISCC.exe` 所在目录加入 PATH，然后执行以下命令。

```powershell
pwsh -NoProfile -File .\build.ps1
```

脚本会清空 `artifacts/publish` 后发布 Release 构建，将安装包输出到 `artifacts/installer`，并显示版本、大小和 SHA256。

</details>

[需求规格](docs/需求规格说明书.md) · [技术设计](docs/技术设计文档.md) · [开发进度](docs/开发任务清单.md)

## 开源许可证

WindowPilot 采用 [GNU 通用公共许可证第 3 版（GPL-3.0）](LICENSE)。
