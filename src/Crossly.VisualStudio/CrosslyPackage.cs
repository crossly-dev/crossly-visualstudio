using System;
using System.ComponentModel.Design;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Crossly.VisualStudio.Commands;
using Microsoft.VisualStudio.Shell;
using Task = System.Threading.Tasks.Task;

namespace Crossly.VisualStudio
{
    public static class CrosslyLinks
    {
        public const string Docs = "https://crossly.net/docs";
        public const string NewToken = "https://crossly.net/settings/api/tokens/new";
        public const string Register = "https://crossly.net/register";
        public const string McpPackage = "https://www.npmjs.com/package/@crossly/mcp";

        public static void Open(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception)
            {
                // No default browser; nothing useful to do.
            }
        }
    }

    /// <summary>
    /// Hosts the Tools &gt; Crossly commands. The editor features (diagnostics, quick fixes, hover, completion) are MEF
    /// components and load with the JSON editor, without this package.
    /// </summary>
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    [Guid(PackageGuidString)]
    public sealed class CrosslyPackage : AsyncPackage
    {
        public const string PackageGuidString = "ebbdd151-f761-45c8-8d93-e8c43fad27b3";
        public static readonly Guid CommandSet = new Guid("9a674697-a809-4d5e-bf45-7a45a5f76e1c");
        public const int OpenDocsId = 0x0100;
        public const int CreateTokenId = 0x0101;
        public const int AddMcpServerId = 0x0102;

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            if (!(await GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService commands)) return;
            commands.AddCommand(new MenuCommand((s, e) => CrosslyLinks.Open(CrosslyLinks.Docs), new CommandID(CommandSet, OpenDocsId)));
            commands.AddCommand(new MenuCommand((s, e) => CrosslyLinks.Open(CrosslyLinks.NewToken), new CommandID(CommandSet, CreateTokenId)));
            commands.AddCommand(new MenuCommand((s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                new McpServerWindow(this).ShowModal();
            }, new CommandID(CommandSet, AddMcpServerId)));
        }
    }
}
