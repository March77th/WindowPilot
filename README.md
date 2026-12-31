<p align="center">
  <img src="docs/images/logo.png" width="96" alt="WindowPilot">
</p>

<h1 align="center">WindowPilot</h1>

<p align="center">一款轻量、现代的 Windows 窗口管理工具</p>

<p align="center">
  <!-- 首版发布后启用
  <a href="https://github.com/March77th/WindowPilot/releases/latest"><img src="https://img.shields.io/github/v/release/March77th/WindowPilot" alt="最新版本"></a>
  <a href="https://github.com/March77th/WindowPilot/releases"><img src="https://img.shields.io/github/downloads/March77th/WindowPilot/total" alt="下载量"></a>
  -->
  <img src="https://img.shields.io/badge/Windows-x64-0078D4" alt="Windows x64">
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-GPL--3.0-39834A" alt="GPL-3.0"></a>
</p>

<p align="center">
  <a href="https://github.com/March77th/WindowPilot/releases">下载与更新</a> ·
  <a href="https://github.com/March77th/WindowPilot/issues/new?title=%5BBug%5D%20">反馈问题</a> ·
  <a href="https://github.com/March77th/WindowPilot/issues/new?title=%5B功能建议%5D%20">功能建议</a>
</p>

![窗口规则](docs/images/rules.png)

<details>
<summary>查看更多截图</summary>

![自动居中](docs/images/centering.png)

<p align="center">
  <img src="docs/images/quick-panel.png" width="375" alt="快捷面板">
</p>

</details>

## 功能特性

让常用应用在打开时就以合适的尺寸出现在指定位置。之后你仍然可以自由移动窗口、调整大小，WindowPilot 不会反复把窗口移回去。

- **窗口规则** — 为不同应用设置宽高或最大化，也可以按窗口类名和标题区分同一应用的不同窗口。
- **自动居中** — 通过黑白名单选择要处理的应用，还可以过滤小窗口。
- **多显示器支持** — 指定自动居中的目标显示器，或用快捷键在当前屏幕居中。
- **快捷面板** — 保存常用尺寸，随时为当前窗口切换宽高。
- **全局快捷键** — 自定义居中和呼出面板的组合键，修改后立即生效。
- **备份与同步** — 将设置导出为本地文件，或手动通过 WebDAV 在多台电脑之间迁移配置。

## 下载安装

WindowPilot 适用于 **Windows x64**。安装包不包含以下运行库，已安装对应版本的用户可以跳过这一步。

| 运行库 | 微软官方下载 |
| --- | --- |
| .NET Runtime 10 | [选择 Windows x64 安装程序](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0) |
| Windows App Runtime 2.7 | [选择 2.7 系列的 x64 安装程序](https://learn.microsoft.com/zh-cn/windows/apps/windows-app-sdk/downloads) |

前往 [GitHub Releases](https://github.com/March77th/WindowPilot/releases)，在最新版本的 **Assets** 中下载并运行 `WindowPilot-<版本号>-win-x64-Setup.exe`。

WindowPilot 需要管理员权限。出现系统授权提示时，请使用当前登录的 Windows 账户授权。

## 快速上手

1. 打开想要调整的应用，在 WindowPilot 的「窗口规则」中选择对应窗口，设置宽高或最大化。
2. 如果还希望窗口自动居中，在「自动居中」中选择目标显示器并设置名单。重新打开目标窗口即可查看效果。
3. 关闭设置后，WindowPilot 会常驻系统托盘。左键单击托盘图标重新打开设置，右键单击可退出程序。

想临时调整当前窗口时，可以使用以下快捷键。两项都可以在「快捷键」中修改。

| 默认快捷键 | 功能 |
| --- | --- |
| <kbd>Alt</kbd> + <kbd>&#96;</kbd> | 在当前显示器居中活动窗口 |
| <kbd>Alt</kbd> + <kbd>1</kbd>（主键盘） | 打开快捷面板 |

## 配置与备份

设置保存在 `%LOCALAPPDATA%\WindowPilot\settings.json`，WebDAV 密码保存在 Windows 凭据管理器中。换机或重装前，可在「备份与同步」中导出配置或上传到 WebDAV。

**卸载前请先备份。** 使用同一账户正常卸载会删除本地设置、WebDAV 凭据和全局自启任务。手动导出的文件和云端备份会保留。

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

WindowPilot 采用 [GNU General Public License v3.0](LICENSE) 许可证。
