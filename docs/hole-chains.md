# 矩形板孔组标注 / Hole dimensions on rectangular plates

[English](#english) · [使用指南](../README.zh-CN.md) · [MIT 声明](third-party/hole-chains-MIT.txt)

`drawing_sheet.dimensions` 在零件工程图上创建关联尺寸。矩形板有一到两组完整的矩形孔阵时，可用 `hole_chains` 生成这份列表。第一组标在下、左两侧，第二组标在上、右两侧。每组都从左边、下边定位首孔，再标相邻孔距。总宽、总高放在外层，孔径用引线。图面无需另附孔心坐标表。

## 示例 / Example

下面的尺寸和偏差仅用于演示。先确认投影方向、实际孔阵、工艺要求和图纸空间，再换成相应数值。把代码保存为仓库根目录下的 `plate.py`，源目录放入相符的零件，指定本机工程图模板。

The numbers and tolerances below are illustrative. Confirm the projection, pattern, engineering requirements and available sheet space. Save the script as `plate.py` at the repository root. Supply your own matching part and local template.

```python
from pathlib import Path
import json
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent / "app"))
from hole_chains import hole_chains
from swplan import Job

groups = [
    dict(x_mm=[12, 72], y_mm=[14, 54], diameter_mm=7.5,
         leader_mm=[106, 91], tolerance_mm=[-0.03, 0.09],
         countersink=dict(diameter_mm=13, leader_mm=[117, 49],
                          tolerance_mm=[0, 0.12], suffix="×82°")),
    dict(x_mm=[33, 43, 59], y_mm=[23, 39], diameter_mm=4.4,
         leader_mm=[118, 27]),
]
marks = hole_chains("Face", [84, 64], 2, groups,
                    overall_tol_mm=0.18, position_tol_mm=0.07)
job = Job("plate01", Path("input"))
job.drawing_sheet(
    "Plate.SLDPRT", Path("sheet.drwdot"),
    sheet_scale=[2, 1],
    views=[dict(name="Face", view="front", x_mm=185, y_mm=210)],
    dimensions=marks,
    formats=["slddrw", "pdf"], out_dir="out",
)
Path("plate.json").write_text(json.dumps(job.data, ensure_ascii=False, indent=2), encoding="utf8")
```

```powershell
py -3.12 .\plate.py
.\swjob.cmd plan .\plate.json --json
# 确认计划后运行 / Run after checking the plan
.\swjob.cmd run .\plate.json --json
```

## 输入和验收

- `size_mm` 为正投影矩形的宽、高。孔列 `x_mm` 从左边量，孔行 `y_mm` 从下边量，单位均为模型毫米。每个列、行组合必须有孔。标注器只取定位和尺寸所需的边，孔数和沉头角度来自输入，请先对照模型确认。
- `scale` 为视图放大倍数，2 表示 2∶1。`leader_mm` 是从视图中心到引线文字的纸面毫米，向右、向上为正。保证被选孔的内外圆可见。厚度可在另一视图单独标。
- `overall_tol_mm` 给总宽高加对称偏差。`position_tol_mm` 只给每条尺寸链的首段加对称偏差。孔径的 `tolerance_mm` 按下偏差、上偏差排列。省略时不另加偏差。若每个孔心都相对于同一基准独立验收，须在技术要求中另行明确。未注公差按项目已批准的要求在模板或 `notes` 中填写。
- 也可在 JSON 中直接传非空 `dimensions`。每项提供 `view`、`scale`、`axis`、`targets`、`value_mm` 和 `at_mm`。`h`、`v` 各取两个目标，`d` 取一个圆。目标的 `xy_mm` 是以投影视图中心为零点的模型毫米，直边取边上一点，圆取中心并给出 `diameter_mm`。`at_mm` 以同一中心计纸面毫米。可选的孔径前缀如 `4×<MOD-DIAM>`，后缀如 `×82°`。
- 显式标注与 `auto_dimensions=true` 互斥。省略 `dimensions` 保留原行为。导出前按视图复核重建后的尺寸与偏差，悬空或错误时任务失败。检查 `drawing-sheet-N.json` 的 `dimensions` 和实际 PDF，确认字距、箭头、引线、图框和相邻视图有足够间隔。仍需人工审图。

## English

Use `drawing_sheet.dimensions` for associative dimensions on a part drawing. The optional Python helper accepts one or two complete rectangular arrays. It puts the first row of dimensions below and to the left, the second above and to the right. Each chain starts at the left or bottom edge and continues with adjacent pitches. Overall dimensions sit outside the chains.

- Supply projected width and height in model mm. Measure `x_mm` from the left and `y_mm` from the bottom. Every combination must exist. Check counts and countersink angles against the model. The helper only selects edges needed by the dimensions.
- `scale` is the actual view ratio, e.g. 2 for 2:1. Enter each `leader_mm` in paper mm relative to the view center, positive right and up. Both rims must be visible for a countersink.
- `overall_tol_mm` applies to width and height. `position_tol_mm` applies only to the first link of each chain. Use `tolerance_mm` for lower and upper diameter deviations. Omitted limits stay unset. State independent datum requirements and approved general tolerances in the template or sheet `notes`.
- For custom JSON, each entry specifies `view`, `scale`, `axis`, `targets`, `value_mm` and `at_mm`. Use two targets for `h` or `v`, one circle for `d`. Specify `xy_mm` in model mm from the view center. Use a point on a straight edge or the circle center plus `diameter_mm`. Label positions in `at_mm` use paper mm from the same center. Optional diameter text can include `prefix` such as `4×<MOD-DIAM>` and `suffix` such as `×82°`.
- Explicit dimensions require a nonempty list and cannot be combined with `auto_dimensions=true`. Omit the list to retain existing behavior. Rebuild checks include the owning view, actual value, tolerance and attachment. Review `dimensions` in `drawing-sheet-N.json` and inspect the exported drawing for clearance between labels, leaders, arrows, frames and adjacent views.
