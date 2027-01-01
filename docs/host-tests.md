# 桌面宿主离线验收

以下测试都不需要真实翻译服务。要启动 Word 或 WPS 实机验收时，请使用断网、无私人文档和密钥的临时账户。桌面软件可能保留最近文件、自动恢复副本或宿主设置。每次只运行一组宿主测试，结束后丢弃测试环境。

## Windows 双架构离线回归

在具备 Windows 构建依赖的开发机上，从仓库根目录运行以下命令。脚本不启动 Word 或 WPS，不注册插件，也不读取已保存的翻译配置。

```powershell
.\build.ps1 -RequireX86
.\tests\native-arch-smoke.ps1 -RequireX86
```

`-RequireX86` 要求 x64 和 x86 均通过。两种架构都应输出以下检查的 `[PASS]`，脚本退出码为 0。预期拦截可能打印 `Active document changed` 等提示。

| 范围 | 核对内容 |
| --- | --- |
| 正式 DLL 和 Rust 核心 | 用内存文档检查旧编号失效、写前切换、只读、原文变化和单元格尾标。单独使用 `127.0.0.1` 的随机端口验证拒绝发送时没有连接，放行时只发一次并读出 2 秒的 `Retry-After`。无批次的请求也可正常完成。 |
| WinForms 批量队列 | 使用实际窗格源码与对应架构的 Rust 核心，模拟宿主、翻译服务、配置和日志。翻译三段，并发数设为 2。已发两条后切换、关闭、同路径重开、变为只读或重新扫描，剩余一条不再发出，两条迟到回复均不写入。长段下一块、术语表回退和 429 重试也须核对文档。 |
| 重试与缓存 | 切到 B 后不能重试，回到仍打开的 A 可定位并重新请求失败段。只有已写入的译文可供后续批次复用。保存配置后，原批次的迟到回复不能填入新缓存。没有文档时，仍可使用划词助手和测试连接。 |
| 多窗格撤销 | A 和 B 先后启动，交换结束顺序。再分别在 A 读取撤销对象、开启撤销记录时启动 B。四种情况下 A 均无迟到写入，B 的两次写入均在同一撤销组内。 |

## Windows 离线包与真实文档测试

在开发机完成双架构构建后，先运行打包回归，再生成一个新的 ZIP。打包回归检查重复生成、拒绝覆盖、文件清单、逐字节比对、解压运行和核心架构。打包与回归均不启动 Office。

```powershell
.\tests\windows-com-kit-smoke.ps1
.\tests\offline-com-smoke.ps1 -Bundle DtWindowsSmoke.zip
```

将 ZIP 和命令输出的 SHA-256 值带到测试机。使用 `Get-FileHash -LiteralPath .\DtWindowsSmoke.zip -Algorithm SHA256` 核对收到的文件。不同版本的 PowerShell 可能采用不同的压缩方式，即使内容相同，重新打包的校验值也可能不同。

完整解压后，按[Windows 验收包说明](windows-com-smoke.md)运行以下命令。第一条只核对私有桌面、临时窗口和 Rust 核心，第二条还会执行模拟队列测试。第三条会启动真实宿主，只在隔离测试账户中运行。

```powershell
.\tests\offline-com-smoke.ps1 -SelfTest
.\tests\offline-com-smoke.ps1 -SelfTest -IncludeQueue
.\tests\offline-com-smoke.ps1 -HostApp Both
```

`-HostApp` 可单选 `Word` 或 `WPS`。测试程序先核对私有桌面，再创建隐藏实例，检查窗口所属进程和宿主架构。三段并发用例在 A 发起翻译，切到 B 后返回第一条译文，再切回 A 返回第二条。旧批次应只发出两条请求、写入零段。手动重试应重新发出三条、写入三段，一次撤销还原 A，B 始终不变。

多窗格用例使用同一应用和适配器。先让 A 在 B 两个单元格的写入之间结束，再让 B 先结束。两轮中 A 都不应改变，B 的两处修改都应能一次撤销。

最后在等待首条回复时关闭 B 并原路径重开。旧批次不得继续发送、写入、定位或重试。重新选择右侧单元格翻译应只写入一处，一次撤销恢复 B。以上批量用例与双架构回归共用检查逻辑。此脚本使用独立 WinForms 控件，功能区和嵌入行为由下一节单独验收。

## Windows 嵌入窗格

在交互式 Windows 会话中使用 64 位 PowerShell 和 64 位 Word 或 WPS 文字。在仓库根目录执行以下命令。`-HostApp` 也可以单选 `Word` 或 `WPS`。

```powershell
.\build.ps1
.\tests\embedded-pane-smoke.ps1 -HostApp Both
# 在下述 WPS 版本上验证实际按钮
.\tests\embedded-pane-smoke.ps1 -HostApp WPS -ClickWpsRibbon
```

脚本从源码编译测试副本，用内存替代配置、日志和网络请求。在 HKCU 临时注册随机的 `DtPaneTest…` 类和加载项，禁用自动加载。测试 WPS 时只把该测试标识加入 `AddinsWL`。测试结束时移除这些注册项。

Word 通过 UI Automation 选中「文档翻译」，定位唯一的「翻译面板」按钮。直接用 `Invoke` 时，Word 有时会让焦点停在可见的功能区。测试改为向按钮所在的私有窗口发送鼠标消息，并核对 `3 BtnDtToggle callbacks`。

Windows WPS 默认直接调用按钮绑定的 `OnTogglePane`，输出 `WPS ribbon callback`。需要检查 WPS 实际按钮时，可按版本选择以下方式。

