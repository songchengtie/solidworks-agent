# SW 脚手架 v1.1（Phase 1–3）全量实机测试与性能报告

- **测试日期**：2026-12-25
- **实机环境**：Windows x64 / SOLIDWORKS 2024 SP5.0（`32.5.0.0048`）/ `inproc` 默认引擎 / 零 `pywin32`
- **最终编译产物**：`SwJob.Core.dll` SHA-256 `14fcb8f421467281e02cd485eb80fb38905f7f76e358a0a4a22ae8f9c5683b0b`（`/warn:4 /warnaserror+` 零告警）
- **数据来源标注**：下表所有时间、体积、质量、BOM、草图状态、配合转角、哈希与离线用例计数均来自本机实跑 JSON 回执与命令行输出（**查 / 模型 / 算**），无估算或推演数字。

---

## 一、离线回归与静态质量门禁（198/198 全绿）

| 检查套件 | 结果 | 覆盖重点 |
|---|---:|---|
| `app/tests/offline.py` | **72 / 72** | 任务锁、FIFO 队列、取消/恢复、查询防篡改、坐标系与对比契约 |
| `app/tests/offline_native.py` | **73 / 73** | 定向 trace、probe、turn、pattern、stock 标件与冷复开校验 |
| `app/tests/offline_migration.py` | **27 / 27** | Phase 1 嵌套子目录/写+只读合并；Phase 2 16 类特征/13 类配合/增量 trace/`source_delta`；Phase 3 `drawing_sheet`/`fab_pack` 契约 |
| `app/tests/profile_mode.py` | **2 / 2** | `production` 强制冷复开 vs `dev-fast` 跳过冷复开 |
| `unittest`（`test_map`/`test_incremental6`/`test_portal6`） | **24 / 24** | 装配地图、增量图失效、门户索引 |
| `ruff check --select F app` | **0 errors** | 静态未定义符号 / 未使用导入检查 |

---

## 二、Phase 1 实机验证：大装配工程化、2 次冷启合并与 DXF 去水印

