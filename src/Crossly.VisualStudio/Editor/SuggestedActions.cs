using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Crossly.Core;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;

namespace Crossly.VisualStudio.Editor
{
    /// <summary>Light-bulb quick fixes (Ctrl+.) for "did you mean": "Change to \"listing.sold\"", "Rename to \"config\"".</summary>
    [Export(typeof(ISuggestedActionsSourceProvider))]
    [Name("Crossly Did You Mean")]
    [ContentType("text")]
    internal sealed class CrosslySuggestedActionsSourceProvider : ISuggestedActionsSourceProvider
    {
        [Import]
        internal ITextDocumentFactoryService Documents = null;

        public ISuggestedActionsSource CreateSuggestedActionsSource(ITextView textView, ITextBuffer textBuffer)
        {
            if (textView == null || textBuffer == null) return null;
            var watched = CrosslyBuffer.For(textBuffer, Documents);
            return watched == null ? null : new CrosslySuggestedActionsSource(textBuffer, watched);
        }
    }

    internal sealed class CrosslySuggestedActionsSource : ISuggestedActionsSource
    {
        readonly ITextBuffer _buffer;
        readonly CrosslyBuffer _watched;
        readonly EventHandler _onUpdated;

        public CrosslySuggestedActionsSource(ITextBuffer buffer, CrosslyBuffer watched)
        {
            _buffer = buffer;
            _watched = watched;
            _onUpdated = (s, e) => SuggestedActionsChanged?.Invoke(this, EventArgs.Empty);
            _watched.Updated += _onUpdated;
        }

        public event EventHandler<EventArgs> SuggestedActionsChanged;

        IEnumerable<(Diagnostic d, SnapshotSpan span)> FixesIn(SnapshotSpan range)
        {
            var analysis = _watched.Current;
            if (analysis == null) yield break;
            foreach (var d in analysis.Diagnostics)
            {
                if (d.Fix == FixKind.None || d.Suggestion == null) continue;
                var span = analysis.SpanOf(d, range.Snapshot);
                if (span.IntersectsWith(range) || span.Contains(range.Start) || span.End == range.Start) yield return (d, span);
            }
        }

        public Task<bool> HasSuggestedActionsAsync(ISuggestedActionCategorySet requestedActionCategories, SnapshotSpan range, CancellationToken cancellationToken) =>
            Task.FromResult(FixesIn(range).Any());

        public IEnumerable<SuggestedActionSet> GetSuggestedActions(ISuggestedActionCategorySet requestedActionCategories, SnapshotSpan range, CancellationToken cancellationToken)
        {
            var actions = FixesIn(range).Select(f => (ISuggestedAction)new DidYouMeanAction(_buffer, f.d, f.span.Snapshot.CreateTrackingSpan(f.span, SpanTrackingMode.EdgeExclusive))).ToList();
            if (actions.Count == 0) return Enumerable.Empty<SuggestedActionSet>();
            return new[] { new SuggestedActionSet(PredefinedSuggestedActionCategoryNames.ErrorFix, actions, "Crossly", SuggestedActionSetPriority.High, null) };
        }

        public void Dispose() => _watched.Updated -= _onUpdated;

        public bool TryGetTelemetryId(out Guid telemetryId)
        {
            telemetryId = Guid.Empty;
            return false;
        }
    }

    internal sealed class DidYouMeanAction : ISuggestedAction
    {
        readonly ITextBuffer _buffer;
        readonly Diagnostic _diagnostic;
        readonly ITrackingSpan _span;

        public DidYouMeanAction(ITextBuffer buffer, Diagnostic diagnostic, ITrackingSpan span)
        {
            _buffer = buffer;
            _diagnostic = diagnostic;
            _span = span;
        }

        public string DisplayText => _diagnostic.Fix == FixKind.RenameKey ? $"Rename to \"{_diagnostic.Suggestion}\"" : $"Change to \"{_diagnostic.Suggestion}\"";
        public bool HasActionSets => false;
        public ImageMoniker IconMoniker => default(ImageMoniker);
        public string IconAutomationText => null;
        public string InputGestureText => null;
        public bool HasPreview => false;

        public Task<IEnumerable<SuggestedActionSet>> GetActionSetsAsync(CancellationToken cancellationToken) => Task.FromResult<IEnumerable<SuggestedActionSet>>(null);

        public Task<object> GetPreviewAsync(CancellationToken cancellationToken) => Task.FromResult<object>(null);

        public void Invoke(CancellationToken cancellationToken)
        {
            var span = _span.GetSpan(_buffer.CurrentSnapshot);
            using (var edit = _buffer.CreateEdit())
            {
                edit.Replace(span, _diagnostic.Replacement);
                edit.Apply();
            }
        }

        public void Dispose()
        {
        }

        public bool TryGetTelemetryId(out Guid telemetryId)
        {
            telemetryId = Guid.Empty;
            return false;
        }
    }
}
