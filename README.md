# Doc Translator for Word & WPS（Word / WPS 文档双语翻译插件）

[![License: MIT](https://img.shields.io/badge/License-MIT-0f766e.svg)](LICENSE)
[![CI](https://github.com/borisxxz/word-wps-doc-translator/actions/workflows/ci.yml/badge.svg)](https://github.com/borisxxz/word-wps-doc-translator/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/borisxxz/word-wps-doc-translator?color=0f766e)](https://github.com/borisxxz/word-wps-doc-translator/releases/latest)
[![Platform](https://img.shields.io/badge/Host-Word%20%7C%20WPS%20(x64%20%2B%20x86)-0f766e.svg)](#安装与使用--quick-install)
[![Core](https://img.shields.io/badge/Core-Rust%20%2B%20WinForms%20(Zero%20Browser)-orange.svg)](#技术架构--architecture)

一款免费开源、免登录、**零浏览器内核（无 WebView2 / Electron）** 的 **Microsoft Word & WPS 文字** 内部逐段双语翻译插件。默认内置 **微软翻译免 Key 开箱即用**，同时彻底开放接入 **13 种主流机器翻译与大模型 API**，支持自由保存任意多个自定义命名引擎。

A fast, free, open-source, **zero-browser (Rust native core + WinForms)** add-in for paragraph-below bilingual translation inside **Microsoft Word** and **WPS Office**. Works out of the box with free Microsoft Translate (no API key needed) and supports 12+ Machine Translation & LLM APIs with custom-named engine profiles, DPAPI local encryption, inline style preservation, universal glossary, and one-click lossless restore.

---

## 界面预览 / Screenshots

| 文档翻译主面板（免 Key 微软翻译 + 视图切换） | 我的引擎配置（自由命名 + 13 种机翻/大模型） |
| :---: | :---: |
| ![文档翻译主面板](docs/screenshots/01-translate-home.png) | ![引擎配置面板](docs/screenshots/02-engines-custom.png) |

| 自定义系统提示词 & 全引擎专业术语表 | 正规 Windows GUI 安装向导（x64 + x86 通用） |
| :---: | :---: |
| ![术语表与提示词](docs/screenshots/03-glossary-prompt.png) | ![Windows GUI 安装向导](docs/screenshots/04-setup-wizard.png) |

---

## 安装与使用 / Quick Install

### Windows（Word + WPS 64/32 位通用，推荐下载 GUI 安装包）
1. 前往 [GitHub Releases](https://github.com/borisxxz/word-wps-doc-translator/releases/latest)（或国内镜像 [CNB Releases](https://cnb.cool/boris007/word-wps-doc-translator/-/releases)）下载最新版 **`WordDocTranslator-Setup-v1.2.0.exe`**（内置 **x64 + x86** 双架构 Rust 原生核心，自动适配 64 位与 32 位 Word / WPS）。
2. 双击运行图形化安装向导（**无需管理员权限**，自动检测本机 Word 与 WPS 并以无损方式写入 WPS `AddinsWL` 白名单，绝不影响其他插件）。
3. 打开 Microsoft Word 或 WPS 文字，即可在顶部功能区看到 **「文档翻译 / Doc Translator」** 选项卡。
4. 默认已内置 **微软翻译（免费免 Key）**，打开文档即可直接点击翻译；如需切换其他机翻或大模型，前往 **「引擎配置」** 填写密钥并保存。
5. 如需卸载：直接在 Windows **「设置 → 应用 → 已安装的应用」** 中点击卸载，或重新运行安装程序选择卸载。

> **WPS 首次提示**：如果 WPS 首次未加载第三方 COM 插件，请在 WPS「文件 → 选项 → 信任中心」勾选 **“启用所有第三方 COM 加载项”** 后重启 WPS。

### macOS / Linux（WPS 文字 JSAPI 离线版）
```bash
chmod +x installers/install-wps-js.sh installers/uninstall-wps-js.sh
./installers/install-wps-js.sh
# 若调用不支持浏览器 CORS 的接口（百度/腾讯/有道/DeepL/Claude 等），启动本地零依赖代理：
node dist/wps-js/DocTranslator_1.0.0/proxy.mjs
```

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
- **标签安全分块 & 会话缓存**：按各引擎字节/字符限额自动在句子边界安全分块，不破坏 `<sN>` 样式标签；重复段落命中会话单飞缓存（0ms、0 额外费用）；内置 429 / `Retry-After` 速率控制与流式内存保护。

### 3. 无损视图切换、划词助手与安全防护
- **视图切换 & 净本导出 & 一键还原**：一键切换 **「双语对照 / 仅看原文 / 仅看译文」**，支持无闪烁导出纯译文净本，或一键完整还原译前状态。
- **单步撤销与修订保护**：整次翻译包裹单步 `Ctrl+Z` 撤销组，自动暂停修订模式（0 幽灵修订），前置拦截受保护视图/只读文档。
- **内置划词助手**：抓取选中文本即时翻译，支持插入光标处或安全替换选中文本。
- **情境式 `?` 指南 & 完整中英文界面**：各区域就近提供 `?` 帮助说明，支持 **中文 / English** 一键完整切换。

---

## 技术架构 / Architecture

| 层级 | 技术栈 | 说明 |
|---|---|---|
| 核心预处理与协议引擎 | Rust (`rust-core/`) | 编译为原生 `doc_translator_core.dll`，负责样式标签、术语表、签名算法、智能跳过与分块 |
| Windows 宿主插件 | C# / .NET Framework 4.x WinForms COM (`win-com/`) | 零 WebView2 进程、原生 DPAPI 加密、原生 HTTP 客户端、32 位透明 Ribbon 图标 |
| macOS / Linux | 零框架原生 JS + WPS JSAPI + `proxy.mjs` (`wps-js/`, `core/`) | 4 标签界面与 Windows 版完全对齐，零外部 npm 依赖 |
| Windows 安装程序 | 单文件自解压 GUI 向导 (`installers/gui-setup/`) | Per-Monitor V2 DPI、自动检测宿主、幂等 `AddinsWL` 写入、标准 Windows 卸载注册 |

---

## 从源码构建与测试 / Build from Source

### 前置依赖（Windows）
- Rust 工具链（`x86_64-pc-windows-msvc` + `i686-pc-windows-msvc`，或 GNU 工具链；构建时自动探测并编译 32/64 位双架构核心）
- Windows 自带 `.NET Framework 4.x` (`csc.exe`，无需额外安装 Visual Studio)
- Node.js 18+（可选，用于运行 JS 核心与代理测试）

### 编译插件与单文件 GUI 安装包
```powershell
# 1. 编译 Rust 核心（x64 + x86 双架构）+ C# COM 插件 + WPS JSAPI 产物
powershell -ExecutionPolicy Bypass -File .\build.ps1

# 2. 验证 64 位与 32 位原生 FFI 加载
powershell -ExecutionPolicy Bypass -File .\tests\native-arch-smoke.ps1

# 3. 打包单文件图形化安装包（输出到 dist\WordDocTranslator-Setup-v1.2.0.exe）
powershell -ExecutionPolicy Bypass -File .\installers\gui-setup\build-installer.ps1 -SkipCoreBuild
```

### 静默安装 / 卸载参数（适合批量部署）
```powershell
WordDocTranslator-Setup-v1.2.0.exe --silent
WordDocTranslator-Setup-v1.2.0.exe --silent --dir="D:\Tools\WordDocTranslator"
WordDocTranslator-Setup-v1.2.0.exe --uninstall --silent
WordDocTranslator-Setup-v1.2.0.exe --uninstall --silent --purge
```

### 运行测试
```powershell
cd rust-core; cargo test
node --test tests/translator-engine.test.js
node --test tests/proxy.test.mjs
powershell -ExecutionPolicy Bypass -File .\tests\live-com-smoke.ps1 -HostApp Word
powershell -ExecutionPolicy Bypass -File .\tests\live-com-smoke.ps1 -HostApp WPS
```

---

## 开源协议 / License

本项目采用 [MIT License](LICENSE) 开源。