| 验证场景 | 任务 ID | 实测耗时 | 实测结果（查 / 模型） |
|---|---|---:|---|
| **嵌套子目录大装 + 轻化自动还原**<br>`机械狗v6.2总装_261224_01.SLDASM`（201 文件，含 `臂模块\` 与 `臂模块\改前备份_261202_2257\` 重名子目录） | `p2-dog-lw-1798231004` | **146.68 s** | `ResolveAllLightWeightComponents` 返回 `code=2` 后自动触发 `SetSuppression2(3)` 兜底还原 85 件 → **`lightweight_left=0`**；总质量 `16.494884 kg` 与 BOM（`83` 种零件 / `1,042` 实例，合计 `16.494884 kg`）误差 `1.08e-11 kg`；`changed=[]` 零污染 |
| **嵌套子目录大装快速导出（无还原对比）** | Phase 1 `export quick` | **73.62 s** | `config="障碍赛（不带臂）"`，质量 `16.4949 kg` |
| **嵌套子目录碳板 1:1 DXF 导出 + 去水印**<br>`臂模块/臂模块底板_碳板_01.SLDPRT` | Phase 1 DXF | **46.14 s** | 自动匹配最大平面 `ExportToDWG2(action=2)` 输出 `26,166 bytes`，`stripped_text_entities=0` |
| **嵌套子目录整装感知采集** | `p1-dog-cap-261225` | **101 s** | `swmodel.cmd asm capture` 成功并写入装配索引 |
| **单清单写+只读 2 次冷启合并**<br>7 步：`build_part×2 + assembly_create + trace + clash + shape + export` | `p1-merge-1798194970` | **102.49 s** | 全流程仅启动 **2 次** SolidWorks（`PID 31704` 写 + `PID 49568` 独立冷复开并串跑 4 步只读）；**4/4 后置只读步命中 `open.reused`**；`swjob query --rehash` 7 步 3 文件全验通过（相比串行 6 次冷启节省 ~120 s 启动开销） |

---

## 三、Phase 2 实机验证：增量重采、16 类零件特征、13 类配合与真实齿轮传动

### 3.1 BR v4.1.7 真实大装配增量重采基准（207 文件 / 1,840 实例 / 3,994 配合）

改动单个零件（`BR-v4.1.6-6S穿槽绑带20宽_带路示意_01.SLDPRT` 修改自定义属性）后对比全量重采与 `swmodel.cmd asm capture-incremental`：

| 阶段指标 | 全量重采 `p2-br-full-1798198374` | 增量重采 `p2-br-inc-1798198374` | 提速倍数 / 变化（算） |
|---|---:|---:|---:|
| **端到端总耗时** | **360.03 s** | **217.44 s** | **1.66×**（节省 `142.59 s`） |
| `rebuild_ms` | `100,444 ms` | `40,603 ms` | **2.47×**（`rebuild=auto`） |
| `features_ms`（零件特征/草图遍历） | `32,198 ms` | `2,651 ms` | **12.15×**（零 COM 复用 `203` 件，仅重读 `1` 变更件） |
| `context_ms`（装配树/配合读取） | `94,270 ms` | `56,698 ms` | **1.66×**（整组复用 `11` 个未变子装配合，仅重读 `2` 脏装配） |

### 3.2 零件特征全覆盖实测（所有草图 100% `status=3, fixed=0`）

| 批次 / 任务 ID | 实测零件 | 覆盖新特征 | 冷复开草图门禁 | 实测体积（模型） | 备注（算） |
|---|---|---|---:|---:|---|
| **P2-A** `test_phase2_live.py`<br>（85.52 s，3 件单会话） | `SlotPlate.SLDPRT` | 直腰形槽、圆弧腰形槽、直线+圆弧混合轮廓、双向 `linear_pattern`、`mirror`、`counterbore`、`countersink` | **7 / 7 全定义** | `91,948.9 mm³` | `fixed=0` |
| 同上 | `TiltedShell.SLDPRT` | `shell`（指定 `open_faces`）、`tilt_axis` ±15° 斜基准面斜孔 | **3 / 3 全定义** | `21,940.3 mm³` | 斜孔圆柱自动编码 `[-1,...]` |
| 同上 | `HelixSpring.SLDPRT` | `helix_sweep` 3D 螺旋弹簧扫描 | **1 / 1 全定义** | `634.9 mm³` | 与理论 `634.77 mm³` 误差 **0.02%** |
| **Bonus** `p2-bonus-1798202095`<br>（94.87 s，3 件单会话） | `LoftBlock.SLDPRT` | 实体 `loft`（30×30 方转 Ø20 圆）+ `face_edges` 顶面全边倒角 C1 + 底面全边圆角 R1.5 | **2 / 2 全定义** | `17,399.72 mm³` | 与棱台理论一致 |
| 同上 | `ThinLoft.SLDPRT` | 薄壁 `loft`（Ø30→Ø20，`thin_thickness=2.0`） | **2 / 2 全定义** | `4,331.49 mm³` | 单实体薄壁 |
| 同上 | `BentPipe.SLDPRT` | 空心 `pipe_sweep`（直线+90°圆弧+直线路径，Ø10、`wall_thickness=1.5`） | **1 / 1 全定义** | `4,257.47 mm³` | 与理论 `4,257.466 mm³` 吻合至 6 位有效数字（`ThinType=0` 为外扩壁厚） |

### 3.3 高级配合与真实 17T / 136T 舵轮齿轮传动实测

| 验证项 | 任务 ID | 实测耗时 | 实测结论（查 / 模型） |
|---|---|---:|---|
| **4 类高级配合**<br>`width` / `symmetric`（零件面+装配基准面）/ `limit_distance` / `limit_angle` | `test_phase2_live.py` P2-B | **89.26 s** | 4 类配合全部创建并冷复开验证通过（累计支持 **13 类**原生配合） |
| **真实 17T / 136T 齿轮装配合 + `turn` 传动比验证**<br>`转向小齿轮M0.6-17T孔6D_改重大_01.SLDPRT` + 导入 STEP `CNC_SW_SpurGear_M0.6_T136_MKIII_250805.SLDPRT`（中心距 45.9 mm） | `p2-gear-17-136-1798197833` + `turn` `method="angle"` | 建装+冷复开+实转全绿 | `gear` 支持无草图导入件圆柱 `face` 选面；`Turn.cs` 新增 `method: "angle"` 临时角度配合精确驱动：17T 旋转 **`-40.000000°`** → 136T 同步旋转 **`+5.000000°`**（精确 `17/136 = 0.125` 传动比，平移误差 `0.000000 mm`） |

---

## 四、Phase 3 实机验证：2D GB 工程图与战队一键加工包

单清单 8 步闭环测试（`test_phase3_live.py`）：`build_part×4`（铝件/钢件/碳板/打印件）→ `assembly_create` → 零件 GB A3 工程图（SLDDRW/PDF/DWG）→ 装配 GB A3 工程图（SLDDRW/PDF，含 BOM 表与自动序号球）→ `fab_pack` 一键加工包。

| 指标 | 实测结果（查） |
|---|---:|
| **总耗时 / SW 启动次数** | **151.93 s / 仅 2 次冷启**（写进程 + 独立冷复开合并执行 3 步只读出图与打包） |
| **文件防篡改保护** | OS 级 `FileAttributes.ReadOnly` 守卫 `SaveAs3` → `verification="verified"`，**0 文件漂移** |
| **零件与装配 GB 图输出** | 正确生成 `.SLDDRW`、`.PDF`、`.DWG`，第一视角、仿宋字体、自动比例、BOM + 序号球无报错 |
| **战队 `fab_pack` 自动分拣** | 按文件名/材料自动分拣输出 `铝件`(STEP+GB图)、`钢件`(STEP+DXF+PDF)、`碳板`(1:1去水印DXF)、`打印件`(STL) + UTF-8 BOM `加工BOM汇总.csv` + `fab_manifest.json` |
| **手绘设置保护** | `options_before == options_after == [True, True, False]`（`10=True, 119=True, 372=False`） |

---

## 五、已知边界与后续方向

1. **`pipe_sweep` / `loft` 薄壁方向说明**：当前 `ThinType=0` 为由基准直径/轮廓**向外**增厚（如 `BentPipe` 基准 Ø10 + 壁厚 1.5 mm 生成内径 Ø10 / 外径 Ø13 管）；如需按外径向内抽壁，可在后续开放 `thin_inward: true`（`ThinType=1`）。
2. **Simulation FEA / 钣金折弯展开**：复杂钣金折弯系数与 Simulation 有限元分析仍不在当前单二进制范围内，保留独立扩展位。
3. **LLM 端到端自动调优（Hillclimbing）**：本轮按用户指示聚焦功能补齐与内核实机闭环，后续可在配额充足时用 Gemini Helium 做端到端盲测与提示词/工具链迭代优化。
