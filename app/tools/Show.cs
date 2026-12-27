using System;
using System.Collections.Generic;
using System.Linq;
using D = System.Collections.Generic.Dictionary<string, object>;
using static SwJob.Util;

namespace SwJob.Tools
{
    // Each line is derived from brief/query. Collect a complete answer before
    // printing so a failed second read cannot leave a partial success message.
    internal sealed class Show
    {
        readonly string job;
        readonly Options options;
        readonly int limit;
        readonly bool filtered;
        readonly List<string> output = new List<string>();
        readonly Func<string[], D> query;

        internal Show(string[] args, Func<string[], D> query)
        {
            options = new Options(args, "file config feature dimension limit", "archive");
            Check(options.Arguments.Count == 1, "usage", "Expected one job ID");
            job = Plan.IdCheck(options.Arguments[0]);
            limit = options.Number("limit", 12);
            Check(limit >= 1 && limit <= 100, "usage", "--limit 范围为 1 到 100");
            filtered = options.Get("feature") != "" || options.Get("dimension") != "";
            Check(!options.Has("feature") || !options.Has("dimension"), "usage",
                  "--feature 与 --dimension 不能同时指定");
            Check(filtered || (options.Get("file") == "" && options.Get("config") == ""),
                  "usage", "--file、--config 与 --feature 或 --dimension 搭配使用");
            this.query = query;
        }

        internal static int Run(string[] args)
        {
            if (args.Length == 1 && Options.IsHelp(args[0]))
            {
                Console.WriteLine("show JOB [--feature NAME | --dimension NAME] [--file FILE] [--config NAME] [--archive] [--limit 1..100]");
                Console.WriteLine("Read recorded measurements. --archive skips live file checks. / 只读实测记录，--archive 跳过当前文件核对。");
                return 0;
            }
            try
            {
                Console.WriteLine(string.Join("\n", new Show(args, Commands.Query).Lines()));
                return 0;
            }
            catch (Exception ex)
            {
                string code = ex is JobError err && err.Code != "usage" ? err.Code + "　" : "";
                Console.Error.WriteLine("无法生成完整摘要。" + code + ex.Message);
                return 2;
            }
        }

        static string NumText(object value)
        {
            if (value == null) return "未知";
            double n = Num(value, "measurement");
            if (Math.Abs(n) < 0.0000005) return "0";
            return n.ToString("F6").TrimEnd('0').TrimEnd('.');
        }

        static string Names(IEnumerable<string> names)
        {
            string joined = string.Join("、", names.Where(x => !string.IsNullOrEmpty(x)));
            return joined == "" ? "未记录" : joined;
        }

        static string Related(D feature, string key)
        {
            if (feature.V(key) == null) return "未记录";
            return Names(feature.Items(key).Select(x => x.S("name", "")));
        }

        D Page(string topic, int? step = null, bool filters = false)
        {
            var args = new List<string> { "query", job, topic, "--offset", "0", "--limit",
                                          topic == "steps" ? "100" : limit.ToString() };
            if (filters)
                foreach (string key in new[] { "file", "feature", "config", "dimension" })
                    if (options.Get(key) != "") args.AddRange(new[] { "--" + key, options.Get(key) });
            if (step.HasValue) args.AddRange(new[] { "--step", step.Value.ToString() });
            if (topic == "steps" && !options.Has("archive"))
                args.AddRange(new[] { "--rehash", "--current" });
            return query(args.ToArray());
        }

        void More(D page)
        {
            if (page["next_offset"] != null)
                output.Add($"  当前显示 {page["returned"]}/{page["total"]} 条，可增加 --limit，或用 swjob.cmd query {job} {page["topic"]} 翻页。");
        }

        static readonly Dictionary<string, string> Reasons = new Dictionary<string, string>
        {
            ["rebuild_failed"] = "重建失败",
            ["mate_error"] = "配合错误",
            ["mate_warning"] = "配合警告",
            ["feature_error"] = "特征错误",
            ["feature_warning"] = "特征警告",
            ["fixed_relation"] = "有固定关系，需核用途",
            ["sketch_relations_unknown"] = "草图关系未核实",
            ["sketch_not_fully_defined"] = "草图未通过完全定义检查",
            ["selected_bore_out_of_reach"] = "实体够不到所选孔",
            ["unknown"] = "未核实"
        };

