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

使用 Python 3 和独立的 WPS 文字测试账户。退出该账户的 WPS，再运行准备脚本。它在指定目录下新建随机子目录，生成两个同名 DOCX 和独立的 `DtJsapiSmoke` 加载项，使用仓库中的 JSAPI 适配器。脚本只准备文件。

```bash
lab=$(python3 tests/prepare-wps-jsapi-smoke.py "$HOME")
printf "%s\n" "$lab"
```

把生成的 `jsaddons` 目录放入临时账户的 WPS 插件目录。下面的命令沿用项目安装脚本中的路径，仅在目标不存在时复制。若已有 `jsaddons`，请改用空白环境，保留现有的 `publish.xml`。

```bash
case "$(uname -s)" in
  Linux) base="$HOME/.local/share/Kingsoft/wps" ;;
  Darwin) base="$HOME/Library/Containers/com.kingsoft.wpsoffice.mac/Data/.kingsoft/wps" ;;
  *) base="" ;;
esac
if [ -n "$base" ] && [ -n "$lab" ] && [ -d "$lab/jsaddons" ] && [ ! -e "$base/jsaddons" ]; then
  mkdir -p "$base" && cp -R "$lab/jsaddons" "$base/jsaddons"
else
  echo "未复制测试插件，请检查系统、准备结果及目标目录。"
fi
```

1. 只打开 `$lab/A/fixture.docx`，不编辑。确认加载的是刚生成的 `DtJsapiSmoke`。选择「JSAPI 验收 → 核对文档」。
2. 等待 `[PASS]` 或 `[FAIL]` 提示。正常情况下仅 A 的右侧单元格从 `Right A` 变为 `Fresh`。关闭两份文档，不保存。
3. 重新只打开 A，选择「JSAPI 验收 → 屏蔽 DocID」。这一轮只对适配器隐藏 `DocID`，每次读取活动文档时返回新包装对象，窗口、选区和范围仍由 WPS 提供。测试结束后也不保存。

两轮都检查同名切换、切回定位、关闭后从同一路径重新打开。B 活动及 A 重开后，旧编号的写入、定位、重试和原批次的撤销组请求都必须被拦截。重新扫描后只写入 A 的右侧单元格。测试会检查生成路径、文档数量、原文和保存状态。若 WPS 恢复了未保存的副本，先关闭副本并打开原始合成文件。
