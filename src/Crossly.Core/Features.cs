// Hover documentation and completion for Crossly files, drawn from the schemas themselves.
// The recipe hover is a port of crossly-vscode src/hover.js; completion is what VS Code's JSON language
// service gives from the jsonValidation contribution (keys, const/enum values, every trigger, condition
// and action type), computed from the bundled schemas so it works offline.
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossly.Core
{
    public sealed class HoverRow
    {
        public string Key;
        public bool Required;
        public string Type;
        public string Description;
    }

    public sealed class HoverContent
    {
        /// <summary>Bold first line, e.g. "Listing sold".</summary>
        public string Title;
        /// <summary>Shown after the title, e.g. "trigger listing.sold" or "(required) string".</summary>
        public string Subtitle;
        public List<string> Paragraphs = new List<string>();
        /// <summary>A trigger/condition/action's config keys.</summary>
        public List<HoverRow> Rows = new List<HoverRow>();
        /// <summary>The branch has no config keys at all.</summary>
        public bool NoConfig;

        public string ToPlainText()
        {
            var lines = new List<string> { string.IsNullOrEmpty(Subtitle) ? Title : $"{Title} · {Subtitle}" };
            foreach (var p in Paragraphs) lines.Add(p);
            if (Rows.Count > 0)
            {
                lines.Add("Config:");
                foreach (var r in Rows) lines.Add($"  {r.Key}{(r.Required ? " (required)" : "")}: {r.Type}{(string.IsNullOrEmpty(r.Description) ? "" : " - " + r.Description)}");
            }
            else if (NoConfig) lines.Add("No config.");
            return string.Join("\n", lines);
        }

        public override string ToString() => ToPlainText();
    }

    public enum CandidateKind { Key, Value, Snippet }

    public sealed class CompletionCandidate
    {
        public CandidateKind Kind;
        /// <summary>Shown in the list: the key or value (strings unquoted).</summary>
        public string Label;
        /// <summary>The key, string value, or literal JSON text (numbers, booleans, null).</summary>
        public string Value;
        public bool IsString;
        public string Detail;
        public string Documentation;

        /// <summary>
        /// The text that replaces the completion span <paramref name="spanText"/>; <paramref name="charBefore"/>
        /// is the character just before the span ('\0' at the start of the document).
        /// </summary>
        public string InsertionFor(string spanText, char charBefore)
        {
            if (Kind == CandidateKind.Snippet || !IsString) return Value;
            var quoted = JsonNode.Quote(Value);
            var bare = quoted.Substring(1, quoted.Length - 2);
            spanText = spanText ?? "";
            if (spanText.StartsWith("\"", StringComparison.Ordinal))
                return "\"" + bare + (spanText.Length > 1 && spanText.EndsWith("\"", StringComparison.Ordinal) ? "\"" : "");
            if (charBefore == '"') return bare;
            return quoted;
        }

        /// <summary>The text the editor filters on, matching what <see cref="InsertionFor"/> inserts.</summary>
        public string FilterTextFor(string spanText) =>
            Kind != CandidateKind.Snippet && IsString && (spanText ?? "").StartsWith("\"", StringComparison.Ordinal) ? "\"" + Value : Value;

        public override string ToString() => $"{Kind}:{Label}";
    }

    public static class SchemaNavigator
    {
        /// <summary>
        /// The subschemas that apply at <paramref name="path"/>, with $ref followed and oneOf/anyOf flattened. A tagged
        /// union (the recipe's trigger/condition/action) is narrowed to the branch the document's "type" names, except
        /// when the next step is "type" itself, so completing a type offers every type.
        /// </summary>
        public static List<JsonNode> ResolveAt(SchemaSet set, JsonNode rootSchema, IList<object> path, JsonNode docRoot)
        {
            var doc = docRoot;
            var current = Expand(set, new[] { rootSchema }, doc, path.Count > 0 ? path[0] : null);
            for (int i = 0; i < path.Count; i++)
            {
                var seg = path[i];
                var next = new List<JsonNode>();
                foreach (var s in current)
                {
                    if (seg is string key)
                    {
                        var props = s.Get("properties");
                        var sub = props?.Get(key);
                        if (sub != null) next.Add(sub);
                        else
                        {
                            var ap = s.Get("additionalProperties");
                            if (ap != null && ap.Kind == JsonKind.Object) next.Add(ap);
                        }
                    }
                    else
                    {
                        var items = s.Get("items");
                        if (items != null && items.Kind == JsonKind.Object) next.Add(items);
                    }
                }
                doc = doc == null ? null
                    : seg is string k2 ? (doc.Kind == JsonKind.Object ? doc.Get(k2) : null)
                    : (doc.Kind == JsonKind.Array && (int)seg < doc.Items.Count ? doc.Items[(int)seg] : null);
                current = Expand(set, next, doc, i + 1 < path.Count ? path[i + 1] : null);
                if (current.Count == 0) break;
            }
            return current;
        }

        static List<JsonNode> Expand(SchemaSet set, IEnumerable<JsonNode> schemas, JsonNode doc, object nextSeg)
        {
            var result = new List<JsonNode>();
            var seen = new HashSet<JsonNode>();
            void Visit(JsonNode s)
            {
                if (s == null || s.Kind != JsonKind.Object || !seen.Add(s)) return;
                result.Add(s);
                if (s.Has("$ref")) Visit(set.Deref(s));
                foreach (var key in new[] { "oneOf", "anyOf" })
                {
                    var branches = s.Get(key);
                    if (branches == null) continue;
                    var pick = branches.Items;
                    var docType = doc != null && doc.Kind == JsonKind.Object ? doc.GetString("type") : null;
                    if (docType != null && !"type".Equals(nextSeg))
                    {
                        var match = pick.Where(b => Validator.BranchTag(b) == docType).ToList();
                        if (match.Count > 0) pick = match;
                    }
                    foreach (var b in pick) Visit(b);
                }
            }
            foreach (var s in schemas) Visit(s);
            return result;
        }

        public static string TypeLine(SchemaSet set, JsonNode s)
        {
            if (s == null) return "";
            if (s.Has("$ref") && !s.Has("type")) s = set.Deref(s) ?? s;
            var c = s.Get("const");
            if (c != null) return c.ToJson();
            var en = s.Get("enum");
            if (en != null) return string.Join(" | ", en.Items.Select(e => e.ToJson()));
            var t = s.Get("type");
            if (t != null && t.Kind == JsonKind.String && t.StringValue == "array" && s.Get("items") != null) return "array of " + TypeLine(set, s.Get("items"));
            if (t != null) return t.Kind == JsonKind.Array ? string.Join(" or ", t.Items.Select(x => x.StringValue)) : t.StringValue;
            var any = s.Get("anyOf") ?? s.Get("oneOf");
            if (any != null) return string.Join(" or ", any.Items.Select(b => TypeLine(set, b)).Where(x => x.Length > 0).Distinct());
            return "";
        }

        public static string Description(SchemaSet set, JsonNode s)
        {
            var d = s?.GetString("description");
            if (d == null && s != null && s.Has("$ref")) d = set.Deref(s)?.GetString("description");
            return d;
        }
    }

    public sealed class CrosslyLanguage
    {
        public static readonly string[] Slots = { "trigger", "condition", "action" };

        readonly SchemaSet _set;

        public CrosslyLanguage(SchemaSet set) { _set = set; }

        public static CrosslyLanguage Bundled => new CrosslyLanguage(SchemaSet.Bundled);

        public SchemaSet Schemas => _set;

        /// <summary>The oneOf branch of <paramref name="slot"/> whose tag is <paramref name="type"/>.</summary>
        public JsonNode BranchFor(string slot, string type) =>
            _set.Recipe.Get("properties")?.Get(slot)?.Get("oneOf")?.Items.FirstOrDefault(b => Validator.BranchTag(b) == type);

        public List<string> Types(string slot) =>
            _set.Recipe.Get("properties")?.Get(slot)?.Get("oneOf")?.Items.Select(Validator.BranchTag).Where(t => t != null).ToList() ?? new List<string>();

        HoverContent DescribeBranch(string slot, JsonNode branch)
        {
            var type = Validator.BranchTag(branch);
            var h = new HoverContent { Title = branch.GetString("title") ?? type, Subtitle = $"{slot} {type}" };
            var desc = branch.GetString("description");
            if (desc != null) h.Paragraphs.Add(desc);
            var cfg = branch.Get("properties")?.Get("config");
            var cprops = cfg?.Get("properties");
            if (cprops != null && cprops.Properties.Count > 0)
            {
                var req = new HashSet<string>(cfg.Get("required")?.Items.Select(i => i.StringValue) ?? Enumerable.Empty<string>());
                foreach (var k in cprops.Keys)
                {
                    var p = cprops.Get(k);
                    h.Rows.Add(new HoverRow { Key = k, Required = req.Contains(k), Type = SchemaNavigator.TypeLine(_set, p), Description = SchemaNavigator.Description(_set, p) });
                }
            }
            else h.NoConfig = true;
            return h;
        }

        HoverContent DescribeProperty(string name, JsonNode s, bool required)
        {
            var h = new HoverContent { Title = name, Subtitle = ((required ? "(required) " : "") + SchemaNavigator.TypeLine(_set, s)).Trim() };
            var title = s.GetString("title");
            if (title != null && title != name) h.Paragraphs.Add(title);
            var d = SchemaNavigator.Description(_set, s);
            if (d != null) h.Paragraphs.Add(d);
            var minL = s.Get("minLength");
            var maxL = s.Get("maxLength");
            if (minL != null || maxL != null) h.Paragraphs.Add($"Length {(minL != null ? minL.RawNumber : "0")} to {(maxL != null ? maxL.RawNumber : "∞")}.");
            return h;
        }

        static HoverContent Note(string text) => new HoverContent { Title = text };

        /// <summary>Hover documentation at <paramref name="offset"/>, or null.</summary>
        public HoverContent HoverAt(string text, int offset, CrosslyFileKind kind)
        {
            if (kind == CrosslyFileKind.None) return null;
            var loc = JsonLocation.At(text, offset);
            if (loc.Token == null) return null;
            var path = new List<object>(loc.Path);
            if (loc.AtPropertyKey) path.Add(loc.PartialKey);
            if (path.Count == 0) return null;
            var tree = JsonParser.Parse(text).Root;

            if (kind == CrosslyFileKind.Recipe || kind == CrosslyFileKind.Bundle)
            {
                var r = RecipeHover(path, loc.AtPropertyKey, tree);
                if (r != null) return r;
            }
            return GenericHover(kind, path, loc.AtPropertyKey, tree);
        }

        HoverContent RecipeHover(List<object> path, bool atKey, JsonNode tree)
        {
            var prefix = new List<object>();
            if ("recipes".Equals(path[0]) && path.Count > 1 && path[1] is int)
            {
                prefix = path.Take(2).ToList();
                path = path.Skip(2).ToList();
            }
            else if ("recipes".Equals(path[0]) && path.Count == 1)
            {
                return Note("A bundle: { \"schemaVersion\": 1, \"recipes\": [ … ] }, each entry one automation recipe.");
            }
            if (path.Count == 0) return null;
            var recipe = _set.Recipe;

            if (path.Count == 1 && path[0] is string top)
            {
                var p = recipe.Get("properties")?.Get(top);
                if (p == null) return null;
                if (Slots.Contains(top) && !atKey) return null;
                return DescribeProperty(top, p, recipe.Get("required")?.Items.Any(i => i.StringValue == top) == true);
            }

            if (!(path[0] is string slot) || !Slots.Contains(slot)) return null;
            var typeNode = JsonParser.NodeAt(tree, prefix.Concat(new object[] { slot, "type" }).ToList());
            var type = typeNode != null && typeNode.Kind == JsonKind.String ? typeNode.StringValue : null;
            var branch = type != null ? BranchFor(slot, type) : null;

            if (path.Count == 2 && "type".Equals(path[1]))
            {
                if (atKey) return Note($"type: which {slot} this is. One of {Types(slot).Count} values; hover the value for its documentation.");
                if (branch == null) return type != null ? Note($"\"{type}\" is not a known {slot} type.") : null;
                return DescribeBranch(slot, branch);
            }
            if (branch == null) return null;
            if (path.Count == 2 && "config".Equals(path[1])) return DescribeBranch(slot, branch);
            if (path.Count == 3 && "config".Equals(path[1]) && path[2] is string key)
            {
                var cfg = branch.Get("properties")?.Get("config");
                var p = cfg?.Get("properties")?.Get(key);
                if (p == null) return Note($"\"{key}\" is not a config key of {type}.");
                return DescribeProperty(key, p, cfg.Get("required")?.Items.Any(i => i.StringValue == key) == true);
            }
            return null;
        }

        HoverContent GenericHover(CrosslyFileKind kind, List<object> path, bool atKey, JsonNode tree)
        {
            // Describe the property the offset is in: its key, or the value of that key.
            int last = path.Count - 1;
            while (last >= 0 && !(path[last] is string)) last--;
            if (last < 0) return null;
            var name = (string)path[last];
            var parentPath = path.Take(last).ToList();
            var parents = SchemaNavigator.ResolveAt(_set, _set.RootFor(kind), parentPath, tree);
            foreach (var parent in parents)
            {
                var p = parent.Get("properties")?.Get(name);
                if (p == null) continue;
                var required = parent.Get("required")?.Items.Any(i => i.StringValue == name) == true;
                return DescribeProperty(name, p, required);
            }
            return null;
        }

        /// <summary>Completion candidates at <paramref name="offset"/> (keys or values; snippets are separate).</summary>
        public List<CompletionCandidate> CompletionsAt(string text, int offset, CrosslyFileKind kind)
        {
            var list = new List<CompletionCandidate>();
            if (kind == CrosslyFileKind.None) return list;
            var loc = JsonLocation.At(text, offset);
            if (loc.Token != null && loc.Token.Kind == TokenKind.String && !loc.InString) return list;
            var tree = JsonParser.Parse(text).Root;
            var root = _set.RootFor(kind);

            if (loc.AtPropertyKey)
            {
                var obj = JsonParser.NodeAt(tree, loc.Path);
                var existing = new HashSet<string>(obj != null && obj.Kind == JsonKind.Object ? obj.Properties.Where(p => loc.Token == null || p.KeyStart != loc.Token.Start).Select(p => p.Key) : Enumerable.Empty<string>());
                var seen = new HashSet<string>();
                foreach (var s in SchemaNavigator.ResolveAt(_set, root, loc.Path, tree))
                {
                    var props = s.Get("properties");
                    if (props == null) continue;
                    var req = new HashSet<string>(s.Get("required")?.Items.Select(i => i.StringValue) ?? Enumerable.Empty<string>());
                    foreach (var k in props.Keys)
                    {
                        if (existing.Contains(k) || !seen.Add(k)) continue;
                        var p = props.Get(k);
                        list.Add(new CompletionCandidate
                        {
                            Kind = CandidateKind.Key,
                            Label = k,
                            Value = k,
                            IsString = true,
                            Detail = ((req.Contains(k) ? "(required) " : "") + SchemaNavigator.TypeLine(_set, p)).Trim(),
                            Documentation = SchemaNavigator.Description(_set, p),
                        });
                    }
                }
                return list;
            }

            var seenValues = new HashSet<string>();
            foreach (var s in SchemaNavigator.ResolveAt(_set, root, loc.Path, tree))
            {
                var c = s.Get("const");
                if (c != null) AddValue(list, seenValues, c, s);
                var en = s.Get("enum");
                if (en != null) foreach (var e in en.Items) AddValue(list, seenValues, e, s);
                var t = s.Get("type");
                var types = t == null ? new string[0] : t.Kind == JsonKind.Array ? t.Items.Select(x => x.StringValue).ToArray() : new[] { t.StringValue };
                if (types.Contains("boolean") && c == null && en == null)
                {
                    foreach (var b in new[] { "true", "false" })
                        if (seenValues.Add(b)) list.Add(new CompletionCandidate { Kind = CandidateKind.Value, Label = b, Value = b, Detail = "boolean", Documentation = SchemaNavigator.Description(_set, s) });
                }
            }
            return list;
        }

        void AddValue(List<CompletionCandidate> list, HashSet<string> seen, JsonNode v, JsonNode schema)
        {
            var json = v.ToJson();
            if (!seen.Add(json)) return;
            string detail = null, doc = SchemaNavigator.Description(_set, schema);
            // A tagged union's "type": document the branch (title and description), not the bare const.
            if (schema.ParentProperty?.Key == "type" && schema.Parent?.ParentProperty?.Key == "properties")
            {
                var branch = schema.Parent.Parent;
                var slot = branch?.Parent?.ParentProperty?.Key == "oneOf" ? branch.Parent.Parent?.ParentProperty?.Key : null;
                detail = branch?.GetString("title");
                if (slot != null) detail = detail == null ? slot : $"{slot}: {detail}";
                doc = branch?.GetString("description") ?? doc;
            }
            list.Add(new CompletionCandidate
            {
                Kind = CandidateKind.Value,
                Label = v.Kind == JsonKind.String ? v.StringValue : json,
                Value = v.Kind == JsonKind.String ? v.StringValue : json,
                IsString = v.Kind == JsonKind.String,
                Detail = detail ?? SchemaNavigator.TypeLine(_set, schema),
                Documentation = doc,
            });
        }

        /// <summary>
        /// The span completion replaces at <paramref name="offset"/>: a string's contents (after the opening quote, up
        /// to the closing one), a bare word, or an empty span at the offset.
        /// </summary>
        public static void CompletionSpan(string text, int offset, out int start, out int end)
        {
            var loc = JsonLocation.At(text, offset);
            var t = loc.Token;
            if (t != null && t.Kind == TokenKind.String && loc.InString)
            {
                start = t.Start + 1;
                end = t.Unterminated ? t.End : t.End - 1;
                if (end < start) end = start;
                return;
            }
            if (t != null && t.Kind != TokenKind.String)
            {
                start = t.Start;
                end = t.End;
                return;
            }
            start = end = offset;
        }
    }
}
