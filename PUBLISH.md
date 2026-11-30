# 发布到 GitHub：需要准备什么

本文件是上传前的操作清单。仓库已经完成敏感信息清理与自检，**尚未提交、尚未推送**。

## 1. 你需要准备的

| 项目 | 说明 |
|---|---|
| GitHub 账号 | 建议开启 2FA |
| 认证方式（二选一） | ① SSH key：`ssh-keygen -t ed25519` 后把公钥加到 GitHub；② Personal Access Token（classic，勾 `repo`；或 fine-grained 只给目标仓库 Contents 读写） |
| 仓库名 | 例如 `ggbh-modloader`，公开/私有自定 |
| 许可证选择 | 没有许可证时默认“保留所有权利”。常见选择：MIT（最宽松）、Apache-2.0（含专利授权）、GPL-3.0（衍生必须开源） |
| 作者信息 | `git config user.name` / `user.email`（提交记录可见） |

不需要：Git LFS（仓库已排除大二进制）、CI、Docker。

## 2. 已经替你处理好的

- 排除游戏资源与运行时载荷：`app/src/main/assets/modbridge/runtime.zip`（含 32MB 游戏代理
  `Assembly-CSharp.dll`，不可再分发）、`jniLibs/`、所有 `*.dll/*.so/*.apk`。
- 排除签名材料：`*.keystore/*.jks/*.p12/*.pem`；`tools/04-build.sh` 已改为从
  `GGBH_KS_PASS` 环境变量读取口令，源码内不再有明文密码。
- 排除内部取证与构建快照：`evidence/`、`tools/compat-rewrite/source.tar*`。
- 排除构建中间产物：`build/`、`bin/`、`obj/`、`.gradle/`、`local.properties`。
- 旧开发记录移入 `docs/README-history.md`，根目录 `README.md` 换成对外版本。
- 新增 `tools/preflight-publish.sh`：检查大文件、禁止扩展名、口令与公网 IP。
  当前 89 个跟踪文件自检 **PASS**。

## 3. 提交与推送

```bash
cd modloader

# 首次配置（只需一次）
git config user.name  "你的名字"
git config user.email "you@example.com"

# 自检（必须 PASS）
bash tools/preflight-publish.sh

# 提交
git add -A
git commit -m "Initial public source: Android ModLoader for Guigubahuang"

# 方式 A：已安装 gh
gh repo create <你的用户名>/ggbh-modloader --public --source=. --remote=origin --push

# 方式 B：网页建空仓库后
git remote add origin git@github.com:<你的用户名>/ggbh-modloader.git
git push -u origin main
```

推送前建议先建**私有**仓库，在网页上抽查 `runtime/`、`tools/`、`.gitignore` 是否符合预期，再转公开。

## 4. 提交前最后三眼

```bash
git status --short                 # 只应出现源码/文档
git ls-files | wc -l               # 当前 89
git ls-files -s | awk '$1!="100644" && $1!="100755"'   # 不应有子模块/异常模式
du -sh .git                        # 应在几 MB 内
```

若曾误提交敏感文件，仅删除文件不够，必须改写历史（`git filter-repo`）并作废已泄露的密钥。

## 5. 许可证

选择后把对应文本保存为 `LICENSE`，并在 `README.md` 的“许可与第三方”一节写明。
MIT 模板（替换年份与姓名）：

```text
MIT License

Copyright (c) 2026 <你的名字>

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

第三方依赖许可证（分发构建产物时需要一并附带）：

| 组件 | 许可证 |
|---|---|
| Il2CppInterop | MIT |
| Harmony / MonoMod | MIT |
| Dobby | Apache-2.0 |
| And64InlineHook | MIT |
| .NET Runtime | MIT |

## 6. 公开仓库不包含、也不应补充的内容

- 游戏 APK、`libil2cpp.so`、`global-metadata.dat`、`resources.arsc`、`res/`。
- 原版管理器 `classes*.dex`、`libggbhbridge.so`、`BridgeRuntime.dll` 等私有二进制。
- 游戏运行时底座 `runtime.zip` 与其中的游戏代理 DLL。
- 用户 Mod、存档、账号信息、签名密钥。

这些文件属于游戏版权方或用户个人数据，公开仓库只保留加载器自身实现。
