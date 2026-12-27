# Offline job tools / 离线任务工具

## Build and scope / 构建与范围

Run the following from the repository root in PowerShell on a workstation with the existing SOLIDWORKS build environment. The direct build compiles the worker, core and companion. It leaves the in-process adapter unchanged. The tests use synthetic JSON, plain text placeholders and a temporary job store. They do not start a CAD session.

在已具备 SOLIDWORKS 构建环境的工位上，从仓库根目录运行以下 PowerShell 命令。直接模式会编译执行程序、核心和辅助工具，保留已有的进程内适配器。测试使用合成 JSON、纯文本占位文件和临时工位目录，全程不启动 CAD 会话。

~~~powershell
.\app\build.ps1 -DirectOnly
.\app\tests\native.ps1
.\app\bin\SwJob.Tools.exe --help
~~~

The drawing, export, sheet, properties and fabrication shortcuts use the companion. Assembly creation uses the same manifest builder and retains the Python registration step for the optional scan. Existing worker rules still govern execution. The new evidence and planning commands below are offline, even when they prepare a job.

零件建模、导出、工程图、属性及加工包的快捷命令通过辅助工具生成计划。装配创建复用清单构建逻辑，可选整装扫描沿用 Python 登记步骤。实际执行仍由原有工位程序管理。以下核验与分批命令均可离线运行，生成计划也不会启动建模。

## Inspect records / 查看记录

~~~powershell
.\swjob.cmd show trace-job --archive
.\swjob.cmd evidence job-a job-b --compare --rehash
.\swjob.cmd sketch-evidence trace-job --filter attention --limit 20
.\swjob.cmd sketch-evidence trace-job --file example.SLDPRT --config Default --filter drivers
~~~

- `show` reads a worker summary. `--archive` skips current file checks. `evidence --rehash` checks the recorded work files. `--compare` requires matching workloads and supports part, build_part, assembly, reassemble and inspect. A match only covers the recorded measurements for that operation. Use the pair command below for pair observations.
- `sketch-evidence` accepts a completed read-only job ending with a single rebuilt trace, optionally preceded by part trials. File and configuration names must match exactly. The totals, coverage gaps, trial list and gate cover the entire trace. Filters narrow the sketch rows only.
- A sketch can fail the status check and still need separate review for fixed or suppressed geometry. A component with intended degrees of freedom may appear under mobility review. Editable dimensions are candidates. The `tested` filter requires an annulus with independent, reversible bore and thickness trials tied to the same file, digest and configuration.
- An incomplete configuration inventory stays visible. No command grants CAD release. Historical evidence does not verify the current source folder.

- `show` 读取任务摘要。`--archive` 跳过当前文件核验。`evidence --rehash` 校验已记录的工作件。`--compare` 要求工作内容匹配，支持 part、build_part、assembly、reassemble 和 inspect。匹配范围限于各操作的记录指标。局部零件对读数使用下方专用命令。
- `sketch-evidence` 接受只读成功任务，末步为一次已重建的 trace，前面可有零件试改。文件名和配置需精确匹配。总数、配置缺口、试改清单及判定覆盖整份记录，筛选只影响草图明细。
- 一张草图可能同时存在状态问题和固定或压缩关系复核项。保留运动自由度的组件会单列。可编辑尺寸只表示候选。`tested` 要求同一文件、摘要和配置的圆环分别完成孔径和厚度可逆试改。
- 未读配置会保留在缺口中。所有命令均不作 CAD 放行结论。历史记录不能证明当前原件保持不变。

## Select the evidence / 指定证据

Save a UTF-8 JSON file using your own job IDs. Each snapshot must contain one complete, rebuilt assembly trace. Each job contributes all its pairs steps unless a one-based `step` is given. Use each unordered pair at most once per selection. For a multi-step order trial, select each direction separately. Raw region and reading indices start at zero.

将以下内容保存为 UTF-8 JSON，换成实际任务号。每个快照须包含一次完整、重建成功的装配 trace。省略 `step` 时会读取该任务所有 pairs 步骤。步骤编号从 1 开始。每组内同一对零件只能出现一次，换序试验须分别选定方向。区域和测量记录的行号从 0 开始。

~~~json
{
  "snapshot": "trace-job",
  "pairs": [{"job": "order-job", "step": 1}],
  "scan": {"job": "scan-job", "step": 1},
  "control": {
    "pairs": [{"job": "order-job", "step": 2}]
  }
}
~~~

~~~powershell
.\swjob.cmd compare-pairs comparison.json --filter changed
.\swjob.cmd compare-pairs comparison.json --filter moved --out new-result.json
~~~

