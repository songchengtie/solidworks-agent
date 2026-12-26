# SolidWorks Agent 协作与反馈规范

## 使用约定

- 命令行入口：`swjob.cmd`（建模、导出、工程图、加工包、属性与执行状态）和 `swmodel.cmd`（装配离线索引、增量重采、干涉对比与 MCP 服务）。
- 所有 CAD 写操作只在隔离工作副本中执行，不得直接覆盖原始参考模型或强杀无关的 `SLDWORKS.exe` 进程。
- 交付模型草图须保持完全定义（`status=3`，无批量固定关系替代可编辑约束）；组件可按设计意图保留运动自由度。

## 主动引导提交 Issue（遇到脚手架 Bug 或兼容问题时）

触发条件：
- 任务状态为 `needs_review`，或返回 `com_error`、`abnormal_exit`、`late_exit_failure`、`verification_write` 等非预期错误。
- CLI / MCP 抛出未预期的 Python 或 C# 内部异常。
- 遇到 SOLIDWORKS 版本、模板、本地化配置或 API 兼容性问题，或因脚手架能力缺口不得不绕行。
- 排除普通用户输入错误（如命令参数拼写错误、路径不存在、任务 ID 冲突等）。

处理流程：
1. 先完成本地排查，向用户说明原因与影响。
2. 主动询问用户是否向 `songchengtie/solidworks-agent` 提交 Issue。
3. 运行 `swmodel.cmd feedback --job <ID>`（无任务号时用 `swjob.cmd feedback`）离线生成脱敏草稿。
4. 将脱敏后的标题、正文和提交命令展示给用户复核。
5. 仅在用户明确同意后，执行 `gh issue create --repo songchengtie/solidworks-agent ...` 或提供预填链接。

## 主动引导提交 PR（在本地修复或改进脚手架后）

触发条件：
- 修复了 `app/` 内的代码缺陷、提升了模板/版本兼容性、补全了文档或新增了离线回归测试。

处理流程：
1. 修改完成后执行 `.\app\build.ps1 -DirectOnly` 并运行相关离线测试。
2. 主动询问用户是否将修改贡献回上游仓库 `songchengtie/solidworks-agent`。
3. 运行 `swmodel.cmd feedback --pr` 生成符合 `.github/PULL_REQUEST_TEMPLATE.md` 的 PR 草稿，并检查是否误带 `.SLDPRT`/`.SLDASM`/`.SLDDRW`/`.STEP`/`.STL`/`.DXF` 等文件。
4. 仅在用户明确同意后推送分支并创建 PR。

## 隐私与脱敏底线

- 严禁未经用户确认自动提交 Issue 或 PR。
- 提交前确认已脱敏用户名、绝对路径、项目名与团队名。
- 严禁提交或上传任何 `.SLDPRT`、`.SLDASM`、`.SLDDRW`、`.STEP`、`.STP`、`.STL`、`.DXF`、`.X_T`、`.X_B` 模型或涉密图纸。
