# 最小总耗时路径计算

参考 `E:\project\CudaObj\CudaObj-01\CudaObj-01` 的 `MainApp/PathCal.cs`：每个 FP 起点计算到全部计算节点的最小耗时前驱，按起点依次写出。新项目直接读取 ArgumentMap.Export 的 `road/`、`tag/`、`fp/` 和 `manifest.json`，使用 ArgumentMap 平面网格坐标。

## 运行

读取器支持导出格式 2、数据库架构 38 和 39。架构 39 仅增加 LN8 集合括号，路径使用的道路、Cross 和 FP 格式保持兼容；其他架构仍须明确验证后才能接入。版本兼容不会跳过文件清单、SHA-256、几何及连通性检查。

先在 WPF 中完成 K/J 并保存地图，再运行 `E:\project\ArgumentMap\Export.cmd` 导出数据。

双击 `E:\project\ArgumentMap\CalculatePaths.cmd`，或运行：

```powershell
& 'E:\project\ArgumentMap\CalculatePaths.cmd'
```

控制台先显示连通性结果。全部检查通过后提示“输入并行计算的数量”，输入后编译本机 CUDA 模块并开始计算；结束后等待按键。发布入口还有 `E:\publish\ArgumentMap\Calculate-Paths.cmd`。

这个数量是每批计算的 FP 起点位置数，所有位置仍会计算。例如 95 个关联位置、输入 40，就按 40、40、15 分三批。沿用旧输入规则：回车或无法解析为整数时默认 40，输入小于等于 0 时使用 10。CUDA 每批同时启动多个独立起点计算，结果仍按原位置排序写入；数量越大，需要的显存和内存越多。CPU 后端保留逐起点计算。检查不通过或使用 `-CheckOnly` 时不会询问数量。

脚本可用 `-BatchSize 20` 直接指定，不再询问；直接运行 .NET 控制台时对应 `--batch-size 20`。标准输入重定向时默认 40，可用 `--prompt-batch-size` 强制读取输入。

```powershell
# 只校验导出文件及连通性，不需要 CUDA。
powershell.exe -NoProfile -ExecutionPolicy Bypass -File E:\project\ArgumentMap\CalculatePaths.ps1 -CheckOnly

# CUDA 计算，并逐个起点与 CPU 结果交叉验证。
powershell.exe -NoProfile -ExecutionPolicy Bypass -File E:\project\ArgumentMap\CalculatePaths.ps1 -Verify

# 每批并行计算 20 个起点，不显示输入提示。
powershell.exe -NoProfile -ExecutionPolicy Bypass -File E:\project\ArgumentMap\CalculatePaths.ps1 -BatchSize 20

# 明确选择 CPU；不会悄悄从 CUDA 降级为 CPU。
powershell.exe -NoProfile -ExecutionPolicy Bypass -File E:\project\ArgumentMap\CalculatePaths.ps1 -Backend cpu

# 自定义导出数据目录和结果目录。
powershell.exe -NoProfile -ExecutionPolicy Bypass -File E:\project\ArgumentMap\CalculatePaths.ps1 -InputPath E:\DB\DBPublish -OutputPath E:\DB\PathResults
```

默认输入与输出都是 `E:\DB\DBPublish`。程序只读磁盘地图，不连接或修改数据库，不要求 Server/WPF 正在运行。退出码：0 成功，2 数据/连通性未通过，1 编译/计算/文件错误，130 用户取消。

需要可编译 .NET 8 项目的 SDK。CUDA 后端还需要 NVIDIA 显卡和驱动、CUDA Toolkit、Visual Studio C++ Build Tools；`Build-Cuda.ps1` 自动定位这些工具，不再硬编码旧项目的 DLL 路径。可以单独运行构建脚本，DLL 默认在 `native/bin`，随后 `dotnet build` 会复制到应用目录。

## WPF 显示路径

