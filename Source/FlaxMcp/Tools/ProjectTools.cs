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
    /// <summary>Project info and source file access (restricted to the project folder).</summary>
    public static class ProjectTools
    {
        private static readonly string[] TextExt = { ".cs", ".cpp", ".h", ".hpp", ".json", ".flaxproj", ".txt", ".md", ".shader", ".hlsl", ".csproj", ".xml", ".yaml", ".yml", ".ini", ".cfg", ".csv", ".glsl", ".flaxproj" };

        [McpTool("project_info", "Project name, version, folders, engine build and the loaded scenes.", ReadOnly = true)]
        public static object Info()
        {
            var o = new JObject
            {
                ["projectFolder"] = Util.ProjectRoot.Replace('\\', '/'),
                ["engineVersion"] = Globals.EngineVersion?.ToString(),
                ["contentFolder"] = Conv.RelPath(Globals.ProjectContentFolder),
                ["sourceFolder"] = "Source",
                ["isPlaying"] = Editor.IsPlayMode,
                ["scenes"] = new JArray(Level.Scenes.Select(s => s.Name)),
            };
            try
            {
                var proj = Directory.GetFiles(Util.ProjectRoot, "*.flaxproj").FirstOrDefault();
                if (proj != null)
                {
                    var j = JObject.Parse(File.ReadAllText(proj));
                    o["name"] = j["Name"];
                    o["version"] = j["Version"];
                    o["company"] = j["Company"];
                    o["minEngineVersion"] = j["MinEngineVersion"];
                    o["references"] = j["References"];
                }
            }
            catch
            {
                // project file parsing is optional
            }
            var modules = new JArray();
            var src = Path.Combine(Util.ProjectRoot, "Source");
            if (Directory.Exists(src))
            {
                foreach (var f in Directory.GetFiles(src, "*.Build.cs", SearchOption.AllDirectories))
                    modules.Add(Conv.RelPath(f));
            }
            o["buildFiles"] = modules;
            return o;
        }

        [McpTool("project_files", "List files in a project folder with sizes (non-recursive unless requested). Skips Cache/Binaries/Logs/.git.", ReadOnly = true)]
        public static object Files(
            string folder = "Source",
            bool recursive = false,
            [McpParam("Glob pattern, e.g. '*.cs'")] string pattern = "*",
            int limit = 300)
        {
            var dir = Util.ProjectPath(folder);
            if (!Directory.Exists(dir))
                throw new McpException($"Folder '{folder}' does not exist.");
            var arr = new JArray();
            int total = 0;
            foreach (var f in Directory.EnumerateFiles(dir, pattern, recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly).OrderBy(x => x))
            {
                if (Util.IsProtectedPath(f))
                    continue;
                total++;
                if (arr.Count < limit)
                    arr.Add(new JObject { ["path"] = Conv.RelPath(f), ["bytes"] = new FileInfo(f).Length });
            }
            return new JObject { ["total"] = total, ["files"] = arr };
        }

        private static string ReadAllTextSmart(string path)
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
                return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            return Encoding.UTF8.GetString(bytes);
        }

        [McpTool("file_read", "Read a text file of the project (source code, json, shaders...). Optional line range.", ReadOnly = true)]
        public static object FileRead(
            string path,
            [McpParam("First line (1-based)")] int start_line = 1,
            [McpParam("Number of lines (0 = until the end, capped)")] int max_lines = 0)
        {
            var full = Util.ProjectPath(path, true);
            if (!File.Exists(full))
                throw new McpException($"'{path}' is not a file.");
            if (Util.IsProtectedPath(full))
                throw new McpException("Protected folder.");
            var ext = Path.GetExtension(full).ToLowerInvariant();
            if (!TextExt.Contains(ext) && !Util.IsAssetFile(full) || ext == ".flax")
                throw new McpException("Only text files can be read (binary .flax assets: use asset_inspect).");
            var text = ReadAllTextSmart(full);
            var lines = text.Replace("\r\n", "\n").Split('\n');
            int from = Math.Max(1, start_line) - 1;
            int cnt = max_lines > 0 ? max_lines : lines.Length;
            var sb = new StringBuilder();
            int shown = 0;
            for (int i = from; i < lines.Length && shown < cnt; i++, shown++)
            {
                sb.Append(i + 1).Append('\t').Append(lines[i]).Append('\n');
                if (sb.Length > 90000)
                {
                    sb.Append("…(truncated, use start_line/max_lines)\n");
                    break;
                }
            }
            return $"{Conv.RelPath(full)} ({lines.Length} lines)\n{sb}";
        }

        [McpTool("file_write", "Create or overwrite a text file in the project (typically C# scripts in Source/, then call editor_compile and poll editor_compile_status). Refuses protected folders and non-text extensions.", Unsafe = true, Destructive = true)]
        public static object FileWrite(
            [McpParam("Project-relative path, e.g. 'Source/Game/Spinner.cs'")] string path,
            [McpParam("Full new content")] string content,
            [McpParam("Overwrite if the file exists")] bool overwrite = true)
        {
            var full = Util.ProjectPath(path);
            if (Util.IsProtectedPath(full))
                throw new McpException("Protected folder.");
            var ext = Path.GetExtension(full).ToLowerInvariant();
            if (!TextExt.Contains(ext))
                throw new McpException($"Extension '{ext}' is not allowed. Allowed: {string.Join(" ", TextExt.Distinct())}.");
            if (File.Exists(full) && !overwrite)
                throw new McpException($"'{path}' already exists.");
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, content, new UTF8Encoding(false));
            return new JObject { ["written"] = Conv.RelPath(full), ["bytes"] = Encoding.UTF8.GetByteCount(content), ["note"] = ext == ".cs" ? "Call editor_compile to rebuild scripts (the MCP server restarts), then editor_compile_status." : null };
        }

        [McpTool("file_edit", "Replace a unique piece of text in a project text file. Fails if old_text is missing or ambiguous.", Unsafe = true, Destructive = true)]
        public static object FileEdit(string path, string old_text, string new_text, [McpParam("Replace every occurrence instead of requiring a unique one")] bool replace_all = false)
        {
            var full = Util.ProjectPath(path, true);
            if (Util.IsProtectedPath(full))
                throw new McpException("Protected folder.");
            var ext = Path.GetExtension(full).ToLowerInvariant();
            if (!TextExt.Contains(ext))
                throw new McpException($"Extension '{ext}' is not allowed.");
            var text = ReadAllTextSmart(full);
            int count = 0, idx = 0;
            while ((idx = text.IndexOf(old_text, idx, StringComparison.Ordinal)) >= 0)
            {
                count++;
                idx += Math.Max(1, old_text.Length);
            }
            if (count == 0)
                throw new McpException("old_text not found.");
            if (count > 1 && !replace_all)
                throw new McpException($"old_text occurs {count} times; add context or pass replace_all=true.");
            text = text.Replace(old_text, new_text);
            File.WriteAllText(full, text, new UTF8Encoding(false));
            return new JObject { ["edited"] = Conv.RelPath(full), ["replacements"] = count };
        }

        [McpTool("project_search", "Search text in project source files (regex or plain), like grep.", ReadOnly = true)]
        public static object Search(
            string pattern,
            [McpParam("Folder, default 'Source'")] string folder = "Source",
            [McpParam("File glob, e.g. '*.cs'")] string glob = "*.cs",
            bool regex = false,
            bool ignore_case = true,
            int limit = 100)
        {
            var dir = Util.ProjectPath(folder);
            Regex rx = null;
            if (regex)
            {
                try { rx = new Regex(pattern, ignore_case ? RegexOptions.IgnoreCase : RegexOptions.None); }
                catch (ArgumentException ex) { throw new McpException("Invalid regex: " + ex.Message); }
            }
            var cmp = ignore_case ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var arr = new JArray();
            int total = 0;
            foreach (var f in Directory.EnumerateFiles(dir, glob, SearchOption.AllDirectories))
            {
                if (Util.IsProtectedPath(f))
                    continue;
                string[] lines;
                try { lines = ReadAllTextSmart(f).Replace("\r\n", "\n").Split('\n'); }
                catch { continue; }
                for (int i = 0; i < lines.Length; i++)
                {
                    bool hit = rx != null ? rx.IsMatch(lines[i]) : lines[i].IndexOf(pattern, cmp) >= 0;
                    if (!hit)
                        continue;
                    total++;
                    if (arr.Count < limit)
                        arr.Add($"{Conv.RelPath(f)}:{i + 1}: {lines[i].Trim()}");
                }
            }
            return new JObject { ["total"] = total, ["matches"] = arr };
        }

        [McpTool("script_create", "Create a new C# script class from a template (Source/Game/<Name>.cs). Types: Script (default), Actor, GamePlugin. Call editor_compile afterwards.", Unsafe = true)]
        public static object ScriptCreate(
            [McpParam("Class name, also the file name")] string name,
            [McpParam("Template: 'Script', 'Actor' or 'GamePlugin'")] string template = "Script",
            [McpParam("Folder, default 'Source/Game'")] string folder = "Source/Game",
            [McpParam("Namespace; omit for global")] string @namespace = null)
        {
            if (!Regex.IsMatch(name, "^[A-Za-z_][A-Za-z0-9_]*$"))
                throw new McpException("Invalid class name.");
            var full = Util.ProjectPath(Path.Combine(folder, name + ".cs"));
            if (File.Exists(full))
                throw new McpException($"'{Conv.RelPath(full)}' already exists.");
            string body;
            switch (template.ToLowerInvariant())
            {
            case "script":
                body = $"public class {name} : Script\n{{\n    /// <inheritdoc />\n    public override void OnStart()\n    {{\n    }}\n\n    /// <inheritdoc />\n    public override void OnUpdate()\n    {{\n    }}\n}}\n";
                break;
            case "actor":
                body = $"public class {name} : Actor\n{{\n    /// <inheritdoc />\n    public override void OnBeginPlay()\n    {{\n        base.OnBeginPlay();\n    }}\n}}\n";
                break;
            case "gameplugin":
                body = $"public class {name} : GamePlugin\n{{\n    public {name}()\n    {{\n        _description = new PluginDescription\n        {{\n            Name = \"{name}\",\n            Category = \"Other\",\n            Description = \"\",\n            Version = new Version(1, 0),\n        }};\n    }}\n\n    /// <inheritdoc />\n    public override void Initialize()\n    {{\n        base.Initialize();\n    }}\n\n    /// <inheritdoc />\n    public override void Deinitialize()\n    {{\n        base.Deinitialize();\n    }}\n}}\n";
                break;
            default:
                throw new McpException("template must be Script, Actor or GamePlugin.");
            }
            string text;
            if (string.IsNullOrEmpty(@namespace))
            {
                text = "using System;\nusing FlaxEngine;\n\n" + body;
            }
            else
            {
                var indented = string.Join("\n", body.TrimEnd('\n').Split('\n').Select(l => l.Length > 0 ? "    " + l : l));
                text = $"using System;\nusing FlaxEngine;\n\nnamespace {@namespace}\n{{\n{indented}\n}}\n";
            }
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, text, new UTF8Encoding(false));
            return new JObject { ["created"] = Conv.RelPath(full), ["note"] = "Call editor_compile to rebuild the scripts (the MCP server restarts), then script_add." };
        }
    }
}
