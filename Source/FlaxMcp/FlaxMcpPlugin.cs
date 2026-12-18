using System;
using FlaxEditor;
using FlaxEngine;

namespace FlaxMcp
{
    /// <summary>
    /// Editor plugin that exposes the running Flax Editor to AI assistants through the Model Context Protocol.
    /// Endpoint: http://localhost:9100/mcp (override with the FLAX_MCP_PORT environment variable).
    /// </summary>
    public sealed class FlaxMcpPlugin : EditorPlugin
    {
        private McpServer _server;

        /// <inheritdoc />
        public FlaxMcpPlugin()
        {
            _description = new PluginDescription
            {
                Name = "Flax MCP",
                Category = "Editor",
                Description = "Model Context Protocol server that lets AI assistants inspect and control the Flax Editor.",
                Author = "RTV Flax",
                Version = new Version(1, 0, 0),
            };
        }

        /// <inheritdoc />
        public override void InitializeEditor()
        {
            base.InitializeEditor();

            try
            {
                ToolRegistry.Build();
                MainThread.Start(Editor);
                _server = new McpServer();
                if (_server.Start())
                    Editor.Log($"[FlaxMcp] MCP server listening on http://localhost:{_server.Port}/mcp ({ToolRegistry.Tools.Count} tools)");
                else
                    MainThread.Stop();
            }
            catch (Exception ex)
            {
                Editor.LogError($"[FlaxMcp] Failed to start: {ex}");
            }
        }

        /// <inheritdoc />
        public override void DeinitializeEditor()
        {
            try
            {
                MainThread.Stop();
                _server?.Stop();
                _server = null;
            }
            catch (Exception ex)
            {
                Editor.LogWarning($"[FlaxMcp] Shutdown error: {ex.Message}");
            }

            base.DeinitializeEditor();
        }
    }
}