- **64 位 WPS 文字 12.1.0.29670** 可在 `-HostApp WPS` 或 `-HostApp Both` 后加 `-ClickWpsRibbon`。这版 WPS 没有向 UI Automation 暴露单个按钮。测试探针先核对宿主及同目录下已加载的 Qt 5.12.12.0，在宿主界面线程按文字和提示定位选项卡和按钮。连续两次命中同一位置后，仅向私有桌面中的功能区窗口发送鼠标移动、按下、松开消息。输出应有 `WPS ribbon mouse messages` 和 `3 BtnDtToggle callbacks`。版本不符、目标不唯一或未收到对应回调都会导致测试失败，不会自动改用默认方式。
- **其他版本**可在测试文档中选中一段文字，点击「文档翻译 → 翻译面板」。用 Tab 移到「翻译选中区域」，再点「翻译面板」隐藏。检查原选区仍在，按右方向键能收起选区。重新选中这段文字并打开面板，核对焦点回到界面语言按钮。

| 验收项 | 操作与通过条件 |
| --- | --- |
| 进入窗格 | 在私有桌面启动新的空白实例，创建两个同名文件。检查窗格的进程和顶层窗口归属，浮窗不算通过。 |
| 隐藏与重开 | 从界面语言按钮按 Tab 到「翻译选中区域」。隐藏后焦点回到打开功能区前的编辑控件，原选区不变。向该控件发送右方向键，确认选区收起，再选回原文。重开后应是同一窗格，焦点回到界面语言按钮。 |
| 键盘导航 | 焦点从界面语言按钮开始，经引擎和语言、翻译、视图、导出到还原。Tab 前进，Shift+Tab 逐项退回。空格打开还原确认，Esc 取消后仍在还原按钮。 |
| 中止 | 从选区翻译开始，焦点转到中止按钮。按 Esc 后才返回模拟译文，两份文件均无变化。重复一次，先用 Tab 移到其他控件，确认焦点留在那里。 |
| 定位与重试 | A 发出请求后切至 B 再返回译文。旧请求写入 0 段，在 B 定位无效。切回 A 可定位到原段落。选择「直接替换原文」后重试，按 Esc 取消后保留失败记录，新增请求和写入均为 0。 |

按键仅发给私有桌面的测试控件。Shift+Tab 通过该宿主线程的修饰键状态和 WinForms 按键预处理验证。测试探针负责读取焦点、控制响应时机、选中失败项和设置替换方式。探针和 WPS 功能区定位代码均不会编入生产插件。

手动复核时，请先把插入位置设为原段落正下方，避免上次保存的「直接替换原文」设置提前触发确认。翻译时先按 Tab 移开焦点，再按 Esc。确认没有抢回焦点后，另外对失败段选择「直接替换原文」并取消重试。Windows 的还原和替换确认应默认选中取消。

## WPS JSAPI 文档身份

请在独立的 macOS 或 Linux 测试账户中使用合成文档。完整步骤、两轮结果和记录表见[离线验收包说明](wps-jsapi-smoke.md)。

**在仓库中准备**时，先退出该账户的 WPS，再运行以下命令。省略 `--stage` 可仅生成文件，原有的 `python3 tests/prepare-wps-jsapi-smoke.py "$HOME"` 仍可使用。

```bash
python3 tests/prepare-wps-jsapi-smoke.py --stage "$HOME"
```

**在另一台电脑验收**时，先在开发机生成便携包。输出文件须为新文件。第二条命令是可选的模拟自检，需要 Python 3 和 Node.js 22 或更新版本。它在临时目录生成并运行测试插件，不会启动 WPS 或安装加载项。将 ZIP 和校验值带到目标机，核对 SHA-256 后在独立账户执行第三条命令，无须 Node.js 或解压。

```bash
python3 tests/prepare-wps-jsapi-smoke.py --bundle DtJsapiSmoke.zip
python3 DtJsapiSmoke.zip --self-test
python3 DtJsapiSmoke.zip --stage "$HOME"
```

`--stage` 仅在测试账户中创建新的 `jsaddons`。已有插件目录或目录经过链接时，程序停止。使用输出路径下的 `A/fixture.docx`，依次验证「核对文档」和「屏蔽 DocID」，两轮之间关闭合成文档且不保存。

`[BLOCKED]` 表示无法确认原窗口，已验证安全停止，未完成实机验收。每轮 `[PASS]` 应记录 4 次模拟请求，实际翻译服务请求 0 次。扫描三段，并发数设为 2，先发 2 条直连请求，切到 B 后才返回首条，切回 A 再返回另一条。第三条未发且迟到写入 0 段。然后用模拟代理重试，发出 1 条后关闭 A 并原路径重开。两条排队请求均未发，旧段落不能写入、定位、重试或开启撤销组。重新扫描后再发 1 条直连请求，仅更新 A 的右侧单元格。

开发机可用 `python3 tests/test_wps_jsapi_kit.py` 检查离线包、路径保护及生成的插件。该回归需要 Node 22 和 Python 3，使用模拟宿主，不会启动 WPS。

另用 `node --test tests/translator-engine.test.js tests/proxy.test.mjs` 检查面板队列、长段分块、限流重试、并发回复和代理请求头。安装了 Edge 和 `playwright-core` 后，用 `node tests/pane-edge.cjs` 和 `node tests/pane-edge.cjs dist/wps-js/DocTranslator_1.0.0/taskpane.html` 分别验证源码和打包面板。浏览器测试使用合成选区和模拟请求，先核对切换后只发出第一段，再检查切回原文档可手动重试，同路径重开仍须重新扫描。
