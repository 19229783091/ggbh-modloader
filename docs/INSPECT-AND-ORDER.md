# 体检与加载顺序（只读层）

管理器新增的两块能力，都不碰引擎、不激活 Mod：

1. **Mod 体检**：点列表里的条目 →「体检（只读）」，静态分析这个 Mod 的构成、
   程序集、资源包和加密资源，给出一份兼容风险报告；
2. **加载顺序**：顶部「自动排序」按依赖和内容类型重排，条目菜单里可以手动
   上移/下移，也可以「钉住」让自动排序绕开它。

## 体检能看到什么

页面来自 `analysis/` 下的四个探针（纯 Java，无第三方依赖）：

| 探针 | 读什么 | 能回答的问题 |
|---|---|---|
| `ModInspector` | 目录树、扩展名、体积 | 这个 Mod 由什么组成（代码/数据表/资源/加密资源各多少） |
| `PeMetadataProbe` | PE 头 → CLI 头 → `#Strings` 堆 | 是不是可加载的托管 DLL、CLR 版本、有没有引用 Harmony、引用了哪些游戏接口 |
| `BundleProbe` | `.ab` 文件头 | 是不是 `UnityFS` 包、出包时的 Unity 版本 |
| `CryptoProbe` | `assert*.bin` 前 4 KB | 用登记表里的 AES 配置能不能解出已知明文头（PE / UnityFS / JSON） |

报告会落盘到仓库条目的 `inspect.json`，下次进同一个 Mod 时不用重新扫。

### 风险等级的算法

`CompatCatalog.riskLevel()` 是启发式，不是结论：

- 引用游戏接口 ≥ 8 个 → +2；≥ 3 个 → +1；
- 引用了 Harmony → +1（说明它在跑补丁）；
- 有加密资源解不开 → +1（可能 key 随版本变了）。

封顶「高」。报告里明确写了这只是静态体检，**不能证明运行时一定可用**。

### 为什么不做资源包深度解析

`BundleProbe` 故意只看文件头。实测这批 Mod 的 `.ab` 出自多个出包工具，
头部里的字符串区和块信息偏移并不统一（例如 `5.x.x` 兼容标记 + 真实版本串并存），
写死解析器会让体检结果随包而异、误报率高。体检的目的只是判断"这个包是给哪版
Unity 出的"，没必要冒这个风险。

## 加载顺序怎么算

`ModOrderEngine` 三层规则，优先级从高到低：

1. **钉住**（`pinned`）：手动固定的条目占住自己当前的槽位，自动排序不再动它；
2. **显式依赖**：Mod 根目录下放 `mod.order.json`：

   ```json
   {
     "priority": 10,
     "prerequisite": ["某个前置 Mod 的标题或 id"]
   }
   ```

   `prerequisite` 里的引用按 `id` 精确匹配，匹配不到再按标题（忽略大小写）。
   依赖关系做拓扑排序；**检测到环会报错并退回类型排序**，不会静默乱排。

3. **启发式分层**（没有声明的 Mod）：

   | 层 | 判据 | 为什么在这层 |
   |---|---|---|
   | 0 框架 | 只带 `ModCode/` | 别人的补丁常常依赖它的类型/入口，必须先加载 |
   | 1 核心补丁 | 带 `ModAssets/`（`assert*.bin`） | 改的是资源容器的基线 |
   | 2 数据表 | 带 `ModExcel/` | 覆盖配置表，应压过基线 |
   | 3 资源 | 带 `ModRes/` | 立绘/声音等，通常最后覆盖 |
   | 4 其它 | 都没有 | 兜底 |

   同一资源被多个 Mod 覆盖时，**越靠后覆盖越新**，所以"更靠内容侧"的排后面。

顺序写回每个条目 `entry.json` 的 `order` 字段，列表按 `order` 展示。

### 已知限制（必须说清）

- 我们只能保证**管理器里的顺序**。游戏侧真正生效的顺序由 `GetLoadOrderData()`
  决定，激活目录是 `ModExportData/MB_<sha256>`（hash 随机），顺序是否被游戏按
  目录名/创建顺序枚举，**还没在真机上核对**；
- 核实方法：构建后在管理器里「查看日志」，调 `ModDiagnostics.DumpLoadOrder`
  会打印 `GetLoadOrderData().mods` 的 id 顺序，和 `entry.json` 的 `order` 对照；
- 游戏自带的 `UserModOrderSupport.dll`（`GGBH.ModBridge.Ordering`，
  `UserOrderPlan`：`orderedIds`/`edges`/`prerequisite`/`dependent`/`priority`）
  说明厂商本来就有顺序计划机制，后续可以把我们的计划对接到它的 JSON schema，
  而不是只停留在管理器 UI。

## 非标准包的导入

导入时如果没有 `ModExportData.cache`（作者只发了 `ModAssets/`、`ModRes/` 目录），
现在也会收进仓库，但标记为**非标准包**：

- 体检、排序、删除都照常；
- **不允许激活**——游戏只认带 cache 的目录，`setEnabled` 会直接拒绝并提示；
- 列表里会显示「非标准包」字样。