1. 在 WPF 完成 K/J 和保存，运行 `E:\project\ArgumentMap\Export.cmd`，再运行 `E:\publish\ArgumentMap\Calculate-Paths.cmd`；检查通过后输入并行数量，等待计算完成。
2. 关闭旧 WPF，通过 `E:\publish\ArgumentMap\Start-Wpf.cmd` 启动最新客户端（启动脚本会编译）。LN 面板及 LN 菜单都有“显示路径…”入口，另有“清除路径”。
3. 地图目录和路径结果目录默认都是 `E:\DB\DBPublish`。点击“加载结果”，输入 LN 编码查找，再选择起点、终点的具体线路位置；同一 LN 的多个位置分别列出，可以交换起终点。也可以点起点或终点旁的“地图选择…”：窗口暂时收起，点击地图上 LN 在线路上的投影圆点，窗口返回并回填该位置。选择期间投影点显示橙色圆圈，可拖动地图、滚轮缩放，Esc 取消并保留原选择；多个投影靠得太近时列出候选，需明确选择具体线路。
4. 点击“显示路径”：视图适配整条路线，橙色高亮带方向箭头，绿点为起点、红点为终点。显示的是线路关联点之间的最小耗时路线；补全所有中间折点，不连 LN 中心、不凭同一 LN 自动换线。状态栏给出整数耗时权重。

本次 WPF 运行期间，关闭路径窗口或显示路径后，已加载的结果、目录和起终点都会保留；再次打开可直接使用，不重复读文件或请求服务。“清除路径”只清除地图高亮。更新磁盘结果后点“重新加载”；更换目录或当前地图与缓存快照不一致时，需重新加载。退出 WPF 后内存缓存释放。

`CalculatedPaths` 只读取和还原结果，不调用任何路径 solver。它核验源地图哈希、结果清单、旧式传播算法标识、索引、前驱链、合法边、最短路条件和 FP 可达性。WPF 刷新当前地图并核对线路几何、方向、速度、Cross 状态及 LN 位置；快照不一致会拒绝显示。修改/加载地图或进入绘制后会清除旧高亮，避免误用。仅查看路径不需要本机运行 CUDA，也不写地图数据库。地图修改后需重新导出和计算。

## 连通性与耗时

1. 校验导出清单的 SHA-256、数量、文件集合、线路连续性、两侧 Cross 和 LN 关联。
   在连通性搜索之前按换线方向检查 Cross 入口：沿线路 A 到达 Cross，A 匹配 RoadCode1 时入口取 RoadOrder1/Percent1，否则取 RoadOrder2/Percent2，另一侧为出口。只有可沿当前线路到达起点（该段允许反向行驶）、Cross 允许从当前线路换出、且入口为第 0 段 percent=0 时才报告并停止（退出码 2）。单向正向线路的起点仅作为出口，不因出口为 (0,0) 拦截；不连通/未设置或禁止该换线方向的 Cross 不报告入口问题。Cross 2/3 的方向沿用下述旧检查器规则。报告包含坐标、入口线路、出口线路和状态；同一 Cross 多个入口命中合并报告。第 1 段及以后 percent=0 的内部节点不属于此限制。用户只需调整报告中的入口线路起点，完成 K/J 并重新导出；程序不修改地图，不改变旧版严格 `> limit` 算法，也不覆盖旧路径结果。
   manifest 中的 `RoadStartCrosses` 是起点 Cross 辅助清单，保留全部状态，road/Cross 的旧格式不变；检查只考虑允许换线的入口。旧导出缺少该辅助清单也可从 road 文件获得完整的可通行 Cross 入口检查。
2. 连通性独立移植自 `HM_5/VRPServer/AppCheckConnection` 的 `CheckConnection / CheckM / GetCrosses / getFastonPosition`，不引用旧项目 DLL。按线路维护可达位置下限（路段号 + 比例），分轮通过 Cross 扩展，下限降低时重新检查，最多 10000 轮。LN 之间双向检查，参照点从已通过集合中按平面 X/Y 距离就近选取；每条线路起点只检查到参照 LN 的单向可达性，不要求能返回线路起点。没有 LN 的线路仍参与；整张地图没有 LN 时明确提示缺少参照点，不能判定通过。

旧检查规则保持严格的位置 `> limit`，Cross 1 双向、2 为 Road2→Road1、3 为 Road1→Road2，反向可行的线路进入位置下限为 0。旧 FP 编码唯一对应一个位置；新 LN 可能有多个位置，因此起点、目标及已通过集合统一以 `(LogicPositionID, RoadCode, RoadOrder)` 标识，与输出 FP 关联一致。不能用同一 LN 在另一条线路上的位置代替目标；不添加 LN 间换线边，LN18 不特殊处理。新项目坐标是平面网格，旧经纬度距离只用于选择参照点，因此替换为平面距离。零/单节点线路仍明确报告，需在 WPF 清理空线路后重新导出。

