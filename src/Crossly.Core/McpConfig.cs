// The Crossly MCP server entry for Visual Studio's MCP host (GitHub Copilot agent mode, VS 2022 17.14+),
// which reads %USERPROFILE%\.mcp.json and <solution>\.mcp.json:
//   { "servers": { "crossly": { "type": "stdio", "command": "npx", "args": ["-y", "@crossly/mcp"], "env": { "CROSSLY_PAT": "..." } } } }
using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Crossly.Core
{
    public static class McpConfig
    {
        public const string ServerName = "crossly";
        public const string Package = "@crossly/mcp";
        public const string TokenVariable = "CROSSLY_PAT";
        public const string Placeholder = "<your Crossly API token>";

        public static JObject ServerEntry(string token) => new JObject
        {
            ["type"] = "stdio",
            ["command"] = "npx",
            ["args"] = new JArray("-y", Package),
            ["env"] = new JObject { [TokenVariable] = string.IsNullOrWhiteSpace(token) ? Placeholder : token.Trim() },
        };

        /// <summary>A complete .mcp.json with only the Crossly server.</summary>
        public static string Snippet(string token = null) =>
            new JObject { ["servers"] = new JObject { [ServerName] = ServerEntry(token) } }.ToString(Formatting.Indented);

        public static string CommandLine => $"{TokenVariable}=<your Crossly API token> npx -y {Package}";

        public enum MergeOutcome { Added, Replaced }

        /// <summary>
        /// Adds (or replaces) the "crossly" server in an existing .mcp.json, keeping every other server and setting.
        /// Throws <see cref="FormatException"/> when the existing text is not a JSON object.
        /// </summary>
        public static string Merge(string existing, string token, out MergeOutcome outcome)
        {
            JObject root;
            if (string.IsNullOrWhiteSpace(existing)) root = new JObject();
            else
            {
                try
                {
                    root = JToken.Parse(existing) as JObject ?? throw new FormatException("The file is not a JSON object.");
                }
                catch (JsonException e)
                {
                    throw new FormatException("The file is not valid JSON: " + e.Message, e);
                }
            }
            if (!(root["servers"] is JObject servers))
            {
                if (root["servers"] != null) throw new FormatException("\"servers\" is not an object.");
                servers = new JObject();
                root["servers"] = servers;
            }
            outcome = servers[ServerName] != null ? MergeOutcome.Replaced : MergeOutcome.Added;
            // Keep a token that is already there when none is given.
            if (string.IsNullOrWhiteSpace(token) && servers[ServerName]?["env"]?[TokenVariable] is JValue old && old.Type == JTokenType.String && (string)old != Placeholder)
                token = (string)old;
            servers[ServerName] = ServerEntry(token);
            return root.ToString(Formatting.Indented) + Environment.NewLine;
        }
    }
}
