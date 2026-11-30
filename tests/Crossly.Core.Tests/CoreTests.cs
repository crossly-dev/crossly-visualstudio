using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Crossly.Core;
using Newtonsoft.Json.Linq;
using Xunit;
using Xunit.Abstractions;

namespace Crossly.Core.Tests
{
    public class JsonTests
    {
        [Fact]
        public void ParsesWithOffsetsCommentsAndTrailingCommas()
        {
            var text = "// c\n{ \"a\": [1, 2.5, true,], /* x */ \"b\": { \"c\": \"d\\n\" }, }";
            var r = JsonParser.Parse(text);
            Assert.True(r.Ok, r.Error);
            var a = r.Root.GetProperty("a");
            Assert.Equal("\"a\"", text.Substring(a.KeyStart, a.KeyEnd - a.KeyStart));
            Assert.Equal(3, a.Value.Items.Count);
            Assert.True(a.Value.Items[0].IsInteger);
            Assert.False(a.Value.Items[1].IsInteger);
            Assert.Equal("d\n", r.Root.Get("b").GetString("c"));
            Assert.Equal("{\"a\":[1,2.5,true],\"b\":{\"c\":\"d\\n\"}}", r.Root.ToJson());
        }

        [Fact]
        public void KeepsThePartialTreeOnASyntaxError()
        {
            var r = JsonParser.Parse("{ \"trigger\": { \"type\": \"listing.sold\" }, \"action\": { \"type\": ");
            Assert.False(r.Ok);
            Assert.Equal("listing.sold", r.Root.Get("trigger").GetString("type"));
            Assert.NotNull(r.Root.Get("action"));
        }

        [Fact]
        public void LocatesKeysAndValues()
        {
            var text = "{ \"trigger\": { \"type\": \"listing.so\" }, \"recipes\": [ {}, { \"na";
            var inValue = JsonLocation.At(text, text.IndexOf("listing.so", StringComparison.Ordinal) + 3);
            Assert.False(inValue.AtPropertyKey);
            Assert.True(inValue.InString);
            Assert.Equal(new object[] { "trigger", "type" }, inValue.Path.ToArray());

            var atKey = JsonLocation.At(text, text.IndexOf("\"type\"", StringComparison.Ordinal) + 2);
            Assert.True(atKey.AtPropertyKey);
            Assert.Equal("type", atKey.PartialKey);
            Assert.Equal(new object[] { "trigger" }, atKey.Path.ToArray());

            var partial = JsonLocation.At(text, text.Length);
            Assert.True(partial.AtPropertyKey);
            Assert.Equal("na", partial.PartialKey);
            Assert.Equal(new object[] { "recipes", 1 }, partial.Path.ToArray());

            var afterColon = JsonLocation.At("{ \"action\": { \"type\": ", 22);
            Assert.Null(afterColon.Token);
            Assert.Equal(new object[] { "action", "type" }, afterColon.Path.ToArray());
        }
    }

    public class SchemaTests
    {
        [Fact]
        public void EveryBundledSchemaUsesOnlySupportedKeywords()
        {
            foreach (var f in SchemaSet.Files) Validator.AssertSupported(SchemaSet.Bundled.Document(f).Root);
        }

        [Fact]
        public void UnsupportedKeywordsThrow()
        {
            var s = JsonParser.Parse("{ \"type\": \"object\", \"properties\": { \"a\": { \"if\": {} } } }").Root;
            Assert.Throws<NotSupportedException>(() => Validator.AssertSupported(s));
        }

        [Fact]
        public void ResolvesTheBundleRefToTheRecipeSchema()
        {
            var items = SchemaSet.Bundled.Bundle.Get("properties").Get("recipes").Get("items");
            Assert.Same(SchemaSet.Bundled.Recipe, SchemaSet.Bundled.Deref(items));
        }

