# 浏览器扩展备份与迁移（Browser Ext Backup）

<p align="center">
  <img src="docs/icon.png" alt="icon" width="96" />
</p>

一个绿色单文件 Windows 小工具：**一键备份 Chrome / Edge 的全部扩展程序 + 扩展设置数据**，拷贝到其他电脑后**一键恢复**，不用再逐个登录、重新配置扩展。

- 🟢 免安装：`浏览器扩展备份.exe` 单文件，Windows 10/11 自带 .NET Framework 4.8，双击即用
- 📦 备份就是普通 `.zip`：可放 U 盘 / 网盘 / 拷到新电脑
- 🌐 支持 **Google Chrome** 与 **Microsoft Edge**（Chromium 内核），自动识别用户数据目录
- 🧩 支持多配置文件；完整迁移 / 仅恢复扩展数据两种模式；恢复前自动保险备份（pre-restore）
- ☁️ **Google Drive 云备份**（v1.1.0）：手动上传备份到自己的 Google Drive（隐藏应用文件夹），新电脑登录同一账号一键下载恢复，可设置云端保留最近 N 份
- 🖥️ 卡片式图形界面 + 命令行模式（`--list` / `--info` / `--backup` / `--restore` / `--drive-*`）

## 下载

前往 [Releases](https://github.com/shaufo/browser-ext-backup/releases/latest) 下载 `browser-ext-backup-v1.1.0.zip`（内含 `浏览器扩展备份.exe` + 使用说明），解压后双击 `浏览器扩展备份.exe` 即可。

也可以克隆源码后运行 `build.ps1` 自行编译（需要 Windows 自带的 .NET Framework 4.x `csc.exe`，无需安装 SDK）。

## 用法

### 一键备份（旧电脑）

1. 建议先**完全关闭浏览器**（不关也能备份，极少数正在写入的文件可能被跳过）。
2. 打开 `浏览器扩展备份.exe`，在「① 备份本机扩展与设置」选择浏览器，勾选要备份的配置文件（一般 `Default` 即可）。
3. 点击 **一键备份**，默认保存到桌面：`Chrome扩展备份_日期-时间.zip`。

### 一键恢复（新电脑）

1. 新电脑先安装并**至少打开一次** Chrome / Edge（生成 `Default` 配置目录），然后完全关闭浏览器。
2. 打开 exe →「② 从备份文件恢复」→ 选择备份 zip → 选择目标浏览器与配置 → 选择恢复模式 → 点击 **开始恢复**。
3. 重新打开浏览器，在 `chrome://extensions`（Edge 为 `edge://extensions`）检查扩展是否都在；若个别扩展被停用，手动开启即可。

| 恢复模式 | 适用场景 | 做了什么 |
| --- | --- | --- |
| **完整迁移**（默认） | 换电脑 / 新配置，扩展直接全部出现 | 恢复扩展程序 + 全部扩展数据 + 扩展注册信息与浏览器偏好（Preferences、Secure Preferences） |
| **仅恢复扩展数据** | 目标机日常在用，不想动浏览器配置 | 只恢复扩展程序文件与扩展数据，不动目标浏览器的 Preferences（目标机需已有同 ID 扩展） |

### 备份内容

- 扩展程序本体 `Extensions\<id>\<version>`
- 扩展设置数据：`Local Extension Settings`（`chrome.storage.local`）、`Sync Extension Settings`、`Extension Rules`、`Extension Scripts`、`Extension State`、`Managed Extension Settings`、`UnpackedExtensions`、`IndexedDB\chrome-extension_*`
- 扩展注册信息：`_registration\Preferences`、`_registration\Secure Preferences`（仅「完整迁移」时写回）
- `backup-info.json`、`扩展清单.html`（每个扩展的名称、ID、版本、商店链接）

**不备份**：书签、历史记录、密码、Cookie、下载记录、普通网站的 Local Storage。

### Google Drive 云备份（可选）

程序内置「Google Drive 云备份」标签页：使用你自己的 Google OAuth 桌面客户端登录（scope 仅 `drive.file`，只能访问本程序创建的云端文件），上传本地备份 zip 到 Drive 隐藏应用文件夹 `appDataFolder`，换电脑登录同一 Google 账号后「刷新列表 → 从云端恢复」。支持云端保留最近 N 份自动清理、退出登录、删除云端备份。Cloud Console 创建 OAuth 客户端的 5 分钟步骤见 [使用说明.md](使用说明.md#三google-drive-云备份v110-新增)。

> 云备份需要网络能访问 Google；Client Secret 与授权令牌用 Windows 当前用户 DPAPI 加密保存在 `%LOCALAPPDATA%\BrowserExtBackup\cloud.json`。

## 实测验证（v1.1.0 / v1.0.0）

- 备份：本机 Chrome `Default` 22 个扩展，约 11 秒，zip 116.9 MB（含扩展本体约 260 MB + 扩展数据）
- 完整迁移恢复：恢复到临时全新用户目录后启动 Chrome 159，`chrome://extensions-internals` 确认 29 个扩展全部加载（21 个商店扩展 + 4 个解压扩展 + 4 个内置），Tampermonkey 等扩展的 LevelDB 设置文件均在
- 仅恢复扩展数据模式：不改动 `Preferences`、`Secure Preferences`
- 覆盖已有目录恢复前自动生成 `pre-restore` 保险备份，且可再次恢复
- v1.1.0 云备份：云端配置读写与 DPAPI 加密、未授权报错、命令行 `--drive-*`、云备份标签页界面均已验证；真实 Google Drive 上传/下载需使用你自己的 OAuth 客户端登录后验证（开发者无法替你完成 Google 账号授权）

> 提示：Chrome 对 `Secure Preferences` 带机器 MAC 校验，同机实测完全正常；跨电脑时若个别扩展被停用，到扩展管理页手动开启即可。备份 zip 内的 `扩展清单.html` 列出了全部扩展的商店链接，可用于兜底手动安装。

更详细的说明见 [使用说明.md](使用说明.md)。

## 从源码编译

```powershell
cd browser-ext-backup
.\build.ps1
```

输出 `浏览器扩展备份.exe`。源码结构：

| 文件 | 说明 |
| --- | --- |
| `src\Core.cs` | 浏览器检测、扩展扫描、备份打包、恢复与保险备份核心逻辑 |
| `src\Cloud.cs` | Google Drive 云备份：OAuth（本机回环 + PKCE）、断点续传上传、列表、下载、删除、保留份数清理 |
| `src\Program.cs` | WinForms 图形界面（本地 / 云备份两个标签页）+ 命令行入口 |
| `build.ps1` | 生成 `app.ico` 并调用 `.NET Framework` 的 `csc.exe` 编译为单文件 exe |
| `app.ico` | 程序图标（16/48/128 PNG 内嵌） |

## 命令行（可选）

```text
浏览器扩展备份.exe --list
浏览器扩展备份.exe --info <备份.zip>
浏览器扩展备份.exe --backup --output <备份.zip> [--browser chrome|edge] [--profile Default|"Profile 1"|all]
                  [--no-ext-files] [--no-registration] [--quiet]
浏览器扩展备份.exe --restore <备份.zip> [--browser chrome|edge] [--profile Default]
                  [--source-profile Default] [--mode full|data] [--kill] [--force-kill] [--quiet]
浏览器扩展备份.exe --drive-config <ClientID> <ClientSecret>
浏览器扩展备份.exe --drive-login | --drive-status | --drive-list
浏览器扩展备份.exe --drive-upload <备份.zip> [--keep N] [--quiet]
浏览器扩展备份.exe --drive-download <文件名或ID> --output <保存路径> [--quiet]
```

## 许可证

[MIT](LICENSE)

> 本地备份/恢复功能完全离线运行，不收集、不上传任何数据；Google Drive 云备份只在你主动点击上传时，把选中的备份文件上传到你自己的 Google 账号。备份文件中可能包含扩展的登录数据，请妥善保管。