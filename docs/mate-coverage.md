## 多件装配的配合检查 / Mate checks for multi-component assemblies

新建装配时，`pose` 给出初始位置，`fixed` 可以固定基准件。两个或更多实例必须通过配合连成一组。每次插入同一文件都算一个独立实例。允许保留转动、滑动等设计自由度，也支持浮动装配。若所有实例都固定、只填坐标或零件分成互不连接的几组，计划会被拒绝。仅把 `after.mates` 改成零、删去 `after` 或填入 `defined` 都不能代替配合。

For new assemblies, `pose` gives the starting position and `fixed` can anchor a base. Two or more occurrences must be connected by mates. Repeated instances count separately. Floating assemblies and intended rotation or sliding are supported. The planner rejects all-fixed assemblies, coordinates alone and disconnected groups. Changing `after.mates` to zero, omitting `after` or listing `defined` cannot substitute for mates.

| 错误 / Error | 处理 / Action |
|---|---|
| `assembly_mates_required` | 补充实例间配合。Add mates between occurrences. |
| `assembly_all_fixed` | 解除非基准件的固定并定义接口。Float non-base components and mate their interfaces. |
| `assembly_disconnected` | 按错误中列出的实例检查缺失的连接。Check the listed occurrences for missing connections. |
| `inactive_mate` | 检查当前配置是否启用所需配合。Confirm the required mate is active in this configuration. |

编辑旧装配时，新增实例必须通过配合接入保留的组件。不会要求重新声明所有既有配合。生产模式在保存前和独立复开后检查新增配合是否启用、实际引用了哪些实例。查看 `events.jsonl` 的 `assembly.mate_coverage`。只读查询仍可用于诊断旧装配。检查通过只说明配合连接符合上述要求，仍需另验运动自由度、接触面、传动和干涉。

When editing an existing assembly, connect new occurrences to retained components. Existing mates need no redeclaration. In production mode the worker checks that new mates are active and reference the intended occurrences before saving and after an independent reopen. See `assembly.mate_coverage` in `events.jsonl`. Read-only diagnostics remain available for older assemblies. Check intended motion, contact, transmission and interference separately.
