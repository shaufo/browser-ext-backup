# 浏览器扩展备份与迁移（Browser Ext Backup）

<p align="center">
  <img src="docs/icon.png" alt="icon" width="96" />
</p>

一个绿色单文件 Windows 小工具：**一键备份 Chrome / Edge 的全部扩展程序 + 扩展设置数据**，拷贝到其他电脑后**一键恢复**，不用再逐个登录、重新配置扩展。

- 🟢 免安装：`浏览器扩展备份.exe` 单文件，Windows 10/11 自带 .NET Framework 4.8，双击即用
- 📦 备份就是普通 `.zip`：可放 U 盘 / 网盘 / 拷到新电脑
- 🌐 支持 **Google Chrome** 与 **Microsoft Edge**（Chromium 内核），自动识别用户数据目录
- 🧩 支持多配置文件；完整迁移 / 仅恢复扩展数据两种模式；恢复前自动保险备份（pre-restore）
- 🔐 **扩展权限自动保留**（v1.4.0）：完整迁移后自动按新电脑的 Windows 用户重算 Chrome `Secure Preferences` 校验，解决换机恢复后 AdGuard「允许运行用户脚本」、站点访问、文件访问、无痕模式等权限被重置的问题；另提供「仅修复扩展权限」按钮，不用重新恢复整份数据即可补回权限
- ⏯️ **扩展开关状态备份**（v1.5.0）：备份时记录每个扩展当前的启用/禁用状态（写入 `extension-states.json`，并在 `扩展清单.html` 的状态列显示），恢复时按备份还原；完整迁移和仅恢复扩展数据两种模式都支持
- 🧰 **手动安装插件也备份**（v1.6.0）：除了 Chrome 商店扩展，也会备份通过「加载已解压的扩展程序」手动安装的扩展源码目录（包括项目文件夹等浏览器配置目录外的路径；自动跳过 `.git`、`node_modules` 等无关大目录），恢复时自动放回目标配置并重写注册信息、迁移本地设置与 IndexedDB，保留权限与启用/禁用状态
- ☁️ **Google Drive 云备份**（v1.3.1）：程序内置 OAuth 桌面客户端，点「登录 Google 账号」即可在浏览器里一键登录授权（不用去 Google Cloud 建项目、不用填 Client ID/密钥；等待授权时可点「取消登录」或直接关闭程序）；云备份页点「一键备份到 Google Drive」会自动按本地页当前选择的浏览器/配置生成备份并直接上传（不用手动选 zip），新电脑登录同一账号即可下载恢复，可设置云端保留最近 N 份
- 🖥️ 卡片式图形界面 + 命令行模式（`--list` / `--info` / `--backup` / `--restore` / `--fix-permissions` / `--drive-*`）

## 下载

