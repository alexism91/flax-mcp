using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using FlaxEditor;
using FlaxEngine;
using Newtonsoft.Json.Linq;

namespace FlaxMcp.Tools
{
    /// <summary>C# script discovery, reading, serialized properties and compilation diagnostics.</summary>
    public static class ScriptTools
    {
        private static readonly Regex ClassRx = new Regex(@"^\s*(?:\[[^\]]*\]\s*)*(?:public|internal|private|protected)?\s*(?:(?:abstract|sealed|static|partial|unsafe)\s+)*(class|struct|interface|enum)\s+(\w+)(?:\s*<[^>]*>)?(?:\s*:\s*([^\{\r\n]+))?", RegexOptions.Multiline);
        private static readonly Regex NsRx = new Regex(@"^\s*namespace\s+([\w\.]+)", RegexOptions.Multiline);

        internal static string ReadSmart(string path)
        {
            byte[] bytes;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var ms = new MemoryStream())
            {
                fs.CopyTo(ms);
                bytes = ms.ToArray();
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
                return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            return Encoding.UTF8.GetString(bytes);
        }

        [McpTool("script_list", "List the C# source files of the project (Source folder) with the types they declare and their base types. Filter by name or by base type (e.g. 'Script', 'Actor', 'GamePlugin').", ReadOnly = true)]
        public static object List(
            [McpParam("Only files/types whose name contains this text")] string search = null,
            [McpParam("Only types deriving (textually) from this base, e.g. 'Script'")] string base_type = null,
            [McpParam("Maximum files")] int limit = 200)
        {
            var root = Path.Combine(Util.ProjectRoot, "Source");
            if (!Directory.Exists(root))
                return new JObject { ["total"] = 0, ["files"] = new JArray() };
            var arr = new JArray();
            int total = 0;
            foreach (var f in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                string text;
                try { text = ReadSmart(f); } catch { continue; }
                var ns = NsRx.Match(text);
                var types = new JArray();
                foreach (Match m in ClassRx.Matches(text))
                {
                    var bases = m.Groups[3].Success ? m.Groups[3].Value.Trim() : "";
                    if (base_type != null && bases.IndexOf(base_type, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    var tname = m.Groups[2].Value;
                    if (search != null && tname.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0 &&
                        f.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    var to = new JObject { ["kind"] = m.Groups[1].Value, ["name"] = tname };
                    if (bases.Length > 0) to["base"] = bases;
                    types.Add(to);
                }
                if (types.Count == 0)
                    continue;
                total++;
                if (arr.Count < limit)
                {
                    var fo = new JObject { ["path"] = Conv.RelPath(f), ["types"] = types };
                    if (ns.Success) fo["namespace"] = ns.Groups[1].Value;
                    arr.Add(fo);
                }
            }
            return new JObject { ["total"] = total, ["files"] = arr };
        }

        [McpTool("script_read", "Read a C# script by file path or by type name, returning the source with line numbers.", ReadOnly = true)]
        public static object Read(
            [McpParam("File path (Source/Game/Player.cs) or a type name (Player)")] string script,
            [McpParam("First line (1-based)")] int start_line = 1,
            [McpParam("Number of lines (0 = all, capped at 2000)")] int max_lines = 0)
        {
            string full = null;
            if (script.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                full = Util.ProjectPath(script, true);
            else
            {
                var root = Path.Combine(Util.ProjectRoot, "Source");
                foreach (var f in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
                {
                    if (Path.GetFileNameWithoutExtension(f).Equals(script, StringComparison.OrdinalIgnoreCase)) { full = f; break; }
                }
                if (full == null)
                {
                    var rx = new Regex(@"\b(class|struct)\s+" + Regex.Escape(script) + @"\b");
                    foreach (var f in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
                    {
                        string t;
                        try { t = ReadSmart(f); } catch { continue; }
                        if (rx.IsMatch(t)) { full = f; break; }
                    }
                }
                if (full == null)
                    throw new McpException($"No script found for '{script}'. Use script_list.");
            }
            var lines = ReadSmart(full).Replace("\r\n", "\n").Split('\n');
            int s = Math.Max(1, start_line);
            int n = max_lines <= 0 ? 2000 : Math.Min(max_lines, 2000);
            var sb = new StringBuilder();
            for (int i = s - 1; i < lines.Length && i < s - 1 + n; i++)
                sb.Append(i + 1).Append('\t').Append(lines[i]).Append('\n');
            return new JObject { ["path"] = Conv.RelPath(full), ["totalLines"] = lines.Length, ["startLine"] = s, ["source"] = sb.ToString() };
        }

        [McpTool("script_get_properties", "Read the serialized (editor-visible) properties and fields of a script attached to an actor.", ReadOnly = true)]
        public static object GetProperties(
            [McpParam("Script id, or 'actor/ScriptTypeName' (e.g. 'Player/PlayerController')")] string script,
            [McpParam("Include read-only members")] bool include_read_only = false)
        {
            var s = Util.ResolveScript(script);
            var o = Util.BriefScript(s);
            o["properties"] = Reflect.DumpProperties(s, typeof(Script), include_read_only, 120);
            return o;
        }

        [McpTool("script_set_properties", "Set properties/fields of a script attached to an actor. Values: numbers, strings, [x,y,z] vectors, '#RRGGBB' colors, asset paths/ids, actor ids/names, enum names.")]
        public static object SetProperties(
            [McpParam("Script id, or 'actor/ScriptTypeName'")] string script,
            [McpParam("Object of property name -> value")] JObject properties)
        {
            if (properties == null || properties.Count == 0)
                throw new McpException("No properties given.");
            var s = Util.ResolveScript(script);
            var t = s.GetType();
            foreach (var p in properties.Properties())
                Reflect.SetPath(s, t, p.Name, p.Value);
            Util.MarkEdited(s);
            var o = Util.BriefScript(s);
            o["properties"] = Reflect.DumpProperties(s, typeof(Script), false, 120);
            return o;
        }

        private static readonly Regex DiagRx = new Regex(@"(?<file>[^\r\n\(\)\]]+?)\((?<line>\d+),(?<col>\d+)(?:,\d+,\d+)?\):\s*(?<sev>error|warning)\s+(?<code>CS\d+):\s*(?<msg>[^\r\n]+)", RegexOptions.IgnoreCase);

        [McpTool("compile_errors", "Retrieve the C# compilation errors/warnings of the last script compilation (parsed from the editor log), plus the editor's compile state. Call editor_compile first to refresh.", ReadOnly = true)]
        public static object CompileErrors(
            [McpParam("Include warnings")] bool warnings = false,
            [McpParam("Only look at this many trailing log lines")] int log_lines = 3000)
        {
            var dir = Path.Combine(Util.ProjectRoot, "Logs");
            var o = new JObject();
            var diags = new JArray();
            var seen = new HashSet<string>();
            var raw = new JArray();
            if (Directory.Exists(dir))
            {
                var latest = new DirectoryInfo(dir).GetFiles("Log_*.txt").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
                if (latest != null)
                {
                    var lines = ReadSmart(latest.FullName).Replace("\r\n", "\n").Split('\n');
                    int start = Math.Max(0, lines.Length - log_lines);
                    // only consider the output after the last compilation start
                    int lastStart = -1;
                    for (int i = lines.Length - 1; i >= start; i--)
                    {
                        if (lines[i].Contains("Starting scripts compilation"))
                        {
                            lastStart = i;
                            break;
                        }
                    }
                    if (lastStart >= 0) start = lastStart;
                    for (int i = start; i < lines.Length; i++)
                    {
                        var l = lines[i];
                        var m = DiagRx.Match(l);
                        if (m.Success)
                        {
                            bool isErr = m.Groups["sev"].Value.Equals("error", StringComparison.OrdinalIgnoreCase);
                            if (!isErr && !warnings)
                                continue;
                            var key = m.Value;
                            if (!seen.Add(key))
                                continue;
                            diags.Add(new JObject
                            {
                                ["severity"] = isErr ? "error" : "warning",
                                ["code"] = m.Groups["code"].Value,
                                ["file"] = Path.IsPathRooted(m.Groups["file"].Value.Trim()) ? Conv.RelPath(m.Groups["file"].Value.Trim()) : m.Groups["file"].Value.Trim(),
                                ["line"] = int.Parse(m.Groups["line"].Value),
                                ["column"] = int.Parse(m.Groups["col"].Value),
                                ["message"] = m.Groups["msg"].Value.Trim(),
                            });
                        }
                        else if (l.Contains("[Error]") && (l.Contains("ompil") || l.Contains("Script") || l.Contains("script")) && raw.Count < 30)
                            raw.Add(l.Trim());
                    }
                }
            }
            o["errorCount"] = diags.Count(d => (string)d["severity"] == "error");
            o["diagnostics"] = diags;
            if (raw.Count > 0) o["otherErrorLines"] = raw;
            o["compileState"] = (JToken)(JObject)EditorTools.CompileStatus();
            return o;
        }
    }
}