检查失败显示实际查询的起终点、LN 中心、线路关联坐标及编码，并停止路径计算。报告不再使用强连通分量或要求全部线路起点互相可达。
3. 通过后按旧版 MCal 的剩余耗时传播方法计算：已到达节点激活出边计时，取最小剩余耗时，所有活跃边同时递减，到时的节点同时标记到达，然后继续传播；Cross 换线为零耗时。CUDA 和 CPU 均使用此流程。多个来源同时到达一个节点时，以来源节点索引确定前驱，避免并发写入导致结果不稳定；每轮先读取再统一提交，避免零耗时环形成前驱循环。

实际移动的代价为 `max(10, ceil(5000 * length / speed))`。跨多个路段时先按各段速度累加 `5000 * length / speed`，最后向上取整并设下限 10。`length` 使用网格平面的欧氏长度（斜线包含根号 2），`speed` 使用导出的线路速度 5–500。这是放大后的整数耗时权重，优化目标仍然是**总耗时最小**，不把权重当作真实毫秒。

同一位置的节点以及 Cross 两侧换线沿用旧逻辑，额外耗时为 0；实际移动才有最小耗时 10。所有边权和累计耗时都使用 Int64。`long.MaxValue` 保留为不可达标志；溢出的候选绕路不会参与最小值比较，若某个可达节点的最小耗时仍无法表示则明确报错，禁止回绕为负数或伪装成不可达。前驱和节点索引仍是 Int32。

CrossState：1 双向换线，2 RoadCode1 → RoadCode2，3 RoadCode2 → RoadCode1。路线前进/后退分别遵守 `PassInDirection` / `PassInOpposeDirection`。未设置和不连通的 Cross 已由导出阶段过滤，不建立换线边。

路径计算中，每条 `(LogicPositionID, RoadCode, RoadOrder)` 关联是独立 FP 起终点。同一个 LN 不会自动连接穿过它的不同线路。旧线路搜索通过后，在初始化 CUDA/CPU solver 之前用实际路径图核对全部 FP 关联位置互通；此图不包含线路起点，仍保留线路起点只需到达参照 FP 的旧规则。旧检查器的 Cross 2/3 含义与旧 CUDA 路径程序相反，路径仍使用 Cross 2=Road1→Road2、3=Road2→Road1；若这类差异导致实际路径图缺失 FP 路径，在计算前报告并停止，不能只提示后继续发布。每行结果另检查全部 FP 目标均可达，任何缺失都禁止发布；非 FP 图节点仍可以有真实不可达标志 -1。

LN 往返检查两个方向；线路起点仍按旧规则仅检查到参照 LN 的方向。不同线路的起点坐标相同不会自动连通，仍须有合法 Cross。报告列出旧规则实际检查中失败的方向，并非枚举全部两两组合。

`--check` 要求至少一个 LN 关联作为参照；整图无 LN 时明确停止。生产预检先调用 `ConnectivityChecker.Check(PublishedMap)`，再调用 `PathGraphReachabilityChecker.Check(PathGraphBuilder.Build(map))` 核对实际输出图的 FP 关联。含所有线路起点的 `BuildForConnectivity` 强连通检查仅用于诊断/测试，不参与生产预检。

## 输出格式

| 文件 | 内容 |
| --- | --- |
| `fpOrder.json` | JSON 整数数组，按 LN 编码、线路编码、路段号排序，每项是一个 FP 关联在图中的节点索引 |
| `resultommm22x.txt` | JSON 整数数组，按 FP 起点逐行拼接的前驱矩阵，每行长度为 NodeCount |
| `path-index.json` | 固定的计算节点表、FP 完整关联键、LN 中心与关联点坐标及边权，用于准确解释一对多关系和索引 |
| `path-manifest.json` | 完成标记、源地图清单哈希、后端、数量、时间公式和结果文件 SHA-256 |

读取起点 `s` 到 FP 目标 `t` 的路线：

```text
node = fpOrder[t]
previous = result[s * NodeCount + node]
重复读取这一行的前驱，直到 -2（起点）；-1 表示不可达。
```