        static string Finding(D row)
        {
            var d = row.Obj("data");
            string reason = d.S("reason");
            if (!Reasons.TryGetValue(reason, out string label)) label = reason;
            if (d.ContainsKey("code")) label += " " + d["code"];
            if (d.ContainsKey("status"))
                label += $"（状态 {d["status"] ?? "None"}，固定关系 {d.V("fixed_relations") ?? "None"}）";
            if (d.ContainsKey("field")) label += " " + d["field"];
            if (d.ContainsKey("solid_gap_mm")) label += $"，轴向还差 {NumText(d["solid_gap_mm"])} mm，仅针对所选孔";
            string text = $"  {label}　{row["file"]} [{d["config"]}] / {row["name"]}";
            if (d.V("ends") != null && d.Arr("ends").Length != 0) text += "　" + Names(Strings(d["ends"]));
            return text;
        }

        void Trace(D data, string label, int step)
        {
            D t = data.Obj("totals");
            bool rebuilt = data.B("rebuilt");
            output.Add(label + $" [{data["config"]}]　" + (rebuilt ? "重建成功" : "重建失败"));
            output.Add($"  本次选取 {t["selected"]} 个文件与配置组合，{t["features"]} 个特征，{t["dimensions"]} 个尺寸，" +
                       $"{t["sketches"]} 张草图。{t["undefined"]} 张未通过完全定义检查，{t["fixed_relations"]} 条固定关系。");
            output.Add($"  记录 {t["instances"]} 个实例，扫描 {t["scanned_mates"]} 条配合，" +
                       $"实测 {t["measured_mates"]} 条，逐条复用 {t.V("partial_reused_mates", 0)} 条，" +
                       $"整组复用 {t.V("group_reused_mates", 0)} 条，保留 {t["mates"]} 条。" +
                       $"范围内有 {t["mate_errors"]} 个配合错误，{t["feature_errors"]} 个特征错误，" +
                       $"{t.V("axial_gaps", 0)} 处轴向够不到所选孔，{t["issues"]} 项读取异常。");
            if (!rebuilt || t.I("undefined") > 0 || t.I("mate_errors") > 0 || t.I("feature_errors") > 0)
                output.Add("  存在未通过的项目，不能据此作为建模范本。");
            if (filtered) return;
            D found = Page("findings", step);
            output.AddRange(found.Items("rows").Select(Finding));
            More(found);
        }

        static string Movement(D d)
        {
            var changes = d.Items("changes").Where(x => x.S("component") != d.S("driver"))
                .Select(x => x.S("component") + (x["angle_deg"] == null
                    ? "（非同轴或有平移）" : " " + NumText(x["angle_deg"]) + "°")).ToArray();
            string extra = changes.Length == 0 ? "　未测到其他顶层件随动" : "　其他件运动 " + Names(changes);
            if (d.V("observed") != null && d.Arr("observed").Length != 0)
                extra += "　孔轴偏移 " + Names(d.Items("observed").Select(h => NumText(h["offset_mm"]))) + " mm";
            if (d.V("residual") != null && d.Arr("residual").Length != 0)
                extra += "　反向恢复有残差，丢弃副本内的更改后重新打开核对";
            return $"  {d["name"]}　要求 {NumText(d["requested_deg"])}°，实测 {NumText(d["actual_deg"])}°" + extra;
        }

        static string Probe(D d)
        {
            var errors = d.Items("errors");
            int warnings = errors.Count(x => x.B("warning"));
            string rebuilt = d.B("rebuilt") ? "重建成功" : "重建失败";
            string issue = $"{rebuilt}，{errors.Length - warnings} 个错误，{warnings} 个警告";
            string pairs = $"{d["aligned"]}/{d["count"]} 同轴，最大偏心 {NumText(d["max_offset_mm"])} mm";
            if (d.ContainsKey("radial_overlap"))
                pairs += $"，超出径向余量 {d["radial_overlap"]} 处，未测得 {d["unknown"]} 处";
            if (d.ContainsKey("edit"))
            {
                var edit = d.Obj("edit");
                pairs += $"，{edit["name"]} 从 {NumText(edit["from"])} 改到 {NumText(edit["to"])} {edit["unit"]}，{d["moved"]} 件随动";
            }
            return $"  {d["name"]}　{issue}。试改时 {pairs}。" + (d.B("restored") ? "已还原" : "未核实还原");
        }

