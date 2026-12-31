# 桌面宿主离线验收

使用断网、无私人文档和密钥的临时账户。桌面软件可能保留最近文件、自动恢复副本或宿主设置。每次只运行一组宿主测试，结束后丢弃测试环境。下面的测试不需要真实翻译服务。

## Windows 嵌入窗格

在交互式 Windows 会话中使用 64 位 PowerShell 和 64 位 Word 或 WPS 文字。在仓库根目录执行以下命令。`-HostApp` 也可以单选 `Word` 或 `WPS`。

```powershell
.\build.ps1
.\tests\embedded-pane-smoke.ps1 -HostApp Both
```

脚本从源码编译测试副本，用内存替代配置、日志和网络请求。在 HKCU 临时注册随机的 `DtPaneTest…` 类和加载项，禁用自动加载。测试 WPS 时只把该测试标识加入 `AddinsWL`。测试结束时移除这些注册项。

| 验收项 | 操作与通过条件 |
| --- | --- |
| 进入窗格 | 在私有桌面启动新的空白实例，创建两个同名文件。Word 使用 UI Automation 调用「文档翻译 → 翻译面板」。Windows WPS 的功能区未向 UI Automation 暴露按钮，测试直接调用绑定的 `OnTogglePane`。检查窗格的进程和顶层窗口归属，浮窗不算通过。 |
| 键盘导航 | 焦点从界面语言按钮开始，经引擎和语言、翻译、视图、导出到还原。Tab 前进，Shift+Tab 逐项退回。空格打开还原确认，Esc 取消后仍在还原按钮。 |
| 中止 | 从选区翻译开始，焦点转到中止按钮。按 Esc 后才返回模拟译文，两份文件均无变化。重复一次，先用 Tab 移到其他控件，确认焦点留在那里。 |
| 定位与重试 | A 发出请求后切至 B 再返回译文。旧请求写入 0 段，在 B 定位无效。切回 A 可定位到原段落。选择「直接替换原文」后重试，按 Esc 取消后保留失败记录，新增请求和写入均为 0。 |

按键仅发给私有桌面的测试控件。Shift+Tab 通过该宿主线程的修饰键状态和 WinForms 按键预处理验证。测试探针负责读取焦点、控制响应时机、选中失败项和设置替换方式。它不会编入生产插件。Windows WPS 的实际功能区按钮仍需在图形界面单独核对。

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