        [Theory]
        [InlineData("C:/work/thank.crossly-recipe.json", CrosslyFileKind.Recipe)]
        [InlineData("C:\\work\\all.crossly-recipes.json", CrosslyFileKind.Bundle)]
        [InlineData("C:\\work\\flow.crossly-workflow.json", CrosslyFileKind.Workflow)]
        [InlineData("C:\\src\\crossly-recipes\\recipes\\sales\\thanks.json", CrosslyFileKind.Recipe)]
        [InlineData("C:\\src\\crossly-recipes\\recipes\\all.json", CrosslyFileKind.Bundle)]
        [InlineData("C:\\src\\crossly-recipes\\recipes\\sales\\all.json", CrosslyFileKind.Recipe)]
        [InlineData("C:\\src\\package.json", CrosslyFileKind.None)]
        public void ClassifiesByPath(string path, CrosslyFileKind kind) => Assert.Equal(kind, CrosslyFiles.Classify(path, "{}"));

        [Fact]
        public void ClassifiesBySchemaUrlAndShape()
        {
            Assert.Equal(CrosslyFileKind.Recipe, CrosslyFiles.Classify("x.json", "{ \"$schema\": \"https://crossly.net/schemas/automation-recipe-v1.json\" }"));
            Assert.Equal(CrosslyFileKind.Workflow, CrosslyFiles.Classify("x.json", "{ \"$schema\": \"https://crossly.net/schemas/workflow-v1.json\" }"));
            Assert.Equal(CrosslyFileKind.Bundle, CrosslyFiles.Classify("a/crossly-recipes/recipes/x.json", "{ \"schemaVersion\": 1, \"recipes\": [] }"));
            Assert.Equal(CrosslyFileKind.None, CrosslyFiles.Classify("x.txt", "https://crossly.net/schemas/automation-recipe-v1.json"));
        }
    }

    public class ValidatorTests
    {
        static readonly Validator V = Validator.Bundled;
        static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", name));

        [Fact]
        public void GoodFixturesAreValid()
        {
            Assert.Empty(V.ValidateText(Fixture("good.crossly-recipe.json"), CrosslyFileKind.Recipe).Diagnostics);
            Assert.Empty(V.ValidateText(Fixture("good.crossly-workflow.json"), CrosslyFileKind.Workflow).Diagnostics);
        }

        [Fact]
        public void SuggestsTheTriggerType()
        {
            var text = Fixture("bad.crossly-recipe.json");
            var r = V.ValidateText(text, CrosslyFileKind.Recipe);
            var typo = Assert.Single(r.Diagnostics, d => d.Pointer == "/trigger/type");
            Assert.Contains("did you mean \"listing.sold\"", typo.Message);
            Assert.Equal("listing.sold", typo.Suggestion);
            Assert.Equal(FixKind.ReplaceValue, typo.Fix);
            Assert.Equal("\"listing.sol\"", text.Substring(typo.Start, typo.End - typo.Start));
            Assert.Equal("\"listing.sold\"", typo.Replacement);
        }

        [Fact]
        public void SuggestsRecipeAndConfigKeys()
        {
            var text = "{ \"schemaVersion\": 1, \"nmae\": \"x\", \"trigger\": { \"type\": \"listing.age_reached\", \"config\": { \"ageDay\": 30 } }, \"action\": { \"type\": \"inbox.send_thank_you\" } }";
            var r = V.ValidateText(text, CrosslyFileKind.Recipe);
            var key = Assert.Single(r.Diagnostics, d => d.Pointer == "/nmae");
            Assert.Equal("name", key.Suggestion);
            Assert.Equal(FixKind.RenameKey, key.Fix);
            Assert.Equal("\"nmae\"", text.Substring(key.Start, key.End - key.Start));
            var cfg = Assert.Single(r.Diagnostics, d => d.Pointer == "/trigger/config/ageDay");
            Assert.Equal("ageDays", cfg.Suggestion);
            Assert.Contains(r.Diagnostics, d => d.Pointer == "/trigger/config" && d.Message.Contains("\"ageDays\""));
        }

        [Fact]
        public void ValidatesBundlesEntryByEntry()
        {
            var r = V.ValidateText(Fixture("bundle.crossly-recipes.json"), CrosslyFileKind.Bundle);
            var d = Assert.Single(r.Diagnostics);
            Assert.Equal("/recipes/1/name", d.Pointer);
            Assert.Equal("/recipes/1/name must be at least 1 character", d.FullMessage);

            var empty = V.ValidateText("{ \"schemaVersion\": 2, \"recipes\": [] }", CrosslyFileKind.Bundle);
            Assert.Contains(empty.Diagnostics, x => x.FullMessage == "/schemaVersion must be 1");
            Assert.Contains(empty.Diagnostics, x => x.FullMessage == "/recipes is empty");
        }

