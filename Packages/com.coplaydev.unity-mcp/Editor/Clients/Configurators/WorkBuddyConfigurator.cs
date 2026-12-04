using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MCPForUnity.Editor.Helpers;
using MCPForUnity.Editor.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MCPForUnity.Editor.Clients.Configurators
{
    /// <summary>
    /// Configures WorkBuddy (WorkBuddy IDE / desktop agent) MCP settings in
    /// ~/.workbuddy/mcp.json.
    ///
    /// WorkBuddy uses the standard "mcpServers" JSON layout with a stdio server entry
    /// (command + args + "type": "stdio"). HTTP transport is intentionally disabled here:
    /// the WorkBuddy preset is stdio-only.
    ///
    /// uvx resolution: WorkBuddy ships its own Python/uvx under
    /// ~/.workbuddy/binaries/python/versions/*/Scripts, which is NOT on the system PATH.
    /// A bare "uvx" command would fail to launch, so this configurator resolves an absolute
    /// uvx path itself instead of relying on the global PATH-based resolver.
    /// Consequently Configure()/CheckStatus() are overridden so the plugin never rewrites
    /// our absolute path back into a bare "uvx".
    ///
    /// Python pinning: uvx otherwise fetches the newest Python (3.15), for which pyyaml
    /// has no prebuilt wheel and fails to build (needs MSVC C++ Build Tools). We pass
    /// "--python X.Y" derived from the bundled uvx path so the server starts in ~2s.
    /// </summary>
    public class WorkBuddyConfigurator : JsonFileMcpConfigurator
    {
        private const string ServerKey = "unityMCP";

        public WorkBuddyConfigurator() : base(new McpClient
        {
            name = "WorkBuddy",
            windowsConfigPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".workbuddy", "mcp.json"),
            macConfigPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".workbuddy", "mcp.json"),
            linuxConfigPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".workbuddy", "mcp.json"),
            SupportsHttpTransport = false, // WorkBuddy preset is stdio-only
        })
        { }

        /// <summary>
        /// Resolve an absolute uvx executable. Prefers the plugin's own resolver when it
        /// yields a real executable, then falls back to WorkBuddy's bundled Python Scripts.
        /// Returns an absolute path when possible, otherwise the bare "uvx" as last resort.
        /// </summary>
        private string ResolveUvxPath()
        {
            try
            {
                string resolved = GetUvxPathOrError();
                if (IsExecutable(resolved)) return resolved;
            }
            catch { }

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string versionsRoot = Path.Combine(home, ".workbuddy", "binaries", "python", "versions");
            if (Directory.Exists(versionsRoot))
            {
                foreach (string dir in Directory.GetDirectories(versionsRoot).OrderByDescending(d => d))
                {
                    foreach (string name in new[] { "uvx.exe", "uvx" })
                    {
                        string candidate = Path.Combine(dir, "Scripts", name);
                        if (File.Exists(candidate)) return candidate;
                    }
                }
            }

            return "uvx";
        }

        private static bool IsExecutable(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            if (path.Equals("uvx", StringComparison.OrdinalIgnoreCase) ||
                path.Equals("uvx.exe", StringComparison.OrdinalIgnoreCase)) return false;
            return File.Exists(path);
        }

        /// <summary>
        /// Derive a "major.minor" Python version from the resolved uvx path, e.g.
        /// .../python/versions/3.13.12/Scripts/uvx.exe -> "3.13". Falls back to "3.13".
        /// Pinning avoids uvx downloading Python 3.15 (where pyyaml needs MSVC to build).
        /// </summary>
        private static string ResolvePythonVersion(string uvxPath)
        {
            const string fallback = "3.13";
            if (string.IsNullOrEmpty(uvxPath)) return fallback;
            try
            {
                // Normalize separators so the marker matches on all OSes.
                string norm = uvxPath.Replace('\\', '/');
                int marker = norm.LastIndexOf("/versions/", StringComparison.OrdinalIgnoreCase);
                if (marker < 0) return fallback;
                string tail = norm.Substring(marker + "/versions/".Length);
                string ver = tail.Split('/')[0]; // e.g. "3.13.12"
                var parts = ver.Split('.');
                if (parts.Length >= 2 && int.TryParse(parts[0], out _) && int.TryParse(parts[1], out _))
                    return parts[0] + "." + parts[1];
            }
            catch { }
            return fallback;
        }

        private static JArray BuildArgs(string uvxPath)
        {
            string py = ResolvePythonVersion(uvxPath);
            return JArray.FromObject(new[]
            {
                "--python", py,
                "--from", "mcpforunityserver", "mcp-for-unity", "--transport", "stdio"
            });
        }

        public override void Configure()
        {
            string path = GetConfigPath();
            McpConfigurationHelper.EnsureConfigDirectoryExists(path);

            JObject root;
            try
            {
                root = File.Exists(path)
                    ? JsonConvert.DeserializeObject<JObject>(File.ReadAllText(path)) ?? new JObject()
                    : new JObject();
            }
            catch
            {
                root = new JObject();
            }

            JObject servers = root["mcpServers"] as JObject ?? new JObject();
            string uvx = ResolveUvxPath();
            servers[ServerKey] = new JObject
            {
                ["command"] = uvx,
                ["args"] = BuildArgs(uvx),
                ["type"] = "stdio",
            };
            root["mcpServers"] = servers;

            McpConfigurationHelper.WriteAtomicFile(path, root.ToString(Formatting.Indented));
            client.SetStatus(McpStatus.Configured);
            client.configuredTransport = ConfiguredTransport.Stdio;
        }

        public override McpStatus CheckStatus(bool attemptAutoRewrite = true)
        {
            try
            {
                string path = GetConfigPath();
                if (!File.Exists(path))
                {
                    client.SetStatus(McpStatus.NotConfigured);
                    client.configuredTransport = ConfiguredTransport.Unknown;
                    return client.status;
                }

                var root = JsonConvert.DeserializeObject<JObject>(File.ReadAllText(path));
                var server = root?["mcpServers"]?[ServerKey] as JObject;
                if (server == null)
                {
                    client.SetStatus(McpStatus.MissingConfig);
                    client.configuredTransport = ConfiguredTransport.Unknown;
                    return client.status;
                }

                bool hasCommand = server["command"] != null;
                bool hasStdioArgs = server["args"] is JArray;
                bool isStdio = string.Equals(server["type"]?.ToString(), "stdio", StringComparison.OrdinalIgnoreCase)
                               || hasStdioArgs;

                if (hasCommand && hasStdioArgs && isStdio)
                {
                    client.SetStatus(McpStatus.Configured);
                    client.configuredTransport = ConfiguredTransport.Stdio;
                    // Intentionally do NOT auto-rewrite: our absolute uvx path must be preserved.
                    return client.status;
                }

                // config exists but is incomplete — offer to rewrite via Configure on user action.
                client.SetStatus(McpStatus.IncorrectPath);
                client.configuredTransport = ConfiguredTransport.Unknown;
            }
            catch (Exception ex)
            {
                client.SetStatus(McpStatus.Error, ex.Message);
                client.configuredTransport = ConfiguredTransport.Unknown;
            }
            return client.status;
        }

        public override string GetManualSnippet()
        {
            try
            {
                string uvx = ResolveUvxPath();
                var root = new JObject();
                var servers = new JObject();
                servers[ServerKey] = new JObject
                {
                    ["command"] = uvx,
                    ["args"] = BuildArgs(uvx),
                    ["type"] = "stdio",
                };
                root["mcpServers"] = servers;
                return root.ToString(Formatting.Indented);
            }
            catch (Exception ex)
            {
                return JsonConvert.SerializeObject(new { error = ex.Message });
            }
        }

        public override IList<string> GetInstallationSteps() => new List<string>
        {
            "WorkBuddy stores MCP servers in ~/.workbuddy/mcp.json",
            "Click Configure to add the unityMCP stdio entry (with --python pinned to the bundled Python to avoid a pyyaml build failure)",
            "Restart WorkBuddy so it picks up the new MCP server",
            "In WorkBuddy, approve/trust the unityMCP server when prompted"
        };
    }
}