The scan and control are optional. A control may specify its own snapshot and scan. Otherwise it uses the primary snapshot and has no scan. The control must cover the same set of pairs. Input digests, recorded runtime, file, configuration and component placements must agree. Any requested report must match its sealed record. A missing scan hit cannot establish clearance.

整装扫描和对照组均可省略。对照组可单独指定快照和扫描，省略时沿用主组快照且不附带扫描。两组测量对象集合必须相同。输入摘要、记录的运行版本、文件、配置及组件位姿须一致，读取的报告必须匹配封存记录。整装未报告不能证明有净空。

| Filter / 筛选 | Meaning / 含义 |
| --- | --- |
| `all` | All selected pairs / 全部选中对 |
| `unknown` | Missing or inconsistent local evidence / 局部读数缺失或矛盾 |
| `review` | Determinate local result with a scan discrepancy / 局部已分类，整装存在分歧 |
| `changed` | Local class, failure details or values differ / 局部分类、失败详情或读数有差异 |
| `moved` | Corresponding closest points moved / 同一零件上的最近点位置变化 |
| `attention` | Union of unknown, review and changed / 未定、争议和读数差异的并集 |

Distance tolerance is 0.0001 mm. Volume uses 0.000001 mm³ absolute or 0.000001 relative tolerance. Endpoint comparisons follow the component when the order reverses. Deltas are control minus baseline. Equivalent unknown readings remain unknown. Totals precede filtering and paging. `--out` writes a new file containing the selected page only. Treat names, hashes and geometry in exported reports as private.

距离容差为 0.0001 mm。体积采用绝对 0.000001 mm³ 或相对 0.000001 容差。反向比较时测点跟随所属组件，差值为对照组减主组。两次未知读数一致仍是未知。总数按筛选和分页前的范围统计。`--out` 只新建文件，保存所选页。导出报告中的名称、摘要及几何信息应留在本地。

## Plan missing measurements / 生成补测计划

Use a separate file without a control. Both `pairs` and `scan` are optional for planning. Omitting earlier jobs excludes their evidence.

规划时另存不含 control 的文件。`pairs` 和 `scan` 均可省略，未列出的历史任务不会参与判断。

~~~json
{
  "snapshot": "trace-job",
  "pairs": [{"job": "previous-job"}],
  "scan": {"job": "scan-job"}
}
~~~

~~~powershell
.\swjob.cmd pair-plan selection.json --group near --limit 48
.\swjob.cmd pair-plan selection.json --group unknown --aba --id repeat-a --source .\isolated-input --out repeat-a.json
.\swjob.cmd plan repeat-a.json --json
~~~

- The planning pass enumerates all part combinations, with quadratic runtime and bounded page size. `near` and `far` contain unmeasured, eligible pairs grouped by box separation. `measured` includes local unknowns. `review` and `unknown` select existing measurements. `blocked` covers missing geometry, ambiguous names and more than 256 body pairs.
- `scan-only` selects confirmed scan hits without local evidence. `scan-review` keeps unresolved scan regions separate. Neither bypasses blocked geometry. Use `all` to inspect the four groups together.
- Pass `--id`, `--source` and `--out` together to prepare a new manifest outside the job store and the input folder. The planner rehashes the input inventory, then checks the manifest with the native planner. Only nonempty, fully eligible pages can be written. Each step handles up to 48 pairs, each ordinary manifest up to 192. `--aba` emits three steps for at most 48 pairs in original, reversed and original order. `--reverse` swaps the starting direction.
- A plan is a point-in-time check. Review it before any later execution. Use an isolated copy of the exact input and retain the original failed attempt when rerunning.

- 规划会枚举所有零件组合，耗时随零件数量呈平方增长，分页限制输出量。`near` 与 `far` 按包围盒距离区分尚未测量的可测对。`measured` 包括局部未定项，`review` 和 `unknown` 筛选已有测量。`blocked` 包含几何未核、名称歧义和超过 256 个实体组合的对象。
- `scan-only` 选择整装确认而无局部证据的零件对，`scan-review` 单列尚有争议的整装记录。两者均不能绕过几何限制。`all` 可同时检查四个分组。
- 同时提供 `--id`、`--source`、`--out`，才能在工位库及输入目录之外生成新清单。规划器重算输入清单摘要，并通过原生计划校验。只输出非空且全页可测的清单。每步最多 48 对，普通清单最多 192 对。`--aba` 生成正向、反向、正向三步，最多 48 对。`--reverse` 交换初始方向。
- 计划只反映校验当时的文件。实际执行前应复核清单，使用相同输入的隔离副本，复跑时保留原始失败。