        void Motion(D d, string op, int step)
        {
            if (op == "pattern")
            {
                output.Add($"  {d["components"]} 个组件，{d["mates"]} 条配合，基线检查 {d["fits"]} 组孔轴。");
                var aligned = Page("fits", step);
                if (aligned.I("total") == aligned.I("returned") && aligned.I("total") == d.I("fits"))
                {
                    var rows = aligned.Items("rows").Select(r => r.Obj("data").Obj("fit")).ToArray();
                    int matches = rows.Count(r => r.S("state") == "aligned");
                    int seated = rows.Count(r => r.V("seat_witnesses") != null && r.I("seat_witnesses") == 4);
                    output.Add($"  原间距下 {matches}/{rows.Length} 同轴，{seated} 组通过座面四点检查。");
                }
            }
            D tests = Page("probes", step);
            foreach (var row in tests.Items("rows"))
                output.Add(op == "turn" ? Movement(row.Obj("data")) : Probe(row.Obj("data")));
            More(tests);
            if (op == "turn")
                output.Add("  以上仅为后台装配求解与重建后的位姿。未测到随动的传动关系仍须复核，齿面接触未验证。");
        }

        void Step(D row)
        {
            string op = row.S("op");
            int index = row.I("step");
            D d = row.Obj("data");
            string file = row.V("file") as string;
            string label = $"第 {index} 步　" + (string.IsNullOrEmpty(file) ? op : file);
            switch (op)
            {
                case "trace": Trace(d, label, index); break;
                case "turn":
                case "probe":
                case "pattern":
                    output.Add(label);
                    Motion(d, op, index);
                    break;
                case "stock":
                    output.Add($"{label}　已测量 {d["stock"]} 种，未核实螺距、等级和采购规格。");
                    D stock = Page("stock", index);
                    foreach (var item in stock.Items("rows"))
                    {
                        D m = item.Obj("data").Obj("measured");
                        string grip = m.B("nut") ? "夹厚 " + NumText(m["grip_mm"]) + " mm" : "不带螺母";
                        output.Add($"  {grip}　{item["file"]} [{m["config"]}]");
                    }
                    More(stock);
                    break;
                case "assembly":
                    output.Add($"{label}　{d["components"]} 个组件，{d["mates"]} 条配合，复用已核规格件 {d.V("reused", 0)} 个。");
                    break;
                case "part":
                case "build_part":
                    output.Add($"{label}　{d["sketches"]} 张草图，{d["dimensions"]} 个尺寸，{d["trials"]} 次试改。");
                    break;
                case "inspect":
                    var t = d.Obj("totals");
                    output.Add($"{label}　{t.V("leaves", "未知")} 个叶实例，{t.V("mates", "未知")} 条配合，{t.V("sketches", "未知")} 张草图。");
                    break;
                default:
                    output.Add($"{label}　{op}，请用 swjob.cmd query {job} steps 查明细。");
                    break;
            }
        }

        void Bore(D d)
        {
            string center = string.Join(", ", d.Arr("local_center_mm").Select(NumText));
            var mates = Strings(d.V("concentric_mates"));
            var title = mates.Length == 0 ? "未记录该孔的同心配合" : Names(mates);
            string name = d.S("name");
            if (!name.Contains("/")) name = d.S("assembly") + " / " + name;
            output.Add($"  {name}　局部孔心 ({center}) mm，Ø{NumText(d["diameter_mm"])}　{title}");
            if (d.V("shafts") == null || d.Arr("shafts").Length == 0)
            {
                output.Add("    没有测得可唯一关联的轴，随动未知");
                return;
            }
            foreach (var shaft in d.Items("shafts"))
            {
                var via = shaft.V("via") as string;
                if (string.IsNullOrEmpty(via)) via = "未记录的中间件";
                output.Add($"    {shaft["component"]}　经 {via}　径向余量 {NumText(shaft.V("radial_clearance_mm"))} mm，" +
                           $"轴向重叠 {NumText(shaft.V("axial_overlap_mm"))} mm");
            }
        }

