using System;
using System.Collections.Generic;
using System.Linq;
using D = System.Collections.Generic.Dictionary<string, object>;
using Feature = System.Tuple<object, string, string>;
using static SwJob.Util;
using static SwJob.Tools.Records;
using static SwJob.Tools.DriverTrials;

namespace SwJob.Tools
{
    internal sealed class SketchProfiles
    {
        readonly D record;
        readonly D[] features;
        readonly D[] sketches;
        readonly D[] dimensions;
        readonly D[] trials;
        readonly Dictionary<Feature, D> byReference = new Dictionary<Feature, D>();
        readonly ILookup<Feature, D> drivers;
        readonly D concerns = new D();

        internal SketchProfiles(D source, D metadata, D[] allTrials)
        {
            record = source;
            features = source.Items("features");
            sketches = source.Items("sketches");
            dimensions = source.Items("dimensions");
            trials = allTrials.Where(t => SameSource(t, record)).ToArray();
            foreach (var item in features) byReference[Reference(item)] = item;
            drivers = dimensions.Where(Editable).ToLookup(d => Reference(d.Obj("owner")));
            if (!Complete(features, sketches)) concerns["sketch_inventory_mismatch"] = true;
            if (!metadata.B("rebuilt")) concerns["root_rebuild_failed"] = true;
            if (source.V("config_rebuilt") is false) concerns["config_rebuild_failed"] = true;
            Flag("context_issues", metadata.I("context_issues"));
            Flag("issues", record.Arr("issues").Length);
            Flag("external_refs", record.Arr("references").Length);
            Flag("feature_codes", features.Count(f => f.V("error") != null && !Equal(f["error"], 0)));
            Flag("sketch_status", sketches.Count(s => !Equal(s.V("status"), 3) || !(s.V("fully_defined") is true)));
            Flag("fixed_or_unknown", sketches.Count(s => !Equal(s.V("fixed"), 0)));
            Flag("suppressed_or_unknown", sketches.Count(s => !(s.V("suppressed") is false)));
            if (sketches.Length == 0) concerns["no_sketch"] = true;
            if (!string.IsNullOrEmpty(source.V("owner") as string)) concerns["virtual"] = true;
        }

        void Flag(string reason, int count)
        {
            if (count != 0) concerns[reason] = count;
        }

        static Feature Reference(D item) => item == null ? null :
            Tuple.Create(item.V("id"), item.V("kind") as string, item.V("name") as string);

        // Count copies as well as distinct references. Absorbed sketches are
        // part of the inventory, even when several features share a name.
        internal static bool Complete(D[] features, D[] sketches)
        {
            var remaining = new Dictionary<Feature, int>();
            foreach (var row in features)
            {
                if (row.S("kind") != "ProfileFeature" && row.S("kind") != "3DProfileFeature") continue;
                var id = Reference(row);
                remaining.TryGetValue(id, out int previous);
                remaining[id] = previous + 1;
            }
            foreach (var sketch in sketches)
            {
                var id = Reference(sketch);
                if (!remaining.TryGetValue(id, out int count)) return false;
                if (count == 1) remaining.Remove(id);
                else remaining[id] = count - 1;
            }
            return remaining.Count == 0;
        }

        D Method(D sketch, bool detailed)
        {
            var ownerKey = Reference(sketch.V("owner") as D);
            D owner = null;
            if (ownerKey != null) byReference.TryGetValue(ownerKey, out owner);
            D relations = new D();
            if (sketch.V("relations") != null)
                foreach (var entry in sketch.Items("relations")) Count(relations, entry.S("kind"), entry.I("count"));
            D[] candidates = drivers[Reference(sketch)].ToArray();
            D[] lengths = candidates.Where(d => d.S("unit") == "mm").ToArray();
            bool ring = !record.B("assembly") && sketches.Length == 1 && owner != null &&
                        owner.S("kind") == "Extrusion" && owner.V("suppressed") is false &&
                        Equal(sketch.V("status"), 3) && Equal(sketch.V("fixed"), 0) && sketch.V("suppressed") is false &&
                        relations.I("COINCIDENT", 0) == 1 && relations.I("DIAMETER", 0) == 2 && lengths.Length == 2;
            D proof = null;
            if (ring && concerns.Count == 0)
            {
                foreach (D trial in trials)
                {
                    proof = Annulus(trial, record, sketch, lengths);
                    if (proof != null) break;
                }
            }
            var result = new D
            {
                ["sketch"] = sketch.S("name"), ["owner"] = owner?.V("name"), ["kind"] = owner?.V("kind"),
                ["relations"] = relations, ["drivers"] = candidates.Length, ["status"] = sketch.V("status"),
                ["fixed"] = sketch.V("fixed"), ["annulus_candidate"] = ring, ["proof"] = proof
            };
            if (detailed)
            {
                result["fully_defined"] = sketch.V("fully_defined");
                result["suppressed"] = sketch.V("suppressed");
                result["id"] = sketch.V("id");
                result["editable"] = candidates.Select(d => new D
                    { ["name"] = d.S("name"), ["value"] = d["value"], ["unit"] = d.S("unit") }).ToArray();
            }
            return result;
        }

        internal D Profile(bool detailed = false)
        {
            var kinds = new D();
            foreach (var item in features)
                if (item.V("suppressed") is false) Count(kinds, item.S("kind"));
            return new D
            {
                ["trials"] = trials.SelectMany(t => t.Items("runs")).Select(Observation).ToArray(),
                ["assembly"] = record.B("assembly"), ["sha256"] = record["sha256"],
                ["owner"] = record.V("owner"), ["configs"] = record.Arr("configurations"),
                ["concerns"] = concerns, ["methods"] = sketches.Select(s => Method(s, detailed)).ToArray(),
                ["features"] = kinds, ["drivers"] = dimensions.Count(Editable), ["dimensions"] = dimensions.Length
            };
        }

        internal static D[] Batch(D input)
        {
            var meta = input.Obj("meta");
            var trials = input.Items("trials");
            return input.Items("records").Select(r => new SketchProfiles(r, meta, trials).Profile()).ToArray();
        }
    }
}
