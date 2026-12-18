# 归序 · Guixu

把 Windows 桌面图标分区、排好，再按需切换布局。归序只调整图标位置，不移动、重命名、修改或删除桌面文件。

**[下载 Windows x64 版](https://github.com/rryx159/Guixu/releases/latest/download/Guixu-v1.0.0-win-x64.zip)**　·　[使用说明](使用说明.txt)　·　[版本记录](https://github.com/rryx159/Guixu/releases)　·　[反馈问题](https://github.com/rryx159/Guixu/issues)

> **源码公开，个人非商业使用免费。** 源码和发行版均采用 [PolyForm Noncommercial 1.0.0](LICENSE)。禁止商业使用。机构使用范围及分发条款请参阅许可证和 [NOTICE.txt](NOTICE.txt)。

## 90 秒看懂归序

https://github.com/user-attachments/assets/2dfbebf9-3be7-4cc9-bc41-d27b8e562ccb

[下载原片（1080p · 60 帧/秒 · 约 83 MB）](https://github.com/rryx159/Guixu/releases/download/v1.0.0/Guixu-v1.0.0-1080p60.mp4)

<details>
<summary>查看归序主界面截图</summary>

![归序主界面，左侧为分区画布，右侧为文件类型和后缀设置](docs/settings.png)

</details>

## 第一次使用

1. 下载并解压 ZIP，双击 **归序.exe**。需要 Windows x64 和 [.NET 10 桌面运行时 x64](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)。
2. 打开 **布局存档**，把当前桌面保存为“初始布局”。在 **固定图标** 中勾选希望留在原位的图标。
3. 选择 **按类型整理** 或 **按颜色整理**。点击 **仅预演** 核对清单，或用 **动画预演** 在桌面上查看移动过程。
4. 保存设置，点击 **一键整理**。如果 Windows 已开启自动排列图标，请先在桌面右键的“查看”菜单中关闭。

## 整理方式

| 功能 | 使用方式 |
| --- | --- |
| 按类型整理 | 拖出分区或选择左右、上下、四宫格预设。支持按真实后缀分类、文件夹与公共桌面快捷方式。 |
| 自动规划 | 按各类图标的数量分配空间，预览容量后再采用。可保留现有分组或铺满工作区。 |
| 按颜色整理 | 在各区已有位置上从蓝色开始连续排列。同色先按文件类型，再按名称。可以手动修正颜色。 |
| 固定图标 | 搜索并勾选图标。整理、补位、存档恢复与撤销都避开固定项。系统图标自动受保护。 |
| 布局存档 | 保存多套命名布局，恢复前查看位置预览。新增图标保留原位，消失的图标跳过。 |
| 撤销 | 保留最近五次有实际移动的操作。恢复存档本身也可撤销，程序意外退出后可继续恢复。 |

**只想移动勾选的类型？** 关闭“自动补齐左侧空位”和“把分区内不属于它的图标移出去”，并确认没有启用收纳未分配类型的“其他”区。

<details>
<summary>查看自动规划、固定图标和布局存档</summary>

![按图标数量规划分区](docs/auto.png)
![搜索并固定图标](docs/pins.png)
![命名布局和恢复预览](docs/layouts.png)

以上界面由模拟桌面生成。
</details>

## 桌面右键与本地数据

- 在归序顶部的 **右键菜单** 中添加“整理”。Windows 11 可以在桌面右键的“显示更多选项”中找到。点击后直接执行已保存的规则，完成后给出简短提示。
- 菜单只写入当前用户的 `HKCU\Software\Classes\DesktopBackground\shell\DesktopOrganizer.Arrange`。更换程序目录后可以更新菜单，移除软件前请先移除菜单。关闭窗口后无需后台常驻。
- 设置、固定名单、颜色修正、存档和撤销记录保存在 `%LocalAppData%\DesktopOrganizer`，无需联网。存档只记录图标身份和位置，不备份文件内容。
- V1.0 只整理主屏。显示器、分辨率、缩放或网格设置变化后，恢复可能暂停。改回原设置即可重试。改名或替换的文件可能需要重新固定。

## 从源代码构建

在 Windows x64 上安装 .NET 10 SDK 和 PowerShell 7，在仓库根目录运行以下命令。项目使用 C#、WPF 和 Windows Shell 的 IFolderView2 接口。

```powershell
dotnet build .\DesktopOrganizer.slnx -c Release -m:1
.\tests\DesktopOrganizer.Tests\bin\Release\net10.0\DesktopOrganizer.Tests.exe
.\tests\DesktopOrganizer.Live\bin\Release\net10.0-windows\DesktopOrganizer.Live.exe --window-check
.\tests\DesktopOrganizer.Live\bin\Release\net10.0-windows\DesktopOrganizer.Live.exe --quick-check
pwsh -File .\tools\Publish.ps1
```

以上三项测试使用模拟数据，不会移动真实桌面图标。打包脚本在仓库根目录生成单文件程序目录与 ZIP，不会注册右键菜单。若要反馈问题，请提供系统版本、缩放比例和复现步骤，避免公开个人文件名、桌面截图或本地备份。