        void Details(bool saved)
        {
            if (options.Get("feature") != "")
            {
                var features = Page("features", filters: true);
                foreach (D row in features.Items("rows"))
                {
                    D r = row.Obj("data");
                    output.Add($"{row["file"]} [{r["config"]}] / {row["name"]}　{r["kind"]}　" +
                               $"父特征 {Related(r, "parents")}，子特征 {Related(r, "children")}");
                }
                if (features.I("total") == 0) output.Add("当前记录未查到指定特征，注意核对文件、配置和读取范围。");
                More(features);
            }
            var dims = Page("dimensions", filters: true);
            foreach (D row in dims.Items("rows"))
            {
                D d = row.Obj("data");
                string mode = d.V("driving") is bool state ? (state ? "驱动" : "非驱动") : "驱动状态未知";
                string label = saved && row.S("op") == "part" ? "副本最终值" : $"第 {row["step"]} 步";
                output.Add($"  {label}　{row["file"]} [{d.V("config") ?? "None"}] / {row["name"]}　" +
                           $"{NumText(d.V("value"))} {d.V("unit", "未知")}　{mode}");
            }
            if (dims.I("total") == 0) output.Add("当前记录未查到匹配尺寸。");
            More(dims);
            var changes = Page("controls", filters: true);
            foreach (var row in changes.Items("rows"))
            {
                D d = row.Obj("data");
                string effect = d.V("effect") as string;
                string title = effect == "center_x" ? "圆心 X" : effect == "center_y" ? "圆心 Y" :
                               effect == "center_z" ? "圆心 Z" : effect == "diameter" ? "直径" : null;
                string detail = title == null ? "未能唯一归因到单个圆柱面" : title + "变化 " + NumText(d["change_mm"]) + " mm";
                output.Add($"  试改 {row["name"]} 从 {NumText(d["from"])} 到 {NumText(d["to"])} {d["unit"]}，{detail}。" +
                           (d.B("restored") ? "本次试改已还原" : "还原未核实"));
            }
            More(changes);
            var links = Page("impact", filters: true);
            D[] bores = links.Items("rows").Select(r => r.Obj("data")).Where(d => (string)d.V("kind") == "bore").ToArray();
            foreach (var bore in bores) Bore(bore);
            output.Add(bores.Length == 0 ? "当前页没有匹配的孔位实测记录，装配影响未知。" : "孔轴关联来自基线几何和配合，改距后的实际随动需另做装配试改。");
            More(links);
        }

        internal string[] Lines()
        {
            var summary = query(new[] { "brief", job });
            string state = summary.S("state");
            if (state != "succeeded")
            {
                string problem = (summary.V("error") as D)?.V("message") as string ?? summary.S("next");
                string msg = $"{job}　{state}　{problem}";
                if (summary.V("feedback") != null || state == "failed" || state == "needs_review")
                    msg += $"\n  提示：可运行 swmodel.cmd feedback --job {job} 生成脱敏 Issue/PR 草稿。";
                throw new JobError("usage", msg);
            }
            var first = Page("steps");
            output.Add(options.Has("archive") ? "历史记录模式。未核对当前输入和工作副本，不能据此判断当前文件。" :
                       $"已核对 {first["checked_inputs"]} 份任务输入和 {first["checked_files"]} 份工作文件。");
            double queue = summary.V("queue_ms") == null ? 0 : summary.N("queue_ms");
            output.Add($"{job}　用时 {NumText(summary.N("elapsed_ms") / 1000)} 秒，含排队 {NumText(queue / 1000)} 秒");
            if (first.Arr("unsealed_records").Length != 0) output.Add("此旧存档有未封存的记录。");
            if (first["next_offset"] != null) output.Add("仅显示前 100 个步骤。完整清单可用 swjob.cmd query 的 --offset 翻页。");
            foreach (var row in first.Items("rows")) Step(row);
            if (filtered) Details(summary.B("saved"));
            if (summary.B("saved"))
            {
                var cold = Page("reopen");
                output.Add(cold.I("total") > 0
                    ? $"仅写工作副本 {summary["changed_count"]} 份，已核对 {cold["total"]} 条独立复开记录。"
                    : $"副本已保存，复开标记 {summary["verification"]}，当前存档缺少独立复开明细。");
            }
            output.Add("结果仅覆盖本次测量，不作建模交付或实物安装放行。");
            return output.ToArray();
        }
    }
}
