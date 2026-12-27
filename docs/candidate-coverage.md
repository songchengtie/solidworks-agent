# Reading candidate coverage / 读懂空间候选的测量范围

## English

Use a registered assembly snapshot. The following read-only queries use its recorded pose.

```powershell
.\swmodel.cmd asm candidates JOB --coverage unmeasured --limit 8
.\swmodel.cmd asm candidates JOB --scan-only
.\swmodel.cmd asm candidates JOB --coverage review
```

The MCP tool `assembly_candidates` accepts `coverage` and `scan_only`. Use the paths or IDs in a row to inspect that pair with `asm pairs JOB ID OTHER`. For an unmeasured pair, `asm measure JOB ID OTHER` prepares a plan. Running that plan requires a separate execution step.

| Field or filter | Meaning |
|---|---|
| `all_box_pairs` | Number of possible combinations of parts with verified bounding boxes in scope. The legacy field `all_measured_pairs` has the same value. |
| `candidates` | Number retained by the spatial screen before the direct-mate filter. Fallback boxes are marked `candidate_only`. |
| `unmeasured` | No local record. The pair meets the snapshot prerequisites for a measurement plan. |
| `blocked` | No local record. See `blocked_reason` for unavailable geometry, an unsuccessful rebuild or more than 256 solid combinations. |
| `unknown` | A local measurement was attempted without a reliable classification. |
| `review` | The local classification needs review against the assembly scan. This includes a local overlap absent from a completed scan. |
| `classified` | Local classification with no known scan dispute. Check `whole_scan_measured` separately. |
| `scan_without_local` | Assembly hits with no local record. A missing scan gives null. |

The five coverage buckets are mutually exclusive. Counts reflect the selected subtrees and direct-mate filter before pagination, coverage filters and `scan_only`. The last filter requires a scan. Combine it only with `all`, `unmeasured` or `blocked`. An empty page cannot establish clearance, validity throughout motion or readiness for release.

## 中文

在已登记的装配快照上运行上面的三条只读查询。它们分别列出可补测对象、整装已报但局部无记录的对象、需要与整装核对的对象，均限已记录的姿态。

MCP 工具 `assembly_candidates` 接受 `coverage` 和 `scan_only`。将返回的路径或 ID 交给 `asm pairs JOB ID OTHER` 可查已有局部记录。对可补测对象使用 `asm measure JOB ID OTHER` 会生成计划，实际测量需另行执行。

| 字段或筛选值 | 含义 |
|---|---|
| `all_box_pairs` | 范围内有已核包围盒的零件组合数，旧字段 `all_measured_pairs` 含义相同。 |
| `candidates` | 空间筛查保留的组合数，尚未按直接配合筛选。使用替代边界的行标记为 `candidate_only`。 |
| `unmeasured` | 尚无局部记录，快照满足制定测量计划的前提。 |
| `blocked` | 尚无局部记录。查看 `blocked_reason` 区分几何未核、重建失败、实体组合超过 256。 |
| `unknown` | 已尝试局部测量，尚无法可靠分类。 |
| `review` | 局部判定需与整装核对，包括整装已测但未报告的局部交叠。 |
| `classified` | 局部已分类，未见已知整装争议。整装是否已测另查 `whole_scan_measured`。 |
| `scan_without_local` | 整装已报且没有局部记录的数量。整装未测时返回 null。 |

五种覆盖状态互斥。计数基于选定的子树和直接配合条件，在分页、覆盖筛选及 `scan_only` 筛选前计算。使用 `scan_only` 需要已有整装扫描，仅能与 `all`、`unmeasured` 或 `blocked` 组合。空页不能证明净空、全行程可行或达到交付标准。
