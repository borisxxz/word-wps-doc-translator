# Windows x64 正式版发布与恢复

## 只读核对

在仓库根目录用 Python 3 运行以下命令。它只读取公开文件，既不需要登录，也不会启动安装程序或修改任何版本。

```bash
python -B scripts/mirror_release.py verify --tag v1.3.0
```

检查器核对 GitHub 的两个附件、大小、SHA-256 和清单内容，再从 CNB 公开地址逐字节比对。给 `--commit` 传入完整的提交 SHA 可同时检查 GitHub 标签指向。旧版清单的 CRLF 和新版的 LF 都可读取，镜像保留原始字节。成功时会输出两行 `Verified` 和各自的摘要。

也可在 GitHub 的 Actions 页面手动运行 Release，选择 `main`，填入已发布标签，保留默认勾选的「只读核对」。此模式不构建安装包，也不会给 Git 步骤传入 CNB 写入令牌。需要从已推送的标签补发时，再取消勾选。

## 下次发布

1. 在 `main` 更新安装程序版本、清单、README 和[版本说明](release-notes.md)。核对两端提交，等待主分支检查通过。仅发布经确认的 Windows x64 正式版本，格式为 `v主版本.次版本.修订号`。
2. 在目标提交创建一次附注标签。将同一个本地标签依次推向 GitHub 和 CNB。下方 PowerShell 示例使用现有远端 `origin`、`cnb` 和**已创建的新标签**。请先核实远端、分支和标签对象，再执行推送。

   ```powershell
   $tag = Read-Host '本次已确认的新标签'
   if ($tag -cnotmatch '^v[0-9]+\.[0-9]+\.[0-9]+$') { throw '请检查版本号' }
   git show --no-patch "refs/tags/$tag"
   if ($LASTEXITCODE) { throw '未找到本地标签' }
   git push origin "refs/tags/$tag"
   if ($LASTEXITCODE) { throw 'GitHub 标签推送失败' }
   git push cnb "refs/tags/$tag"
   if ($LASTEXITCODE) { throw 'CNB 标签推送失败' }
   ```

3. [GitHub Release 工作流](../.github/workflows/release.yml) 解析实际标签并确认提交属于 `main`。新版本从该提交构建，运行测试后通过 [GitHub CLI](https://cli.github.com/manual/gh_release_create) 发布安装包和 `SHA256SUMS.txt`。已公开的正式版直接复用。若有重名草稿或预发布版，流程停止并要求核对。
4. [CNB 构建](../.cnb.yml) 响应 [`tag_push` 事件](https://docs.cnb.cool/zh/build/trigger-rule.html)，使用[构建期间的临时令牌](https://docs.cnb.cool/zh/build/build-in-env.html)读取标签并写入当前仓库的 Release。它最多等待约 15 分钟获取 GitHub 公开附件。两端的标签对象和提交必须一致。新版本先建草稿，核对两个附件后公开。只有 GitHub 最新版才会在 CNB 同步标为最新。
5. 在 GitHub 工作流摘要检查两个 `Verified` 结果。CNB 也会独立核对公开下载。若镜像任务失败，GitHub 已发布的版本仍然可用。请保留原标签和已上传的文件。

**只推 GitHub 的可选配置**。如果需要 GitHub 代推代码和标签，请在 GitHub 仓库的 Actions secrets 配置 `CNB_TOKEN`。使用[仅授权目标仓库的 CNB 访问令牌](https://docs.cnb.cool/zh/guide/access-token.html)，授予 `repo-code:rw` 与 `repo-release:rw`。GitHub 的凭据只供 Git 步骤使用。该步骤只做快进同步，若 CNB 的 `main` 已包含发布提交则保留其进度。默认推向 `boris007/word-wps-doc-translator`，可用仓库变量 `CNB_REPO` 指定其他目标。若更换 GitHub 源仓库，也要调整 CNB 同步命令的 `--source`。不要把个人登录凭据粘贴进仓库、日志或 Issue。

## 失败时从哪里继续

| 现象 | 恢复方法 |
| --- | --- |
| GitHub 已发布，CNB 找不到标签 | 从持有原标签的本地仓库补推同一个标签到 CNB。不要按同名重新打标签。若两端对象不同，先核查历史，勿强推。 |
| GitHub 构建尚未结束，CNB 等待超时 | 先查看 GitHub Release。确认正式附件齐全后，在 CNB 重新运行该标签的构建。 |
| CNB 草稿已存在或只确认了一个附件 | 重新运行原 CNB 标签构建。脚本只接续自己标记的草稿，跳过摘要一致的文件，补传缺失项。手工草稿、预发布、已有文件不一致或设置了过期时间都会中止。 |
| CNB 构建成功，GitHub 核对超时 | 先运行上面的只读命令，再重跑 GitHub 失败的镜像任务。也可从 `main` 手动运行 Release 工作流并填入已发布标签。重跑 GitHub 不会为已存在的 CNB 标签重新触发 `tag_push`。 |
| 下载摘要不同或安装包内容有误 | 检查两端发布记录与原始构建附件。保留现有文件用于核对，修复另发新版本。 |

标签构建使用该标签里的流水线配置。`v1.3.0` 发布时尚无 CNB 标签同步任务，现有版本可直接只读核对。不要为了验证新流程重新发布旧版。

## 离线回归

```bash
python -B tests/test_mirror_release.py -v
```

测试使用模拟的服务响应。Linux 上还会使用 Git 和 Bash 在临时仓库里检查标签冲突、主分支分叉、重复同步与缺少令牌等情况，Git 只允许本地文件传输。
