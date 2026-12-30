# WindowPilot

WindowPilot 是一款 Windows 窗口管理工具。窗口打开时，它会按进程名、窗口类名和可选的标题条件应用尺寸规则或自动居中。之后你可以自由移动和调整窗口。

## 开始使用

1. 在 Windows x64 上安装 WindowPilot。程序需要 .NET 10 和 Windows App Runtime，安装包不包含运行库。程序以管理员权限运行，授权账户需与当前登录账户一致。
2. 在「自动居中」中设置显示器、黑白名单和小窗口过滤条件。在「窗口尺寸规则」中选择已打开的窗口，指定宽高或最大化。
3. 关闭设置窗口后，程序会常驻托盘。左键单击托盘图标重新打开设置，右键单击可退出。

默认按 Alt + 反引号居中当前窗口，按 Alt + 主键盘数字 1 打开快捷尺寸面板。两个组合键均可修改。

## 配置与备份

本地设置保存在 `%LOCALAPPDATA%\WindowPilot\settings.json`。在「备份与同步」中可手动导出文件或通过 WebDAV 备份。密码保存在 Windows 凭据管理器中。

本地配置按字段读取，缺失项使用默认值。降级后保存可能丢失旧程序不认识的字段。只接受带 `"windowPilotBackup": 1` 标识的备份，旧测试版备份无法导入。升级后请重新导出备份。

**卸载前请先备份。** 同账户正常卸载会删除本地设置、WebDAV 凭据和全局自启任务，保留手动导出的文件和云端备份。

## 构建与打包

在 Windows x64 上安装 .NET 10 SDK，在仓库根目录运行 `dotnet build WindowPilot.slnx -c Debug -m:1`。首次构建会还原 NuGet 依赖。

打包还需 PowerShell 7 和 Inno Setup 7（含简体中文语言文件）。将 Inno Setup 装在默认路径，或将 ISCC.exe 加入 PATH，然后执行：

```powershell
pwsh -NoProfile -File .\build.ps1
```

脚本清空 `artifacts/publish` 后发布 Release，生成安装包到 `artifacts/installer`，并输出版本、大小和 SHA256。临时验证文件放在 `artifacts/temp`。

[需求规格](docs/需求规格说明书.md) · [技术设计](docs/技术设计文档.md) · [开发进度](docs/开发任务清单.md)
