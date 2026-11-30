using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel.Composition;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Crossly.Core;
using Microsoft.VisualStudio.Core.Imaging;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion.Data;
using Microsoft.VisualStudio.Language.StandardClassification;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Adornments;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;

namespace Crossly.VisualStudio.Editor
{
    /// <summary>
    /// Completion from the bundled schemas (keys, every trigger/condition/action type, const and enum values) and the
    /// six Crossly snippets (type crossly- in any .json file).
    /// </summary>
    [Export(typeof(IAsyncCompletionSourceProvider))]
    [Name("Crossly Completion")]
    [ContentType("text")]
    internal sealed class CrosslyCompletionSourceProvider : IAsyncCompletionSourceProvider
    {
        [Import]
        internal ITextDocumentFactoryService Documents = null;

        public IAsyncCompletionSource GetOrCreate(ITextView textView)
        {
            var watched = CrosslyBuffer.For(textView.TextBuffer, Documents);
            if (watched == null) return null;
            return textView.Properties.GetOrCreateSingletonProperty(typeof(CrosslyCompletionSource), () => new CrosslyCompletionSource(watched));
        }
    }

    internal sealed class CrosslyCompletionSource : IAsyncCompletionSource
    {
        static readonly CrosslyLanguage Language = CrosslyLanguage.Bundled;
        static readonly Lazy<List<Snippet>> SnippetList = new Lazy<List<Snippet>>(LoadSnippets);
        const string SnippetPrefix = "crossly-";

        static readonly ImageElement KeyIcon = Icon(KnownMonikers.Property);
        static readonly ImageElement ValueIcon = Icon(KnownMonikers.EnumerationItemPublic);
        static readonly ImageElement SnippetIcon = Icon(KnownMonikers.Snippet);

        readonly CrosslyBuffer _watched;

        public CrosslyCompletionSource(CrosslyBuffer watched) { _watched = watched; }

        static ImageElement Icon(Microsoft.VisualStudio.Imaging.Interop.ImageMoniker m) => new ImageElement(new ImageId(m.Guid, m.Id));

        static List<Snippet> LoadSnippets()
        {
            try
            {
                var dir = Path.GetDirectoryName(typeof(CrosslyCompletionSource).Assembly.Location);
                var file = Path.Combine(dir, "Snippets", "crossly.snippet");
                return File.Exists(file) ? Snippets.Load(file) : new List<Snippet>();
            }
            catch (Exception)
            {
                return new List<Snippet>();
            }
        }

        /// <summary>The run of [A-Za-z-] ending at the caret, if it could be the start of "crossly-…".</summary>
        static bool SnippetWord(ITextSnapshot snapshot, int caret, out Span span)
        {
            int start = caret;
            while (start > 0)
            {
                char c = snapshot[start - 1];
                if (char.IsLetter(c) || c == '-') start--;
                else break;
            }
            span = Span.FromBounds(start, caret);
            if (span.Length < 2) return false;
            var word = snapshot.GetText(span).ToLowerInvariant();
            return SnippetPrefix.StartsWith(word, StringComparison.Ordinal) || word.StartsWith(SnippetPrefix, StringComparison.Ordinal);
        }

        public CompletionStartData InitializeCompletion(CompletionTrigger trigger, SnapshotPoint triggerLocation, CancellationToken token)
        {
            if (trigger.Reason == CompletionTriggerReason.Insertion)
            {
                char c = trigger.Character;
                if (!(char.IsLetterOrDigit(c) || c == '"' || c == '.' || c == '_' || c == '-' || c == ':' || c == ' ')) return CompletionStartData.DoesNotParticipateInCompletion;
            }
            else if (trigger.Reason != CompletionTriggerReason.Invoke && trigger.Reason != CompletionTriggerReason.InvokeAndCommitIfUnique)
            {
                return CompletionStartData.DoesNotParticipateInCompletion;
            }

            var snapshot = triggerLocation.Snapshot;
            var text = snapshot.GetText();
            int caret = triggerLocation.Position;
            var loc = JsonLocation.At(text, caret);

            if (!loc.InString && SnippetWord(snapshot, caret, out var word))
                return new CompletionStartData(CompletionParticipation.ProvidesItems, new SnapshotSpan(snapshot, word));

            if (CrosslyFiles.Classify(_watched.FilePath, text) == CrosslyFileKind.None) return CompletionStartData.DoesNotParticipateInCompletion;
            // After ':' or a space, only start where a value goes; after other characters, only inside a key or value.
            if (trigger.Reason == CompletionTriggerReason.Insertion && (trigger.Character == ':' || trigger.Character == ' ') && (loc.AtPropertyKey || loc.Token != null))
                return CompletionStartData.DoesNotParticipateInCompletion;
            CrosslyLanguage.CompletionSpan(text, caret, out int start, out int end);
            if (start > caret || end < caret) start = end = caret;
            return new CompletionStartData(CompletionParticipation.ProvidesItems, new SnapshotSpan(snapshot, Span.FromBounds(start, end)));
        }

