# FlaxMcp — Model Context Protocol server for the Flax Editor

An editor-only plugin that runs an MCP server **inside the Flax Editor**, so an AI client (Claude Code, Claude Desktop, …)
can inspect and edit the open project: scenes, actors, scripts, assets, materials and node graphs (Visject), particles,
lighting / environment / post-process, physics, navigation, UI, settings, play mode, screenshots, logs, builds.

- Transport: MCP *Streamable HTTP* (stateless, JSON responses), endpoint **`http://localhost:9100/mcp`**
- Health check: `GET http://localhost:9100/health`
- Protocol versions: 2025-06-18, 2025-03-26, 2024-11-05 (batches supported)
- 130 tools, discovered by reflection from `Tools/*.cs` (`[McpTool]` methods; the JSON schemas are generated from the C# signatures)

## Install in a project

1. Copy the `Source/FlaxMcp` folder of this repository into the project's `Source` folder.
2. In `Source/GameEditorTarget.Build.cs` add `Modules.Add("FlaxMcp");`
   ```csharp
   public override void Init() { base.Init(); Modules.Add("Game"); Modules.Add("FlaxMcp"); }
   ```
3. Open the project in the editor (it compiles the module). The log shows
   `[FlaxMcp] MCP server listening on http://localhost:9100/mcp (130 tools)`.

Client configuration (Claude Code):

```powershell
claude mcp add --scope user --transport http flax-mcp http://localhost:9100/mcp
```

## Configuration (environment variables, read when the editor starts)

| Variable | Effect |
| --- | --- |
| `FLAX_MCP_PORT` | Port (default `9100`) |
| `FLAX_MCP_TOKEN` | If set, clients must send `Authorization: Bearer <token>` |
| `FLAX_MCP_SAFE=1` | Hides the tools marked `Unsafe` (`file_write`, `file_edit`, `script_create`, `object_invoke`, `content_import`, `content_import_model`, `content_import_texture`, `editor_build_game`) |

## Security model

- Listens on **loopback only** (`localhost` / `127.0.0.1`); requests with another `Host`, or a browser `Origin` that is not
  localhost, are rejected (DNS-rebinding protection).
- File tools are confined to the project folder; `Cache`, `Binaries`, `Logs`, `.git` and `.vs` are protected.
- `object_invoke` can call any public engine method — use `FLAX_MCP_SAFE=1` when that is not wanted.

## Tools

| Area | Tools |
| --- | --- |
| Editor | `editor_state`, `editor_play`, `editor_stop`, `editor_pause`, `editor_resume`, `editor_step_frame`, `editor_compile`, `editor_compile_status`, `editor_save_all`, `editor_undo`, `editor_redo`, `editor_open_asset`, `editor_build_navmesh`, `editor_build_csg`, `editor_build_sdf`, `editor_bake_lightmaps`, `editor_cancel_lightmap_bake`, `editor_clear_lightmaps`, `editor_bake_env_probes`, `editor_build_game` |
| Viewport / log | `viewport_screenshot`, `viewport_get_camera`, `viewport_set_camera`, `viewport_focus`, `log_read`, `log_write` |
| Scenes | `scene_list`, `scene_hierarchy`, `scene_open`, `scene_close`, `scene_save`, `scene_create`, `scene_reload`, `scene_raycast` |
| Actors | `actor_find`, `actor_get`, `actor_create`, `actor_delete`, `actor_duplicate`, `actor_rename`, `actor_set_transform`, `actor_set_parent`, `actor_set_active`, `actor_set_tags_layer` |
| Scripts | `script_add`, `script_remove`, `script_list_types`, `script_create` |
| Selection | `selection_get`, `selection_set` |
| Reflection (whole engine API) | `object_get`, `object_set`, `object_invoke`, `type_search`, `type_describe` (with XML docs) |
| Content | `content_list`, `content_search`, `content_types`, `content_info`, `content_create`, `content_create_folder`, `content_move`, `content_copy`, `content_delete`, `content_refresh`, `content_import`, `content_import_model`, `content_import_texture` |
| Assets | `asset_inspect`, `content_rename`, `content_find_references`, `content_reimport`, `prefab_create`, `prefab_spawn`, `prefab_apply` |
| Scripts (C#) | `script_list`, `script_read`, `script_get_properties`, `script_set_properties`, `compile_errors` (+ `script_create`, `script_add`, `file_edit`) |
| Materials | `material_create` (domain / blend mode / shading model…), `material_get_info`, `material_set_info`, `material_get_parameters`, `material_set_parameter`, `material_set_actor_slot`, `shader_source` |
| Visject graphs | `graph_get`, `graph_node_types`, `graph_edit` — materials, material functions, particle emitters / emitter functions, animation graphs / functions |
| Particles | `particle_templates` (Smoke, Sparks, Ribbon Spiral, Constant Burst, Periodic Burst), `particle_emitter_create`, `particle_emitter_info`, `particle_system_create`, `particle_system_get`, `particle_system_set` (timeline + emitter tracks), `particle_effect_spawn` |
| Lighting / environment | `light_create`, `environment_create` (sun + sky + sky light + fog), `postfx_create`, `postfx_set` (bloom, GI, AO, tone mapping…), `lighting_info` |
| Physics (actors) | `rigidbody_create`, `collider_create`, `physics_actor_info`, `physics_material_create`, `nav_info`, `anim_graph_info`, `anim_set_parameter` |
| UI | `ui_canvas_create`, `ui_control_types`, `ui_control_create`, `ui_control_get`, `ui_control_set`, `ui_hierarchy` |
| Settings | `settings_list`, `settings_get`, `settings_set` |
| Physics / nav | `physics_raycast`, `physics_linecast`, `physics_overlap`, `physics_get_settings`, `nav_find_path`, `nav_project_point`, `tags_list`, `layers_list` |
| Project files | `project_info`, `project_files`, `project_search`, `file_read`, `file_write`, `file_edit` |

### Visject graph editing (`graph_get` / `graph_node_types` / `graph_edit`)

The graph tools reuse the editor's own surface classes headless, so node archetypes, box types and connection rules are
exactly those of the visual editor. Typical flow:

1. `graph_get` — nodes (id, group, type, title, values, inputs with `from: ["node:box"]`, outputs), parameters, material info.
2. `graph_node_types` (`search`, `group`) — what can be spawned in this kind of graph.
3. `graph_edit` with an `ops` array (applied in order, saved once at the end; `dry_run: true` validates without saving):
   `add_node` (`ref`, `group`, `type`, `x`, `y`, `values`, `param`), `connect` (`from`, `to`), `disconnect`, `set_values`,
   `set_input` (default value of an unconnected input), `move`, `delete`, `clear`, `add_param`, `set_param`, `remove_param`, `comment`.
   Boxes are addressed as `ref:boxIdOrName` (e.g. `"mul:0"`, `"1:Roughness"`); `ref` names given by `add_node` can be reused
   by later ops. Node `group` / `type` accept names (also alternative titles) or numeric ids.

Animation state machines can be authored too (nested graphs are addressed with a context path):

- `open_context {path}` enters a sub-graph: a State Machine node opens its states graph, a State node opens its pose graph,
  `"t:<stateIdOrRef>:<index>"` opens a transition's rule graph. Following ops edit that graph; `close_context` goes back up.
  `graph_get` accepts the same path in its `context` argument.
- `add_transition {from, to, blend?, default_rule?, interruption?, solo?, enabled?, order?}` links two states (the Entry node
  and the "Any" node can be the source). Internal nodes hidden from the palette (Any = group 9 / type 34, Entry, Rule Output)
  are reachable through `add_node` by id; `list_archetypes` lists every archetype of the open graph.
- `set_transition {state, index, blend?}` changes the blend duration of an existing transition of `state` (a blend of `0` avoids a
  visible pop when the source state is a non-looping clip: the blend restarts the outgoing clip from its first frame).
- The editor sorts transitions by order when the graph is reloaded, so re-read the transition list (`graph_get` with `context`)
  before addressing `t:<state>:<index>`. Edit each transition's rule graph in its own `graph_edit` call: opening several rule graphs of the same state in one call can resolve to the same graph.

Material pipeline settings (domain, blend mode, shading model, usage flags, cull mode…) are not part of the graph: use
`material_create` / `material_set_info`.

### Conventions

- Ids are the engine's own 32-hex form (as in `.scene` files and logs).
- Paths are project-relative with forward slashes (`Content/Materials/Foo.flax`, `Source/Game/Player.cs`).
- Vectors `[x,y,z]`, rotations as euler degrees, colors `[r,g,b,a]` or `"#RRGGBB"`, enums by name,
  assets/actors by path, name or id.
- `object_get` / `object_set` targets: an id, an actor name or path (`Scene/Parent/Child`), `asset:Content/X.flax`
  or `static:FlaxEngine.Time`. Property paths support nesting: `Transform.Translation.X`, `Parameters[0].Name`.

## Notes

- After editing C# scripts call `editor_compile`. The script reload recreates the plugin, so the server restarts:
  it is unreachable for a few seconds; poll `/health` or retry.
- Play mode, imports and screenshots complete over several editor frames; the call returns when they are done.
- Tool calls run on the editor main thread (30 ms budget per frame), so a modal dialog in the editor blocks them.
- All paths given to the engine are rewritten to the engine's registry spelling (`Util.ToEnginePath`). Passing a
  differently spelled path (e.g. all backslashes) to `Content.GetAssetInfo` makes the engine register the file twice
  and rewrite the asset id — do not bypass that helper when adding tools.

- Headless surfaces have no editor undo stack: `SurfaceNode.SetValue` / `InputBox.Value` throw (`ArgumentNullException: before`).
  `GraphTools` therefore writes `node.Values[i]` directly. Do not call the undo-based setters.
- The particle system timeline editor needs a preview viewport; `ParticleTools` loads it headless and ignores the
  `NullReferenceException` raised by its final `OnPlay()` (all tracks are loaded by then).
- `compile_errors` parses the newest `Logs/Log_*.txt` (errors after the last "Starting scripts compilation") into
  `file / line / column / code / message`.

- `graph_edit` is atomic: if one op fails nothing is saved. Created scenes are named after the file, so two scenes can share
  a name — use the path or id with `scene_*`.
- Not exercised against a real workload: lightmap / env-probe / SDF / game builds (`editor_bake_*`, `editor_build_*`).

## Adding a tool

```csharp
namespace FlaxMcp.Tools
{
    public static class MyTools
    {
        [McpTool("my_tool", "What it does.", ReadOnly = true)]
        public static object Run([McpParam("Actor id/name")] string actor, int count = 3) { ... }
    }
}
```

Parameters without a default value are required. Return any JSON-able value, an `McpImage`, or an `McpDeferred`
(polled each frame until `IsReady()`), and throw `McpException` for user-facing errors.

## License

[MIT](LICENSE)
