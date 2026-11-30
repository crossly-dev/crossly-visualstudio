using System;
using System.Collections.Generic;
using System.Windows.Threading;
using Crossly.Core;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;

namespace Crossly.VisualStudio.Editor
{
    /// <summary>The diagnostics of one snapshot of a Crossly file.</summary>
    internal sealed class Analysis
    {
        public ITextSnapshot Snapshot;
        public CrosslyFileKind Kind;
        public IReadOnlyList<Diagnostic> Diagnostics;

        public SnapshotSpan SpanOf(Diagnostic d, ITextSnapshot target)
        {
            int len = Snapshot.Length;
            int start = Math.Min(Math.Max(0, d.Start), len);
            int end = Math.Min(Math.Max(start, d.End), len);
            if (end == start && end < len) end++;
            var span = new SnapshotSpan(Snapshot, Span.FromBounds(start, end));
            return target == null || target == Snapshot ? span : span.TranslateTo(target, SpanTrackingMode.EdgeExclusive);
        }
    }

    /// <summary>
    /// Watches one text buffer: classifies it (recipe, bundle, workflow or none) and re-validates it 300 ms after the
    /// last edit. Taggers, the Error List and quick fixes all read <see cref="Current"/>.
    /// </summary>
    internal sealed class CrosslyBuffer
    {
        static readonly Lazy<Validator> SharedValidator = new Lazy<Validator>(() => Validator.Bundled);

        readonly ITextBuffer _buffer;
        readonly ITextDocument _document;
        readonly DispatcherTimer _timer;

        public Analysis Current { get; private set; }
        public event EventHandler Updated;

        public string FilePath => _document?.FilePath;

        CrosslyBuffer(ITextBuffer buffer, ITextDocument document)
        {
            _buffer = buffer;
            _document = document;
            // Analysis runs on the UI thread (the Error List needs it), whichever thread created the buffer.
            var ui = System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                _timer.Stop();
                Analyze();
            }, ui);
            _timer.Stop();
            _buffer.Changed += (s, e) => Restart();
            if (_document != null)
            {
                _document.FileActionOccurred += (s, e) =>
                {
                    if ((e.FileActionType & FileActionTypes.DocumentRenamed) != 0) Restart();
                };
            }
            Restart();
        }

        public static bool IsJsonFile(string path) =>
            path != null && (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jsonc", StringComparison.OrdinalIgnoreCase));

        /// <summary>The watcher for a buffer backed by a .json file, else null.</summary>
        public static CrosslyBuffer For(ITextBuffer buffer, ITextDocumentFactoryService documents)
        {
            if (buffer == null) return null;
            if (buffer.Properties.TryGetProperty(typeof(CrosslyBuffer), out CrosslyBuffer existing)) return existing;
            if (documents == null || !documents.TryGetTextDocument(buffer, out var document) || !IsJsonFile(document.FilePath)) return null;
            return buffer.Properties.GetOrCreateSingletonProperty(typeof(CrosslyBuffer), () => new CrosslyBuffer(buffer, document));
        }

        /// <summary>What kind of Crossly file the buffer is now (from its path and current text).</summary>
        public CrosslyFileKind KindOf(ITextSnapshot snapshot) => CrosslyFiles.Classify(FilePath, snapshot.GetText());

        void Restart()
        {
            if (!_timer.Dispatcher.CheckAccess())
            {
                // Only re-arms the debounce timer on the UI thread: nothing to await, and faults are filed.
#pragma warning disable VSSDK007
                ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    Restart();
                }).FileAndForget("crossly/buffer/restart");
#pragma warning restore VSSDK007
                return;
            }
            _timer.Stop();
            _timer.Start();
        }

        void Analyze()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var snapshot = _buffer.CurrentSnapshot;
            var text = snapshot.GetText();
            var kind = CrosslyFiles.Classify(FilePath, text);
            IReadOnlyList<Diagnostic> diagnostics = Array.Empty<Diagnostic>();
            if (kind != CrosslyFileKind.None)
            {
                try
                {
                    diagnostics = SharedValidator.Value.ValidateText(text, kind).Diagnostics;
                }
                catch (Exception)
                {
                    // A validator bug must never break editing; the file simply shows no Crossly diagnostics.
                    diagnostics = Array.Empty<Diagnostic>();
                }
            }
            var previous = Current;
            Current = new Analysis { Snapshot = snapshot, Kind = kind, Diagnostics = diagnostics };
            if (previous == null && diagnostics.Count == 0 && kind == CrosslyFileKind.None) return;
            ErrorListSync.Update(FilePath, Current);
            Updated?.Invoke(this, EventArgs.Empty);
        }
    }
}