        public Task<CompletionContext> GetCompletionContextAsync(IAsyncCompletionSession session, CompletionTrigger trigger, SnapshotPoint triggerLocation, SnapshotSpan applicableToSpan, CancellationToken token)
        {
            var snapshot = triggerLocation.Snapshot;
            var text = snapshot.GetText();
            int caret = triggerLocation.Position;
            var spanText = applicableToSpan.GetText();
            char before = applicableToSpan.Start.Position > 0 ? snapshot[applicableToSpan.Start.Position - 1] : '\0';
            var items = ImmutableArray.CreateBuilder<CompletionItem>();

            var loc = JsonLocation.At(text, caret);
            if (!loc.InString && SnippetWord(snapshot, caret, out _))
            {
                var line = snapshot.GetLineFromPosition(caret);
                var lineText = line.GetText();
                var indent = new string(lineText.TakeWhile(char.IsWhiteSpace).ToArray());
                var newline = line.GetLineBreakText();
                if (string.IsNullOrEmpty(newline)) newline = Environment.NewLine;
                foreach (var s in SnippetList.Value)
                {
                    var c = new CompletionCandidate { Kind = CandidateKind.Snippet, Label = s.Shortcut, Value = s.ExpandIndented(indent, newline), Detail = s.Title, Documentation = s.Description };
                    items.Add(Item(c, spanText, before, SnippetIcon, "0"));
                }
            }

            var kind = CrosslyFiles.Classify(_watched.FilePath, text);
            if (kind != CrosslyFileKind.None)
            {
                foreach (var c in Language.CompletionsAt(text, caret, kind))
                    items.Add(Item(c, spanText, before, c.Kind == CandidateKind.Key ? KeyIcon : ValueIcon, "1"));
            }
            return Task.FromResult(items.Count == 0 ? CompletionContext.Empty : new CompletionContext(items.ToImmutable()));
        }

        CompletionItem Item(CompletionCandidate c, string spanText, char before, ImageElement icon, string sortGroup)
        {
            var item = new CompletionItem(
                c.Label,
                this,
                icon,
                ImmutableArray<CompletionFilter>.Empty,
                c.Detail ?? "",
                c.InsertionFor(spanText, before),
                sortGroup + c.Label,
                c.FilterTextFor(spanText),
                ImmutableArray<ImageElement>.Empty);
            item.Properties.AddProperty(typeof(CompletionCandidate), c);
            return item;
        }

        public Task<object> GetDescriptionAsync(IAsyncCompletionSession session, CompletionItem item, CancellationToken token)
        {
            if (!item.Properties.TryGetProperty(typeof(CompletionCandidate), out CompletionCandidate c)) return Task.FromResult<object>(null);
            var parts = new List<object>
            {
                new ClassifiedTextElement(
                    new ClassifiedTextRun(PredefinedClassificationTypeNames.Identifier, c.Label, ClassifiedTextRunStyle.Bold),
                    new ClassifiedTextRun(PredefinedClassificationTypeNames.Comment, string.IsNullOrEmpty(c.Detail) ? "" : "  " + c.Detail)),
            };
            if (!string.IsNullOrEmpty(c.Documentation)) parts.Add(new ClassifiedTextElement(new ClassifiedTextRun(PredefinedClassificationTypeNames.NaturalLanguage, c.Documentation)));
            if (c.Kind == CandidateKind.Snippet) parts.Add(new ClassifiedTextElement(new ClassifiedTextRun(PredefinedClassificationTypeNames.Literal, c.Value)));
            return Task.FromResult<object>(new ContainerElement(ContainerElementStyle.Stacked, parts));
        }
    }
}
