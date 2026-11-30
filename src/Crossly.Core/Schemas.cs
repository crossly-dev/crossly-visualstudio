// The bundled Crossly JSON Schemas (embedded resources, so everything works offline) and the
// file patterns that select them: the same mapping as crossly-vscode's jsonValidation contribution.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace Crossly.Core
{
    public enum CrosslyFileKind { None, Recipe, Bundle, Workflow }

    public sealed class SchemaDocument
    {
        public string FileName;
        public string Url;
        public JsonNode Root;
    }

    public sealed class SchemaSet
    {
        public const string BaseUrl = "https://crossly.net/schemas/";
        public const string RecipeFile = "automation-recipe-v1.json";
        public const string BundleFile = "automation-recipe-bundle-v1.json";
        public const string WorkflowFile = "workflow-v1.json";
        public const string RecipeUrl = BaseUrl + RecipeFile;
        public const string BundleUrl = BaseUrl + BundleFile;
        public const string WorkflowUrl = BaseUrl + WorkflowFile;

        public static readonly string[] Files = { RecipeFile, BundleFile, WorkflowFile };

        readonly Dictionary<string, SchemaDocument> _byFile = new Dictionary<string, SchemaDocument>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<JsonNode, SchemaDocument> _byRoot = new Dictionary<JsonNode, SchemaDocument>();

        static SchemaSet _bundled;
        static readonly object Gate = new object();

        /// <summary>The schemas embedded in this assembly (resource names "Crossly.Schemas.&lt;file&gt;").</summary>
        public static SchemaSet Bundled
        {
            get
            {
                lock (Gate)
                {
                    if (_bundled != null) return _bundled;
                    var asm = typeof(SchemaSet).GetTypeInfo().Assembly;
                    var texts = new Dictionary<string, string>();
                    foreach (var f in Files)
                    {
                        using (var s = asm.GetManifestResourceStream("Crossly.Schemas." + f))
                        {
                            if (s == null) throw new InvalidOperationException("Missing embedded schema " + f);
                            using (var r = new StreamReader(s)) texts[f] = r.ReadToEnd();
                        }
                    }
                    _bundled = FromTexts(texts);
                    return _bundled;
                }
            }
        }

        public static SchemaSet FromTexts(IDictionary<string, string> filesToText)
        {
            var set = new SchemaSet();
            foreach (var kv in filesToText)
            {
                var parsed = JsonParser.Parse(kv.Value);
                if (!parsed.Ok) throw new InvalidOperationException($"Schema {kv.Key} is not valid JSON: {parsed.Error}");
                var doc = new SchemaDocument { FileName = kv.Key, Url = BaseUrl + kv.Key, Root = parsed.Root };
                set._byFile[kv.Key] = doc;
                set._byRoot[parsed.Root] = doc;
            }
            return set;
        }

        public SchemaDocument Document(string file) => _byFile.TryGetValue(file, out var d) ? d : null;

        public JsonNode Recipe => Document(RecipeFile)?.Root;
        public JsonNode Bundle => Document(BundleFile)?.Root;
        public JsonNode Workflow => Document(WorkflowFile)?.Root;

        public JsonNode RootFor(CrosslyFileKind kind)
        {
            switch (kind)
            {
                case CrosslyFileKind.Recipe: return Recipe;
                case CrosslyFileKind.Bundle: return Bundle;
                case CrosslyFileKind.Workflow: return Workflow;
                default: return null;
            }
        }

        /// <summary>Follows a "$ref" in <paramref name="schema"/>; returns null when there is none.</summary>
        public JsonNode Deref(JsonNode schema)
        {
            var r = schema?.GetString("$ref");
            if (r == null) return null;
            var root = schema;
            while (root.Parent != null) root = root.Parent;
            int hash = r.IndexOf('#');
            string file = hash < 0 ? r : r.Substring(0, hash);
            string pointer = hash < 0 ? "" : r.Substring(hash + 1);
            if (file.Length > 0)
            {
                if (file.StartsWith("./", StringComparison.Ordinal)) file = file.Substring(2);
                if (file.StartsWith(BaseUrl, StringComparison.Ordinal)) file = file.Substring(BaseUrl.Length);
                var doc = Document(file) ?? throw new InvalidOperationException($"Unresolvable $ref \"{r}\"");
                root = doc.Root;
            }
            var target = root;
            if (pointer.Length > 0)
            {
                foreach (var raw in pointer.TrimStart('/').Split('/'))
                {
                    var seg = raw.Replace("~1", "/").Replace("~0", "~");
                    target = target?.Kind == JsonKind.Object ? target.Get(seg)
                        : target?.Kind == JsonKind.Array && int.TryParse(seg, out int i) && i < target.Items.Count ? target.Items[i] : null;
                }
            }
            return target ?? throw new InvalidOperationException($"Unresolvable $ref \"{r}\"");
        }
    }

    public static class CrosslyFiles
    {
        /// <summary>
        /// Which Crossly schema a file uses, from its path (the crossly-vscode patterns) and, failing that, a
        /// "$schema" naming one of the Crossly schema URLs near the top of the file.
        /// </summary>
        public static CrosslyFileKind Classify(string filePath, string text)
        {
            var kind = ByPath(filePath);
            if (kind == CrosslyFileKind.Recipe && LooksLikeBundle(text)) return CrosslyFileKind.Bundle;
            if (kind != CrosslyFileKind.None) return kind;
            if (filePath != null && !filePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && !filePath.EndsWith(".jsonc", StringComparison.OrdinalIgnoreCase)) return CrosslyFileKind.None;
            var head = text == null ? "" : text.Length > 4000 ? text.Substring(0, 4000) : text;
            if (head.Contains(SchemaSet.BundleUrl)) return CrosslyFileKind.Bundle;
            if (head.Contains(SchemaSet.RecipeUrl)) return LooksLikeBundle(text) ? CrosslyFileKind.Bundle : CrosslyFileKind.Recipe;
            if (head.Contains(SchemaSet.WorkflowUrl)) return CrosslyFileKind.Workflow;
            return CrosslyFileKind.None;
        }

        public static CrosslyFileKind ByPath(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) return CrosslyFileKind.None;
            var p = filePath.Replace('\\', '/');
            var name = p.Substring(p.LastIndexOf('/') + 1).ToLowerInvariant();
            if (name.EndsWith(".crossly-recipe.json", StringComparison.Ordinal)) return CrosslyFileKind.Recipe;
            if (name.EndsWith(".crossly-recipes.json", StringComparison.Ordinal)) return CrosslyFileKind.Bundle;
            if (name.EndsWith(".crossly-workflow.json", StringComparison.Ordinal)) return CrosslyFileKind.Workflow;
            const string marker = "/crossly-recipes/recipes/";
            int at = p.ToLowerInvariant().LastIndexOf(marker, StringComparison.Ordinal);
            if (at >= 0 && name.EndsWith(".json", StringComparison.Ordinal))
            {
                var rest = p.Substring(at + marker.Length);
                return rest.Equals("all.json", StringComparison.OrdinalIgnoreCase) ? CrosslyFileKind.Bundle : CrosslyFileKind.Recipe;
            }
            return CrosslyFileKind.None;
        }

        /// <summary>{ "schemaVersion", "recipes": [...] } with no "trigger": a bundle, whatever the file is called.</summary>
        public static bool LooksLikeBundle(string text)
        {
            var parsed = JsonParser.Parse(text ?? "");
            var root = parsed.Root;
            return root != null && root.Kind == JsonKind.Object && root.Get("recipes")?.Kind == JsonKind.Array && !root.Has("trigger");
        }
    }
}
