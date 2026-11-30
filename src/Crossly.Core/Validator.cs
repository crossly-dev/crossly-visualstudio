// Validates a document against the bundled Crossly schemas and turns each error into a span of the text,
// with a "did you mean" suggestion (and a quick fix) for mistyped trigger/condition/action types and keys.
// Port of crossly-vscode src/validator.js + src/problems.js. Like that validator, it implements exactly
// the JSON Schema keywords the Crossly schemas use and AssertSupported throws on any other, so a schema
// change can never be silently half-checked (the unit tests run it over every bundled schema).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Crossly.Core
{
    public enum FixKind { None, ReplaceValue, RenameKey }

    public sealed class Diagnostic
    {
        /// <summary>JSON Pointer of the offending value ("" for the root).</summary>
        public string Pointer;
        public string Message;
        public int Start, End;
        /// <summary>The suggested name for a "did you mean", else null.</summary>
        public string Suggestion;
        public FixKind Fix;

        /// <summary>The text that replaces [Start, End) to apply the suggestion.</summary>
        public string Replacement => Suggestion == null ? null : JsonNode.Quote(Suggestion);

        public string FullMessage => $"{(Pointer.Length == 0 ? "(root)" : Pointer)} {Message}";

        public override string ToString() => FullMessage;
    }

    public sealed class ValidationResult
    {
        public CrosslyFileKind Kind;
        public JsonParseResult Parse;
        public List<Diagnostic> Diagnostics = new List<Diagnostic>();
        public bool Ok => Parse != null && Parse.Ok && Diagnostics.Count == 0;
    }

    public sealed class Validator
    {
        static readonly HashSet<string> Annotations = new HashSet<string> { "$schema", "$id", "title", "description", "$comment", "examples", "default", "$defs" };
        static readonly HashSet<string> Supported = new HashSet<string>(Annotations.Concat(new[]
        {
            "type", "properties", "required", "additionalProperties", "const", "enum", "oneOf", "anyOf", "minLength", "maxLength",
            "items", "minItems", "maxItems", "$ref", "pattern", "minimum", "maximum", "exclusiveMinimum", "propertyNames",
        }));

        readonly SchemaSet _schemas;

        public Validator(SchemaSet schemas) { _schemas = schemas; }

        public static Validator Bundled => new Validator(SchemaSet.Bundled);

        /// <summary>Throws if a schema uses a keyword this validator does not implement.</summary>
        public static void AssertSupported(JsonNode schema, string path = "#")
        {
            if (schema == null) return;
            if (schema.Kind == JsonKind.Array)
            {
                for (int i = 0; i < schema.Items.Count; i++) AssertSupported(schema.Items[i], $"{path}/{i}");
                return;
            }
            if (schema.Kind != JsonKind.Object) return;
            foreach (var k in schema.Keys)
            {
                if (!Supported.Contains(k)) throw new NotSupportedException($"Unsupported JSON Schema keyword \"{k}\" at {path}. The Crossly validator needs updating.");
                var v = schema.Get(k);
                if (k == "properties" || k == "$defs") foreach (var p in v.Keys) AssertSupported(v.Get(p), $"{path}/{k}/{p}");
                else if (k == "oneOf" || k == "anyOf") AssertSupported(v, $"{path}/{k}");
                else if (k == "items" || k == "propertyNames" || (k == "additionalProperties" && v.Kind == JsonKind.Object)) AssertSupported(v, $"{path}/{k}");
            }
        }

        /// <summary>Validate a document's text as a file of the given kind.</summary>
        public ValidationResult ValidateText(string text, CrosslyFileKind kind)
        {
            var result = new ValidationResult { Kind = kind, Parse = JsonParser.Parse(text ?? "") };
            var schema = _schemas.RootFor(kind);
            // Syntax errors are the JSON editor's to report; only a complete document is checked against the schema.
            if (schema == null || !result.Parse.Ok) return result;
            Validate(schema, result.Parse.Root, "", result.Diagnostics);
            return result;
        }

        public List<Diagnostic> Validate(JsonNode schema, JsonNode value)
        {
            var list = new List<Diagnostic>();
            Validate(schema, value, "", list);
            return list;
        }

        static string Ptr(string path, object key) => $"{path}/{key.ToString().Replace("~", "~0").Replace("/", "~1")}";

        static Diagnostic At(JsonNode node, string path, string message)
        {
            var d = new Diagnostic { Pointer = path, Message = message };
            SpanFor(node, out d.Start, out d.End);
            return d;
        }

        /// <summary>A property's key for objects and arrays (as crossly-vscode underlines), else the value itself.</summary>
        static void SpanFor(JsonNode node, out int start, out int end)
        {
            if ((node.Kind == JsonKind.Object || node.Kind == JsonKind.Array) && node.ParentProperty != null)
            {
                start = node.ParentProperty.KeyStart;
                end = node.ParentProperty.KeyEnd;
            }
            else if (node.Kind == JsonKind.Object || node.Kind == JsonKind.Array)
            {
                start = node.Start;
                end = node.Start + 1;
            }
            else
            {
                start = node.Start;
                end = node.End;
            }
        }

        static bool MatchesType(JsonNode v, string type)
        {
            switch (type)
            {
                case "object": return v.Kind == JsonKind.Object;
                case "array": return v.Kind == JsonKind.Array;
                case "string": return v.Kind == JsonKind.String;
                case "boolean": return v.Kind == JsonKind.Boolean;
                case "null": return v.Kind == JsonKind.Null;
                case "number": return v.Kind == JsonKind.Number;
                case "integer": return v.IsInteger;
                default: return false;
            }
        }

        static int CodePoints(string s)
        {
            int n = 0;
            for (int i = 0; i < s.Length; i++) if (!char.IsLowSurrogate(s[i])) n++;
            return n;
        }

        static string Num(double d) => d.ToString("R", CultureInfo.InvariantCulture);

        void Validate(JsonNode schema, JsonNode value, string path, List<Diagnostic> errors)
        {
            if (schema == null || value == null) return;
            if (schema.Kind == JsonKind.Boolean)
            {
                if (!schema.BoolValue) errors.Add(At(value, path, "is not allowed here"));
                return;
            }
            if (schema.Kind != JsonKind.Object) return;

            if (schema.Has("$ref")) Validate(_schemas.Deref(schema), value, path, errors);

            var type = schema.Get("type");
            if (type != null)
            {
                var types = type.Kind == JsonKind.Array ? type.Items.Select(t => t.StringValue).ToList() : new List<string> { type.StringValue };
                if (!types.Any(t => MatchesType(value, t)))
                {
                    errors.Add(At(value, path, $"must be {string.Join(" or ", types)}, got {JsonNode.TypeName(value)}"));
                    return;
                }
            }
            var cnst = schema.Get("const");
            if (cnst != null && !JsonNode.DeepEquals(value, cnst)) errors.Add(At(value, path, $"must be {cnst.ToJson()}"));
            var en = schema.Get("enum");
            if (en != null && en.Kind == JsonKind.Array && !en.Items.Any(e => JsonNode.DeepEquals(value, e)))
            {
                string near = value.Kind == JsonKind.String ? DidYouMean.Closest(value.StringValue, en.Items.Where(e => e.Kind == JsonKind.String).Select(e => e.StringValue)) : null;
                var d = At(value, path, $"must be one of {string.Join(", ", en.Items.Select(e => e.ToJson()))}{(near != null ? $" (did you mean \"{near}\"?)" : "")}");
                if (near != null) { d.Suggestion = near; d.Fix = FixKind.ReplaceValue; }
                errors.Add(d);
            }

            if (value.Kind == JsonKind.String)
            {
                var minL = schema.Get("minLength");
                var maxL = schema.Get("maxLength");
                int len = CodePoints(value.StringValue);
                if (minL != null && len < minL.NumberValue) errors.Add(At(value, path, $"must be at least {Num(minL.NumberValue)} character{(minL.NumberValue == 1 ? "" : "s")}"));
                if (maxL != null && len > maxL.NumberValue) errors.Add(At(value, path, $"must be at most {Num(maxL.NumberValue)} characters"));
                var pattern = schema.GetString("pattern");
                if (pattern != null && !Regex.IsMatch(value.StringValue, pattern, RegexOptions.ECMAScript | RegexOptions.CultureInvariant))
                    errors.Add(At(value, path, $"must match the pattern {pattern}"));
            }

            if (value.Kind == JsonKind.Number)
            {
                var min = schema.Get("minimum");
                var max = schema.Get("maximum");
                var xmin = schema.Get("exclusiveMinimum");
                if (min != null && value.NumberValue < min.NumberValue) errors.Add(At(value, path, $"must be at least {Num(min.NumberValue)}"));
                if (max != null && value.NumberValue > max.NumberValue) errors.Add(At(value, path, $"must be at most {Num(max.NumberValue)}"));
                if (xmin != null && value.NumberValue <= xmin.NumberValue) errors.Add(At(value, path, $"must be greater than {Num(xmin.NumberValue)}"));
            }

            if (value.Kind == JsonKind.Object)
            {
                var req = schema.Get("required");
                if (req != null)
                    foreach (var r in req.Items)
                        if (!value.Has(r.StringValue)) errors.Add(At(value, path, $"is missing required property \"{r.StringValue}\""));
                var props = schema.Get("properties");
                var additional = schema.Get("additionalProperties");
                var names = schema.Get("propertyNames");
                foreach (var p in value.Properties)
                {
                    if (names != null)
                    {
                        var keyNode = new JsonNode { Kind = JsonKind.String, StringValue = p.Key, Start = p.KeyStart, End = p.KeyEnd, Parent = value };
                        var keyErrors = new List<Diagnostic>();
                        Validate(names, keyNode, Ptr(path, p.Key), keyErrors);
                        foreach (var ke in keyErrors) { ke.Message = "property name " + ke.Message; errors.Add(ke); }
                    }
                    if (p.Value == null) continue;
                    var sub = props?.Get(p.Key);
                    if (sub != null) Validate(sub, p.Value, Ptr(path, p.Key), errors);
                    else if (additional != null && additional.Kind == JsonKind.Boolean && !additional.BoolValue)
                    {
                        var known = props == null ? new List<string>() : props.Keys.ToList();
                        var near = DidYouMean.Closest(p.Key, known);
                        var d = new Diagnostic
                        {
                            Pointer = Ptr(path, p.Key),
                            Message = $"is not an allowed property{(near != null ? $" (did you mean \"{near}\"?)" : known.Count > 0 ? $" (allowed: {string.Join(", ", known)})" : "")}",
                            Start = p.KeyStart,
                            End = p.KeyEnd,
                        };
                        if (near != null) { d.Suggestion = near; d.Fix = FixKind.RenameKey; }
                        errors.Add(d);
                    }
                    else if (additional != null && additional.Kind == JsonKind.Object) Validate(additional, p.Value, Ptr(path, p.Key), errors);
                }
            }

            if (value.Kind == JsonKind.Array)
            {
                var minI = schema.Get("minItems");
                var maxI = schema.Get("maxItems");
                if (minI != null && value.Items.Count < minI.NumberValue)
                    errors.Add(At(value, path, minI.NumberValue == 1 ? "is empty" : $"must have at least {Num(minI.NumberValue)} items"));
                if (maxI != null && value.Items.Count > maxI.NumberValue) errors.Add(At(value, path, $"must have at most {Num(maxI.NumberValue)} items"));
                var items = schema.Get("items");
                if (items != null) for (int i = 0; i < value.Items.Count; i++) Validate(items, value.Items[i], Ptr(path, i), errors);
            }

            var oneOf = schema.Get("oneOf");
            if (oneOf != null) errors.AddRange(ValidateOneOf(oneOf.Items, value, path));
            var anyOf = schema.Get("anyOf");
            if (anyOf != null) errors.AddRange(ValidateAnyOf(anyOf.Items, value, path));
        }

        /// <summary>The "type" const a tagged-union branch pins (properties.type.const), or null.</summary>
        public static string BranchTag(JsonNode branch) => branch?.Get("properties")?.Get("type")?.Get("const")?.StringValue;

        // The recipe schema's oneOf branches are tagged unions: each branch pins properties.type.const.
        // When a branch's tag matches, report that branch's errors, which is what a person needs to fix.
        IEnumerable<Diagnostic> ValidateOneOf(List<JsonNode> branches, JsonNode value, string path)
        {
            var results = branches.Select(b => { var l = new List<Diagnostic>(); Validate(b, value, path, l); return l; }).ToList();
            int passing = results.Count(r => r.Count == 0);
            if (passing == 1) return Enumerable.Empty<Diagnostic>();
            if (passing > 1) return new[] { At(value, path, $"matches {passing} alternatives; it must match exactly one") };
            var tags = branches.Select(BranchTag).ToList();
            if (tags.All(t => t != null) && value.Kind != JsonKind.Object)
                return new[] { At(value, path, $"must be object, got {JsonNode.TypeName(value)}") };
            if (tags.All(t => t != null))
            {
                var typeNode = value.Get("type");
                if (typeNode == null) return new[] { At(value, path, "is missing required property \"type\"") };
                int i = typeNode.Kind == JsonKind.String ? tags.IndexOf(typeNode.StringValue) : -1;
                if (i >= 0) return results[i];
                var near = typeNode.Kind == JsonKind.String ? DidYouMean.Closest(typeNode.StringValue, tags) : null;
                var d = At(typeNode, Ptr(path, "type"), $"{typeNode.ToJson()} is not a known type{(near != null ? $" (did you mean \"{near}\"?)" : "")}");
                if (near != null) { d.Suggestion = near; d.Fix = FixKind.ReplaceValue; }
                return new[] { d };
            }
            return new[] { At(value, path, "does not match any allowed alternative") };
        }

        IEnumerable<Diagnostic> ValidateAnyOf(List<JsonNode> branches, JsonNode value, string path)
        {
            var results = branches.Select(b => { var l = new List<Diagnostic>(); Validate(b, value, path, l); return l; }).ToList();
            if (results.Any(r => r.Count == 0)) return Enumerable.Empty<Diagnostic>();
            // When exactly one alternative has the value's JSON type, its errors are the useful ones.
            var typed = new List<int>();
            for (int i = 0; i < branches.Count; i++)
            {
                var t = branches[i].Get("type");
                if (t == null) { typed.Clear(); break; }
                var types = t.Kind == JsonKind.Array ? t.Items.Select(x => x.StringValue) : new[] { t.StringValue };
                if (types.Any(x => MatchesType(value, x))) typed.Add(i);
            }
            if (typed.Count == 1) return results[typed[0]];
            var expected = branches.Select(b => b.Get("type")).Where(t => t != null).SelectMany(t => t.Kind == JsonKind.Array ? t.Items.Select(x => x.StringValue) : new[] { t.StringValue }).Distinct().ToList();
            if (typed.Count == 0 && expected.Count > 0) return new[] { At(value, path, $"must be {string.Join(" or ", expected)}, got {JsonNode.TypeName(value)}") };
            return new[] { At(value, path, "does not match any allowed alternative") };
        }
    }

    public static class DidYouMean
    {
        public static int Distance(string a, string b)
        {
            var d = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
            for (int j = 0; j <= b.Length; j++) d[0, j] = j;
            for (int i = 1; i <= a.Length; i++)
                for (int j = 1; j <= b.Length; j++)
                    d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            return d[a.Length, b.Length];
        }

        /// <summary>The closest candidate within max(2, len/4) edits (case-insensitive), as crossly-vscode does, or null.</summary>
        public static string Closest(string word, IEnumerable<string> candidates)
        {
            if (word == null) return null;
            string best = null;
            int bestD = int.MaxValue;
            foreach (var c in candidates)
            {
                if (c == null) continue;
                int dd = Distance(word.ToLowerInvariant(), c.ToLowerInvariant());
                if (dd < bestD) { best = c; bestD = dd; }
            }
            return best != null && bestD <= Math.Max(2, word.Length / 4) ? best : null;
        }
    }
}
