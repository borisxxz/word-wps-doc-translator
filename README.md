# Doc Translator for Word & WPS（Word / WPS 文档双语翻译插件）

[![License: MIT](https://img.shields.io/badge/License-MIT-0f766e.svg)](LICENSE)
[![CI](https://github.com/borisxxz/word-wps-doc-translator/actions/workflows/ci.yml/badge.svg)](https://github.com/borisxxz/word-wps-doc-translator/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/borisxxz/word-wps-doc-translator?color=0f766e)](https://github.com/borisxxz/word-wps-doc-translator/releases/latest)
[![Windows x64 · Word / WPS x64](https://img.shields.io/badge/Windows_x64-Word_x64_%7C_WPS_x64-0f766e.svg)](#安装与使用--quick-install)
[![Core](https://img.shields.io/badge/Core-Rust%20%2B%20WinForms%20(Zero%20Browser)-orange.svg)](#技术架构--architecture)

一款免费开源、免登录、**零浏览器内核（无 WebView2 / Electron）** 的 **Microsoft Word & WPS 文字** 内部逐段双语翻译插件。默认内置 **微软翻译免 Key 开箱即用**，同时彻底开放接入 **13 种主流机器翻译与大模型 API**，支持自由保存任意多个自定义命名引擎。

A fast, free, open-source, **zero-browser (Rust native core + WinForms)** add-in for paragraph-below bilingual translation inside **Microsoft Word** and **WPS Office**. Works out of the box with free Microsoft Translate (no API key needed) and supports 12+ Machine Translation & LLM APIs with custom-named engine profiles, DPAPI local encryption, inline style preservation, universal glossary, and one-click lossless restore.

---

**[下载 v1.3.0（Windows x64）](https://github.com/borisxxz/word-wps-doc-translator/releases/tag/v1.3.0)** ｜ [CNB 下载](https://cnb.cool/boris007/word-wps-doc-translator/-/releases/tag/v1.3.0) ｜ [版本说明](docs/release-notes.md)

**遇到问题**　[安装、加载与翻译排查](docs/troubleshooting.md) ｜ [GitHub 问题反馈](https://github.com/borisxxz/word-wps-doc-translator/issues/new?template=bug-report.yml) ｜ [CNB 问题反馈](https://cnb.cool/boris007/word-wps-doc-translator/-/issues)

在任一平台选择「问题反馈」即可。请用虚构文字描述问题，勿上传原文档、完整日志、配置文件或 API 密钥。

本版加强了切换文档时的回写保护，改进了还原、连续撤销和导出副本。Windows 版仅支持 64 位 Word 和 WPS 文字。

## 界面预览 / Screenshots

面板将翻译、视图切换、导出和还原分区，减少误操作。聚焦顶部标签后，按左右方向键切换，Home / End 跳到首尾。Windows 原生面板在插件加载时读取系统应用主题，WPS JS 面板跟随宿主提供的色彩偏好。

![WPS JS 面板（离线演示）](docs/screenshots/05-wps-preview.png)

下方的 Windows 插件面板来自此前发布版，安装向导截图来自 v1.3.0 的 x64 候选版。

| 文档翻译主面板（免 Key 微软翻译 + 视图切换） | 我的引擎配置（自由命名 + 13 种机翻/大模型） |
| :---: | :---: |
| ![文档翻译主面板](docs/screenshots/01-translate-home.png) | ![引擎配置面板](docs/screenshots/02-engines-custom.png) |

| 自定义系统提示词 & 全引擎专业术语表 | Windows x64 安装向导 |
| :---: | :---: |
| ![术语表与提示词](docs/screenshots/03-glossary-prompt.png) | ![Windows GUI 安装向导](docs/screenshots/04-setup-wizard.png) |

---

## 安装与使用 / Quick Install

### Windows（x64）

**仅支持 64 位 Windows 上的 64 位 Microsoft Word 或 WPS 文字。不支持 32 位 Windows、Word 或 WPS。** 即使 Windows 是 64 位，也请在 Word 或 WPS 的「关于」页面确认应用本身的位数。

Requires 64-bit Windows and 64-bit Word or WPS. 32-bit versions are unsupported.

1. 前往 [GitHub Releases](https://github.com/borisxxz/word-wps-doc-translator/releases/latest) 或 [CNB Releases](https://cnb.cool/boris007/word-wps-doc-translator/-/releases)，下载同一版本的 `WordDocTranslator-Setup-v*.exe` 和 `SHA256SUMS.txt`。v1.3.0 安装包未签名，请先[核对 SHA-256](docs/troubleshooting.md)。
2. 保存文档并退出 Word 和 WPS。用日常办公的 Windows 账户运行图形化安装向导，在「安装选项」勾选需要的应用。默认按当前用户安装，无需管理员权限。
3. 打开 Microsoft Word 或 WPS 文字，即可在顶部功能区看到 **「文档翻译 / Doc Translator」** 选项卡。
4. 默认已内置 **微软翻译（免费免 Key）**，打开文档即可直接点击翻译；如需切换其他机翻或大模型，前往 **「引擎配置」** 填写密钥并保存。
5. 如需卸载：直接在 Windows **「设置 → 应用 → 已安装的应用」** 中点击卸载，或重新运行安装程序选择卸载。

> 如果没有看到「文档翻译」、打不开面板或翻译失败，请按[排查指南](docs/troubleshooting.md)检查应用位数、加载项状态和引擎设置。

### macOS / Linux（WPS 文字 JSAPI 插件）

使用支持 JS 加载项的 WPS 文字、Bash 和 Python 3.9 或更新版本。退出 WPS，在源码根目录或解压后的 `WordDocTranslator-WPS-JS-v*.zip` 目录运行以下命令，重启 WPS 生效。无需在本机构建 Windows 插件。

```bash
bash installers/install-wps-js.sh
```

若调用不支持浏览器 CORS 的接口，可按脚本结尾给出的命令启动本地代理。卸载时退出 WPS，在同一目录运行 `bash installers/uninstall-wps-js.sh`。

要将插件带到另一台电脑，在源码根目录执行 `python3 installers/wps_js.py --bundle WordDocTranslator-WPS-JS.zip`。请指定未占用的文件名。若已执行 `build.ps1`，可加 `--check-build` 核对两种构建的插件内容。详见[安装包说明](docs/wps-js-package.md)。用于验收的 `DtJsapiSmoke.zip` 只含测试工具和合成样本生成器。

若启动代理时设置了环境变量 `PROXY_TOKEN`，请在「引擎配置」中填写本地代理地址和相同的令牌。面板仅将该令牌放在代理请求的 `X-Proxy-Token` 头中，带令牌的代理请求遇到重定向会停止。直连翻译服务时不会附加该令牌。

---

## 核心功能 / Key Features

### 1. 13 种翻译引擎全覆盖 + 无限自定义命名引擎
- **普通机器翻译（8 种，独立分开）**：
  - **微软翻译（免 Key 免费版 / Edge）**：默认开箱即用，支持保留段内样式；
  - **Azure 翻译（官方认知服务 API v3）**：独立密钥 + Region（支持每月 200 万字符免费额度）；
  - **DeepL API (Free / Pro)**、**百度翻译 (MD5)**、**腾讯翻译君 (TC3-HMAC-SHA256)**、**有道智云 (SHA256 v3)**、**Google Cloud Translate v2**、**小牛翻译开放 API**。
- **大模型翻译（4 类协议 + 10+ 一键预设）**：
  - **OpenAI 兼容**：内置 DeepSeek、OpenAI、通义千问、Kimi、豆包/方舟、硅基流动、OpenRouter、本地 Ollama、LM Studio（自动兼容 `o1/o3/o4/R1` 思考模型并剥离 `<think>`）；
  - **Anthropic Claude**、**Google Gemini**（支持 Gemini 2.5 过滤思维链，走安全 Header 鉴权）、**Azure OpenAI**。
- **通用自定义 HTTP 模板**：可对接任意私有翻译接口。
- **我的引擎配置管理**：支持点击 **「+ 新建自定义」** / **「另存为新引擎」** 保存任意多个引擎配置并自由起名（如 `公司 DeepSeek`、`本地 Ollama`、`论文润色 Claude`），一键切换与测试连通；所有 API 密钥通过 **Windows DPAPI** 仅在本机当前用户下加密存储，绝不上传第三方。

### 2. 高保真排版保留、全引擎术语表与智能分块
- **逐段双语插入原段下方**：自动克隆原段落字体、字号、对齐、缩进与间距；自动剥离译文的多余列表编号与大纲层级；保留段内加粗、斜体、下划线、颜色、高亮与上下标。
- **全引擎术语表**：支持 RFC-4180 CSV 导入与 ASCII 词边界匹配（`AI` 绝不误改 `said`/`main`/`email`），**对全部机翻引擎与大模型均生效**。
- **分块与会话缓存**按引擎的字节或字符限额切分长段，保留 `<sN>` 样式标签。无需参考前文的重复段落可共享同一请求。遇到 HTTP 429 时会退避重试，并读取 `Retry-After`。

### 3. 无损视图切换、划词助手与安全防护
- **视图切换、导出和还原**。可切换 **「双语对照 / 仅看原文 / 仅看译文」**，导出纯译文或双语副本，也可清除由插件插入的译文。
- **单步撤销与修订保护**：整次翻译包裹单步 `Ctrl+Z` 撤销组，自动暂停修订模式（0 幽灵修订），前置拦截受保护视图/只读文档。
- **内置划词助手**：抓取选中文本即时翻译，支持插入光标处或安全替换选中文本。
- **情境式 `?` 指南 & 完整中英文界面**：各区域就近提供 `?` 帮助说明，支持 **中文 / English** 一键完整切换。

---

## 技术架构 / Architecture

| 层级 | 技术栈 | 说明 |
|---|---|---|
| 核心预处理与协议引擎 | Rust (`rust-core/`) | 编译为原生 `doc_translator_core.dll`，负责样式标签、术语表、签名算法、智能跳过与分块 |
| Windows 宿主插件 | C# / .NET Framework 4.x WinForms COM (`win-com/`) | 零 WebView2 进程、原生 DPAPI 加密、原生 HTTP 客户端、透明背景的功能区图标 |
| macOS / Linux | 零框架原生 JS + WPS JSAPI + `proxy.mjs` (`wps-js/`, `core/`) | 4 标签界面与 Windows 版完全对齐，零外部 npm 依赖 |
| Windows 安装程序 | 单文件自解压 GUI 向导 (`installers/gui-setup/`) | Per-Monitor V2 DPI、自动检测宿主、幂等 `AddinsWL` 写入、标准 Windows 卸载注册 |

---

## 从源码构建与测试 / Build from Source

### 前置依赖（Windows）
- 64 位 Windows、64 位 PowerShell 和 x64 Rust 工具链，推荐 `x86_64-pc-windows-msvc`
- Windows 自带 `.NET Framework 4.x` (`csc.exe`，无需额外安装 Visual Studio)
- Node.js 22 或更新版本（可选，用于运行 JS、代理和 WPS 模拟测试）

### 编译插件与单文件 GUI 安装包
```powershell
# 1. 构建 x64 Rust 核心、C# COM 插件和 WPS JSAPI 产物
.\build.ps1

# 2. 验证 x64 核心和 Windows 插件
.\tests\native-arch-smoke.ps1

# 3. 用独立的本地预览版本打包并核对文件，不运行安装向导
$version = "0.0.0-local.1"
.\installers\gui-setup\build-installer.ps1 -Version $version -SkipCoreBuild
.\tests\installer-package-smoke.ps1 -Version $version
```

输出为 `dist\WordDocTranslator-Setup-v0.0.0-local.1.exe`。`-Version` 使用三段数字，可附加 `-rc.1` 等预发布标记。文件名、产品版本、安装向导和 Windows 应用列表保留完整标记。Windows 的数字文件版本采用四段格式，例如 `0.0.0.0`。打包检查会核对中英文系统要求，并将内嵌的 COM 插件和 x64 Rust 核心与本次构建结果逐个比对。

### 静默安装 / 卸载参数（适合批量部署）
```powershell
.\WordDocTranslator-Setup-v1.3.0.exe --silent
.\WordDocTranslator-Setup-v1.3.0.exe --silent --dir="D:\Tools\WordDocTranslator"
.\WordDocTranslator-Setup-v1.3.0.exe --uninstall --silent
.\WordDocTranslator-Setup-v1.3.0.exe --uninstall --silent --purge
```

### 回写保护

批量翻译在扫描前后核对活动文档，写入前再次核对文档、段落内容和中止状态。仅勾选「正文」会跳过表格。切换文档后，请先切回原文档再定位或重试失败段。若原文已修改，请用「翻译选中区域」重新扫描修改后的段落。过期的扫描结果和空白译文会记为失败，后续段落可继续处理。重试失败段时选择「直接替换原文」也需要确认。此检查针对文本，无法识别纯格式修改。

- Windows Word、WPS 文字和 WPS JS 面板在发送每一段、长段分块和自动重试前，都会核对原文档、扫描批次和可写状态。一旦发现活动文档已切换、关闭或无法确认，当前批次会停止发送和写入。已发出的请求无法收回。切回仍打开的原文档后，扫描结果仍有效时可手动重试失败段。同路径重开的文档需重新扫描。
- Windows 同一应用的窗格共享扫描结果。在另一个窗格开始扫描会使旧段落编号失效，旧批次结束时不会关闭新批次的撤销记录。只有成功写入的译文可供后续批次复用，重试时不会使用被拦截的迟到回复。
- 在窗格中点击「中止翻译」或按 Esc 可停止当前批次。Windows COM 功能区的「中止全部翻译」作用于当前应用内所有文档窗格的批量任务。已经写入的段落需要单独撤销。
- 从 Windows 功能区打开「翻译面板」后，焦点落在界面语言按钮上，可用 Tab 和 Shift+Tab 在窗格内前进、后退。再次点击「翻译面板」隐藏窗格后，可继续用键盘编辑原选区。重新打开时从界面语言按钮开始。
- 从翻译按钮启动时，焦点转到「中止翻译」。结束时如果焦点还在那里，就回到发起按钮。Windows 的替换和还原确认默认取消，可按 Esc 退出。
- Windows 功能区和窗格在显示还原确认框前记住原文档。确认时切换或重开文档会停止还原。划词助手以点击插入或替换时的活动文档为准，写入前会再次核对。
- 等待划词翻译时清空或修改原文，旧译文不会重新填入或自动复制。用划词助手替换选区时，请只选一个单元格内的文字。无法确认段落或单元格边界时，插件停止该次写入。
- WPS JS 面板先读取设置，再处理功能区命令。两处存储的同一命令只执行一次，超过 30 秒的命令会被丢弃。面板启动时若宿主未提供文档标识，或活动文档已切换，请选中目标文档后在面板重新操作。功能区「文档还原」也会通过面板确认。
- WPS JS 面板在点击翻译、还原或划词助手的读写按钮时记住原文档。确认期间切换或重开文档会停止操作。准备好写入范围后再次检查编辑保护。断点续翻连续跳过大量段落时仍可中止。
- WPS 缺少有效的 `DocID` 且每次都返回新文档对象时，面板会核对完整路径、原窗口及其所属文档。无法核实时会停止写入。新扫描一开始，旧段落编号就会失效，即使扫描在核对文档时中断。关闭再打开同一文件后请重新扫描。

### 运行测试

Node 测试使用模拟的 WPS 宿主和本机回环。Windows 测试在 x64 进程中验证正式 DLL、Rust 核心和 WinForms 队列。文档和翻译服务均在内存中模拟，HTTP 检查仅连接 `127.0.0.1`，无需安装 Office。详见[宿主验收步骤](docs/host-tests.md)。

```powershell
cargo test --locked --manifest-path rust-core/Cargo.toml
node --test tests/translator-engine.test.js tests/proxy.test.mjs
.\build.ps1
.\tests\native-arch-smoke.ps1
```

**Windows 离线验收包**可带到另一台 x64 电脑。构建完成后，执行 `.\tests\offline-com-smoke.ps1 -Bundle DtWindowsSmoke.zip`。使用未占用的文件名。测试机完整解压后运行 `.\tests\offline-com-smoke.ps1 -SelfTest`，加 `-IncludeQueue` 可复测还原确认、划词读写、视图、导出、书签撤销和 WinForms 队列。两种模式都不启动 Office。目标机无需 Rust 工具链，详见[Windows 验收包说明](docs/windows-com-smoke.md)。

**Windows 实机验收**请使用断网的临时测试账户。以下命令会在私有桌面启动新建的隐藏实例，核对宿主位数和窗口归属。两份同名合成文档用于检查切换、中止、手动重试和连续撤销。另一份混排文档用于验证合并表格、页眉页脚、文本框、已有修订、三种视图和三份导出副本的重新打开。可加 `-ExportOnly` 单测混排与导出。测试无需注册插件，配置、日志和翻译服务均在内存中模拟。

```powershell
.\tests\offline-com-smoke.ps1 -HostApp Word
.\tests\offline-com-smoke.ps1 -HostApp WPS
```

**Windows 嵌入窗格**可先在 64 位 PowerShell 运行 `.\tests\embedded-pane-smoke.ps1 -CompileOnly`，只编译两种探针和驱动，不注册插件或启动 Office。实测请使用可丢弃的测试环境。运行 `.\tests\embedded-pane-smoke.ps1 -HostApp Both` 会临时注册独立测试插件，在私有桌面核对打开、隐藏、重开、键盘导航、中止、定位与取消重试。Word 使用功能区按钮，WPS 默认调用按钮回调。64 位 WPS 12.1.0.29670 可追加 `-ClickWpsRibbon`，向实际功能区发送鼠标消息并验证三次按钮回调。详见[宿主验收步骤](docs/host-tests.md)。

**macOS 和 Linux 离线验收**可在开发机执行 `python3 tests/prepare-wps-jsapi-smoke.py --bundle DtJsapiSmoke.zip`。有 Node.js 22 或更新版本时，可先用 `python3 DtJsapiSmoke.zip --self-test` 在模拟宿主中验证生成的插件。实机验收只需 Python 3 和 WPS 文字，按[验收包说明](docs/wps-jsapi-smoke.md)分别检查原生与屏蔽 `DocID` 两种模式下的并发请求、切换文档、迟到写入和重开保护。仓库回归使用 `python3 tests/test_wps_jsapi_kit.py`。

安装了 Edge 和 `playwright-core` 时，可用 `node tests/pane-edge.cjs` 检查独立面板的键盘顺序和窄窗布局，也可在命令末尾指定构建后的 `dist/wps-js/DocTranslator_1.0.0/taskpane.html`。旧的 `tests/live-com-smoke.ps1` 还会检查已注册插件、尝试联网并改写当前用户的 DPAPI 配置文件，仅限使用可丢弃的测试配置。

---

## 常见问题与引擎配置速查 / FAQ & Provider Recipes

可先按[问题现象排查](docs/troubleshooting.md)。若仍未解决，请在 [GitHub](https://github.com/borisxxz/word-wps-doc-translator/issues/new?template=bug-report.yml) 或 [CNB](https://cnb.cool/boris007/word-wps-doc-translator/-/issues) 提供版本、复现步骤和脱敏后的错误提示。

<details>
<summary><b>1. 双击安装包时 Windows 弹出“Windows 已保护你的电脑（SmartScreen）”怎么办？</b></summary>

v1.3.0 的 Windows 安装程序未签名。请从上方 GitHub 或 CNB 的版本页下载安装包和 `SHA256SUMS.txt`，在下载目录运行以下命令。

```powershell
Get-FileHash .\WordDocTranslator-Setup-v1.3.0.exe -Algorithm SHA256
```

将输出的 `Hash` 与同版本 `SHA256SUMS.txt` 中该文件的值比对。来源不明或校验不一致时请勿运行。
</details>

<details>
<summary><b>2. WPS 文字安装后顶部没有出现「文档翻译」选项卡？</b></summary>

1. 在「关于 WPS」中确认 WPS 为 **64 位**。不支持 32 位 WPS，重新安装插件无法改变 WPS 的位数。
2. 保存并关闭文档后，从托盘彻底退出 WPS，再重新启动。
3. 若仍未显示，请检查 WPS 信任中心中的 COM 加载项设置。
</details>

<details>
<summary><b>3. 常用翻译引擎怎么填？（开箱即用 / DeepSeek / 本地 Ollama / Azure）</b></summary>

打开插件 **「引擎配置」** 标签页，可点击 **「+ 新建自定义」** 或 **「另存为新引擎」** 保存多套配置并自由起名（点下方厂商按钮会自动填入默认地址与模型，且保留你的自定义名称）：

| 场景 | 推荐引擎类型 | 关键填写项 | 说明 |
|---|---|---|---|
| **零配置开箱即用** | `微软翻译 (免Key免费版)` | 无需任何 Key | 默认已启用，支持保留段内加粗/颜色与术语表 |
| **高稳定官方机翻** | `Azure 翻译 (官方 API v3)` | 订阅 Key + Region（如 `eastasia`） | 与免 Key 版相互独立，微软官方每月含 200 万字符免费额度 |
| **高性价比中文润色** | `OpenAI 兼容` → 点 **DeepSeek** 模板 | API Key，模型 `deepseek-chat` | 自动兼容推理模型并清理 `<think>` 思维链 |
| **完全离线隐私翻译** | `OpenAI 兼容` → 点 **Ollama** 模板 | 地址 `http://127.0.0.1:11434/v1/chat/completions`，模型如 `qwen2.5:7b` | 无需联网、Key 留空即可本地运行 |
| **学术/长文精翻** | `Anthropic Claude` / `Google Gemini` | 官方 API Key + 对应模型名 | 结合「术语提示」页自定义系统提示词与术语表效果最佳 |
</details>

<details>
<summary><b>4. API 密钥和文档内容安全吗？会经过作者服务器吗？</b></summary>

- 在线翻译会将待翻译内容发送到所选引擎的服务地址。使用自定义地址或代理时，请核对实际接收方。插件无需经过作者的服务器。「测试连接」也会向所选服务发送示例短句。
- Windows 插件通过当前用户的 **DPAPI** 加密保存配置，存放在 `%APPDATA%\WordDocTranslator`。请勿分享这个目录、完整日志或含密钥的截图。
</details>

<details>
<summary><b>5. 翻译后不想保留双语、或想恢复原状怎么办？</b></summary>

- **一键撤销**：整次全文/选区翻译包裹在单步 Undo 组内，按一次 **`Ctrl+Z`** 即可瞬间撤回。
- **视图切换**只改变原文和译文的显示方式。点击后若切换文档或关闭后重开，请回到目标文档重新操作。
- **导出纯译文**会从副本中删除插件用成对书签标记的原文。未翻译、被跳过或没有标记的内容仍然保留，请在分享前核对副本。**导出双语副本**保留原文和译文。发现缺少配对书签或删除失败时，纯译文导出会停止。Windows 请选择与原件不同的路径，WPS 网页面板需先保存原文档。
- **一键还原**会删除由插件标记的译文并显示原文。选择「直接替换原文」后，请用宿主的撤销功能或备份恢复。
</details>

<details>
<summary><b>6. 维护者如何同步 GitHub 和 CNB 正式版？</b></summary>

将同一个正式标签推到两端后，GitHub 构建 x64 安装包，CNB 的标签构建用临时令牌同步并核对公开附件。此方式无需在 GitHub 保存 CNB 密钥。若只向 GitHub 推送，可以另配仓库级密钥让它代推标签。详见[发布、只读核对与失败恢复](docs/release-mirror.md)。
</details>

---

## 开源协议 / License

本项目采用 [MIT License](LICENSE) 开源。