路径计算节点按线路编码（Ordinal）、路段号、由精确坐标得到的位置比例排序；原始百分比仅允许极小的保存舍入误差，同位置的稳定顺序见 `path-index.json`。路径图仍只有 FP 和 Cross 两侧节点，折点用于累计长度；线路起点不加入路径矩阵。`path-manifest.json` 记录 `ConnectivityPolicy=AppCheckConnection.RoadLimit.Association.v2`、`RoadStartCount`、`PathCrossPolicy` 和 `PathGraphReachabilityVerified=true`；成功发布时 `UnreachableFpAssociationPairs` 必须为 0。

两个旧文件保留了“索引数组 + 扁平前驱矩阵”的格式。新地图的一对多 FP、节点排序、平面距离和方向规则，应以本次 `path-index.json` 为准；旧 HM_5 如果仍自行重建旧节点列表，不能直接混用这套新索引。

## 发布和验证

2026-11-07 再次走查路径计算入口、CPU 传播阶段、CUDA 托管调用及内核：运行入口只选择上述两种旧式传播后端。原生 Python 对照脚本改用逐轮全边动态规划和无限精度整数独立校验，消除测试中残留的堆式搜索实现；测试仍验证实际前驱链和路径耗时。完整回归 **232 项通过、0 失败、0 跳过**，原生 Python 对照 **3,792 个起点通过**；构建 0 警告、0 错误。报告目录：`.artifacts/test-results/cuda-paths/20261107T084519283Z-550a56bc/`。

2026-11-02 接入 WPF 后完整验证：**56 项单元、83 项集成、36 项真实 GPU、57 项导出回归，共 232 成功、0 失败、0 跳过**。另有 **50 项 WPF 定位、窗口渲染与客户端部署回归通过**。构建 0 警告、0 错误。报告：`.artifacts/test-results/cuda-paths/20261102T152100021Z-2ba54cca/` 和 `.artifacts/test-results/path-display/wpf-path-regression.trx`。

新增路径显示测试用临时合成地图实际完成“导出 → GPU 计算 → 写结果 → WPF 加载 → 交换起终点 → 渲染 → 清除”，覆盖跨段折点、反向行驶、同 LN 多位置、错误算法标识、文件哈希、快照混用、前驱环、错索引、编辑草稿和过期结果。界面截图：`.artifacts/renders/path-display-dialog.png`、`path-display-map.png`。本轮未替用户重新计算实际地图，也未覆盖正式结果。

2026-11-02 改为旧版剩余耗时传播后：53 项单元、72 项集成、33 项真实 GPU、57 项导出回归，共 **215 成功、0 失败、0 跳过**。覆盖并行输入、末批处理、位置排序、不同批量矩阵一致、同时到达、Cross 三种状态与线路方向组合、Int64 溢出及 CPU/GPU 对照。报告目录：`.artifacts/test-results/cuda-paths/20261102T144328233Z-6bb3dd2b`。

本次逐项走查旧 `MainApp/PathCal.cs`、`CudaGPU/MCal.cs`、`CudaRun/PathCore/MCal.cu`，以及新建图、托管调用、原生内核、结果校验代码。新实现全部位于本项目：`native/ArgumentMapPathCore.cu`、`CudaPathSolver.cs`、`CpuPathSolver.cs`；正常构建和运行不依赖旧项目或旧 DLL。

| 核对项 | 旧版实现 | 新版实现与适配 |
| --- | --- | --- |
| 推进方法 | `CalculateMinStep → Reduce → Copy`：取活跃线路剩余耗时最小值、统一递减、标记到达 | CPU 和 GPU 均使用同样的剩余耗时传播流程 |
| 前进、后退和换线 | `ToNext/ToPrevious/Direct/IsOn` | 用图的有向边保存这些关系；Cross 1 双向，2 为 Road1→Road2，3 为 Road2→Road1，与旧 PathCal 一致 |
| 起点身份 | 每个 FP 编码一个位置 | 每个 `(LN编码, RoadCode, RoadOrder)` 一个位置；不会按 LN 编码合并或凭 LN 自动换线 |
| 排序和输出 | 计算节点按线路/段号/比例排序，FP 另有起点索引，结果按起点整行拼接 | 保留此结构及新版位置索引；同位置事件增加确定的顺序，避免输入枚举顺序影响结果 |
| 移动耗时 | 地理长度、线路首段速度、Int32，最小 1 | 保留用户指定的平面距离、分段速度、`max(10, ceil(5000×length/speed))` 和 Int64；同位置及 Cross 换线耗时 0 |
| 并发写前驱 | 多个线程可能同时写同一 `lastRecord_Out` | 分阶段读取和提交，同时到达时选较小来源索引；避免数据竞争和零耗时前驱环 |
| 完成条件 | 所有目标 FP 到达后停止，非 FP 不一定全部展开 | 继续传播到没有可推进边，得到全部可达节点结果，支持逐行完整最短路校验；不新增通行边 |
| 故障处理 | 固定 `60000000` 哨兵，部分 CUDA 错误只打印 | Int64 边界和分配失败明确报错；失败不发布结果，下一批初始化不复用旧状态 |

