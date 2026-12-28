using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using D = System.Collections.Generic.Dictionary<string, object>;
using static SwJob.Util;

namespace SwJob.Tools
{
    internal static class BuildSpecs
    {
        static string Template(D part, string extension)
        {
            string path = Path.GetFullPath(part.S("template"));
            Check(File.Exists(path) && CI.Equals(Path.GetExtension(path), extension), "missing_file",
                  "Expected an existing " + extension + " template");
            return path;
        }

        static D Build(D spec, string root, D[] steps, string note)
        {
            return new D
            {
                ["schema"] = 1, ["id"] = Plan.IdCheck(spec.S("id")),
                ["engine"] = spec.S("engine", "inproc"), ["source"] = root, ["units"] = "mm-deg",
                ["steps"] = steps, ["notes"] = note
            };
        }

        internal static D Drawing(D spec)
        {
            D[] parts;
            if (spec.ContainsKey("parts"))
            {
                var shared = new[] { "template", "config", "material", "database" };
                parts = spec.Items("parts").Select(part =>
                {
                    var item = new D(part);
                    foreach (string k in shared)
                        if (!item.ContainsKey(k) && spec.ContainsKey(k)) item[k] = spec[k];
                    return item;
                }).ToArray();
            }
            else parts = new[] { spec };
            Check(parts.Length > 0, "bad_batch", "parts must be a nonempty array");
            var steps = parts.Select(Part).ToArray();
            var source = Path.GetFullPath(spec.S("source", steps[0].S("template")));
            if (Path.HasExtension(source) && !Directory.Exists(source)) source = Path.GetDirectoryName(source);
            return Build(spec, source, steps,
                "source-free drawing build. reference intentionally omitted; batch steps share one session");
        }

        static bool Coordinate(object value) =>
            value is int || value is long || value is double || value is decimal;

        static D Part(D part)
        {
            foreach (var field in new[] { "config", "database", "material" })
                Check(part.ContainsKey(field), "invalid_field", "Missing field " + field);
            string template = Template(part, ".prtdot");
            var features = part.Items("features");
            Check(features.Length > 0, "bad_features", "Expected at least one feature");
            var post = new[] { "fillet", "chamfer", "circular_pattern" };
            int sketches = 0;
            var normalized = new List<D>();
            foreach (D raw in features)
            {
                raw.S("title");
                var feature = new D(raw);
                object[] polygons = raw.Arr("polygons", true);
                if (polygons.Length > 0 && polygons[0] is object[] point &&
                    point.Length == 2 && point.All(Coordinate))
                    polygons = new object[] { polygons };
                feature["polygons"] = polygons;
                feature["circles"] = raw.Arr("circles", true);
                normalized.Add(feature);
                if (!post.Contains(raw.S("kind", "boss"))) ++sketches;
            }
            var expect = part.ContainsKey("expect") ? new D(part.Obj("expect")) : new D();
            Check(expect.I("sketches", sketches) == sketches, "count_contract",
                  "expect.sketches does not match sketch-producing features");
            expect["sketches"] = sketches;
            string output = part.S("file").Replace('\\', '/');
            Check(!Path.IsPathRooted(output) && !output.Split('/').Any(x => x == ".." || x.Length == 0),
                  "unsafe_name", "Expected relative part path within the work directory");
            return new D
            {
                ["op"] = "build_part", ["file"] = output, ["config"] = part.S("config", ""),
                ["origin"] = part.S("origin", "drawing"), ["template"] = template,
                ["template_sha256"] = FileHash(template), ["database"] = part.S("database", ""),
                ["material"] = part.S("material", ""), ["features"] = normalized,
                ["copy"] = false, ["trials"] = Array.Empty<object>(), ["expect"] = expect
            };
        }

        internal static D Assembly(D spec)
        {
            string template = Template(spec, ".asmdot");
            var parts = new List<D>();
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (D part in spec.Items("parts"))
            {
                string key = part.S("key");
                Check(keys.Add(key), "duplicate_component", "Duplicate instance key " + key);
                object pose = part.V("pose");
                if (pose == null) pose = new[] { 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0 };
                else part.Vec("pose", 12);
                var item = new D
                {
                    ["file"] = part.S("file"), ["key"] = key,
                    ["config"] = part.S("config", spec.S("config", "默认")), ["pose"] = pose
                };
                if (part.ContainsKey("fixed")) item["fixed"] = part.B("fixed");
                parts.Add(item);
            }
            Check(parts.Count != 0, "bad_batch", "parts must be a nonempty array");
            var mates = spec.Items("mates", true);
            Plan.ValidateNewAssembly(parts.ToArray(), mates);
            var step = new D
            {
                ["op"] = "assembly_create", ["file"] = Base(spec.S("file")),
                ["template"] = template, ["template_sha256"] = FileHash(template),
                ["config"] = spec.S("config", ""), ["parts"] = parts, ["mates"] = mates,
                ["defined"] = spec.Arr("defined", true),
                ["after"] = spec.V("after", new { components = parts.Count, mates = mates.Length }),
                ["scan"] = spec.B("scan")
            };
            string source = Path.GetFullPath(spec.S("source", Path.GetDirectoryName(template)));
            return Build(spec, source, new[] { step },
                         "OpenDoc6 + AddComponents3 minimal assembly. AddComponent4 is not used.");
        }
    }
}
