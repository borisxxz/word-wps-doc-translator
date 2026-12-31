# 桌面宿主离线验收

使用断网、无私人文档和密钥的临时账户。桌面软件可能保留最近文件、自动恢复副本或宿主设置。每次只运行一组宿主测试，结束后丢弃测试环境。下面的测试不需要真实翻译服务。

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

**在另一台电脑验收**时，可先在开发机生成便携包。输出文件须为新文件。将 ZIP 带到目标机器后，无需下载依赖或解压，在目标机执行第二条命令。

```bash
python3 tests/prepare-wps-jsapi-smoke.py --bundle DtJsapiSmoke.zip
python3 DtJsapiSmoke.zip --stage "$HOME"
```

`--stage` 仅在测试账户中创建新的 `jsaddons`。已有插件目录或目录经过链接时，程序停止。使用输出路径下的 `A/fixture.docx`，依次验证「核对文档」和「屏蔽 DocID」，两轮之间关闭合成文档且不保存。

`[BLOCKED]` 表示无法确认原窗口，已验证安全停止，未完成实机验收。每轮 `[PASS]` 都应记录模拟直连和模拟代理各 1 次，实际翻译服务请求 0 次。在 B 活动和同路径重开 A 后，分别拦截旧批次的后续请求、写入、定位、重试和撤销组。重新扫描后仅更新 A 的右侧单元格。

开发机可用 `python3 tests/test_wps_jsapi_kit.py` 检查离线包、路径保护及生成的插件。该回归需要 Node 22 和 Python 3，使用模拟宿主，不会启动 WPS。

另用 `node --test tests/translator-engine.test.js tests/proxy.test.mjs` 检查面板队列、长段分块、限流重试、并发回复和代理请求头。安装了 Edge 和 `playwright-core` 后，用 `node tests/pane-edge.cjs` 和 `node tests/pane-edge.cjs dist/wps-js/DocTranslator_1.0.0/taskpane.html` 分别验证源码和打包面板。浏览器测试使用合成选区和模拟请求，先核对切换后只发出第一段，再检查切回原文档可手动重试，同路径重开仍须重新扫描。
