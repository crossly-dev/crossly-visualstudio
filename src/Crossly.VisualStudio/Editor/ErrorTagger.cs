using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Adornments;
using Microsoft.VisualStudio.Text.Tagging;
using Microsoft.VisualStudio.Utilities;

namespace Crossly.VisualStudio.Editor
{
    /// <summary>Red squiggles for Crossly schema errors and "did you mean" suggestions.</summary>
    [Export(typeof(ITaggerProvider))]
    [ContentType("text")]
    [TagType(typeof(IErrorTag))]
    internal sealed class CrosslyErrorTaggerProvider : ITaggerProvider
    {
        readonly ITextDocumentFactoryService _documents;

        [ImportingConstructor]
        public CrosslyErrorTaggerProvider(ITextDocumentFactoryService documents)
        {
            _documents = documents;
            _documents.TextDocumentDisposed += (s, e) =>
            {
                try
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    ErrorListSync.Clear(e.TextDocument.FilePath);
                }
                catch (InvalidOperationException)
                {
                }
            };
        }

        public ITagger<T> CreateTagger<T>(ITextBuffer buffer) where T : ITag
        {
            var watched = CrosslyBuffer.For(buffer, _documents);
            if (watched == null) return null;
            return buffer.Properties.GetOrCreateSingletonProperty(typeof(CrosslyErrorTagger), () => new CrosslyErrorTagger(buffer, watched)) as ITagger<T>;
        }
    }

    internal sealed class CrosslyErrorTagger : ITagger<IErrorTag>
    {
        readonly ITextBuffer _buffer;
        readonly CrosslyBuffer _watched;

        public CrosslyErrorTagger(ITextBuffer buffer, CrosslyBuffer watched)
        {
            _buffer = buffer;
            _watched = watched;
            _watched.Updated += (s, e) =>
            {
                var snapshot = _buffer.CurrentSnapshot;
                TagsChanged?.Invoke(this, new SnapshotSpanEventArgs(new SnapshotSpan(snapshot, 0, snapshot.Length)));
            };
        }

        public event EventHandler<SnapshotSpanEventArgs> TagsChanged;

        public IEnumerable<ITagSpan<IErrorTag>> GetTags(NormalizedSnapshotSpanCollection spans)
        {
            var analysis = _watched.Current;
            if (spans.Count == 0 || analysis == null || analysis.Diagnostics.Count == 0) yield break;
            var target = spans[0].Snapshot;
            foreach (var d in analysis.Diagnostics)
            {
                var span = analysis.SpanOf(d, target);
                if (!spans.IntersectsWith(new NormalizedSnapshotSpanCollection(span))) continue;
                yield return new TagSpan<IErrorTag>(span, new ErrorTag(PredefinedErrorTypeNames.SyntaxError, "Crossly: " + d.FullMessage));
            }
        }
    }
}
