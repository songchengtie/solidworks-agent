using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using D = System.Collections.Generic.Dictionary<string, object>;
using static SwJob.Util;

namespace SwJob.Tools
{
    internal static class Records
    {
        internal static void Require(bool ok, string message)
        {
            if (!ok) throw new JobError("record_changed", message);
        }

        internal static string Child(string directory, string name)
        {
            Require(!string.IsNullOrWhiteSpace(name) && !Path.IsPathRooted(name), "Invalid relative path");
            string path = Path.GetFullPath(Path.Combine(directory, name));
            Require(UnderDir(path, directory), "Record outside attempt: " + name);
            return path;
        }

        internal static D[] Rows(string file)
        {
            object data = Serializer().DeserializeObject(ReadText(file));
            Require(data is object[], "Expected array " + Path.GetFileName(file));
            return ((object[])data).Select(item =>
                item as D ?? throw new JobError("invalid_json", "Expected record in " + Path.GetFileName(file))).ToArray();
        }

        internal static IEnumerable<D> Events(string folder)
        {
            foreach (string line in File.ReadLines(Path.Combine(folder, "events.jsonl"), Utf))
                yield return Parse(line);
        }

        // Check the record digests over the bytes actually read, including any BOM.
        // The manifest must be closed against simultaneous replacement at both ends.
        internal static void Seals(string folder, D state)
        {
            D seals = state.Obj("record_hashes");
            foreach (string file in new[] { "request.json", "input.json", "output.json", "steps.json" })
                Require(seals.ContainsKey(file), "unsealed " + file);
            foreach (var entry in seals)
            {
                string file = Path.Combine(folder, Base(entry.Key));
                Require(FileHash(file) == (string)entry.Value, "record changed " + entry.Key);
            }
        }

        internal static bool IsNumber(object value) =>
            value is int || value is long || value is decimal || value is double || value is float;

        internal static bool Equal(object first, object second)
        {
            if (ReferenceEquals(first, second)) return true;
            if (first == null || second == null) return false;
            if (first is D a && second is D b)
                return a.Count == b.Count && a.All(x => b.ContainsKey(x.Key) && Equal(x.Value, b[x.Key]));
            if (first is D || second is D) return false;
            if (first is string || second is string || first is bool || second is bool) return first.Equals(second);
            if (IsNumber(first) && IsNumber(second))
            {
                if (first is double || second is double) return Convert.ToDouble(first) == Convert.ToDouble(second);
                return Convert.ToDecimal(first) == Convert.ToDecimal(second);
            }
            if (first is IEnumerable one && second is IEnumerable two)
            {
                var x = one.Cast<object>().ToArray();
                var y = two.Cast<object>().ToArray();
                return x.Length == y.Length && x.Zip(y, Equal).All(ok => ok);
            }
            return first.Equals(second);
        }

        internal static void Count(D totals, string key, long value = 1)
        {
            long previous = Convert.ToInt64(totals.V(key, 0));
            totals[key] = checked(previous + value);
        }

        internal static void Merge(D totals, D values)
        {
            foreach (string key in values.Keys) Count(totals, key, values.I(key));
        }

        internal static double Median(IEnumerable<double> source)
        {
            double[] vals = source.OrderBy(x => x).ToArray();
            Require(vals.Length > 0, "No observations");
            int middle = vals.Length / 2;
            return vals.Length % 2 == 1 ? vals[middle] : (vals[middle - 1] + vals[middle]) / 2;
        }

        internal static D State(string job, out string folder)
        {
            string root = Path.Combine(Home, "jobs", Plan.IdCheck(job));
            D state = Read(Path.Combine(root, "state.json"));
            Require(state.S("id") == job && state.I("number") > 0, "job mismatch");
            folder = Path.Combine(root, "attempt-" + state.I("number").ToString("000"));
            Require(Same(folder, state.S("attempt")), "attempt mismatch");
            return state;
        }

        internal static string Fingerprint(object value)
        {
            var text = new StringBuilder();
            Append(text, value);
            return Sha(Utf.GetBytes(text.ToString()));
        }

        static void Quoted(StringBuilder text, string s)
        {
            text.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': text.Append("\\\""); break;
                    case '\\': text.Append("\\\\"); break;
                    case '\n': text.Append("\\n"); break;
                    case '\r': text.Append("\\r"); break;
                    case '\t': text.Append("\\t"); break;
                    case '\b': text.Append("\\b"); break;
                    case '\f': text.Append("\\f"); break;
                    default:
                        if (c < 32) text.Append("\\u").Append(((int)c).ToString("x4"));
                        else text.Append(c);
                        break;
                }
            }
            text.Append('"');
        }

        // Keep integers, booleans and decimal observations distinct in the
        // canonical JSON used by the original evidence reports.
        static void Append(StringBuilder text, object value)
        {
            if (value == null) text.Append("null");
            else if (value is bool flag) text.Append(flag ? "true" : "false");
            else if (value is string s) Quoted(text, s);
            else if (value is D dictionary)
            {
                text.Append('{');
                bool first = true;
                foreach (var key in dictionary.Keys.OrderBy(k => k, StringComparer.Ordinal))
                {
                    if (!first) text.Append(',');
                    Quoted(text, key);
                    text.Append(':');
                    Append(text, dictionary[key]);
                    first = false;
                }
                text.Append('}');
            }
            else if (value is IEnumerable list)
            {
                text.Append('[');
                bool first = true;
                foreach (object item in list)
                {
                    if (!first) text.Append(',');
                    Append(text, item);
                    first = false;
                }
                text.Append(']');
            }
            else if (value is long || value is int) text.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
            else
            {
                Require(IsNumber(value), "Unsupported evidence value");
                double number = Convert.ToDouble(value);
                Require(!double.IsInfinity(number) && !double.IsNaN(number), "Nonfinite evidence");
                string token = number.ToString("R", CultureInfo.InvariantCulture).ToLowerInvariant();
                text.Append(token);
                if (!token.Contains(".") && !token.Contains("e")) text.Append(".0");
            }
        }
    }
}