        [Fact]
        public void ValidatesWorkflows()
        {
            var r = V.ValidateText(Fixture("bad.crossly-workflow.json"), CrosslyFileKind.Workflow);
            Assert.Contains(r.Diagnostics, d => d.Pointer == "/graph/nodes/0/id" && d.Message.StartsWith("must match the pattern"));
            Assert.Contains(r.Diagnostics, d => d.Pointer == "/graph/nodes/0/onErorr" && d.Suggestion == "onError" && d.Fix == FixKind.RenameKey);
            Assert.Contains(r.Diagnostics, d => d.Pointer == "/graph/nodes/1/onError" && d.Suggestion == "continue" && d.Fix == FixKind.ReplaceValue);
        }

        [Fact]
        public void ReportsTypeAndRequiredErrors()
        {
            var r = V.ValidateText("{ \"schemaVersion\": \"1\", \"trigger\": { }, \"action\": [] }", CrosslyFileKind.Recipe);
            Assert.Contains(r.Diagnostics, d => d.FullMessage.StartsWith("(root) is missing required property \"name\""));
            Assert.Contains(r.Diagnostics, d => d.FullMessage == "/trigger is missing required property \"type\"");
            Assert.Contains(r.Diagnostics, d => d.FullMessage == "/action must be object, got array");
        }

        [Fact]
        public void SkipsSyntaxErrors()
        {
            var r = V.ValidateText("{ \"trigger\": ", CrosslyFileKind.Recipe);
            Assert.False(r.Parse.Ok);
            Assert.Empty(r.Diagnostics);
        }

        [Fact]
        public void DidYouMeanUsesTheVsCodeThreshold()
        {
            Assert.Equal("listing.sold", DidYouMean.Closest("listing.sol", new[] { "listing.sold", "listing.liked" }));
            Assert.Null(DidYouMean.Closest("zzz", new[] { "listing.sold" }));
            Assert.Equal("action", DidYouMean.Closest("ACTON", new[] { "action", "trigger" }));
        }
    }

    public class CorpusTests
    {
        readonly ITestOutputHelper _out;
        public CorpusTests(ITestOutputHelper output) { _out = output; }

