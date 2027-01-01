# 从源码构建与测试

[项目首页](../README.md) · [宿主验收步骤](host-tests.md) · [发布与同步](release-mirror.md)

以下命令默认在仓库根目录执行。Windows 构建使用 64 位 PowerShell。只想使用插件时，直接按[图文教程](quick-start.md)下载安装包即可。

## 构建 Windows 插件

### 前置依赖

- 64 位 Windows、64 位 PowerShell 和 x64 Rust 工具链，推荐 `x86_64-pc-windows-msvc`
- Windows 的 `.NET Framework 4.x` 编译器 `csc.exe`。Rust 使用 MSVC 工具链时还需可用的链接器和 Windows SDK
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

下面是四个独立示例。进入已核验的安装包所在目录，按需执行其中一条。默认卸载保留用户配置和密钥，**加上 `--purge` 会一并清除这些数据**。

```powershell
.\WordDocTranslator-Setup-v1.3.0.exe --silent
.\WordDocTranslator-Setup-v1.3.0.exe --silent --dir="D:\Tools\WordDocTranslator"
.\WordDocTranslator-Setup-v1.3.0.exe --uninstall --silent
.\WordDocTranslator-Setup-v1.3.0.exe --uninstall --silent --purge
```

## 打包 macOS / Linux 的 WPS 文字插件

在源码根目录用 Python 3.9 或更新版本生成可带到另一台电脑的 ZIP，输出文件名必须未被占用。

```bash
python3 installers/wps_js.py --bundle WordDocTranslator-WPS-JS.zip
```

若已执行 `build.ps1`，可加 `--check-build` 核对两种构建的插件内容。详见 [WPS 文字插件说明](wps-js-package.md)。下文用于验收的 `DtJsapiSmoke.zip` 只含测试工具和合成样本生成器。

## 运行测试

### 离线回归

Node 测试使用模拟的 WPS 宿主和本机回环。Windows 测试在 x64 进程中验证正式 DLL、Rust 核心和 WinForms 队列。文档和翻译服务均在内存中模拟，HTTP 检查仅连接 `127.0.0.1`，无需安装 Office。详见[宿主验收步骤](host-tests.md)。

```powershell
cargo test --locked --manifest-path rust-core/Cargo.toml
node --test tests/translator-engine.test.js tests/proxy.test.mjs
.\build.ps1
.\tests\native-arch-smoke.ps1
```

**Windows 离线验收包**可带到另一台 x64 电脑。构建完成后，执行 `.\tests\offline-com-smoke.ps1 -Bundle DtWindowsSmoke.zip`。使用未占用的文件名。测试机完整解压后运行 `.\tests\offline-com-smoke.ps1 -SelfTest`，加 `-IncludeQueue` 可复测还原确认、划词读写、视图、导出、书签撤销和 WinForms 队列。两种模式都不启动 Office。目标机无需 Rust 工具链，详见[Windows 验收包说明](windows-com-smoke.md)。

### 宿主验收

**Windows 实机验收**请使用断网的临时测试账户。以下命令会在私有桌面启动新建的隐藏实例，核对宿主位数和窗口归属。两份同名合成文档用于检查切换、中止、手动重试和连续撤销。另一份混排文档用于验证合并表格、页眉页脚、文本框、已有修订、三种视图和三份导出副本的重新打开。可加 `-ExportOnly` 单测混排与导出。测试无需注册插件，配置、日志和翻译服务均在内存中模拟。

```powershell
.\tests\offline-com-smoke.ps1 -HostApp Word
.\tests\offline-com-smoke.ps1 -HostApp WPS
```

**Windows 嵌入窗格**可先在 64 位 PowerShell 运行 `.\tests\embedded-pane-smoke.ps1 -CompileOnly`，只编译两种探针和驱动，不注册插件或启动 Office。实测请使用可丢弃的测试环境。运行 `.\tests\embedded-pane-smoke.ps1 -HostApp Both` 会临时注册独立测试插件，在私有桌面核对打开、隐藏、重开、键盘导航、中止、定位与取消重试。Word 使用功能区按钮，WPS 默认调用按钮回调。64 位 WPS 12.1.0.29670 可追加 `-ClickWpsRibbon`，向实际功能区发送鼠标消息并验证三次按钮回调。详见[宿主验收步骤](host-tests.md)。

**macOS 和 Linux 离线验收**可在开发机执行 `python3 tests/prepare-wps-jsapi-smoke.py --bundle DtJsapiSmoke.zip`。有 Node.js 22 或更新版本时，可先用 `python3 DtJsapiSmoke.zip --self-test` 在模拟宿主中验证生成的插件。实机验收只需 Python 3 和 WPS 文字，按[验收包说明](wps-jsapi-smoke.md)分别检查原生与屏蔽 `DocID` 两种模式下的并发请求、切换文档、迟到写入和重开保护。仓库回归使用 `python3 tests/test_wps_jsapi_kit.py`。

安装了 Edge 和 `playwright-core` 时，可用 `node tests/pane-edge.cjs` 检查独立面板的键盘顺序和窄窗布局，也可在命令末尾指定构建后的 `dist/wps-js/DocTranslator_1.0.0/taskpane.html`。旧的 `tests/live-com-smoke.ps1` 还会检查已注册插件、尝试联网并改写当前用户的 DPAPI 配置文件，仅限使用可丢弃的测试配置。

## 引擎与文本处理

Windows 插件调用编译后的 Rust 核心 `doc_translator_core.dll`，WPS 网页面板使用 JavaScript 实现。

- Windows 核心在 [providers.rs](../rust-core/src/providers.rs) 中构建请求并解析响应，支持 OpenAI 兼容接口、Claude、Gemini、Azure OpenAI 等协议。针对部分推理模型调整请求参数，从回复中去掉 `<think>` 块。百度、腾讯和有道等接口的请求签名会调用 [crypto_sign.rs](../rust-core/src/crypto_sign.rs) 中的函数。
- [glossary.rs](../rust-core/src/glossary.rs) 支持双列 CSV 和 `原文 => 译文`，按 ASCII 词边界匹配英文术语，避免用 `AI` 替换 `said` 中的字母。[inline_tags.rs](../rust-core/src/inline_tags.rs) 用 `<sN>` 标记段内样式。长段按引擎的字节或字符限制切分。
- 无需前文的重复段落可共享同一请求。遇到 HTTP 429 时，队列会等待后重试，并读取 `Retry-After`。Windows 端见 [TranslatorPaneControl.cs](../win-com/TranslatorPaneControl.cs)，WPS 网页面板见 [translator-queue.js](../core/src/engine/translator-queue.js)。
- WPS 网页面板通过 [host-bridge.js](../core/src/bridge/host-bridge.js) 请求服务。本机代理设置了 `PROXY_TOKEN` 时，在「引擎配置」填写相同的令牌。令牌只放入代理请求的 `X-Proxy-Token` 头中，带令牌的请求遇到重定向会停止。直连服务时不附加该令牌。

## 回写保护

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