前往 [Releases](https://github.com/shaufo/browser-ext-backup/releases/latest) 下载 `browser-ext-backup-v1.6.0.zip`（内含 `浏览器扩展备份.exe` + 使用说明），解压后双击 `浏览器扩展备份.exe` 即可。

也可以克隆源码后运行 `build.ps1` 自行编译（需要 Windows 自带的 .NET Framework 4.x `csc.exe`，无需安装 SDK）。

## 用法

### 一键备份（旧电脑）

1. 建议先**完全关闭浏览器**（不关也能备份，极少数正在写入的文件可能被跳过）。
2. 打开 `浏览器扩展备份.exe`，在「① 备份本机扩展与设置」选择浏览器，勾选要备份的配置文件（一般 `Default` 即可）。
3. 点击 **一键备份**，默认保存到桌面：`Chrome扩展备份_日期-时间.zip`。

### 一键恢复（新电脑）

1. 新电脑先安装并**至少打开一次** Chrome / Edge（生成 `Default` 配置目录），然后完全关闭浏览器。
2. 打开 exe →「② 从备份文件恢复」→ 选择备份 zip → 选择目标浏览器与配置 → 选择恢复模式 → 点击 **开始恢复**。
3. 重新打开浏览器，在 `chrome://extensions`（Edge 为 `edge://extensions`）检查扩展是否都在、启用/禁用状态是否与备份时一致；完整迁移会自动修复扩展权限（v1.4.0），若个别扩展仍被停用，手动开启即可。
4. 如果已经用旧版本恢复过、发现 AdGuard 等扩展的「允许运行用户脚本」或站点权限没打开：在「② 从备份文件恢复」选择当时的备份 zip 和目标浏览器，点击 **仅修复扩展权限**，程序会从备份中读取各扩展的权限字段写回并重新签名，不覆盖扩展数据、书签和浏览记录。

| 恢复模式 | 适用场景 | 做了什么 |
| --- | --- | --- |
| **完整迁移**（默认） | 换电脑 / 新配置，扩展直接全部出现 | 恢复扩展程序 + 全部扩展数据 + 扩展注册信息与浏览器偏好（Preferences、Secure Preferences），按目标电脑重算扩展权限校验；手动加载的扩展自动放入目标配置 `UnpackedExtensions` 并重写路径/迁移 ID |
| **仅恢复扩展数据** | 目标机日常在用，不想动浏览器配置 | 只恢复扩展程序文件与扩展数据，不动其它浏览器偏好；仍会同步备份中的扩展启用/禁用状态（目标机需已有同 ID 的商店扩展）；手动加载的扩展会恢复文件并补写注册信息 |

### 备份内容

- 扩展程序本体 `Extensions\<id>\<version>`
- 手动安装的扩展：`manual-extensions.json`（名称、版本、原路径、是否带 key 等注册清单）+ `UnpackedExtensionFiles\<id>\`（浏览器配置目录外的手动扩展源码目录，自动跳过 `.git`、`node_modules`、`.svn` 等）；位于配置内 `UnpackedExtensions\` 的文件随整目录备份
- 扩展设置数据：`Local Extension Settings`（`chrome.storage.local`）、`Sync Extension Settings`、`Extension Rules`、`Extension Scripts`、`Extension State`、`Managed Extension Settings`、`UnpackedExtensions`、`IndexedDB\chrome-extension_*`
- 扩展注册信息：`_registration\Preferences`、`_registration\Secure Preferences`（仅「完整迁移」时写回）
- 扩展开关状态：`extension-states.json`（每个扩展备份时是启用还是禁用，以及禁用原因；即使不包含注册信息也会保存）
- `backup-info.json`、`扩展清单.html`（每个扩展的名称、ID、版本、启用状态、商店链接）

**不备份**：书签、历史记录、密码、Cookie、下载记录、普通网站的 Local Storage。

### Google Drive 云备份（可选，v1.3.1 一键登录 + 一键云端备份）

程序内置「Google Drive 云备份」标签页，**不需要自己去 Google Cloud 创建项目或填写 Client ID / Client Secret**：

1. 点「登录 Google 账号」→ 默认浏览器自动打开 Google 授权页；
2. 选择要用的 Google 账号 → 若提示“Google 尚未验证此应用”，点「高级 → 继续前往（不安全）」（个人自用应用未提交 Google 审核时的正常提示）→ 点「继续 / 允许」；
3. 页面显示「授权完成」后回到程序，状态变为「已登录 Google 账号」；
   - 如果不想继续授权，点右侧「取消登录」即可退出等待；直接关闭程序窗口也会立即退出，不会卡住（关闭浏览器授权页不会自动结束等待，请点「取消登录」或关闭程序）；
4. 在「② 一键备份到 Google Drive」点 **一键备份到 Google Drive**：程序会按「备份与恢复（本地）」页当前选择的浏览器、配置文件和扩展选项，自动完成本机打包并直接上传到 Google Drive（不用手动选择 zip 文件）；上传成功后临时 zip 自动清理；
5. 文件保存在你 Google Drive 的「浏览器扩展备份」文件夹（在 Google 云端硬盘网页里可见）；
6. 换电脑运行同一个 exe → 点「登录 Google 账号」登录同一账号 → 「刷新列表」→ 选中备份「从云端恢复…」。

支持云端保留最近 N 份自动清理、退出登录、删除云端备份。程序只申请 `drive.file` 权限（只能读写本程序创建的云端文件，看不到你 Drive 里的其他文件）；登录授权令牌用 Windows 当前用户 DPAPI 加密保存在 `%LOCALAPPDATA%\BrowserExtBackup\cloud.json`。

> 云备份需要网络能访问 Google。正式发布的 exe 内置了桌面 OAuth 客户端；如果从源码自行编译且没有 `oauth-client.local.json`，程序不含内置凭据，需要用命令行 `--drive-config` 配置自己的 OAuth 客户端后才能登录。

## 实测验证（v1.6.0 / v1.5.0 / v1.4.0 / v1.3.1 / v1.3.0 / v1.2.0 / v1.1.0 / v1.0.0）

- v1.6.0 手动安装扩展：本机 Chrome `Default` 的 4 个解压加载扩展（Sun-Panel 伴侣、收藏夹、MailFlow 未读提醒、Tampermonkey 更新助手；其中 2 个源目录在浏览器配置外）全部进入备份；恢复后 4 个手动扩展在 Chrome 159 临时配置里全部加载为 ENABLED，3 个无 manifest key 的扩展自动按新路径重算 ID、迁移 `Local Extension Settings` / `IndexedDB` 与 `protection.macs` 条目，65 项 MAC 与 `super_mac` 校验 0 项不匹配；仅恢复扩展数据和目标完全缺少手动扩展注册信息两种场景也验证通过
- v1.5.0 扩展开关状态：备份 zip 正确生成 `extension-states.json`（逐一记录启用/禁用与 `disable_reasons`），即使 `--no-registration` 也会保存；模拟目标配置状态被改反后，完整迁移和仅恢复扩展数据两种模式都能把状态恢复为备份值，且重算后 65 项 MAC 与 `super_mac` 校验全部通过
- v1.4.0 权限修复（Chrome 159 实测）：在临时配置副本上重算 `Secure Preferences` 后启动 Chrome，通过扩展 API 确认 AdGuard 的 `userScriptsAccess.isEnabled=true`、`runtimeHostPermissions.hostAccess=ON_ALL_SITES`、`<all_urls>` 已授权；全部 65 项 MAC 与 `super_mac` 校验 0 项不匹配；模拟权限被重置后执行「仅修复扩展权限」，AdGuard 的 `user_scripts_enabled` / `allowlist` / 站点访问均恢复为备份值
- 备份：本机 Chrome `Default` 22 个扩展，约 11 秒，zip 116.9 MB（含扩展本体约 260 MB + 扩展数据）
- 完整迁移恢复：恢复到临时全新用户目录后启动 Chrome 159，`chrome://extensions-internals` 确认 29 个扩展全部加载（21 个商店扩展 + 4 个解压扩展 + 4 个内置），Tampermonkey 等扩展的 LevelDB 设置文件均在
- 仅恢复扩展数据模式：不改动 `Preferences`、`Secure Preferences`
- 覆盖已有目录恢复前自动生成 `pre-restore` 保险备份，且可再次恢复
- v1.3.1 修复：等待 Google 授权时新增「取消登录」按钮，点击后立即恢复界面；直接点击窗口右上角关闭程序会取消后台等待并立即退出（实测等待授权期间关闭窗口约 0.8 秒内进程退出，无残留窗口/进程）
- v1.3.0 云备份（真实 Google 账号 + GUI 端到端验证）：点击「一键备份到 Google Drive」，自动完成本机 Chrome `Default` 备份（22 个扩展 / 3075 个文件 / 116.7 MB）并上传到 Google Drive「浏览器扩展备份」文件夹，无需选择文件；临时 zip 上传成功后自动清理，云端列表自动刷新。同时修复了大文件上传超过 60 秒被 .NET 请求超时中止的问题（上传超时改为 15 分钟）
- v1.2.0 云备份（真实 Google 账号端到端验证）：内置 OAuth 客户端一键登录（浏览器授权 + 本机回环 + PKCE）、DPAPI 加密保存授权令牌、上传到 Google Drive「浏览器扩展备份」文件夹、云端列表、下载恢复（SHA-256 与源文件一致）、保留最近 N 份自动清理、access token 过期后 refresh token 自动续期，均已验证通过；界面无 Client ID/密钥输入框，仅保留「登录 Google 账号」一键按钮

> 提示：Chrome 的 `Secure Preferences` 带有机器相关的 MAC 校验；v1.4.0 起完整迁移会自动按目标电脑重新签名以保留扩展权限。Edge 若提示无法自动修复权限，可在扩展管理页手动开启，备份 zip 内的 `扩展清单.html` 列出了全部扩展的商店链接。手动加载的扩展如果没有 manifest `key`，扩展 ID 会随目录路径变化，程序恢复时会自动计算新 ID 并迁移设置数据、IndexedDB 和校验条目，无需手动重新加载。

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
| `src\PrefMac.cs` | 扩展权限修复：识别浏览器签名种子、读取/写回权限字段、按当前 Windows 用户 SID 重算 `Secure Preferences` 的 MAC / `super_mac`；手动扩展路径/ID 计算与注册迁移 |
| `src\Cloud.cs` | Google Drive 云备份：内置 OAuth（本机回环 + PKCE）、文件夹定位/创建、断点续传上传、列表、下载、删除、保留份数清理 |
| `src\OAuthSecrets.cs` | 源码占位类；正式构建时 `build.ps1` 会读取本地忽略的 `oauth-client.local.json` 生成临时同名类替换它，避免 OAuth 客户端凭据进入公开仓库 |
| `src\Program.cs` | WinForms 图形界面（本地 / 云备份两个标签页）+ 命令行入口 |
| `build.ps1` | 生成 `app.ico`、按需注入内置 OAuth 凭据并调用 `.NET Framework` 的 `csc.exe` 编译为单文件 exe |
| `app.ico` | 程序图标（16/48/128 PNG 内嵌） |

## 命令行（可选）

```text
浏览器扩展备份.exe --list
浏览器扩展备份.exe --info <备份.zip>
浏览器扩展备份.exe --backup --output <备份.zip> [--browser chrome|edge] [--profile Default|"Profile 1"|all]
                  [--no-ext-files] [--no-registration] [--quiet]
浏览器扩展备份.exe --restore <备份.zip> [--browser chrome|edge] [--profile Default]
                  [--source-profile Default] [--mode full|data] [--kill] [--force-kill] [--quiet]
浏览器扩展备份.exe --fix-permissions <备份.zip> [--browser chrome|edge] [--profile Default]
                  [--source-profile Default] [--kill] [--force-kill] [--quiet]
浏览器扩展备份.exe --drive-config default    清除自定义客户端，改用内置客户端
浏览器扩展备份.exe --drive-config <ClientID> <ClientSecret>   高级：配置自定义 OAuth 客户端
浏览器扩展备份.exe --drive-login | --drive-status | --drive-list
浏览器扩展备份.exe --drive-upload <备份.zip> [--keep N] [--quiet]
浏览器扩展备份.exe --drive-download <文件名或ID> --output <保存路径> [--quiet]
```

## 许可证

[MIT](LICENSE)

> 本地备份/恢复功能完全离线运行，不收集、不上传任何数据；Google Drive 云备份只在你主动点击上传时，把选中的备份文件上传到你自己的 Google 账号。备份文件中可能包含扩展的登录数据，请妥善保管。