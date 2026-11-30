using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;

namespace Crossly.VisualStudio.Editor
{
    /// <summary>Mirrors each open Crossly file's diagnostics into the Error List (Build + IntelliSense).</summary>
    internal static class ErrorListSync
    {
        static ErrorListProvider _provider;

        static ErrorListProvider Provider
        {
            get
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (_provider == null)
                {
                    _provider = new ErrorListProvider(ServiceProvider.GlobalProvider)
                    {
                        ProviderName = "Crossly",
                        ProviderGuid = new Guid("96916cfd-9d4e-4baf-9890-08d0cbaff540"),
                    };
                }
                return _provider;
            }
        }

        public static void Update(string file, Analysis analysis)
        {
            if (string.IsNullOrEmpty(file)) return;
            try
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                var provider = Provider;
                provider.SuspendRefresh();
                try
                {
                    Remove(provider, file);
                    foreach (var d in analysis.Diagnostics)
                    {
                        var span = analysis.SpanOf(d, null);
                        var line = span.Start.GetContainingLine();
                        var task = new ErrorTask
                        {
                            Text = d.FullMessage,
                            Document = file,
                            Line = line.LineNumber,
                            Column = span.Start.Position - line.Start.Position,
                            ErrorCategory = TaskErrorCategory.Error,
                            Category = TaskCategory.CodeSense,
                        };
                        task.Navigate += Navigate;
                        provider.Tasks.Add(task);
                    }
                }
                finally
                {
                    provider.ResumeRefresh();
                }
            }
            catch (InvalidOperationException)
            {
                // Not on the UI thread or no shell (unit-test hosts); the squiggles still show.
            }
        }

        public static void Clear(string file)
        {
            if (string.IsNullOrEmpty(file) || _provider == null) return;
            ThreadHelper.ThrowIfNotOnUIThread();
            Remove(_provider, file);
        }

        static void Remove(ErrorListProvider provider, string file)
        {
            var stale = provider.Tasks.OfType<ErrorTask>().Where(t => string.Equals(t.Document, file, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var t in stale) provider.Tasks.Remove(t);
        }

        static void Navigate(object sender, EventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(sender is ErrorTask task) || _provider == null) return;
            // ErrorListProvider.Navigate expects a 1-based line.
            task.Line++;
            _provider.Navigate(task, VSConstants.LOGVIEWID.Code_guid);
            task.Line--;
        }
    }
}
