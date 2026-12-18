using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using FlaxEditor;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FlaxMcp
{
    /// <summary>
    /// Minimal MCP server (Streamable HTTP transport, JSON responses, stateless) hosted inside the Flax Editor.
    /// Listens on loopback only. Optional bearer token: FLAX_MCP_TOKEN. Port: FLAX_MCP_PORT (default 9100).
    /// </summary>
    internal sealed class McpServer
    {
        public const string ServerName = "flax-mcp";
        public const string ServerVersion = "1.0.0";
        private static readonly string[] SupportedProtocols = { "2025-06-18", "2025-03-26", "2024-11-05" };

        private HttpListener _listener;
        private Thread _thread;
        private volatile bool _stopping;
        private int _active;
        private string _token;

        public int Port { get; private set; }

        public static int ConfiguredPort
        {
            get
            {
                var s = Environment.GetEnvironmentVariable("FLAX_MCP_PORT");
                return int.TryParse(s, out var p) && p > 0 && p < 65536 ? p : 9100;
            }
        }

        public bool Start()
        {
            Port = ConfiguredPort;
            _token = Environment.GetEnvironmentVariable("FLAX_MCP_TOKEN");
            if (string.IsNullOrEmpty(_token))
                _token = null;

            _listener = new HttpListener();
            // The Host header must match one of these prefixes, which also blocks DNS-rebinding attacks.
            _listener.Prefixes.Add($"http://localhost:{Port}/");
            _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
            try
            {
                _listener.Start();
            }
            catch (Exception ex)
            {
                Editor.LogError($"[FlaxMcp] Could not listen on port {Port}: {ex.Message}. Set FLAX_MCP_PORT to use another port.");
                _listener = null;
                return false;
            }

            _thread = new Thread(Loop) { IsBackground = true, Name = "FlaxMcp.Listener" };
            _thread.Start();
            return true;
        }

        public void Stop()
        {
            _stopping = true;
            try
            {
                _listener?.Stop();
                _listener?.Close();
            }
            catch
            {
                // ignored
            }
            _listener = null;
            _thread?.Join(2000);
            // let in-flight requests finish (they are failed by MainThread.Stop)
            for (int i = 0; i < 40 && Volatile.Read(ref _active) > 0; i++)
                Thread.Sleep(50);
        }

        private void Loop()
        {
            while (!_stopping)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = _listener.GetContext();
                }
                catch (Exception)
                {
                    if (_stopping)
                        break;
                    Thread.Sleep(50);
                    continue;
                }
                Interlocked.Increment(ref _active);
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        Handle(ctx);
                    }
                    catch (Exception ex)
                    {
                        try
                        {
                            Editor.LogWarning($"[FlaxMcp] request failed: {ex.Message}");
                            ctx.Response.StatusCode = 500;
                            ctx.Response.Close();
                        }
                        catch
                        {
                            // ignored
                        }
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _active);
                    }
                });
            }
        }

        // ------------------------------------------------------------------ HTTP

        private void Handle(HttpListenerContext ctx)
        {
            var req = ctx.Request;
            var res = ctx.Response;
            var path = req.Url.AbsolutePath.TrimEnd('/');
            if (path.Length == 0)
                path = "/";

            // Reject browser cross-origin requests (a web page must not be able to drive the editor).
            var origin = req.Headers["Origin"];
            if (!string.IsNullOrEmpty(origin) && !IsLocalOrigin(origin))
            {
                Respond(res, 403, "text/plain", "Forbidden origin");
                return;
            }

            if (_token != null)
            {
                var auth = req.Headers["Authorization"];
                if (auth == null || !auth.Equals("Bearer " + _token, StringComparison.Ordinal))
                {
                    res.AddHeader("WWW-Authenticate", "Bearer");
                    Respond(res, 401, "text/plain", "Unauthorized");
                    return;
                }
            }

            if (req.HttpMethod == "GET" && (path == "/health" || path == "/"))
            {
                var info = new JObject
                {
                    ["server"] = ServerName,
                    ["version"] = ServerVersion,
                    ["endpoint"] = "/mcp",
                    ["tools"] = ToolRegistry.Tools.Count,
                    ["ready"] = MainThread.IsRunning,
                };
                Respond(res, 200, "application/json", info.ToString(Formatting.None));
                return;
            }

            if (path != "/mcp" && path != "/")
            {
                Respond(res, 404, "text/plain", "Not found. The MCP endpoint is /mcp");
                return;
            }

            if (req.HttpMethod != "POST")
            {
                // No server-initiated SSE stream: 405 as allowed by the Streamable HTTP spec.
                res.AddHeader("Allow", "POST");
                Respond(res, 405, "text/plain", "Method not allowed");
                return;
            }

            string body;
            using (var reader = new StreamReader(req.InputStream, Encoding.UTF8))
                body = reader.ReadToEnd();

            JToken parsed;
            try
            {
                parsed = JToken.Parse(body);
            }
            catch (Exception)
            {
                Respond(res, 400, "application/json", Error(null, -32700, "Parse error").ToString(Formatting.None));
                return;
            }

            if (parsed is JArray batch)
            {
                var responses = new JArray();
                foreach (var item in batch)
                {
                    var r = HandleMessage(item as JObject);
                    if (r != null)
                        responses.Add(r);
                }
                if (responses.Count == 0)
                    Respond(res, 202, null, null);
                else
                    Respond(res, 200, "application/json", responses.ToString(Formatting.None));
                return;
            }

            var response = HandleMessage(parsed as JObject);
            if (response == null)
                Respond(res, 202, null, null);
            else
                Respond(res, 200, "application/json", response.ToString(Formatting.None));
        }

        private static bool IsLocalOrigin(string origin)
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri))
                return false;
            var h = uri.Host;
            return h == "localhost" || h == "127.0.0.1" || h == "[::1]" || h == "::1";
        }

        private static void Respond(HttpListenerResponse res, int code, string contentType, string body)
        {
            res.StatusCode = code;
            if (body != null)
            {
                var bytes = Encoding.UTF8.GetBytes(body);
                res.ContentType = contentType + "; charset=utf-8";
                res.ContentLength64 = bytes.Length;
                res.OutputStream.Write(bytes, 0, bytes.Length);
            }
            else
            {
                res.ContentLength64 = 0;
            }
            res.Close();
        }

        // ------------------------------------------------------------------ JSON-RPC

        private static JObject Error(JToken id, int code, string message)
        {
            return new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id ?? JValue.CreateNull(),
                ["error"] = new JObject { ["code"] = code, ["message"] = message },
            };
        }

        private static JObject Result(JToken id, JToken result)
        {
            return new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };
        }

        private JObject HandleMessage(JObject msg)
        {
            if (msg == null)
                return Error(null, -32600, "Invalid Request");

            var method = (string)msg["method"];
            var id = msg["id"];

            // A response or a notification: nothing to answer.
            if (method == null || id == null)
                return null;

            try
            {
                switch (method)
                {
                case "initialize":
                    return Result(id, Initialize(msg["params"] as JObject));
                case "ping":
                    return Result(id, new JObject());
                case "tools/list":
                    return Result(id, new JObject { ["tools"] = ToolRegistry.ListJson() });
                case "tools/call":
                    return Result(id, CallTool(msg["params"] as JObject));
                case "resources/list":
                    return Result(id, new JObject { ["resources"] = new JArray() });
                case "resources/templates/list":
                    return Result(id, new JObject { ["resourceTemplates"] = new JArray() });
                case "prompts/list":
                    return Result(id, new JObject { ["prompts"] = new JArray() });
                default:
                    return Error(id, -32601, $"Method not found: {method}");
                }
            }
            catch (Exception ex)
            {
                return Error(id, -32603, ex.Message);
            }
        }

        private static JObject Initialize(JObject p)
        {
            var requested = (string)p?["protocolVersion"];
            var version = requested != null && SupportedProtocols.Contains(requested) ? requested : SupportedProtocols[0];
            return new JObject
            {
                ["protocolVersion"] = version,
                ["capabilities"] = new JObject { ["tools"] = new JObject { ["listChanged"] = false } },
                ["serverInfo"] = new JObject { ["name"] = ServerName, ["version"] = ServerVersion },
                ["instructions"] = Instructions,
            };
        }

        private const string Instructions =
            "Controls a running Flax Engine editor. Ids are 32-hex GUIDs. Paths are relative to the project folder (e.g. 'Content/Materials/Foo.flax', 'Source/Game/Player.cs'). " +
            "Start with editor_state, scene_list and scene_hierarchy. Inspect with actor_get / object_get, change with object_set / actor_* tools. " +
            "Use type_search and type_describe to discover the scripting API (properties, methods, docs) of any engine or game type. " +
            "Vectors accept [x,y,z] arrays, colors accept [r,g,b,a] or '#RRGGBB', enums accept names, asset/actor references accept ids or project paths. " +
            "After editing C# scripts call editor_compile; the MCP server restarts after the script reload, so wait a few seconds and retry the next call if it fails.";

        private static JObject CallTool(JObject p)
        {
            var name = (string)p?["name"];
            if (string.IsNullOrEmpty(name))
                throw new McpException("Missing tool name.");
            var args = p["arguments"] as JObject ?? new JObject();

            try
            {
                var result = MainThread.Run(() => ToolRegistry.Invoke(name, args), 30000);
                return ToToolResult(result);
            }
            catch (McpException ex)
            {
                return ErrorResult(ex.Message);
            }
            catch (Exception ex)
            {
                Editor.LogWarning($"[FlaxMcp] tool '{name}' failed: {ex}");
                return ErrorResult($"{ex.GetType().Name}: {ex.Message}");
            }
        }

        private static JObject ErrorResult(string message)
        {
            return new JObject
            {
                ["content"] = new JArray(new JObject { ["type"] = "text", ["text"] = message }),
                ["isError"] = true,
            };
        }

        private const int MaxResultChars = 120000;

        private static JObject ToToolResult(object result)
        {
            var content = new JArray();
            switch (result)
            {
            case McpImage img:
                if (!string.IsNullOrEmpty(img.Caption))
                    content.Add(new JObject { ["type"] = "text", ["text"] = img.Caption });
                content.Add(new JObject { ["type"] = "image", ["data"] = Convert.ToBase64String(img.Data), ["mimeType"] = img.MimeType });
                break;
            case null:
                content.Add(new JObject { ["type"] = "text", ["text"] = "OK" });
                break;
            case string s:
                content.Add(new JObject { ["type"] = "text", ["text"] = Truncate(s) });
                break;
            default:
            {
                var tok = Conv.ToToken(result);
                var text = tok.Type == JTokenType.String ? (string)tok : tok.ToString(Formatting.None);
                content.Add(new JObject { ["type"] = "text", ["text"] = Truncate(text) });
                break;
            }
            }
            return new JObject { ["content"] = content, ["isError"] = false };
        }

        private static string Truncate(string s)
        {
            if (s.Length <= MaxResultChars)
                return s;
            return s.Substring(0, MaxResultChars) + $"\n…(output truncated, {s.Length} characters in total; narrow the query)";
        }
    }
}
