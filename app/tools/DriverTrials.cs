using System;
using System.Linq;
using D = System.Collections.Generic.Dictionary<string, object>;
using static SwJob.Util;
using static SwJob.Tools.Records;
using static SwJob.Tools.Geometry;

namespace SwJob.Tools
{
    // A dimension is only a candidate until a reversible trial shows the
    // expected geometric change and checks all other dimension values.
    internal static class DriverTrials
    {
        const double Tolerance = 1e-5;
        static bool Near(double left, double right) => Math.Abs(left - right) <= Tolerance;

        internal static bool Editable(D item)
        {
            return item.V("driving") is true && item.V("linked") is false &&
                   item.V("read_only") is false && item.V("owner") is D owner && owner.Count > 0 &&
                   (item.V("unit") as string == "mm" || item.V("unit") as string == "deg") && Finite(item.V("value"));
        }

        internal static bool SameSource(D trial, D record)
        {
            return trial != null && trial.V("commit") is false && trial.S("file") == record.S("file") &&
                   trial.V("source_sha256") is string sha && sha.Length > 0 &&
                   sha == record.S("sha256") && trial.Obj("initial").S("config") == record.S("config");
        }

        static bool OneSketch(D state, D sketch)
        {
            var data = state.Items("sketch_data");
            return state.I("bodies") == 1 && state.I("sketches") == 1 && data.Length == 1 &&
                   data[0].S("name") == sketch.S("name") && data[0].I("status") == 3 && data[0].I("fixed") == 0;
        }

        static bool SameOrigin(double[] a, double[] b)
        {
            return a != null && b != null && a[0] == b[0] && Near(a[1], b[1]) && Near(a[2], b[2]);
        }

        static bool OnlyRequested(D before, D after, D change)
        {
            D oldValues = before.Obj("dims");
            D newValues = after.Obj("dims");
            string name = change.S("name");
            if (oldValues.Count != before.I("dimensions") || newValues.Count != oldValues.Count ||
                !oldValues.ContainsKey(name)) return false;
            foreach (var entry in oldValues)
            {
                string key = entry.Key;
                double[] old = Vector(entry.Value, 2);
                double[] now = Vector(newValues.V(key), 2);
                if (old == null || now == null || now[0] != old[0]) return false;
                if (key == name && !Near(old[1], change.N("from"))) return false;
                if (!Near(now[1], key == name ? change.N("to") : old[1])) return false;
            }
            return true;
        }

        static bool Thickness(D before, D observed, D driver, D sketch, double thickness, int axis,
                              double step, double[] box, D delta)
        {
            if (!Equal(driver.V("owner"), sketch.V("owner")) || !Near(driver.N("value"), thickness) ||
                !Equal(observed["cylinders"], before["cylinders"]) ||
                !Near(box[axis + 3] - box[axis], step) || delta.N("volume_delta") * step <= 0) return false;
            for (int k = 0; k < box.Length; k++)
                if (k % 3 != axis && !Near(box[k], 0)) return false;
            return true;
        }

        static bool Bore(D observed, D driver, D[] dimensions, double[] inner, double[] outer,
                         D change, double step, double[] box, D delta)
        {
            if (!dimensions.Any(d => Equal(d, driver)) || !Near(change.N("from"), inner[3]) ||
                !Equal(delta.Arr("removed"), new[] { inner }) || delta.Arr("added").Length != 1 ||
                delta.N("volume_delta") * step >= 0 || !box.All(v => Near(v, 0))) return false;
            var newInner = Vector(delta.Arr("added")[0], 4);
            if (!SameOrigin(inner, newInner) || newInner[3] <= 0 || newInner[3] >= outer[3] ||
                !Near(newInner[3], change.N("to"))) return false;
            var cylinders = observed.Arr("cylinders");
            return cylinders.Length == 2 && cylinders.Any(x => Equal(x, outer)) && cylinders.Any(x => Equal(x, newInner));
        }

        internal static D Annulus(D trial, D record, D sketch, D[] dimensions)
        {
            if (!SameSource(trial, record) || dimensions.Length != 2 ||
                !dimensions.All(d => Editable(d) && d.S("unit") == "mm")) return null;
            D initial = trial.Obj("initial"), final = trial.Obj("final");
            if (!OneSketch(initial, sketch) || !OneSketch(final, sketch)) return null;
            foreach (string key in new[] { "dims", "box", "cylinders", "config", "bodies" })
                if (!Equal(initial[key], final[key])) return null;
            var cylinders = initial.Arr("cylinders").Select(value => Vector(value, 4)).ToArray();
            if (cylinders.Length != 2 || !SameOrigin(cylinders[0], cylinders[1])) return null;
            double[] inner = cylinders[0], outer = cylinders[1];
            if (inner[3] > outer[3]) { var tmp = outer; outer = inner; inner = tmp; }
            if (inner[3] <= 0 || inner[3] >= outer[3] || inner[0] < 0 || inner[0] > 2 ||
                inner[0] != Math.Truncate(inner[0])) return null;
            var diameters = dimensions.Select(d => d.N("value")).OrderBy(v => v).ToArray();
            if (!Near(diameters[0], inner[3]) || !Near(diameters[1], outer[3])) return null;
            int axis = (int)inner[0];
            var bounds = Vector(initial.V("box"), 6);
            if (!ValidBox(bounds)) return null;
            double thickness = bounds[axis + 3] - bounds[axis];
            if (thickness <= 0) return null;
            D tested = new D();
            foreach (var run in trial.Items("runs"))
            {
                D change = run.Obj("trial");
                string name = change.S("name");
                var matches = record.Items("dimensions").Where(d => d.S("name") == name && d.V("owner") is D).ToArray();
                if (matches.Length != 1 || !Editable(matches[0]) || matches[0].S("unit") != "mm" ||
                    change.S("unit", "mm") != "mm" || !run.B("restored")) continue;
                D driver = matches[0], observed = run.Obj("changed"), delta = run.Obj("delta");
                if (initial.S("config") != observed.S("config") || !OneSketch(observed, sketch) ||
                    !OnlyRequested(initial, observed, change) || !Near(driver.N("value"), change.N("from")) ||
                    delta.I("unrelated_dimensions") != initial.I("dimensions") - 1) continue;
                var box = Vector(delta.V("box_delta"), 6);
                var changed = Vector(observed.V("box"), 6);
                if (!ValidBox(changed) || box == null ||
                    !Enumerable.Range(0, 6).All(i => Near(changed[i] - bounds[i], box[i]))) continue;
                double step = change.N("to") - change.N("from");
                if (Thickness(initial, observed, driver, sketch, thickness, axis, step, box, delta))
                    tested["thickness"] = name;
                if (Bore(observed, driver, dimensions, inner, outer, change, step, box, delta))
                    tested["bore"] = name;
            }
            if (tested.Count != 2 || tested.S("thickness") == tested.S("bore")) return null;
            return new D
            {
                ["bore_mm"] = inner[3], ["outside_mm"] = outer[3],
                ["thickness_mm"] = thickness, ["drivers"] = tested
            };
        }

        internal static D Observation(D run)
        {
            D delta = run.Obj("delta");
            return new D
            {
                ["change"] = run["trial"], ["restored"] = run["restored"],
                ["volume_delta_mm3"] = delta["volume_delta"], ["box_delta_mm"] = delta["box_delta"],
                ["added"] = delta["added"], ["removed"] = delta["removed"],
                ["unrelated_dimensions"] = delta["unrelated_dimensions"]
            };
        }
    }
}