原生对照测试直接编译**未改动的旧 MCal.cu 源码**和新内核到独立测试 EXE，不加载旧 DLL：双向线路、双向 Cross、Cross 2/3 单向换线循环，在批量 1、2、40 下共 **75 个起点**；最小耗时与独立 Floyd–Warshall 校验一致，这些夹具的 FP 前驱也一致。该结果不表示在所有等耗时分岔中都必须选中与旧线程调度完全相同的前驱。

新内核另外核对 **3,500 个起点、87,379 个目标**，覆盖随机有向图、零耗时、不可达、超过 Int32 的耗时、255/256/257/513/1025 节点边界和批量 1/2/7/40/95。Compute Sanitizer 的 memcheck（包含泄漏）、racecheck、synccheck、initcheck 均为 0 错误；这是对上述测试输入的检查，不是对任意输入的形式证明。原生接口 Python 独立无限精度校验另通过 **3,792 个起点**，同时验证路径边、前驱链、溢出、非法参数和中途重启。

原生审查报告和源码 SHA-256：`.artifacts/gpu-algorithm-audit/20261102T144328179Z/`。可运行 `E:\project\ArgumentMap\Test-LegacyGpu.ps1 -Sanitizers` 重现；仅此对照脚本需要旧源码目录，可用 `-LegacyRoot` 指定。它只使用合成数据，不读实际地图和数据库。旧源码编译时的初始化跳转等警告保留在 `compile.txt`，未为消除警告改写旧算法。

读取与计算持有和 Export 相同的目录锁，防止地图快照被并发导出替换。输出逐行写入同级暂存目录，避免整张前驱矩阵驻留内存。每行检查最短路条件、前驱边、可达性和前驱环；发布前再次检查全部输入哈希。取消或计算失败时不会安装暂存结果。

旧的四个结果文件保存到同级 `DBPublish.paths-backup-*`，随后安装新文件，`path-manifest.json` 最后写入。普通文件错误会回滚；多文件切换不是操作系统级原子事务，意外断电时可能需要从备份恢复。消费者必须等待计算结束，并校验完成标记和其中的哈希，不能在发布过程中混读新旧文件。旧备份不自动删除。

重新导出地图后，必须重新计算路径。不能把不同地图快照的 `fpOrder.json`、前驱矩阵和节点表混合使用。

双击 `E:\publish\ArgumentMap\Test-CudaPaths.cmd` 可以构建并分组运行完整测试，控制台结束后保留。源码入口是 `E:\project\ArgumentMap\Test-CudaPaths.cmd`。

```powershell
# 完整验证：单元测试、文件/流程集成测试、真实 GPU 测试、导出回归。
powershell.exe -NoProfile -ExecutionPolicy Bypass -File E:\project\ArgumentMap\Test-CudaPaths.ps1

# 单独运行一组。Unit / Integration 无需 NVIDIA 显卡或 CUDA Toolkit。
powershell.exe -NoProfile -ExecutionPolicy Bypass -File E:\project\ArgumentMap\Test-CudaPaths.ps1 -Suite Unit
powershell.exe -NoProfile -ExecutionPolicy Bypass -File E:\project\ArgumentMap\Test-CudaPaths.ps1 -Suite Integration
powershell.exe -NoProfile -ExecutionPolicy Bypass -File E:\project\ArgumentMap\Test-CudaPaths.ps1 -Suite Cuda
```

`All` 会先重新构建 CUDA DLL，再构建测试程序集。三组路径测试互不重复：

