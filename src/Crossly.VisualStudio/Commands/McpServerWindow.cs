using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Crossly.Core;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace Crossly.VisualStudio.Commands
{
    /// <summary>
    /// Tools &gt; Crossly &gt; Add Crossly MCP Server...: writes the Crossly server (npx -y @crossly/mcp, CROSSLY_PAT) into the
    /// .mcp.json that GitHub Copilot agent mode reads (VS 2022 17.14 and later), for the user or for the open solution,
    /// keeping every other server in the file. Or copies the JSON.
    /// </summary>
    internal sealed class McpServerWindow : DialogWindow
    {
        readonly IServiceProvider _services;
        readonly PasswordBox _token;
        readonly TextBlock _status;

        public McpServerWindow(IServiceProvider services)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _services = services;
            Title = "Add Crossly MCP Server";
            Width = 640;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            HasMinimizeButton = false;
            HasMaximizeButton = false;

            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(Text(
                "Lets GitHub Copilot agent mode (Visual Studio 2022 17.14 or later) manage your Crossly listings, orders and automations " +
                "through the Crossly MCP server, npx -y @crossly/mcp. Node.js 20 or later must be on the PATH."));
            root.Children.Add(Text("1. Create an API token at crossly.net (Create API Token below) and paste it here. Leave it empty to write a placeholder you fill in later."));

            var tokenRow = new DockPanel { Margin = new Thickness(0, 4, 0, 8) };
            var label = new Label { Content = "API token (" + McpConfig.TokenVariable + "):", VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(label, Dock.Left);
            tokenRow.Children.Add(label);
            _token = new PasswordBox { MinWidth = 300, VerticalContentAlignment = VerticalAlignment.Center };
            tokenRow.Children.Add(_token);
            root.Children.Add(tokenRow);

            root.Children.Add(Text("2. Add the server to your user configuration (%USERPROFILE%\\.mcp.json, every solution) or to the open solution's .mcp.json. The token is stored in that file in plain text, so don't commit a solution .mcp.json that holds one."));
            root.Children.Add(new TextBox
            {
                Text = McpConfig.Snippet(),
                IsReadOnly = true,
                FontFamily = new FontFamily("Consolas"),
                Margin = new Thickness(0, 4, 0, 8),
                TextWrapping = TextWrapping.NoWrap,
            });
            root.Children.Add(Text("3. In the Copilot Chat window, switch to Agent mode and enable the Crossly tools. Command-line form: " + McpConfig.CommandLine));

            var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(Button("Add to my user .mcp.json", (s, e) => AddTo(UserConfigPath)));
            var solutionPath = SolutionConfigPath();
            var addSolution = Button("Add to solution .mcp.json", (s, e) => AddTo(solutionPath));
            addSolution.IsEnabled = solutionPath != null;
            if (solutionPath == null) addSolution.ToolTip = "Open a solution first.";
            buttons.Children.Add(addSolution);
            buttons.Children.Add(Button("Copy JSON", (s, e) => Copy()));
            buttons.Children.Add(Button("Create API Token", (s, e) => CrosslyLinks.Open(CrosslyLinks.NewToken)));
            buttons.Children.Add(Button("Close", (s, e) => Close(), isCancel: true));
            root.Children.Add(buttons);

            _status = new TextBlock { Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
            root.Children.Add(_status);
            Content = root;
        }

        static string UserConfigPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".mcp.json");

        static string SolutionConfigPath()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(Package.GetGlobalService(typeof(SVsSolution)) is IVsSolution solution)) return null;
            if (solution.GetSolutionInfo(out string dir, out _, out _) != 0 || string.IsNullOrEmpty(dir)) return null;
            return Path.Combine(dir, ".mcp.json");
        }

        static TextBlock Text(string s) => new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };

        static Button Button(string label, RoutedEventHandler onClick, bool isCancel = false)
        {
            var b = new Button { Content = label, Margin = new Thickness(6, 0, 0, 6), Padding = new Thickness(10, 3, 10, 3), MinWidth = 80, IsCancel = isCancel };
            b.Click += onClick;
            return b;
        }

        void Copy()
        {
            try
            {
                Clipboard.SetText(McpConfig.Snippet(_token.Password));
                _status.Text = "Copied. Paste it into a .mcp.json file (merge the \"crossly\" entry into \"servers\" if the file has other servers).";
            }
            catch (Exception e)
            {
                _status.Text = "Could not copy: " + e.Message;
            }
        }

        void AddTo(string path)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (path == null) return;
            try
            {
                var existing = File.Exists(path) ? File.ReadAllText(path) : null;
                var merged = McpConfig.Merge(existing, _token.Password, out var outcome);
                File.WriteAllText(path, merged, new UTF8Encoding(false));
                VsShellUtilities.OpenDocument(_services, path);
                var placeholder = merged.Contains(McpConfig.Placeholder);
                _status.Text = (outcome == McpConfig.MergeOutcome.Replaced ? "Updated the Crossly server in " : "Added the Crossly server to ") + path + "." +
                    (placeholder ? " Replace " + McpConfig.Placeholder + " with your token and save." : " Save the file and Copilot reloads its servers.");
            }
            catch (FormatException e)
            {
                _status.Text = path + " was left unchanged: " + e.Message + " Fix it, or use Copy JSON.";
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                _status.Text = "Could not write " + path + ": " + e.Message;
            }
        }
    }
}
