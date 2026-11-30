using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Threading;
using System.Threading.Tasks;
using Crossly.Core;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.Language.StandardClassification;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Adornments;
using Microsoft.VisualStudio.Utilities;

namespace Crossly.VisualStudio.Editor
{
    /// <summary>Hover documentation for every trigger, condition and action type and every key, from the schemas.</summary>
    [Export(typeof(IAsyncQuickInfoSourceProvider))]
    [Name("Crossly Quick Info")]
    [ContentType("text")]
    [Order]
    internal sealed class CrosslyQuickInfoSourceProvider : IAsyncQuickInfoSourceProvider
    {
        [Import]
        internal ITextDocumentFactoryService Documents = null;

        public IAsyncQuickInfoSource TryCreateQuickInfoSource(ITextBuffer textBuffer)
        {
            var watched = CrosslyBuffer.For(textBuffer, Documents);
            if (watched == null) return null;
            return textBuffer.Properties.GetOrCreateSingletonProperty(typeof(CrosslyQuickInfoSource), () => new CrosslyQuickInfoSource(textBuffer, watched));
        }
    }

    internal sealed class CrosslyQuickInfoSource : IAsyncQuickInfoSource
    {
        static readonly CrosslyLanguage Language = CrosslyLanguage.Bundled;

        readonly ITextBuffer _buffer;
        readonly CrosslyBuffer _watched;

        public CrosslyQuickInfoSource(ITextBuffer buffer, CrosslyBuffer watched)
        {
            _buffer = buffer;
            _watched = watched;
        }

        public Task<QuickInfoItem> GetQuickInfoItemAsync(IAsyncQuickInfoSession session, CancellationToken cancellationToken)
        {
            var point = session.GetTriggerPoint(_buffer.CurrentSnapshot);
            if (point == null) return Task.FromResult<QuickInfoItem>(null);
            var snapshot = point.Value.Snapshot;
            var text = snapshot.GetText();
            int offset = point.Value.Position;
            var kind = CrosslyFiles.Classify(_watched.FilePath, text);
            if (kind == CrosslyFileKind.None) return Task.FromResult<QuickInfoItem>(null);
            var hover = Language.HoverAt(text, offset, kind);
            if (hover == null) return Task.FromResult<QuickInfoItem>(null);
            var token = JsonLocation.At(text, offset).Token;
            int start = token?.Start ?? offset;
            int length = token == null ? 0 : token.End - token.Start;
            var span = snapshot.CreateTrackingSpan(start, length, SpanTrackingMode.EdgeInclusive);
            return Task.FromResult(new QuickInfoItem(span, Render(hover)));
        }

        static object Render(HoverContent h)
        {
            var parts = new List<object>();
            var head = new List<ClassifiedTextRun>
            {
                new ClassifiedTextRun(PredefinedClassificationTypeNames.Identifier, h.Title, ClassifiedTextRunStyle.Bold),
            };
            if (!string.IsNullOrEmpty(h.Subtitle)) head.Add(new ClassifiedTextRun(PredefinedClassificationTypeNames.Comment, "  " + h.Subtitle));
            parts.Add(new ClassifiedTextElement(head));
            foreach (var p in h.Paragraphs) parts.Add(new ClassifiedTextElement(new ClassifiedTextRun(PredefinedClassificationTypeNames.NaturalLanguage, p)));
            if (h.Rows.Count > 0)
            {
                parts.Add(new ClassifiedTextElement(new ClassifiedTextRun(PredefinedClassificationTypeNames.NaturalLanguage, "Config:", ClassifiedTextRunStyle.Bold)));
                foreach (var r in h.Rows)
                {
                    var runs = new List<ClassifiedTextRun>
                    {
                        new ClassifiedTextRun(PredefinedClassificationTypeNames.Identifier, "  " + r.Key),
                    };
                    if (r.Required) runs.Add(new ClassifiedTextRun(PredefinedClassificationTypeNames.Keyword, " (required)"));
                    if (!string.IsNullOrEmpty(r.Type)) runs.Add(new ClassifiedTextRun(PredefinedClassificationTypeNames.Comment, " " + r.Type));
                    if (!string.IsNullOrEmpty(r.Description)) runs.Add(new ClassifiedTextRun(PredefinedClassificationTypeNames.NaturalLanguage, " - " + r.Description));
                    parts.Add(new ClassifiedTextElement(runs));
                }
            }
            else if (h.NoConfig)
            {
                parts.Add(new ClassifiedTextElement(new ClassifiedTextRun(PredefinedClassificationTypeNames.NaturalLanguage, "No config.", ClassifiedTextRunStyle.Italic)));
            }
            return new ContainerElement(ContainerElementStyle.Stacked | ContainerElementStyle.VerticalPadding, parts);
        }

        public void Dispose()
        {
        }
    }
}
