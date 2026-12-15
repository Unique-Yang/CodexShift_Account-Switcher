# CodexShift

**直接在 Codex 里切换账号和工作空间。** 打开左下角头像菜单，点击「退出登录」旁的 **「切换账号」**，无需回到桌面找快捷方式，也不用先退出登录。

[![下载 CodexShift 最新安装包 · Windows x64 · MSI](docs/download.svg)](https://github.com/Unique-Yang/CodexShift_Account-Switcher/releases/latest/download/CodexShift-x64.msi)

**Windows 10/11 x64** · 双击 MSI 安装，打开「CodexShift」，点击顶栏的 **「开启菜单入口」**。需要 Microsoft Store 版 Codex，无需另装 Node.js 或 npm。

[安装与更新说明](installer/README.md) · [发布说明与单文件版](https://github.com/Unique-Yang/CodexShift_Account-Switcher/releases/latest)

<p align="center">
  <img src="docs/codex-menu.png" width="480" alt="Codex 头像菜单示意图，退出登录右侧有深色的切换账号按钮">
  <br>
  <sub>点击「切换账号」打开 CodexShift，选定目标后才会切换。</sub>
</p>

在选择器里展开账号，查看各空间的剩余额度和重置时间，再点击目标行的 **「切换空间」** 或 **「切换账号」**。关闭选择器后，菜单入口仍然可用。安装时勾选「开机启动」后，下次登录 Windows 会自动启用菜单入口。

> [!WARNING]
> **选择目标前请保存工作。** 点击目标行后，切换器会先停止本轮后台额度查询，核对账号并重启 Codex，必要时会结束后台桌面进程，正在运行的任务可能中断。仅查看或刷新额度不会重启 Codex。

CodexShift 是独立的 Windows 社区工具，与 OpenAI 无隶属关系。菜单按钮由切换器提供，不修改 Codex 安装文件。

<p align="center">
  <img src="docs/workspaces.png" width="390" alt="CodexShift v1.0.0 按账号分组的工作空间列表，显示当前工作空间、剩余额度和重置时间">
  <br>
  <sub>CodexShift v1.0.0 · 预览使用虚构账号和模拟额度。</sub>
</p>

## 快速开始

两个版本均需要 Windows x64、.NET Framework 4.8 和 Microsoft Store 版 Codex，使用当前 Windows 用户的默认 `%USERPROFILE%\.codex` 目录。

### MSI 安装版（推荐）

1. 首次使用请先安装 Microsoft Store 版 Codex。已有旧版切换器时，先关闭菜单入口并退出切换器。
2. [下载最新安装包](https://github.com/Unique-Yang/CodexShift_Account-Switcher/releases/latest/download/CodexShift-x64.msi)，双击后可以选择安装目录、桌面快捷方式、开机启动和安装后立即运行。安装版内含第三方账号管理工具 [codex-auth](https://github.com/loongphy/codex-auth)，使用商店版 Codex 自带的 CLI。
3. 从桌面或开始菜单打开「CodexShift」。如果列表为空，点击「添加账号」并完成浏览器登录。

安装程序会优先使用已有的安装目录，并保留本机账号、工作空间备注和独立授权。详见[构建、安装和卸载说明](installer/README.md)。

### 单文件 EXE 版

使用 [Switcher.exe](https://github.com/Unique-Yang/CodexShift_Account-Switcher/releases/latest/download/Switcher.exe) 时需要 Windows PowerShell 5.1 和带 npm 的 Node.js。

#### 1. 安装命令行依赖

[Codex CLI](https://github.com/openai/codex) 提供登录和工作空间会话，[codex-auth](https://github.com/loongphy/codex-auth) 是管理本机登录记录的第三方工具。它会接触登录凭据，请在确认信任后安装。单文件版不包含这两个工具。

在 Windows PowerShell 中运行以下命令。这里列出开发时验证过的 npm 版本，已有兼容版本可跳过安装。

```powershell
npm.cmd install --global @openai/codex@0.177.4 @loongphy/codex-auth@0.4.1
npm.cmd root --global
```

正常情况下，第二条命令应输出当前用户的 `%APPDATA%\npm\node_modules` 路径。程序按这个目录查找两个包的 Windows x64 原生组件。自定义 npm 路径、其他包管理器和 ARM64 安装布局需要调整 [Accounts.cs](src/Accounts.cs)。

#### 2. 运行切换器

**已下载 EXE** 的用户可直接双击 `Switcher.exe`，点击「开启菜单入口」，再打开 Codex 左下角的头像菜单。

**从源码编译** 的用户请先解压源码，在包含 `Build.ps1` 的目录打开 Windows PowerShell。编译使用 .NET Framework 自带的 64 位 C# 编译器，无需 Visual Studio。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Build.ps1
.\Switcher.exe
```

上面的执行策略仅对本次 PowerShell 进程生效。请先检查脚本来源和内容。编译本身不需要登录账号。

#### 3. 可选安装

需要桌面快捷方式时，关闭选择器后执行下方命令。脚本会把程序复制到 `%USERPROFILE%\.codex-tools\desktop\Switcher.exe`，并创建「CodexShift Portable」快捷方式。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install.ps1
```

## 日常使用

| 操作 | 方法和影响 |
| --- | --- |
| 添加账号 | 点击「添加账号」，按浏览器提示登录。添加期间 Codex 会退出，成功后新登录成为当前账号。 |
| 选择工作空间 | 点击邮箱展开或收起分组。「正在使用」标记当前空间。点击铅笔可以修改仅本机可见的备注。 |
| 刷新额度 | 打开窗口、回到前台或按 `F5` 时刷新已保存和已独立授权的空间，包括收起的分组。先显示各空间的上次缓存，再原位更新。 |
| 授权刷新 | 共用登录的空间有时无法单独读取额度。点击该行的「授权刷新」，在浏览器中选择相同邮箱和目标空间。成功后可自动刷新。 |
| 补齐空间 | 「同步全部」仅在有待同步记录时出现，会临时切换当前登录下可访问的空间，并尝试恢复原空间。此操作可能重启 Codex。日常查额度无需同步。 |
| 删除记录 | 点击垃圾桶，确认只删除一个空间或整个账号的本机记录。涉及当前登录时可能重启 Codex。不会注销线上账号或退出团队。 |
| 打开菜单入口 | 点击顶栏「开启菜单入口」，再打开 Codex 头像菜单，在「退出登录」旁点击「切换账号」。这一步仅打开选择器。 |

菜单入口是独立的小窗口，通过 Windows UI 自动化定位菜单项。关闭选择器后，已开启的入口仍会运行。它不修改 Codex 安装文件。MSI 安装版可选择在登录 Windows 时自动启用入口，默认关闭。

切换完成后，窗口底部会显示本次耗时。将鼠标停在标题栏空白处，可查看各阶段的耗时。

如果 Codex 没有返回工作空间切换确认，CodexShift 会重新读取实际登录，核对账号和目标空间。仅凭缓存不会判定切换成功。如果目标空间已经生效，但没有检测到 Codex 窗口，请手动打开 Codex，无需再次切换。

## 本机数据与隐私

只管理本人有权使用的账号。登录、同步与额度查询会通过本机命令行工具访问相关服务。请勿把以下目录、登录快照、命令输出或包含真实账号的截图提交到公开仓库或 Issue。

| 位置 | 内容 |
| --- | --- |
| `%USERPROFILE%\.codex` | Codex 主登录和配置。切换器会把 `auth.json` 的路径交给 codex-auth 导入登录快照。 |
| `%LOCALAPPDATA%\CodexAccountSwitcher\Workspaces` | 空间备注、忽略标记、已核实的空间标识和名称、额度及重置时间缓存。 |
| `%LOCALAPPDATA%\CodexAccountSwitcher\QuotaProfiles` | 各空间的独立 Codex 登录目录，**含完整登录凭据**。 |

如需清除独立授权，请在移除主账号前点击对应空间的「自动刷新」并退出独立登录。删除主账号记录或卸载选择器不会自动清除所有独立登录。

## 常见问题

- **列表为空或提示找不到 codex-auth**　MSI 安装版缺少组件时，请重新运行安装包进行修复。单文件版请检查 `npm.cmd root --global` 的输出，在本机运行 `codex-auth.cmd list --skip-api` 核对记录。尚未登记的账号可通过「添加账号」登录。
- **显示缓存或破折号**　缓存时间表示上一次核实的时间。破折号代表未知，只有 `0%` 表示该周期已用尽。重置时间按本地时区显示。可按 `F5` 重试，必要时重新授权。
- **无法核实工作空间**　工作空间功能依赖 Codex 的实验性 `app-server` 接口。安装版使用商店版自带的 CLI，单文件版还可回退到 npm 版。若版本不兼容，先核对 Codex 中的实际登录，避免连续切换。
- **重启或恢复失败**　请先核对当前账号与空间，再手动启动 Codex。不要同时运行多个切换工具。
- **菜单按钮未出现**　确认菜单入口已开启。若新版菜单布局发生变化，或菜单旁没有足够空间，可直接运行选择器。

## 开发与测试

在仓库根目录打开 Windows PowerShell。以下两条命令分别测试并构建单文件版和 MSI 安装版。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Build.ps1 -Test
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\installer\Build-Setup.ps1 -Test
```

在有交互桌面的 Windows 会话中运行。测试使用模拟账号和测试窗口，覆盖进程退出、切换、删除、空间分组、额度缓存和菜单定位。测试生成的程序、图标和截图已由 [.gitignore](.gitignore) 排除。可选的 `-CheckLocal` 会读取当前机器上的真实登录状态，常规测试无需传入。

| 路径 | 用途 |
| --- | --- |
| [src/](src/) | WPF 界面、账号切换、会话检查与额度缓存 |
| [tests/Checks.cs](tests/Checks.cs) | 模拟后端与回归测试 |
| [tests/Icon.cs](tests/Icon.cs) | 编译时生成应用图标 |
| [Build.ps1](Build.ps1) · [Install.ps1](Install.ps1) | 编译、测试与单文件版快捷方式安装 |
| [installer/](installer/) | MSI 构建脚本、WiX 配置、安装向导文案与说明 |

## 更新与卸载

更新前关闭菜单入口并退出选择器。MSI 安装版请按[安装及更新说明](installer/README.md#安装及更新)操作。

单文件版可使用新源码重新编译，已安装的用户再运行一次安装脚本。卸载时关闭菜单入口和选择器，删除桌面快捷方式及 `%USERPROFILE%\.codex-tools\desktop\Switcher.exe` 即可。保留同目录中的其他工具。账号、缓存及 npm 依赖需单独管理。

## 许可

本项目采用 [MIT 许可证](LICENSE)。外部依赖各自遵循其原有许可。