        /// <summary>Every recipe in crossly-dev/crossly-recipes (cloned by CI into RECIPES_DIR) validates without throwing.</summary>
        [Fact]
        public void PublicRecipeCorpus()
        {
            var dir = Environment.GetEnvironmentVariable("RECIPES_DIR");
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                _out.WriteLine("RECIPES_DIR not set; corpus check skipped.");
                return;
            }
            int files = 0, invalid = 0;
            foreach (var f in Directory.EnumerateFiles(Path.Combine(dir, "recipes"), "*.json", SearchOption.AllDirectories))
            {
                var kind = CrosslyFiles.Classify(f.Replace(dir, "/x/crossly-recipes"), File.ReadAllText(f));
                Assert.NotEqual(CrosslyFileKind.None, kind);
                var r = Validator.Bundled.ValidateText(File.ReadAllText(f), kind);
                Assert.True(r.Parse.Ok, f + ": " + r.Parse.Error);
                files++;
                if (r.Diagnostics.Count > 0)
                {
                    invalid++;
                    _out.WriteLine($"warning: {f}: {string.Join("; ", r.Diagnostics.Take(3))}");
                }
            }
            _out.WriteLine($"{files} corpus files, {invalid} with schema errors.");
            Assert.True(files > 0);
        }
    }

    public class FeatureTests
    {
        static readonly CrosslyLanguage L = CrosslyLanguage.Bundled;

        static int Caret(ref string text)
        {
            int i = text.IndexOf('|');
            text = text.Remove(i, 1);
            return i;
        }

        [Fact]
        public void HoverOnATriggerTypeDescribesItsConfig()
        {
            var text = "{ \"trigger\": { \"type\": \"listing.age_|reached\" } }";
            int at = Caret(ref text);
            var h = L.HoverAt(text, at, CrosslyFileKind.Recipe);
            Assert.NotNull(h);
            Assert.Equal("trigger listing.age_reached", h.Subtitle);
            var row = Assert.Single(h.Rows);
            Assert.Equal("ageDays", row.Key);
            Assert.True(row.Required);
            Assert.Equal("integer", row.Type);
        }

        [Fact]
        public void HoverOnKeysAndUnknownTypes()
        {
            var text = "{ \"recipes\": [ { \"na|me\": \"x\", \"trigger\": { \"type\": \"nope\" } } ] }";
            int at = Caret(ref text);
            var name = L.HoverAt(text, at, CrosslyFileKind.Bundle);
            Assert.Equal("name", name.Title);
            Assert.StartsWith("(required) string", name.Subtitle);

            var unknown = L.HoverAt(text, text.IndexOf("nope", StringComparison.Ordinal) + 1, CrosslyFileKind.Bundle);
            Assert.Equal("\"nope\" is not a known trigger type.", unknown.Title);

            var typeKey = L.HoverAt(text, text.IndexOf("\"type\"", StringComparison.Ordinal) + 1, CrosslyFileKind.Bundle);
            Assert.StartsWith("type: which trigger this is. One of 29 values", typeKey.Title);
        }

        [Fact]
        public void HoverInWorkflowsUsesTheSchemaDescriptions()
        {
            var text = "{ \"graph\": { \"nodes\": [ { \"onE|rror\": \"stop\" } ] } }";
            int at = Caret(ref text);
            var h = L.HoverAt(text, at, CrosslyFileKind.Workflow);
            Assert.Equal("onError", h.Title);
            Assert.Contains("\"inherit\"", h.Subtitle);
        }

        [Fact]
        public void CompletesEveryTriggerType()
        {
            var text = "{ \"trigger\": { \"type\": \"listing.s|\" } }";
            int at = Caret(ref text);
            var items = L.CompletionsAt(text, at, CrosslyFileKind.Recipe);
            Assert.Equal(L.Types("trigger").Count, items.Count);
            var sold = Assert.Single(items, c => c.Value == "listing.sold");
            Assert.StartsWith("trigger", sold.Detail);
            CrosslyLanguage.CompletionSpan(text, at, out int s, out int e);
            Assert.Equal("listing.s", text.Substring(s, e - s));
            Assert.Equal("listing.sold", sold.InsertionFor("listing.s", '"'));
            Assert.Equal("\"listing.sold\"", sold.InsertionFor("\"listing.s\"", ' '));
            Assert.Equal("\"listing.sold\"", sold.InsertionFor("", ' '));
        }

        [Fact]
        public void CompletesTypesEvenWhenOneIsAlreadySet()
        {
            var text = "{ \"action\": { \"type\": \"inbox.send_thank_you|\" } }";
            int at = Caret(ref text);
            Assert.Equal(L.Types("action").Count, L.CompletionsAt(text, at, CrosslyFileKind.Recipe).Count);
        }

        [Fact]
        public void CompletesConfigKeysOfTheChosenType()
        {
            var text = "{ \"trigger\": { \"type\": \"listing.age_reached\", \"config\": { \"|\" } } }";
            int at = Caret(ref text);
            var items = L.CompletionsAt(text, at, CrosslyFileKind.Recipe);
            var c = Assert.Single(items);
            Assert.Equal("ageDays", c.Value);
            Assert.Equal(CandidateKind.Key, c.Kind);
        }

        [Fact]
        public void CompletesRecipeKeysNotYetPresent()
        {
            var text = "{ \"schemaVersion\": 1, \"|\" }";
            int at = Caret(ref text);
            var keys = L.CompletionsAt(text, at, CrosslyFileKind.Recipe).Select(c => c.Value).ToList();
            Assert.Contains("trigger", keys);
            Assert.Contains("action", keys);
            Assert.DoesNotContain("schemaVersion", keys);
        }

        [Fact]
        public void CompletesWorkflowEnumsAndBooleans()
        {
            var text = "{ \"graph\": { \"nodes\": [ { \"onError\": |, \"disabled\": false } ] } }";
            int at = Caret(ref text);
            var values = L.CompletionsAt(text, at, CrosslyFileKind.Workflow).Select(c => c.Value).ToList();
            Assert.Equal(new[] { "inherit", "stop", "continue", "error_output" }, values);

            var t2 = "{ \"graph\": { \"nodes\": [ { \"disabled\": | } ] } }";
            int at2 = Caret(ref t2);
            Assert.Equal(new[] { "true", "false" }, L.CompletionsAt(t2, at2, CrosslyFileKind.Workflow).Select(c => c.Value));
        }
    }

    public class SnippetTests
    {
        static List<Snippet> Load() => Snippets.Load(Path.Combine(AppContext.BaseDirectory, "snippets", "crossly.snippet"));

        [Fact]
        public void ShipsTheSixSnippets()
        {
            Assert.Equal(
                new[] { "crossly-recipe", "crossly-recipe-condition", "crossly-bundle", "crossly-trigger", "crossly-condition", "crossly-action" },
                Load().Select(s => s.Shortcut));
        }

        [Fact]
        public void RecipeSnippetsExpandToValidRecipes()
        {
            foreach (var s in Load().Where(x => x.Shortcut.StartsWith("crossly-recipe", StringComparison.Ordinal)))
            {
                var text = s.Expand();
                var r = Validator.Bundled.ValidateText(text, CrosslyFileKind.Recipe);
                Assert.True(r.Parse.Ok, s.Shortcut + ": " + r.Parse.Error);
                // The condition snippet leaves config empty for the user to fill; nothing else may be wrong.
                Assert.All(r.Diagnostics, d => Assert.StartsWith("/condition", d.Pointer));
            }
        }

        [Fact]
        public void SlotSnippetsUseKnownTypes()
        {
            var l = CrosslyLanguage.Bundled;
            foreach (var slot in CrosslyLanguage.Slots)
            {
                var s = Load().Single(x => x.Shortcut == "crossly-" + slot);
                Assert.Contains(s.Defaults[slot], l.Types(slot));
                Assert.Contains(s.Defaults[slot], s.Expand());
            }
        }

        [Fact]
        public void ReindentsMultilineExpansions()
        {
            var s = Load().Single(x => x.Shortcut == "crossly-bundle");
            Assert.Equal("{\r\n    \"schemaVersion\": 1,", string.Join("\r\n", s.ExpandIndented("  ", "\r\n").Split(new[] { "\r\n" }, StringSplitOptions.None).Take(2)));
        }
    }

    public class McpConfigTests
    {
        [Fact]
        public void SnippetIsTheVisualStudioFormat()
        {
            var o = JObject.Parse(McpConfig.Snippet("tok"));
            var s = o["servers"]["crossly"];
            Assert.Equal("stdio", (string)s["type"]);
            Assert.Equal("npx", (string)s["command"]);
            Assert.Equal(new[] { "-y", "@crossly/mcp" }, s["args"].Select(a => (string)a));
            Assert.Equal("tok", (string)s["env"]["CROSSLY_PAT"]);
            Assert.Equal(McpConfig.Placeholder, (string)JObject.Parse(McpConfig.Snippet())["servers"]["crossly"]["env"]["CROSSLY_PAT"]);
        }

        [Fact]
        public void MergeKeepsOtherServersAndAnExistingToken()
        {
            var existing = "{ // mine\n \"servers\": { \"github\": { \"url\": \"https://api.githubcopilot.com/mcp/\" }, \"crossly\": { \"env\": { \"CROSSLY_PAT\": \"crossly_pat_old\" } } }, \"inputs\": [] }";
            var merged = JObject.Parse(McpConfig.Merge(existing, "", out var outcome));
            Assert.Equal(McpConfig.MergeOutcome.Replaced, outcome);
            Assert.NotNull(merged["servers"]["github"]);
            Assert.NotNull(merged["inputs"]);
            Assert.Equal("crossly_pat_old", (string)merged["servers"]["crossly"]["env"]["CROSSLY_PAT"]);

            var fresh = JObject.Parse(McpConfig.Merge(null, "new", out outcome));
            Assert.Equal(McpConfig.MergeOutcome.Added, outcome);
            Assert.Equal("new", (string)fresh["servers"]["crossly"]["env"]["CROSSLY_PAT"]);
        }

        [Fact]
        public void MergeRefusesBrokenFiles()
        {
            Assert.Throws<FormatException>(() => McpConfig.Merge("{ \"servers\": ", "t", out _));
            Assert.Throws<FormatException>(() => McpConfig.Merge("[]", "t", out _));
            Assert.Throws<FormatException>(() => McpConfig.Merge("{ \"servers\": [] }", "t", out _));
        }
    }
}
