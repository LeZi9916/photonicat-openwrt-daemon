# AGENTS.md

本文件适用于仓库根目录及其所有子目录。若更深层目录存在自己的 `AGENTS.md`，以更深层文件为准。

## 项目概览

photonicat-openwrt-daemon 是为Photonicat v1实现的openwrt具备基本功能的daemon，支持与luci前端通信。

- 原daemon仓库： photonicat/rockchip_rk3568_pcat_manager。
- 技术栈：C# / .NET 11，启用 Nullable。当前开发环境为 Windows；目标平台Linux arm64 NativeAOT。

## 必须遵守的规则

- 开始修改前运行 `git status --short`。工作区中的既有修改属于用户；不得覆盖、回退、格式化或清理与任务无关的改动。
- 不得提交日志、抓包、密钥、真实运行配置、PID/socket 文件、数据库、构建输出和打包产物等本地运行数据或敏感数据。
- 行为兼容优先于实现偏好。与基线冲突时按基线实现并用测试固定；确需有意偏离时，必须在 `docs/` 记录差异、理由、影响范围和复现条件。

## 仓库结构

- `src/`：C# 实现，按职责拆分程序集；目录、命名空间与程序集职责保持一致。
- `tests/`：单元测试、协议编解码向量、配置/过滤用例和集成测试，目录结构与 `src/` 对应。
- `docs/`：设计说明、兼容性差异、平台支持矩阵和运维文档。
- `.editorconfig`：C# 格式与命名规则的权威来源。

## 工作方式

1. 阅读本文件、根目录 `README.md`（若存在）以及清单中与任务相关的章节。
2. 用 `rg`/`rg --files` 查找调用方、报文布局、配置关键字、序列化字段、平台条件编译分支和原版测试；不要凭记忆猜测 BIRD 行为。
3. 只做完成任务所需的最小改动；不要顺便升级包、重命名、重排文件或格式化无关代码。
4. 先对齐数据模型、边界条件和错误路径，再实现协议流程；新增行为应先有可复现的测试、报文样本或原版输出作为依据。
5. 编码优先考虑可读性和可维护性；改动后必须运行测试。测试集中没有覆盖时，新建测试用例。
6. 新增或修改 API 时同步新增或修改测试，覆盖正常路径、边界值、错误路径，以及适用的取消与并发语义。
7. 运行与改动范围匹配的验证（如 `dotnet build`、`dotnet test`、`dotnet format --verify-no-changes`）。平台相关代码在目标系统验证；无法运行硬件或平台测试时，明确记录“未验证”，不得用编译成功推断运行成功。
8. 完成前检查 `git diff --check`、`git status --short` 和最终 diff，确认没有生成文件、秘密或无关改动。

## C# 与代码约定

- `.editorconfig` 是格式与命名规则的权威来源，应严格遵守。C# 使用 4 空格缩进、CRLF、花括号、文件范围命名空间以及命名空间外的 `using`。
- 所有 C# 代码不要使用单行语句样式。
- 所有 C# 代码都应启用 Nullable。
- 为统一代码风格，局部变量尽可能使用 `var`。
- 成员声明应当避免和特性处于同一行。
- 命名空间应与目录和程序集职责一致，通常位于 `Photonicat.OpenWrt.*` 下。
- 遵循相邻代码的语言特性和可见性；不要为风格偏好大范围改写已有文件。
- 运行时日志应包含可定位上下文，但不得输出密钥、令牌、密码或用户隐私。
- 所有成员均需添加英文 XML 文档，说明成员的用途；方法应说明各参数、返回值以及可能抛出的异常类型。
- 报文编解码统一使用 `Span<byte>`/`ReadOnlySpan<byte>` 与 `BinaryPrimitives`，显式声明字节序，先检查长度和取值范围再读取；不要依赖 C 结构体内存布局。
- 协议计时使用单调时钟，密钥有效期和 CLI 时间使用墙钟；时钟、随机数和接收元数据应可注入以便测试。
- 异步与网络代码必须支持取消，明确跨异步边界的缓冲区所有权，避免在事件循环中执行阻塞操作。

## 日志输出

- 按 `Debug`、`Info`、`Warning`、`Error` 4 个等级，在合适的位置输出日志。
- 日志应包含协议/通道/对端/前缀/配置文件与行号等可定位上下文；被 CLI 或脚本消费的输出保持与基线一致的格式和语义。

## Git 提交规范

- 所有提交信息必须使用英文；主题与正文都使用英文，不得包含中文。
- 采用 Conventional Commits 1.0.0：`<type>(<scope>): <subject>`。`scope` 可省略；破坏性变更在 `type` 后加 `!`，并在 footer 写明 `BREAKING CHANGE: ...`。
- 允许的 `type`：
  - `feat`：新增功能或新增兼容行为。
  - `fix`：缺陷修复。
  - `refactor`：不改变行为的重构。
  - `perf`：性能优化。
  - `test`：测试新增或调整。
  - `docs`：文档。
  - `build`：构建系统或依赖。
  - `ci`：持续集成。
  - `chore`：杂项维护。
  - `revert`：回滚提交。
- `scope` 使用小写模块名，例如 `bgp`、`ospf`、`rip`、`babel`、`bfd`、`radv`、`rpki`、`mrt`、`bmp`、`mpls`、`evpn`、`l3vpn`、`kernel`、`netlink`、`rib`、`filter`、`config`、`cli`、`types`、`codec`、`daemon`、`client`、`tests`、`docs`。
- `subject` 使用祈使语气，首字母小写，不以句号结尾，不超过 72 个字符（建议 50 以内）。说明“做了什么”，不要使用 `update`、`fix bug`、`WIP` 这类主题。
- 主题与正文之间空一行；正文说明动机、行为变化和兼容性影响，每行不超过 72 个字符，不要只重复主题。
- 使用 footer 关联议题：`Fixes: #123`、`Refs: #456`；破坏性变更使用 `BREAKING CHANGE: <description>`。
- 一个提交只包含一个逻辑变更；行为修改与其测试放在同一提交；不要混入无关格式化、重命名或依赖升级。
- 提交前检查 `git diff --cached`，确认暂存内容与提交信息一致；除非用户明确要求，不要 amend、rebase、force-push 或改写他人提交。

示例：

```text
feat(bgp): add RFC 4271 finite state machine

Implement the Idle through Established states and the
ConnectRetry, Keepalive, and Hold timers against the baseline
implementation.

Refs: #42
```

```text
fix(rip): reject truncated authentication trailers

Validate the packet length before decoding the authentication
trailer, matching BIRD 2.20.0 behavior.

Fixes: #57
```

```text
feat(config)!: require an explicit channel address family

BREAKING CHANGE: implicit IPv4 channels are no longer inferred.
```

## 完成标准

- 改动聚焦且符合现有程序集/目录边界。
- 新增或修改的行为有对应测试，相关测试通过；纯文档或注释改动可豁免。
- 相关验证已通过，或清楚列出未运行项及原因，尤其是 Linux/BSD/内核相关测试。
- 没有新增本地数据、构建产物或秘密。
- 提交信息符合“Git 提交规范”。
- 最终说明包含修改内容、验证命令与结果、未验证项，以及必要的兼容性差异。