| 测试组 | 验证内容 |
| --- | --- |
| Unit | 最小耗时、独立 Floyd–Warshall 对照、有向连通性、精确取整、Int64 边界、前驱链、非法图 |
| Integration | 临时地图导出与读取、损坏/冲突文件、SHA-256、安全路径、锁竞争、源文件变化、取消、发布恢复、真实 CLI 进程及退出码 |
| Cuda | 实际 GPU 与 CPU 距离及前驱对照、跨线程扫描、同距稳定顺序、更换图缓存、溢出和资源释放 |
| Export | 原有地图导出回归测试 |

测试文件位于 `ArgumentMap.Tests/CudaPathTests.cs` 以及 `CudaPathTests.Unit.cs`、`CudaPathTests.Integration.cs`、`CudaPathTests.Gpu.cs`、`CudaPathTests.Coordinates.cs`、`CudaPathTests.RoadStarts.cs`。线路起点专项覆盖无 LN 孤立线路、双向/单向 Cross、相同坐标、前缀路段方向、多段唯一取起点、全无 LN 地图、零/单节点线路、独立全对可达性对照、真实 CLI 和原输出索引保持。单元测试使用内存图；文件集成测试生成并清理专用临时目录，不连接 MySQL、不读取或修改实际 `E:\DB\DBPublish`。真实 GPU 测试缺少硬件、驱动或 DLL 时明确失败，不会降级或跳过。

每次运行生成独立目录下的 TRX 报告和 `summary.json` / `summary.txt`，最新汇总位于 `E:\project\ArgumentMap\.artifacts\test-results\cuda-paths\latest-summary.txt`。测试失败、意外跳过或筛选后零个案例，脚本都返回非零退出码。

2026-10-30 本机完整分组验证：28 项单元测试、36 项文件/流程集成测试、15 项真实 GPU 测试、57 项导出回归，合计 **136 成功、0 失败、0 跳过**。编译 0 警告、0 错误；原生 CUDA 另用 Python 无限精度参考算法核对 **3,792 个起点**，距离和前驱全部一致。

2026-10-31 加入线路起点检查后的完整分组验证：**38 项单元、46 项集成、15 项真实 GPU、57 项导出回归，共 156 成功、0 失败、0 跳过**，编译 0 警告、0 错误。报告目录为 `.artifacts/test-results/cuda-paths/20261031T065335611Z-0f8ba9e3`。

补测发现并修复了“非最短候选路线溢出，错误拒绝有效最短路”的数值边界问题。CPU 与 CUDA 都会继续查找可表示的最小耗时；若最终最小耗时无法表示则报错。已有有限解、稍后找到有限解、真正不可表示及错误后复用 solver 均有固定回归案例。

2026-10-31 对实际导出快照运行只读预检：文件校验通过，但发现 15 条零节点空线路，无法取得起点坐标，因此明确列出线路编码并以退出码 2 停止，尚未执行该快照的完整连通性计算，也未更新正式路径结果。清单保存在 `E:\project\ArgumentMap\.artifacts\path-connectivity-check.txt`；补充这些线路节点或移除不再需要的空线路并重新导出后，再运行检查。

2026-11-01 按旧 AppCheckConnection 独立实现连通性：不引用旧 DLL，测试目录 LegacyConnectivityReference 保存旧检查方法源码及字段适配器，用作独立对照。移除生产预检的强连通门槛；普通路径图强连通检查保留为路径算法诊断测试。完整验证为 43 项单元、48 项集成、15 项真实 GPU、57 项导出回归，共 163 成功、0 失败、0 跳过，报告目录 `.artifacts/test-results/cuda-paths/20261101T124128377Z-ca74e196`。

历史 v1 快照曾做 285 次定向查询，记录在 `.artifacts/legacy-connectivity-audit/result.txt`。该适配器当时错误地复用了 LN 编码作为多个位置的共同目标身份，源码查询一致不能证明一对多业务适配正确。2026-11-02 已修正：测试适配器为每个具体关联生成独立旧 FP 身份，旧搜索方法正文不变；生产检查与矩阵使用相同的关联身份。新增同 LN 多位置隔离/互通、真实 CLI 提前失败、旧搜索与路径方向不一致时禁止启动 solver，以及发布前 FP 完整性回归。
