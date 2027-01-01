# Word / WPS 文档双语翻译插件

[![License: MIT](https://img.shields.io/badge/License-MIT-0f766e.svg)](LICENSE)
[![CI](https://github.com/borisxxz/word-wps-doc-translator/actions/workflows/ci.yml/badge.svg)](https://github.com/borisxxz/word-wps-doc-translator/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/borisxxz/word-wps-doc-translator?color=0f766e)](https://github.com/borisxxz/word-wps-doc-translator/releases/latest)
[![Windows x64 · Word / WPS x64](https://img.shields.io/badge/Windows_x64-Word_x64_%7C_WPS_x64-0f766e.svg)](docs/quick-start.md)
[![Core](https://img.shields.io/badge/Core-Rust%20%2B%20WinForms%20(Zero%20Browser)-orange.svg)](docs/development.md)

在 Word 或 WPS 文字中翻译选中的段落或整份文档。译文默认放在原段下方，方便核对术语和格式。完成后可导出双语或纯译文副本。

**[GitHub 下载 v1.3.0](https://github.com/borisxxz/word-wps-doc-translator/releases/tag/v1.3.0) · [CNB 下载 v1.3.0](https://cnb.cool/boris007/word-wps-doc-translator/-/releases/tag/v1.3.0)** · [版本说明](docs/release-notes.md)

**[图文使用教程](docs/quick-start.md) · [练习文档 DOCX](docs/examples/stargazing.docx)** · [安装与翻译排查](docs/troubleshooting.md)

问题反馈可选 [GitHub](https://github.com/borisxxz/word-wps-doc-translator/issues/new?template=bug-report.yml) 或 [CNB](https://cnb.cool/boris007/word-wps-doc-translator/-/issues)。

**Doc Translator for Word & WPS** is a free, open-source add-in for bilingual translation. The Windows installer requires 64-bit Windows and 64-bit Word or WPS Writer.

## 安装与使用 / Quick Install

### Windows x64

**仅支持 64 位 Windows 上的 64 位 Microsoft Word 或 WPS 文字。** 32 位 Windows、Word 和 WPS 均不支持。请在 Word 或 WPS 的「关于」页面确认应用本身的位数。

> 插件无需登录。默认的微软翻译免填密钥，需要联网。在线翻译会将待译内容发送给所选服务。使用自己的文档前，请先备份原件，并确认内容可以发给该服务。

1. 从上方任一版本页下载 `WordDocTranslator-Setup-v1.3.0.exe` 和 `SHA256SUMS.txt`。安装包未签名，运行前请[核对 SHA-256](docs/troubleshooting.md#安装包打不开或升级失败)。
2. 保存文档并退出 Word 和 WPS。用日常办公的 Windows 账户运行安装包，在[安装选项](docs/screenshots/06-setup-options.png)中勾选要使用的应用。默认按当前用户安装，无需管理员权限。
3. 打开[练习文档](docs/examples/stargazing.docx)，另存一份可编辑的副本。点击顶部的 **「文档翻译 → 翻译面板」**，选中以 `Meet your guide` 开头的段落，点 **「翻译选中区域」**。
4. 确认中文出现在英文下方，再点「开始全文翻译」。跟着[图文教程](docs/quick-start.md)检查表格，导出双语和纯译文两种副本。

卸载时，在 Windows 的「设置 → 应用 → 已安装的应用」中找到插件并卸载，也可以重新运行安装程序选择卸载。

### macOS / Linux 上的 WPS 文字

需要支持 JS 加载项的 WPS 文字、Bash 和 Python 3.9 或更新版本。v1.3.0 的正式版附件仅提供 Windows 安装包和校验文件。macOS 上的 WPS 文字尚未完成实机验收。

完全退出 WPS，在源码根目录或解压后的 [WPS 文字插件包](docs/wps-js-package.md)中执行以下命令，重启 WPS 后生效。

```bash
bash installers/install-wps-js.sh
```

遇到跨域限制时，按[本机代理说明](docs/wps-js-package.md)设置。卸载时退出 WPS，在同一目录运行 `bash installers/uninstall-wps-js.sh`。也可以[自行打包 WPS 网页插件](docs/development.md)，无需构建 Windows 插件。

## 界面预览 / Screenshots

Windows 版把翻译、视图和导出分开。图中为 v1.3.0 面板的离线预览。

![Windows 翻译面板，可翻译全文或选中段落，切换原文和译文视图，导出副本或还原](docs/screenshots/01-translate-home.png)

[安装向导](docs/screenshots/04-setup-wizard.png) · [翻译范围](docs/screenshots/07-scope.png) · [引擎配置](docs/screenshots/02-engines-custom.png) · [术语表与提示词](docs/screenshots/03-glossary-prompt.png) · [WPS JS 面板预览](docs/screenshots/05-wps-preview.png)

## 核心功能 / Key Features

| 任务 | 怎样操作 |
| --- | --- |
| 查词 | 用「划词助手」读取选中的词句，可复制译文、插入光标处或替换选区。「翻译选中区域」会处理选区涉及的整段文字。 |
| 排版 | 在「排版 · 范围 · 高级设置」选择「原段正下方（双语）」，可保留段内加粗、斜体、颜色等样式。按需勾选表格、文本框、页眉页脚等范围。 |
| 术语 | 在「术语提示」中每行填写一条 `原文 => 译文`，或导入 CSV / TXT。术语表适用于机翻和大模型，系统提示词只用于大模型。 |
| 续翻 | 勾选「断点续翻」跳过已翻译的段落。需要中止时在面板按 `Esc`，已经写入的译文会保留。 |
| 导出 | 「仅看译文」改变显示方式。要另存文件，点「导出双语」或「导出纯译文」。[查看两种副本的区别](docs/quick-start.md#导出两份文件)。 |

面板支持中文和英文。聚焦顶部标签后，用左右方向键切换，`Home` / `End` 跳到首尾。Windows 原生面板在加载时读取系统应用主题，WPS 网页面板跟随宿主提供的色彩偏好。

### 翻译引擎

可在「引擎配置」中创建、命名和切换多套配置。Windows 版提供 13 种接口类型，调用其他服务时可能需要密钥或付费。

- **机器翻译**包括微软免 Key 翻译、Azure 翻译、DeepL、百度翻译、腾讯翻译君、有道智云、Google Cloud Translate 和小牛翻译。
- **大模型**支持 OpenAI 兼容接口、Anthropic Claude、Google Gemini 和 Azure OpenAI。预设包括 DeepSeek、OpenAI、通义千问、Kimi、豆包、硅基流动、OpenRouter、本地 Ollama 和 LM Studio。
- **自定义 HTTP 模板**可对接自有翻译服务。

## 常见问题与引擎配置速查 / FAQ & Provider Recipes

可先按[问题现象排查](docs/troubleshooting.md)。若仍未解决，请在 [GitHub](https://github.com/borisxxz/word-wps-doc-translator/issues/new?template=bug-report.yml) 或 [CNB](https://cnb.cool/boris007/word-wps-doc-translator/-/issues) 提供版本、复现步骤和脱敏后的错误提示。请使用虚构文字说明问题，勿上传原件、配置文件、完整日志或密钥。

<details>
<summary><b>1. 双击安装包时 Windows 弹出“Windows 已保护你的电脑（SmartScreen）”怎么办？</b></summary>

v1.3.0 的 Windows 安装程序未签名。请从上方 GitHub 或 CNB 的版本页下载安装包和 `SHA256SUMS.txt`，在下载目录运行以下命令。

```powershell
Get-FileHash -LiteralPath .\WordDocTranslator-Setup-v1.3.0.exe -Algorithm SHA256
Get-Content -LiteralPath .\SHA256SUMS.txt
```

将输出的 `Hash` 与同版本 `SHA256SUMS.txt` 中该文件的值比对。来源不明、校验不一致或被组织策略阻止时请勿运行。
</details>

<details>
<summary><b>2. WPS 文字安装后顶部没有出现「文档翻译」选项卡？</b></summary>

1. 在「关于 WPS」中确认 WPS 为 **64 位**。不支持 32 位 WPS，重新安装插件无法改变 WPS 的位数。
2. 保存并关闭文档后，从托盘彻底退出 WPS，再重新启动。
3. 若仍未显示，请检查 WPS 信任中心中的 COM 加载项设置。
</details>

<details>
<summary><b>3. 微软翻译、Azure、DeepSeek 和本地 Ollama 怎么填？</b></summary>

在「引擎配置」中点「+ 新建自定义」，填写名称，选择厂商模板。也可用「另存为新引擎」保留原有设置。下面的地址和模型名是插件的模板示例，请按实际服务调整。

| 厂商模板 | 需要确认的内容 |
| --- | --- |
| 微软翻译(免Key) | 默认启用，无需密钥。 |
| Azure 翻译(API) | 填订阅密钥和对应的 Region，例如 `eastasia`。 |
| DeepSeek | 填 API Key，核对模型名，例如 `deepseek-chat`。 |
| Ollama 本地 | 先启动本地服务，将 `qwen2.5:7b` 换成已安装的模型名。 |
| Claude 或 Gemini | 填对应服务的 API Key 和可用的模型名。 |

Ollama 模板的本机地址为 `http://127.0.0.1:11434/v1`。如果服务监听其他端口，请同步调整地址。
</details>

<details>
<summary><b>4. API 密钥和文档内容安全吗？会经过作者服务器吗？</b></summary>

- 在线翻译会将待翻译内容发送到所选引擎的服务地址。使用自定义地址或代理时，请核对实际接收方。插件无需经过作者的服务器。「测试连接」也会向所选服务发送示例短句。
- Windows 插件通过当前用户的 **DPAPI** 加密保存配置，存放在 `%APPDATA%\WordDocTranslator`。请勿分享这个目录、完整日志或含密钥的截图。
</details>

<details>
<summary><b>5. 怎么保留译文、恢复原文或撤销操作？</b></summary>

- **保留工作文件。** 切换视图只改变显示方式。两种导出副本都会移除插件书签，之后要续翻、切换视图或还原，请用保留书签的工作文件。
- **分享前核对副本。** 「导出纯译文」只删除有成对书签的原文，未翻译或被跳过的内容仍可能保留。书签缺失或删除失败时，纯译文导出会停止。Windows 请选择与原件不同的路径，WPS 网页面板需先保存原文档。
- **撤销刚才的操作。** 在 Word 或 WPS 的撤销菜单中确认操作后按 `Ctrl+Z`。
- **删除标记的译文。** 「一键还原」作用于整份文档。使用「直接替换原文」后，请通过撤销或备份找回被替换的内容。
</details>

<details>
<summary><b>6. 维护者如何同步 GitHub 和 CNB 正式版？</b></summary>

将同一个正式标签推到两端后，GitHub 构建 x64 安装包，CNB 的标签构建用临时令牌同步并核对公开附件。此方式无需在 GitHub 保存 CNB 密钥。若只向 GitHub 推送，可以另配仓库级密钥让它代推标签。详见[发布、只读核对与失败恢复](docs/release-mirror.md)。
</details>

## 技术架构 / Architecture

| 组件 | 实现与职责 |
| --- | --- |
| [Rust 核心](rust-core/src/lib.rs) | 编译为原生 DLL，负责样式标记、术语表、接口签名、智能跳过和分块。 |
| [Windows 插件](win-com/Connect.cs) | C# / .NET Framework 4.x COM 加载项。原生 WinForms 面板无需 WebView2 或 Electron，配置使用 DPAPI 加密。 |
| [WPS 网页面板](core/ui/app.js) | macOS 和 Linux 使用原生 JS 和 [WPS JSAPI](wps-js/wps-translate-adapter.js)，可选用[本机代理](wps-js/proxy.mjs)，无外部 npm 依赖。 |
| [安装向导](installers/gui-setup/SetupWizard.cs) | Windows 单文件安装程序。检测宿主，更新 `AddinsWL`，注册卸载程序，支持 Per-Monitor V2 DPI。 |

## 从源码构建与测试 / Build from Source

[开发文档](docs/development.md)收录构建命令、静默安装参数、WPS 文字插件打包、测试和回写保护机制。[宿主验收步骤](docs/host-tests.md)说明怎样在独立环境核对 Word 和 WPS 的实际行为。

## 开源协议 / License

本项目采用 [MIT License](LICENSE) 开源。
