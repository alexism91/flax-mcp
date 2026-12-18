using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FlaxEditor;
using FlaxEditor.Content;
using FlaxEngine;
using Newtonsoft.Json.Linq;
using FlaxObject = FlaxEngine.Object;

namespace FlaxMcp.Tools
{
    /// <summary>Asset rename, reference search, reimport and prefab creation.</summary>
    public static class ContentExtraTools
    {
        [McpTool("content_rename", "Rename an asset or folder (keeps its folder and extension unless you give one). References from other assets are preserved.")]
        public static object Rename(
            [McpParam("Current path")] string path,
            [McpParam("New file or folder name (extension optional)")] string new_name)
        {
            if (string.IsNullOrWhiteSpace(new_name) || new_name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0)
                throw new McpException("new_name must be a plain name without path separators.");
            var src = Util.ProjectPath(path, true);
            var dir = Path.GetDirectoryName(src);
            var name = new_name;
            if (File.Exists(src) && string.IsNullOrEmpty(Path.GetExtension(name)))
                name += Path.GetExtension(src);
            var dst = Path.Combine(dir, name);
            return ContentTools.Move(Conv.RelPath(src), Conv.RelPath(Util.ProjectPath(Conv.RelPath(dst))));
        }

        [McpTool("content_find_references", "Find the assets that reference a given asset (who uses it) and the assets it references itself. Scenes and prefabs are included.", ReadOnly = true)]
        public static object FindReferences(
            [McpParam("Asset path or id")] string asset,
            [McpParam("Maximum results")] int limit = 200)
        {
            var target = Assets.Info(asset);
            var usedBy = new JArray();
            int scanned = 0;
            var projectRoot = Util.ToEnginePath(Util.ProjectRoot).Replace('\\', '/');
            foreach (var id in FlaxEngine.Content.GetAllAssets())
            {
                if (id == target.ID || !FlaxEngine.Content.GetAssetInfo(id, out var info))
                    continue;
                var p = (info.Path ?? "").Replace('\\', '/');
                if (!p.StartsWith(projectRoot, StringComparison.OrdinalIgnoreCase))
                    continue;
                scanned++;
                Guid[] refs;
                try { refs = Editor.GetAssetReferences(id); }
                catch { continue; }
                if (refs != null && refs.Contains(target.ID))
                {
                    if (usedBy.Count < limit)
                        usedBy.Add(Assets.InfoJson(info));
                }
            }

            var uses = new JArray();
            try
            {
                foreach (var rid in Editor.GetAssetReferences(target.ID) ?? new Guid[0])
                {
                    if (FlaxEngine.Content.GetAssetInfo(rid, out var ri))
                        uses.Add(Assets.InfoJson(ri));
                    else
                        uses.Add(new JObject { ["id"] = Conv.Id(rid), ["missing"] = true });
                }
            }
            catch { }
            return new JObject { ["asset"] = Assets.InfoJson(target), ["usedBy"] = usedBy, ["references"] = uses, ["assetsScanned"] = scanned };
        }

        [McpTool("content_reimport", "Reimport an asset from its original source file (model, texture, audio...) with the previously used import settings.")]
        public static object Reimport([McpParam("Imported asset path or id")] string asset)
        {
            var info = Assets.Info(asset);
            var full = Util.ProjectPath(Conv.RelPath(info.Path), true);
            var item = Editor.Instance.ContentDatabase.Find(full) as BinaryAssetItem;
            if (item == null)
                throw new McpException("The asset is not an imported binary asset known to the content database.");
            if (!item.GetType().Name.Contains("Asset"))
                throw new McpException("Not a reimportable asset.");
            var importing = Editor.Instance.ContentImporting;
            importing.Reimport(item, null, true);
            return new McpDeferred
            {
                TimeoutSeconds = 180,
                IsReady = () => !importing.IsImporting,
                GetResult = () => new JObject { ["reimported"] = Conv.RelPath(full), ["note"] = "If nothing changed check log_read: the original source file may be missing." },
            };
        }

        [McpTool("prefab_create", "Create a prefab asset from an actor in the scene (the actor is linked to the new prefab).")]
        public static object PrefabCreate(
            [McpParam("Source actor id, name or path")] string actor,
            [McpParam("Output path, e.g. 'Content/Prefabs/Enemy.prefab'")] string path)
        {
            if (Editor.IsPlayMode)
                throw new McpException("Stop play mode first.");
            var a = Util.ResolveActor(actor);
            if (path.EndsWith(".flax", StringComparison.OrdinalIgnoreCase))
                path = path.Substring(0, path.Length - 5);
            var full = Util.ProjectPath(path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) ? path : path + ".prefab");
            if (File.Exists(full))
                throw new McpException($"'{path}' already exists.");
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            if (PrefabManager.CreatePrefab(a, full, true))
                throw new McpException("Prefab creation failed (see log_read).");
            return new McpDeferred
            {
                TimeoutSeconds = 20,
                IsReady = () => FlaxEngine.Content.GetAssetInfo(full, out _),
                GetResult = () =>
                {
                    FlaxEngine.Content.GetAssetInfo(full, out var info);
                    return Assets.InfoJson(info);
                },
                OnTimeout = () => $"Prefab written to '{Conv.RelPath(full)}'; call content_refresh if it is not visible yet.",
            };
        }
    }
}
