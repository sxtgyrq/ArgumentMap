# 地图数据导出

在项目目录执行：

```powershell
.\Export.cmd
```

本机也提供 `E:\publish\ArgumentMap\Export-Map.cmd`。双击任一 `.cmd` 入口都会显示控制台，实时显示配置路径、编译过程、地图检查和导出结果；无论成功或失败，结束后都等待按键，窗口不会立即关闭。

`Export.ps1` 已逐行添加中文注释。直接在已有 PowerShell 中运行它时使用当前控制台并返回退出码；希望独立显示并保留窗口时，请双击上述 `.cmd` 入口。

默认读取 `E:\publish\ArgumentMap\server-db.json`，输出到 `E:\DB\DBPublish`。可以指定路径：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Export.ps1 -SettingsPath "E:\配置\server-db.json" -OutputPath "E:\DB\ArgumentMapPublish"
```

只检查，不写导出文件：

```powershell
.\Export.cmd -CheckOnly
```

需要 .NET 8 SDK 和可连接的 MySQL；不需要启动 WPF 或 Server。配置选择顺序为显式 `-SettingsPath`、环境变量 `ARGUMENTMAP_MYSQL_CONFIG`、本机发布配置、源码目录的 `ArgumentMap.Server\appsettings.Local.json`。配置和数据库密码不会复制到导出目录。

## 导出前检查

- **任何 LN 没有线路穿过时，暂停整个导出。** 提示 LN 编码、值和中心坐标，已有导出保持不变。
- “穿过”沿用 J 的业务规则：横线、竖线穿过 LN 正方形形成关联；45° 线擦过顶点不算关联。以当前线路几何检查，不能靠残留的旧关联蒙混通过。
- 有线路穿过、但关联未保存或与几何不一致，提示先按 J 计算关联。
- 线路或 Cross 有待计算标记、缺少整数交点或存在旧交点，提示先按 K 完成计算。
- Cross 单向状态、百分比和归属路段保持原样；工具不会自动计算 K/J、改状态、改数据库或执行数据库升级。
- 没有路段的空线路保留在 `RoadsName.txt` 与 `manifest.json` 的 `LinesWithoutSegments` 中。

失败退出码：`2` 表示地图校验未通过；`1` 表示配置、读取或文件发布失败；`0` 表示成功。

## 输出文件

所有文件使用 UTF-8，无 BOM。除 tag 为兼容旧项目使用纯文本外，其余均为 JSON；文件扩展名保留 `.txt`。

| 文件 | 内容 |
| --- | --- |
| `road/{RoadCode}_{RoadOrder}.txt` | 一个线段的坐标、线路属性、Cross 和 LN 关联 |
| `tag/record_{i}.txt` | `RoadCode,RoadOrder`，从 0 编号，按线路编码及路段序号排序 |
| `RoadsName.txt` | `{ "线路编码": "线路名称" }` |
| `fp/p{LogicPositionID}_{RoadCode}_{RoadOrder}.txt` | LN 与某个线段的一条关联 |
| `manifest.json` | 格式版本、数据库架构版本、快照时间、数量及各文件 SHA-256；不包含自身哈希 |

`RoadOrder` 为 **从 0 开始的线段起点序号**，连接节点 i 与 i+1。线路最后一个点不另生成 road 文件。`LogicPositionID` 就是 `LogicalNodes.Code`（10 位大写字母），不重新分配 ID。

同一个 LN 穿过两条线路，生成两个 fp 文件；同一条折线在不同线段穿过这个 LN，也按不同 `RoadOrder` 分别生成文件。一个 fp 文件不会覆盖另一个关联。

### road 字段

`RoadCode`、`RoadOrder`、`StartX`、`StartY`、`EndX`、`EndY`、`Owner`、`IsLocked`、`IsChanged`、`Version`、`StartNodeIsChanged`、`EndNodeIsChanged`、`RoadName`、`RoadDetail`、`Speed`、`PassInDirection`、`PassInOpposeDirection`、`Cross1`、`Cross2`、`PassLogicalNodes`。

`Cross1` 保存当前路段属于 `RoadCode1/RoadOrder1` 的交点；`Cross2` 保存属于 `RoadCode2/RoadOrder2` 的交点。内部对象与旧项目 `ServerInfoModel.OssModel.DictCross` 使用完全相同的 10 个 JSON 字段，大小写和字段顺序如下，没有新增版本字段：

```json
{
  "RoadCode1": "BBBBBBBBBB",
  "RoadCode2": "AAAAAAAAAA",
  "BDLongitude": 10,
  "BDLatitude": 20,
  "IsChanged": 0,
  "CrossState": 1,
  "RoadOrder1": 0,
  "RoadOrder2": 0,
  "Percent1": 0.5,
  "Percent2": 0.5
}
```

`BDLongitude` 对应 ArgumentMap 的整数 X，`BDLatitude` 对应整数 Y，只沿用旧字段名，不进行经纬度转换。道路编码为 JSON 字符串，其余为 JSON 数字；坐标和百分比可以直接由旧 `double` 属性读取。百分比序列化仍保留 MySQL decimal 的保存精度。

同时沿用旧发布查询的 `CrossState > 0` 条件：只有可通行交点进入 `Cross1/Cross2`；未设置（0）和不连通（-1）不进入道路文件。没有符合条件的交点时输出空数组 `[]`。所有原始 Cross（包括被过滤的状态）仍参与导出前完整性检查，待计算记录仍会阻止发布。

Cross 的两侧顺序不随当前 road 文件切换：`RoadCode1` 始终为字典序较大的编码。`CrossState` 为 -1 不连通、0 未设置、1 双向、2 Road1→Road2、3 Road2→Road1。

当前 `manifest.json` 的 `FormatVersion` 为 2；`Counts.Crosses` 是数据库 Cross 总数，`PublishedCrossCount` 是纳入道路文件的唯一交点数，`ExcludedCrossCount` 是过滤掉的未设置/不连通交点数。同一交点会在两侧道路的对应数组中各出现一次。

`PassLogicalNodes` 内的对象和对应 fp 文件内容相同，方便沿路段查 LN。

### fp 字段

`LogicPositionID`、`RoadCode`、`RoadOrder`、`RoadPercent`、`PositionX`、`PositionY`、`RoadVersion`、`IsChanged`、`Owner`、`Version`、`CenterX`、`CenterY`、`SideLength`、`Value`、`Info`、`LogicLanguage`、`OperandKind`。

`CenterX/Y` 是 LN 正方形中心；`PositionX/Y` 是中心在线段上的垂足，两者含义不同。`Version` 是 LN 版本，`RoadVersion` 是关联记录的线路版本。fp 坐标采用 ArgumentMap 网格字段名；road 内 Cross 专门沿用上述旧字段名。百分比直接从 MySQL DECIMAL 读取并按 decimal 写 JSON，避免通过 double 丢失保存精度。

## 数据与文件一致性

工具通过一个 InnoDB Repeatable Read 只读事务读取业务表的一致快照，不读取登录表、密码、LoginCode 或撤销历史。导出代表快照时刻的已保存数据；之后继续编辑的内容会在下次导出中反映。

检查全部通过后，先写同一父目录中的临时目录，校验全部文件及 SHA-256，再切换为目标目录。旧的 ArgumentMap 导出完整保留为同级 `DBPublish.backup-<UTC时间>-<标识>`，避免遗留已删除对象的旧文件混进新导出。切换期间目标目录可能短暂不可用；读取程序应在导出完成后加载一整套文件。

目标目录已有其他项目的数据时拒绝覆盖，需要另选输出目录。工具不自动删除旧备份；磁盘空间可按需要人工管理。文件写入失败会保留临时目录用于排查，命令会报告路径。

## 验证

`ArgumentMap.Tests/MapExportTests.cs` 覆盖一对一、一对多、同线路不同段、未穿过 LN 阻断、K/J 状态、Cross 单向与端点、百分比精度、中文和逻辑符号、稳定排序、重复发布与旧文件保留。

```powershell
dotnet test ArgumentMap.Tests\ArgumentMap.Tests.csproj --filter "FullyQualifiedName~MapExportTests"
```
