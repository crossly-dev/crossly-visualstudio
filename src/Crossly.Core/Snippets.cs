// Reads the Visual Studio .snippet file the extension ships (snippets/crossly.snippet, generated from the
// schema by scripts/gen-snippets.js), so the same snippets are offered in the completion list as well as
// through Insert Snippet (Ctrl+K, Ctrl+X).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace Crossly.Core
{
    public sealed class Snippet
    {
        public string Title;
        public string Shortcut;
        public string Description;
        public string Code;
        public string Delimiter = "$";
        public Dictionary<string, string> Defaults = new Dictionary<string, string>();

        /// <summary>The code with every placeholder at its default, the $end$/$selected$ markers removed.</summary>
        public string Expand()
        {
            var d = Delimiter;
            var s = Code.Replace(d + "end" + d, "").Replace(d + "selected" + d, "");
            foreach (var kv in Defaults) s = s.Replace(d + kv.Key + d, kv.Value);
            return s.Replace(d + d, d);
        }

        /// <summary>The expansion re-indented so every line after the first starts with <paramref name="indent"/>.</summary>
        public string ExpandIndented(string indent, string newline)
        {
            var lines = Expand().Replace("\r\n", "\n").Split('\n');
            return string.Join(newline, lines.Select((l, i) => i == 0 || l.Length == 0 ? l : indent + l));
        }
    }

    public static class Snippets
    {
        static readonly XNamespace Ns = "http://schemas.microsoft.com/VisualStudio/2005/CodeSnippet";

        public static List<Snippet> Load(string path) => Parse(File.ReadAllText(path));

        public static List<Snippet> Parse(string xml)
        {
            var doc = XDocument.Parse(xml);
            var list = new List<Snippet>();
            foreach (var cs in doc.Descendants(Ns + "CodeSnippet"))
            {
                var header = cs.Element(Ns + "Header");
                var body = cs.Element(Ns + "Snippet");
                var code = body?.Element(Ns + "Code");
                if (header == null || code == null) continue;
                var s = new Snippet
                {
                    Title = (string)header.Element(Ns + "Title"),
                    Shortcut = (string)header.Element(Ns + "Shortcut"),
                    Description = (string)header.Element(Ns + "Description"),
                    Code = code.Value,
                    Delimiter = (string)code.Attribute("Delimiter") ?? "$",
                };
                var decl = body.Element(Ns + "Declarations");
                if (decl != null)
                    foreach (var lit in decl.Elements(Ns + "Literal"))
                        s.Defaults[(string)lit.Element(Ns + "ID")] = (string)lit.Element(Ns + "Default") ?? "";
                list.Add(s);
            }
            return list;
        }
    }
}
