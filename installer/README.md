# CodexShift Windows 安装包

双击 MSI，接受许可后，在「安装位置与启动选项」页进行设置。点击「下一步」确认，再点击「安装」。开始菜单始终保留「CodexShift」入口。

| 选项 | 默认值 | 效果 |
| --- | --- | --- |
| 安装文件夹 | `%LOCALAPPDATA%\CodexShift` | 可以直接输入路径，或点击「浏览」选择当前用户可写的专用目录。 |
| 创建桌面快捷方式 | 开启 | 在当前用户桌面创建「CodexShift」。 |
| 开机启动 | 关闭 | 登录 Windows 时按已保存的开关状态在后台启动菜单入口，不弹出切换器窗口，也不自动切换账号。 |
| 安装完成后立即打开账号切换器 | 开启 | 点击安装向导的「完成」时打开主窗口。此项与开机启动相互独立。 |

安装后可在 Windows 的「设置 → 应用 → 启动」中管理已经创建的启动项。首次打开 CodexShift 时菜单入口默认开启。点击顶栏「菜单入口已开」或右键选择「关闭菜单入口」后，重开主窗口或登录 Windows 时都不会再自动开启。点击「开启菜单入口」可恢复。

## 使用条件

- Windows 10 或 11 x64，.NET Framework 4.8 或更高版本。
- 当前 Windows 用户安装了 Microsoft Store 版 Codex（包系列 `OpenAI.Codex_2p2nqsd0c76g0`），并能使用其自带的 CLI。未找到时，切换器会提示打开 Microsoft Store。登录及查询额度需要联网。
- 安装版使用内置的 codex-auth 0.4.1 和商店版 Codex 附带的 CLI，无需另装 Node.js、npm 或全局命令行工具。安装包不含任何账号。账号列表为空时，点击「添加账号」并完成浏览器登录。

## 安装及更新

安装仅对当前用户有效。升级会沿用旧版安装路径，保留原有的账号、空间备注和独立授权。升级前请关闭菜单入口并退出切换器。在新版向导中确认安装位置和选项。修复和卸载会使用实际安装路径，账号记录和额度缓存不会随安装目录移动。安装包附带主程序和 codex-auth 的 MIT 许可证。切换前请保存工作。

如果以前使用单文件版本，请从新的「CodexShift」快捷方式打开，在提示时确认关闭旧版。若旧版正在处理账号，请等待操作完成。旧版 EXE 与旧版快捷方式不会自动移除。卸载时先关闭菜单入口和窗口，再到 Windows「设置 → 应用 → 已安装的应用」卸载「CodexShift」。卸载会保留 Codex 登录、独立授权和额度缓存。

## 从源码构建

在 Windows x64 的项目根目录运行以下命令。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\installer\Build-Setup.ps1 -Test
```

首次构建需要网络、Windows 自带的 tar.exe 和 .NET Framework 编译器。脚本下载并校验固定版本的 WiX 3.14.1 与 codex-auth Windows x64 包。使用 `-Packaged` 编译的主程序只能连同安装包内的 runtime 目录使用。生成文件位于 `dist`，不包含编译工具和测试文件。

发布不同版本时更新 Setup.wxs 中的 Product Id、Version、构建脚本中的文件名及应用文件版本，保留 CodexShift 的 UpgradeCode 和兼容迁移规则。安装包和单文件版为独立构建，请分别测试。

本地构建文件名含版本号。上传 GitHub Release 时将 MSI 附件命名为 `CodexShift-x64.msi`，让首页的下载按钮始终指向最新正式版。
