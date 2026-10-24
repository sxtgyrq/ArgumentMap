# 语言模型与候选命题

启动 `E:\publish\ArgumentMap\Start-WPF.cmd` 或 `Start-All.cmd`，WPF 打开时会在后台启动本机模型。
主菜单位置为：**视图 → 语言模型 → 帮助**。点击“语言模型 → 从文章中提取命题…”输入文字。

程序先按句末标点／换行生成 `S1`、`S2` 等编号；逗号和引号内部的句末标点不拆开条件及其上下文。
原句文本及位置由程序保留，模型只返回 `sourceIds` 编号数组，不再负责抄写引用原文。
同一原句可以提取多条候选，一条候选也可以引用多个原句。

模型首先提取完整命题（`text`），并标明陈述、条件、否定、可能性、合取、析取或转述（`kind`）。
否定、量词、时间、条件和人物感受保留在完整命题中，不再填写主谓宾表格。
条件命题作为一条完整命题展示，`components` 中的前件和后件是它的组成部分，未被单独断言；
例如“如果下雨，小明就带伞”不等于“已经下雨”或“已经带伞”。程序校验前后件是否齐全，不能据此自动证明模型理解正确。
导出的 JSON 标记 `schemaVersion: 2`，与旧版主谓宾输出结构不同。
程序逐条检查字段与编号；
通过的候选正常显示，失败的候选单独显示原序号、错误字段、原因和模型原始条目。
未被有效候选覆盖的原句会提示核对；不会因为一条失败清空整批结果。复制 JSON 包含原句、通过条目、失败条目及说明。
若整个响应不是有效 JSON 或没有候选数组，仍会明确报错，因为此时无法可靠划分条目。
结果是候选命题，并不是事实验证或形式证明。可以复制 JSON，当前不会自动创建 LN 或线路。
下一步的逻辑推理需要单独定义公理、规则、符号语义和可检查的证明过程，地图连通性不能代替证明。

## 配置与替换

发布启动器使用 `E:\publish\ArgumentMap\modelsettings.json`。
项目 `Start.ps1` 默认使用 `WpfArgumentMap\modelsettings.json`，可通过 `-ModelSettingsPath` 指定文件。
直接运行 WPF exe 默认读取同目录 `modelsettings.json`；环境变量 `ARGUMENTMAP_MODEL_CONFIG` 可覆盖路径。
修改配置后，在命题窗口点击“重试连接”。切换本机模型文件前需先结束旧模型进程，否则运行中的同名服务仍会被复用。

- `ModelPath`：GGUF 模型文件；`ExecutablePath`：模型运行程序。
- `BaseUrl`：兼容 Chat Completions 的接口根地址，包含 `/v1/` 且以 `/` 结尾。
- `Model`：API 模型名；本机默认用固定别名 `argumentmap-local`，不绑定 Huihui 品牌。
- `AutoStart`：本机为 `true`；连接其他已运行服务或远程服务时设为 `false`。
- `Arguments`：直接传给运行程序的参数数组，不经过命令行 shell。支持 `{modelPath}`、`{port}`、`{alias}`、`{logFile}` 占位符。
- `ApiKeyEnvironmentVariable`：需要鉴权时填写环境变量名，密钥放在该环境变量里。
- `JsonResponseFormat`、`DisableThinking`：分别控制 JSON 输出请求和 llama.cpp 的关闭思考扩展；其他服务不支持时设为 `false`。
- `RequestTimeoutSeconds`、`StartupTimeoutSeconds`、`MaxOutputTokens`：请求超时、启动超时、最大输出 token。

默认模型只监听本机 `127.0.0.1:8081`，地图 Server 地址仍单独配置。
模型服务在 WPF 关闭后保留，下次打开会复用，避免重新加载。它会继续占用内存／显存。
如需释放资源，可在任务管理器中结束对应路径的 `llama-server.exe`；不会自动停止其他已有模型服务。
日志在 `%LOCALAPPDATA%\ArgumentMap\Models\model-*.log`。启动失败不会阻止地图登录和编辑。
多个 WPF 启动时通过文件锁协调，仅模型列表中存在配置的模型名才认为服务就绪。

`ArgumentMap.AI` 独立于数据库和 WPF：`ILanguageModelClient` 是替换接口，
`ChatCompletionsClient` 为当前 HTTP 实现，`PropositionAnalyzer` 负责提示约束与结构校验。
不兼容该 HTTP 协议的模型只需另写适配器，不必修改地图业务或命题界面。

## 测试

```powershell
dotnet test ArgumentMap.Tests/ArgumentMap.Tests.csproj -c Release --filter "TestCategory=LanguageModel&TestCategory!=LiveModel"
# 显式运行真实本机模型集成测试（会启动模型，并保留供 WPF 使用）：
$env:ARGUMENTMAP_TEST_LIVE_MODEL='1'
dotnet test ArgumentMap.Tests/ArgumentMap.Tests.csproj -c Release --filter "TestCategory=LiveModel"
```

真实模型测试覆盖肯定、否定与条件句；这些样例通过不代表任意自然语言都能正确解析。
