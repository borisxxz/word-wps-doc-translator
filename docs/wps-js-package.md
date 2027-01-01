# WPS 文字网页插件 · macOS / Linux

这个 ZIP 包含实际翻译插件和可选的本地代理。使用在线翻译引擎时，选中的内容会发给所选服务。仅测试宿主兼容性时请使用独立的 `DtJsapiSmoke.zip` 验收包。

## 安装

需要支持 JS 加载项的 WPS 文字、Bash 和 Python 3.9 或更新版本。先核对 ZIP 与同一批次提供的 SHA-256 值，解压到空目录。完全退出 WPS，进入包含 `installers` 和 `dist` 的解压目录，执行以下命令。

```bash
bash installers/install-wps-js.sh
```

重新启动 WPS 文字，在「文档翻译」选项卡打开面板。WPS 内部登记名仍为 `DocTranslator_1.0.0`，与外层候选包或预览包的版本号分别管理。

脚本仅处理当前用户的插件文件。在 `publish.xml` 中更新同名、同版本的文字插件条目。已有的其他插件和目录中的额外文件会保留。配置无法解析、目标是链接或文件不完整时，先检查错误提示和原配置，避免手动清空插件目录。

| 系统 | 当前用户的插件目录 |
| --- | --- |
| macOS | `~/Library/Containers/com.kingsoft.wpsoffice.mac/Data/.kingsoft/wps/jsaddons` |
| Linux | `~/.local/share/Kingsoft/wps/jsaddons` |

## 可选的本机代理

当所选翻译服务不支持浏览器跨域请求时，可用 Node.js 22 或更新版本运行以下命令。使用代理期间保持该终端运行。

```bash
node dist/wps-js/DocTranslator_1.0.0/proxy.mjs
```

在引擎配置中填入 `http://127.0.0.1:18923/proxy`。如果启动前配置了 `PROXY_TOKEN`，请在面板中填入相同的令牌。

## 卸载

完全退出 WPS，回到解压目录执行以下命令。重新启动 WPS 后生效。

```bash
bash installers/uninstall-wps-js.sh
```

本包不含 Windows COM 插件。测试状态和已知限制请参阅[项目版本说明](https://github.com/borisxxz/word-wps-doc-translator/blob/main/docs/release-notes.md)。
