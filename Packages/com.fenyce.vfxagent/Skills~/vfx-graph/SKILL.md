---
name: vfx-graph
description: Inspect, diagnose, fix and author Unity VFX Graph (.vfx) assets in this project through the VFX Graph package's own editor API (VfxGraphTool), driven from `unity command script eval`. Use for any VFX Graph work - "particles don't show", compile problems, building or editing graphs. Never hand-edit .vfx YAML.
---

# VFX Graph via VfxGraphTool

A project loads vfxagent from a clone of its repository (a git submodule, say), through
`"com.fenyce.vfxagent": "file:<clone>/Packages/com.fenyce.vfxagent"` in `Packages/manifest.json`, so the package can be
changed in place; installed as a git package instead, it is a read-only copy in `Library/PackageCache/`. Its `Editor/`
holds an editor-only assembly named **`Unity.Testing.VisualEffectGraph.Editor`**.
That name is in the VFX Graph package's `InternalsVisibleTo` list (`com.unity.visualeffectgraph/Editor/PackageInfo.cs`),
so `VfxGraphTool` can use the package's internal editor API (VFXGraph, VFXContext, VFXBlock, VFXSlot, VFXParameter,
compile, error reporter) - the same API the VFX Graph window uses. Code run directly by `unity command script eval` can NOT
see those internals: an op the package lacks belongs in the package (`VfxGraphOps.cs`, `VfxGraphTool.cs`).

Engine-internal types are not visible even to this assembly (VisualEffectResource, VisualEffectObject,
VFXCompilationMode, VisualEffectAssetDesc): reach them through reflection (see LoadGraph, CompileReportToFile).

## Changing vfxagent, or updating it or VFX Graph
After a change, run `VfxSelfTest.Run(@"<report path>")` and require every check to pass (`69/69`, or the current
total), and `VfxCoverage.Run`. A lesson that only works around a gap in the tool goes once the tool is fixed.
This skill lives only here, in the package's `Skills~/vfx-graph/`: change it in the same commit as the code it
describes. A project loads it through a symbolic link to this folder, `.claude/skills/vfx-graph`, kept in its
repository: a clone needs git's `core.symlinks` on and, on Windows, Developer Mode, or the link is a plain file.

## Calls (from `unity command script eval --file <file>.cs --project-path <repository root> --format json`)
- `VfxGraphTool.Describe(path, compile:false)` - readable dump: contexts + flow links, blocks with settings/inputs/links,
  exposed parameters, operators, validation errors. Fast; use it first.
- `VfxGraphTool.DescribeToFile(path, outFile)` / `CompileReportToFile(path, outFile)` / `ForceReimportToFile(path, outFile)` -
  slow work runs on a later editor tick and writes a report file (needed only past `script eval`'s timeout: 30 s by
  default, raised with `--timeout <seconds>`);
  poll until the file exists. Use forward-slash paths (`cygpath -m`). Since 0.1.3 every job is kept in SessionState
  (survives a domain reload), driven by both `EditorApplication.update` and `delayCall`, and always writes its file
  (`FAILED: ...` on an exception). A report still missing after a few seconds: `VfxGraphTool.RunPendingJobs()` runs the
  pending jobs at once and says how many it ran (`no pending jobs` = they already ran: check the path).
- `CompileReportToFile` compiles like the importer (Runtime mode) and lists the compiled systems: "success=True" with
  **0 systems** means every system was silently skipped (see Lessons).
- `FixOwnerOrder(path)` - reorders particle data owners (Init, Update, Output) and saves.
- `Save(graph)` (internal) - writes through `VisualEffectResourceExtensions.WriteAssetWithSubAssets`, like the window's Save.

## Editing: use the op-script interpreter (NO C# recompile per task)
`VfxGraphOps.ApplyToFile(@"<script>", "<report path>")` applies a whole list of edits in one go on a later editor
tick and writes a per-line report (stops at the first bad line, saying what exists). If the report does not appear,
`VfxGraphTool.RunPendingJobs()` runs it now; or call `VfxGraphOps.Apply(script)` synchronously in the eval, with a `--timeout`
long enough for it; check its returned report. The full op list is below; the
header of the package's `Editor/VfxGraphOps.cs` is the source of truth when the C# changes.
Workflow: Describe once -> write the full script
-> one ApplyToFile -> read report (compile line: systems > 0). In shell wrappers keep script and report file names distinct.
A failing line stops the script and ROLLS THE GRAPH BACK in memory: `Apply` keeps a `graph.Backup()` from after the
last `copy`/`open`/`newsubgraph`/`save` and on error calls `graph.Restore`, `PrepareGraph`, `UpdateSubAssets`,
`EditorUtility.SetDirty`. The report ends with `stopped; rolled back to the state before line N` (or `...after the
last save (line N)`), so a fixed script can be re-run without reopening the asset. Disk is untouched by the rollback:
a `save` line earlier in the script has already written those edits.
Expose every tuning value as a parameter (`param` + `link`)
so the user tunes in the VisualEffect Inspector without any graph edit.
Custom HLSL lives in .hlsl files (e.g. Assets/VFX/MyEffect.hlsl) referenced by the block: **no apostrophes
anywhere in VFX HLSL, comments included** (generator breaks: "syntax error: unexpected token 's'", runtime
"Kernel at index (0) is invalid"). GPU shader errors are not in the compile report: check
`Logs/shadercompiler-*.log` for the effect name + "error".

## Op reference (one op per line, '#' comments, quote names with spaces)
Selectors: `Spawn` / `Init` / `Update` / `Output` (or `Output:<TypeName>`, e.g. `Output:VFXURPLitMeshOutput`);
`<Kind>@<name>` picks a context by its name or system title (e.g. `Spawn@spawn Circle U`); `#<id>` picks a
context made by `addctx`, `addsubgraph ctx` or `clippaste` earlier in the same script. Block selector = the block's name (substring ok);
`"name#n"` = the n-th block with that name (0-based).
- `copy <src.vfx> <dst.vfx>` - copy (replacing dst) and make dst the target.
- `open <path.vfx>` - target an existing graph.
- `newsubgraph <operator|block> <path>` - create and save an empty `.vfxoperator` / `.vfxblock` and make it the
  current target. The extension must match and the file must not exist; a block also gets its required
  `VFXBlockSubgraphContext`. e.g. `newsubgraph block Assets/VFX/SpawnShape.vfxblock`
- `subparam <in|out> <float|int|bool|vector3|mesh|texture2d|gradient|curve|skinnedmesh|transform> "<name>" [default]` -
  add an interface parameter in the current graph: `in` is exposed, `out` has `isOutput=true`.
  e.g. `subparam in float "Density" 0.5`  |  `subparam out vector3 "Result"`
  An `out` parameter has no output slot: link the internal producer into it with `link2 <src> P:<name>`.
- `enable <ctx> "<block>"` / `disable <ctx> "<block>"` - toggle a block on/off.
- `set <ctx> "<block>" <slot>=<value> ...` - block input values. Slot names may be dotted sub-slot paths:
  `arcSphere.sphere.center` (unnamed top slot: `.center`).
- `setctx <ctx> <slot>=<value> ...` - context input values (e.g. `bounds=aabox(0,6,0;50,24,50)`).
- `setop <OperatorType>[#n] <slot>=<value> ...` - input values of the first, or n-th, operator of that type.
- `setting <ctx> ["<block>"] <name>=<value> ...` - model SETTINGS (not slots); enums by name, e.g. `blendMode=Additive`.
- `param <float|int|bool|vector3|vector4|color|mesh|texture2d|gradient|curve|skinnedmesh|transform|graphicsbuffer> "<name>" [value]` -
  create or update an exposed parameter. `vector4` / `color` values: `(r,g,b,a)` or `(r,g,b)` (a = 1), HDR > 1 allowed;
  the same syntax works in `paramset "<name>" value=(0.4,0.42,0.5)` and `set`/`setin` on Color / Vector4 slots.
  Set a Color from C# with `VisualEffect.SetVector4`.
- `paramlist [unused]` - log every input parameter and what it feeds (`B:<ctx>/<block>/<slot>`, `(DISABLED)` marked);
  `unused` = only those linked to nothing (leftovers of a copied graph, which also block `paramrename`).
- `paramprune [disabled]` - delete the input parameters linked to nothing; `disabled` also deletes those whose every
  link goes into a disabled block (disabled blocks KEEP their links). A parameter feeding an operator is always kept.
  In a subgraph an unlinked interface input is part of its interface: do not prune there.
- `paramrename "<old>" "<new>"` - rename an exposed parameter; errors if `<new>` already exists.
  e.g. `paramrename "Speed" "Velocity"`
- `paramdelete "<name>"` - delete an exposed parameter (unlinks and removes it).
  e.g. `paramdelete "Old Param"`
- `paramset "<name>" key=value ...` - set an exposed parameter's properties. Keys: `exposed=true|false`,
  `tooltip="text"`, `category="Cat"` (empty `""` = root), `order=<int>`, `value=<v>` (same parsing as `param`),
  `range=<min>;<max>` (float/int/uint only), `enum=A;B;C` (int/uint only), `filter=Default` (clear the filter).
  e.g. `paramset "Speed" range=0;100 tooltip="speed" category="Motion" order=1`
- `category add "<name>"` / `category rename "<old>" "<new>"` / `category delete "<name>"` - manage blackboard
  categories. `rename` updates the entry and every parameter whose category is `<old>`; `delete` removes only the
  entry and moves its parameters to the root (category = ""), it does NOT delete the parameters (unlike the window).
  e.g. `category add "Motion"`  |  `category rename "Motion" "Movement"`  |  `category delete "Motion"`
- `attr add "<name>" <float|int|uint|bool|vector2|vector3|vector4> ["description"]` - add a custom attribute.
  e.g. `attr add "MySeed" float "random seed"`
- `attr rename "<old>" "<new>"` - rename a custom attribute. e.g. `attr rename "MySeed" "Seed"`
- `attr delete "<name>"` - delete a custom attribute. e.g. `attr delete "MySeed"`
- `attr order "<name>" <int>` - reorder a custom attribute. e.g. `attr order "Seed" 0`
- `addblock <ctx> <BlockType> [setting=value ...]` - append a new block to the context.
  e.g. `addblock Init PositionMesh sourceMesh=SkinnedMeshRenderer`
- `addctx <ContextType> <id> [setting=value ...]` - new context; select it as `#<id>` in later lines.
  e.g. `addctx VFXURPLitPlanarPrimitiveOutput lit1 uvMode=Flipbook blendMode=Opaque`
- `linkflow <fromCtx> <toCtx>` - flow link (e.g. Update -> new Output).
  e.g. `linkflow Update #lit1`
- `unlinkflow <fromCtx> <toCtx>` - remove that one flow link (`toCtx.UnlinkFrom(fromCtx)`); errors if the contexts are
  not flow-linked. `removectx` already unlinks everything, so this is for rewiring a graph in place.
- `removectx <ctx>` - delete a context: unlinks its flow and data links first, then `VFXModel.RemoveModel` and a UI
  sanitize (so group contents drop it). e.g. `removectx Output`
- `opsetting <OperatorType[#n]> name=value ...` - SETTINGS of an existing operator; a value may be `asset:<path>`.
  e.g. `opsetting Random[0] constant=false`
- `addop <OperatorType> <id> [setting=value ...]` - new operator, referred to by `<id>` later in this script
  (types: `Random seed=PerParticle constant=true`, `Subtract`, `Divide`, `Saturate`, `OneMinus`, `Multiply`, ...).
  e.g. `addop Subtract sub1`. An unnamed output slot appears as `(unnamed)` in the report.
- `removeop <OperatorType[#n]|#id>` - delete an operator (first or n-th of a type, or an `addop` id as `#id`) with
  `VFXModel.RemoveModel` (unlinks all its data links) plus a UI sanitize, so it also leaves graph groups.
  e.g. `removeop Subtract`  |  `removeop Saturate#2`  |  `removeop #sub1`
- `clipcopy <item> [<item> ...]` - copy to a static clipboard that survives `open` and separate `Apply` calls.
  Items: `O:<id>` for an operator made earlier in this script (`addop`/`addsubgraph op`/`addvariant op`/`clippaste` id),
  `O:<OperatorType>[#n]` for an existing operator (same selector as `setop`, also accepted as `Op:<OperatorType>[#n]`),
  `P:<exposed name>` for a parameter, `C:<ctx selector>` for a context with its ordered blocks and data, or
  `B:<ctx>/<block>` for a block (the same block selector as `set`, including `name#n`). `B:` items must be copied alone,
  from one source context. Context copies include block settings/values/enabled state, data settings, and copied flow/data
  links. Groups and stickies are not supported; Custom HLSL blocks and subgraph references are copied as-is.
- `clippaste [<dx> <dy>]` - paste contexts/operators/parameters into the CURRENT graph at that offset (default `40 40`),
  e.g. after `open`ing another graph. Pasted operators are registered as `paste1`, `paste2`, ... and pasted contexts as
  `#pastectx1`, `#pastectx2`, ... (in paste order) for later ops. Cross-graph parameters are reused by name+type or created
  with a unique name; data links leaving the copied selection are dropped across graphs.
- `clippaste into <ctx selector>` - append a blocks-only clipboard to that context. Every block is checked with the
  target's `AcceptChild` compatibility rules; an incompatible block is an error, not silently skipped.
  Example: `clipcopy "B:Init/Set Position" B:Init/Velocity#0` then `clippaste into Update`.
  Cross-graph operator/parameter example: `open Assets/VFX/A.vfx` / `clipcopy Op:Multiply#1 P:Speed` /
  `open Assets/VFX/B.vfx` / `clippaste` / `link2 O:paste1 Op:sub1.a`
- `tosubgraph <new .vfxoperator path> <item> [<item> ...]` - convert a selection of operators and parameter nodes
  (`O:<id|Type[#n]>` / `P:<param>`, the `clipcopy` item forms; anything else, blocks/contexts included, is an error)
  into a NEW subgraph operator asset and replace them with one `VFXSubgraphOperator` node (script id `sub1`, then
  `sub2`, ...). Incoming links from nodes outside the selection become exposed INPUT parameters (one per distinct
  external source, named after the source parameter's exposed name or else the fed slot, made unique); outgoing links
  to nodes outside become `isOutput` OUTPUT parameters (named after the first outside input slot they feed, else the
  source slot, else `out`, made unique). Interface names contain no spaces or parentheses. A selected parameter still
  used outside stays in the graph and feeds the matching wrapper input. The new asset is saved before the wrapper
  node is built, then the originals are removed. The report lists the asset path, how many nodes moved, and the
  input/output names (use them with `link2`). Follow with `save` and usually `refreshparents <new asset>`. Limits:
  needs at least one operator; custom HLSL, groups and block conversion are not supported; a failure after the asset
  was created restores the current graph in memory but leaves the new asset file on disk (delete it or reuse the path).
  e.g. `open Assets/VFX/Main.vfx` / `tosubgraph Assets/VFX/Noise.vfxoperator O:Multiply#1 O:Random#0 P:Seed` /
  `save` / `refreshparents Assets/VFX/Noise.vfxoperator`
- `addsubgraph op <asset path> <id>` / `addsubgraph block <ctxSelector> <asset path>` /
  `addsubgraph ctx <asset path> <id>` - add a node referencing an existing `.vfxoperator`, `.vfxblock`, or `.vfx`
  asset respectively. `op` registers `<id>` for `O:` / `Op:` and `ctx` for `#<id>`; self/cyclic references are errors.
  e.g. `addsubgraph op Assets/VFX/Density.vfxoperator density1`  |
  `addsubgraph block Init Assets/VFX/SpawnShape.vfxblock`  |  `addsubgraph ctx Assets/VFX/Explosion.vfx explosion1`
- `addvariant <ctx|op|block> "<libraryName>" <id|ctx> [setting=value ...]` - new node from a VFXLibrary descriptor,
  picked by the EXACT name the VFX Graph node search shows (quote names with spaces or `|`; disambiguates entries
  that share a type: `Log/Log2/Log10`, `Normalize/Safe Normalize`, `Output Particle|...`). When descriptors share a
  name, a trailing `Name#k` (1-based, in library order) picks the k-th: in this project `"And#1"` = Logic And,
  `"And#2"` = Bitwise And (same for `Or`). ctx/op: 2nd arg = name,
  3rd = id; block: 2nd = ctx, 3rd = name. e.g. `addvariant op "Subtract" sub1`
- `link2 <src> <dst>` - link an output to an input. src: `P:<param>` | `O:<id>[.slot]`; dst: `Op:<id>.<slot>` |
  `B:<ctx>/<block>/<slot>` | `C:<ctx>/<slot>` | `P:<output param>` (quote specs with spaces). Subgraph operator slot
  names are its exposed input/output parameter names.
  `P:<name>` as a DESTINATION is the subgraph interface: a parameter with `isOutput == true` (made by
  `subparam out`) has no output slot, so an internal producer is linked into its `inputSlots[0]`; a non-output
  parameter is an error there (link into an actual input instead).
  e.g. `link2 P:Wind B:Init/Velocity/velocity`. An operator `<id>` can also be an existing operator's type: `O:Multiply`, `Op:Multiply#1.b`.  |  `link2 O:density1.Result Op:mul1.a`  |
  `link2 O:mul1 P:Result` (feeds the subgraph's `out` interface parameter `Result`)
- `unlink <dst>` - remove the data link(s) on that input slot (`VFXSlot.UnlinkAll`); errors if nothing is linked.
  `unlink? ...` (same arguments) only logs `unlink? nothing linked ...` and goes on: use it in scripts that clean up
  links that may or may not exist. A spec with spaces is quoted WHOLE: `unlink? "B:Init/Dust Spawn/_Center"`
  (not `B:Init/"Dust Spawn"/_Center`).
  `unlink <src> <dst>` - remove only the link between that source (`P:`/`O:`, same syntax as `link2`) and that input
  (`VFXSlot.Unlink`); errors if they are not linked. Compound slots link per sub-slot
  (`arcSphere.sphere.center`), so pass the exact endpoint you linked. e.g. `unlink B:Init/Velocity/velocity`  |
  `unlink P:Wind B:Init/Velocity/velocity`
- `setin <dst> <value>` - set a value on an operator / block / context input slot (same dst syntax as `link2`).
  e.g. `setin Op:sub1.a 2.5`
- `space <ctx> "<block>" <slot> <None|Local|World>` - set a spaceable slot's space (e.g. a skinned mesh transform -> `World`).
- `dataspace <ctx> <Local|World>` - coordinate space of the whole particle system (the Space setting of its contexts). e.g. `dataspace Init World`
- `link "<param>" <ctx> "<block>" <slot>` - link an exposed parameter to a block input.
- `linkop "<param>" <OperatorType> <slot>` - link an exposed parameter to an operator input.
- `linkctx "<param>" <ctx> <slot>` - link an exposed parameter to a context input (e.g. a mesh output's mesh).
- `hlsl <ctx> "<block name>" file=<path> function=<name> [relink=byname|none]` - add or update a Custom HLSL block using
  a .hlsl file. Its inputs are the function's parameters with a `_` prefix (`_Radius`). On an UPDATE every input is
  unlinked first (the swapped slots kept their links by POSITION, so a changed signature left inputs linked to the old
  parameter at that position); `relink=byname` (default) then relinks each old link to the input of the same name,
  `relink=none` leaves every input unlinked. The log names each input's source (`_Gain<-P:Gain, _Extra`) and lists
  the old links that found no input (`dropped old links: _Amount<-P:Amount`). New params: give them unique names, and
  link every input explicitly (`link2 P:Gain "B:Update/My Block/_Gain"`).
  A file written to disk in the same session is imported first. The op FAILS (and rolls back) when the block reports a
  validation error (e.g. "The attribute `stripIndex` is not writable"): such a block would be skipped at compile time
  while the compile report says success. It WARNS when the file defines several attribute functions (see Lessons).
- `refreshparents <subgraph asset path>` - after saving the subgraph, find every root `.vfx` in `Assets/` whose
  recursive dependencies include it, then `PrepareGraph()` and force-reimport each one (logging every refreshed path).
  e.g. `refreshparents Assets/VFX/Density.vfxoperator`
- `save` / `compile` / `describe` - save; print a Runtime-mode compile report (check `systems=` > 0; it also lists every
  model validation error as `INVALID [...]`, the badges the graph window shows); print a Describe dump into the report.
  Subgraph nodes include their `m_Subgraph` asset path in the Describe dump. An input fed by a parameter shows
  `<- P:<name>` (the `link2` source syntax); one fed by an operator shows `<- O<n>.<slot>`.
- `gpucheck` - compile the graph and report the GPU shader errors of its compute kernels (each generated kernel is
  compiled as a temporary .compute asset, then deleted). Run it after `save` whenever the graph has Custom HLSL: shader
  errors ("invalid subscript", syntax) never reach the compile report. Render (output) shaders are not checked.
Values: `0.3` `12` `true` `(0,-4,0)` `(r,g,b,a)` `asset:Assets/x.png` `aabox(cx,cy,cz;sx,sy,sz)` `gradient:white-fade`
`gradient:0=r,g,b,a;0.1=r,g,b,a` (HDR allowed) `curve:0=1;0.7=0.5;1=0` (AnimationCurve keys time=value, smoothed).

## Recipes
`RECIPES.md` next to this file: tested techniques (per-particle hash randomness, start fully formed, individual
drift, galaxy clumps, emergent filaments, touch ripples, floor collision, twinkle, skinned points baked to a texture
for several bodies, restyle without touching behaviour, inward homing after Turbulence, a shader and a VFX sharing one
procedural edge, holding runtime values, a flipbook card on one particle with its own heat, a streak that follows a
moving object, a far effect kept a few pixels wide, the camera position in a Local-space system, budget). Read it
before building a new effect.

## Editing internals
- Copy a working graph as the starting point (`AssetDatabase.CopyAsset`), `LoadGraph` the copy, edit, `Save(graph)`,
  then `CompileReportToFile` to confirm systems > 0. Long edits: run them through `VfxGraphTool.RunLater` like the `...ToFile` calls.
- Toggle a block: `SetEnabled(block, bool)` (writes `block.activationSlot.value`; `VFXBlock.enabled` is read-only).
- Slot values: `Input(model, "name").value = ...`; links: `inputSlot.Link(outputSlot)`. `Input` lists the real slot
  names when a name is wrong.
- New exposed parameter: `AddExposedParameter<T>(graph, name, value)` (CreateInstance<VFXParameter> + Init(type)).
- Custom HLSL block: `CreateInstance<CustomHLSL>()`, `context.AddChild`, `sourceCode = code`, then
  `SelectHlslFunction(block, "Fn")` - it runs the FIRST function by default, so helpers defined above the main function
  get picked otherwise. Its input slots are the function's parameters prefixed with `_` (`_Radius`).
- Bounds: Initialize's `bounds` (AABox) is in system space; copying a graph made for a small object keeps tiny bounds.
- A Custom HLSL block added by script only gets attributes the system ALREADY stores: reading/writing a new one
  (seed via VFXRAND, particleId, a size/color that is a graph constant) fails in the GPU compile with
  "invalid subscript '<attr>'" while the compile report says success. Check `Logs/shadercompiler-*.log` for ok=0.
  For randomness, give the function an input fed by `addop Random <id> seed=PerParticle constant=true`: a hash of an
  attribute repeats on every particle when that attribute is the same on all of them (a constant lifetime).
- Sample Mesh / Position Mesh need the sampled mesh's FBX **Read/Write enabled**.

## Runtime checks (no internals needed)
`VisualEffect.GetParticleSystemNames/GetSpawnSystemNames` (+ `GetParticleSystemInfo(name).aliveCount`) on scene
components show what the imported asset really contains. `aliveCount` reads back from the GPU: 0 in Edit mode means nothing.
`GetSpawnSystemInfo(nameID)` reads a spawner's state on the CPU at once: loop state and index, this frame's spawn count,
time in the loop. Read it every frame of a Play-mode eval stepped at a fixed `Time.captureFramerate` to measure emission.
`VFXManager.GetBatchedEffectInfo(asset)` gives a graph's instancing batches; `ProfilerRecorder` on `ProfilerCategory.Render`
"Draw Calls Count" and "SetPass Calls Count" the draw cost. Measured: 24 instances of one graph stayed one batch, one draw
call each and one SetPass call in all, whether their exposed values were the same or each had a float or texture of its
own, set before or after they started.

## Lessons
- A `set` on a whole compound slot can report success and change nothing, with only an exception in the console:
  `set Init "Velocity" Direction=(1,0,0)` left `(0,1,0)`. Set its sub-slot instead (`Direction.direction=`,
  `_Position.position=`, `Force.vector=`, `Up.direction=`), and confirm the value with `describe`.
- `copy` onto an existing asset deletes it and creates a new one with a new GUID, which breaks every scene and prefab
  reference to it. `copy` once, then `open` for every later edit.
- A script that ends without `save` still leaves its edits in the graph held in memory, and the next script that
  `open`s and saves it writes them too. Probe a copy of the graph, or undo the probe before the next save.
- A later script selects a context only by its label or its system's title (`Init@<title>`, `"Output@<label>"`), and no
  op sets either: contexts made by `addctx` have neither once the script ends, and two outputs of one system are told
  apart only by label. Set them once through reflection on the tool's own load and save, from `script eval`:
  `var g = typeof(VfxGraphTool).GetMethod("LoadGraph", Any).Invoke(null, new object[] { path });` with
  `Any = Static | Instance | Public | NonPublic`, then on each of `g`'s `children` that has a `contextType`, the
  `label` property, and the `title` field of what its `GetData()` returns; then `VfxGraphTool.Save` the same way.
- A Shader Graph is drawn by its own output contexts, `addvariant ctx "Output Particle|Shader Graph|Quad"` (or `|Mesh`);
  an ordinary output given one errors with WrongOutputShaderGraph. Their shader sits in the output's shading trait
  (`m_Shading.shaderGraph`), which `setting` cannot reach: set it there, then `Invalidate(kSettingChanged)` and
  `ResyncSlots(true)`. Its exposed properties then become the output's
  inputs, named by reference (`_BaseColor`).
- A Shader Graph output passes its shader uv0.xy and a white vertex colour from a quad, and the mesh's own attributes
  from a mesh: nothing else per particle. Per-particle values go in through exposed properties: link an operator into the
  output's input, or into one component (`link2 O:age "C:Output@Spark/_Data.x"`).
- In URP a Shader Graph output's `sortingPriority` is hidden and taken from its material's queue offset. The outputs of
  one effect draw in the asset's Output Render Order: each output's `vfxSystemSortPriority` (on `IVFXSubRenderer`),
  lowest first, 0 for all by default. Set it by reflection.
- A Color input takes linear values, passed to the shader as they are; a material's colour is stored gamma
  (`Color.linear` converts it).
- An output's particle sort: `setting <out> sort=Off` spares the GPU sort; `sort=On sortMode=YoungestInFront` (with
  `revertSorting=true`, oldest in front) or `sortMode=DistanceToCamera`.
- VFX Graph exposes no Shader Graph keyword: the imported `ShaderGraphVfxAsset` lists properties only, so a keyword
  stays off. Bake it into the graph instead (`shader-graph` skill).
- The Flipbook Player never wraps `texIndex`: past the last cell the output samples outside the atlas, so a particle
  that lives longer than one loop goes black. Wrap it in a Custom HLSL block (`fmod`), as the flipbook recipe does.
- A particle's size defaults to 0.1: a quad given only Set Scale is a tenth of the size meant. Set Size as well.
- Gradient Mapped colour samples the gradient at the texture's alpha, which is linear, while its colour is decoded from
  sRGB: a gradient keyed by eye on the colour reads far too bright in the faint parts.
- Custom HLSL cannot use `scale` ("Variadic attribute"): read and write `scaleX`, `scaleY`, `scaleZ`.
- The package's `DefaultParticle.tga` is a debug texture with coloured axes, and `DefaultDot.tga` a hard-edged disc:
  neither makes a soft glow.
- A VisualEffect DROPS values set from code (`SetFloat`, `SetVector4`, ...) when it is disabled and enabled again: they
  silently revert to the graph defaults. Use the package's runtime component `VfxPropertyHold`
  (`hold.SetFloat("Gather", 0.7f)`; it re-applies every held value each LateUpdate) or re-set the values after enabling.
- A VisualEffect added at runtime and given its asset once enabled never spawns, even after `Reinit()` and `Play()`:
  add it to an inactive GameObject, set the asset, then activate it.
- A particle strip draws nothing when two or more of its particles are born at one point in one frame, as a Constant
  Spawn Rate above the frame rate does to a strip that follows its GameObject. A rate of 0.95 divided by
  `Delta Time (VFX)` did not cure it. Lay the strip out instead (RECIPES.md: a streak that follows a moving object).
- Writing `attributes.alpha` (or any attribute the system does not store yet) from an Update HLSL block needs it STORED:
  `addblock Init SetAttribute attribute=alpha` first. `age` is stored as soon as lifetime/age are used.
- No op removes a block: `disable` it. Disabled blocks keep their input links (Describe still shows them): they keep
  "unused" parameters alive (`paramprune disabled` removes those).
- Edit mode tells nothing about a running effect: `aliveCount` reads 0 and `Simulate()` + a manual render showed
  nothing. Judge the look in Play (and never compile or apply during Play: check
  `EditorApplication.isPlayingOrWillChangePlaymode` first, as the user may be in Play).
- `param texture2d` accepts a RenderTexture at runtime (`VisualEffect.SetTexture`).
- `paramprune` straight after `removectx` removed nothing, though the removed blocks' parameters were left linked to
  nothing: delete those with `paramdelete`, and confirm with `paramlist unused`.
- Quote a whole `asset:` value whose path has spaces: `"asset:Assets/VFX/My Texture.png"`.
- Particle strips: no block can set a particle's strip (Custom HLSL: "The attribute `stripIndex` is not writable"; a
  `Set Strip Index` block only gives a constant). Feed the Initialize context's own `stripIndex` INPUT per particle
  instead, e.g. `addvariant op "Get|_Spawn Index" si` + `addvariant op "Divide" div` + `link2 O:si Op:div.a` +
  `link2 P:PointsPerStrip Op:div.b` + `link2 O:div C:Init/stripIndex`. `particleIndexInStrip` then follows spawn order,
  and both `stripIndex` and `particleIndexInStrip` are readable in a strip system's Update (Custom HLSL).
- A `Single Burst` spawner loops (the context's `LoopDuration`): a second burst refills strips / adds particles. To play
  once, `setting Spawn loopDuration=Constant loopCount=Constant` and `setctx Spawn LoopDuration=<s> LoopCount=1`; each
  burst's `Delay` is its start (`"Single Burst#1"` picks the second). Re-init from C# when a data size changes.
- The Spawn context's `DelayBeforeLoop` (`setting ... delayBeforeLoop=Constant`) is waited out before EVERY loop. For a
  delay before the first only, feed it delay x (1 - min(LoopIndex, 1)) from `addop SpawnState <id>`. That operator's
  `SpawnTotalTime` counts from the current loop's start: over `LoopDuration` it reads a rate curve along the loop, fed
  into `Constant Spawn Rate`'s `Rate`. A burst's `Delay` also counts from its loop's start. The frame a loop changes
  state spawns nothing.
- Per-point data from C#: a float texture works everywhere (`param texture2d`, an RGBAFloat `Texture2D`, one texel per
  point, x = index in strip, y = strip) read in Custom HLSL with `VFXSampler2D P` and `P.t.Load(int3(x, y, 0))`; or
  (0.1.2+) `param graphicsbuffer` + `VisualEffect.SetGraphicsBuffer` and a `StructuredBuffer<T>` HLSL parameter.
- Every Custom HLSL block includes the WHOLE .hlsl file in its own context: a second function that touches an attribute
  that context does not store breaks the GPU compile of the other block ("invalid subscript"). One function per file.
- A system's title (`Update@Trail`) belongs to its particle data: remove or relink the Update/Output before the Init,
  or the later selectors no longer find the title.
- Compute shader compiler messages are filled lazily: `ShaderUtil.GetComputeShaderMessages` is empty until the kernel
  is queried (`FindKernel` / `IsSupported`). A reimport of an unchanged graph reuses cached kernels and logs nothing.
- Self-test checks: avoid wants that also match the success text ("shader error" is inside "no shader errors").
- A system compiles only if its `VFXDataParticle` owner list starts with the Init context and ends with an Output
  (`VFXDataParticle.CanBeCompiled`). Wrong order => silently skipped, no error anywhere.
- A disconnected Output gets its own empty particle data: particles simulate but nothing renders.
- Graph files reference meshes/textures by GUID inside slot values: a wrong mesh (e.g. triangle count from another
  model) silently kills spawning. Describe shows every slot value.
- The VFX editor keeps loaded graphs in memory: editing the .vfx on disk does nothing until the editor reloads it, and
  saving from the VFX window writes the in-memory version back. Always edit through the API, then Save.
- Editor log for this project: `Logs/Editor.log`; VFX import lines say "[static dependencies only]" when nothing compiled.
- Lit outputs need `useNormalMap=true` for their normal slot to exist: set it (via `setting`/`addctx`)
  before trying to set or link the normal slot.
- An `asset:` value is a project path (`asset:Assets/x.png`), loaded through the AssetDatabase - not a GUID or name.
- Use `describe` to learn the real slot names; a wrong name lists the valid ones in the error.
- `addvariant` library names carry markup such as `|Set|_Position`; a wrong name returns the closest matching names.
  Some are never found (`Orient: Fixed Axis`, a custom attribute's Get): add those by type, `addblock <ctx> Orient
  mode=FixedAxis`, `addop VFXAttributeParameter <id> attribute=<name>`, `addop AgeOverLifetime <id>`,
  `addop SampleCurve <id>` (its value by `setin Op:<id>.curve "curve:..."`). Library names with markup: `"One Minus
  (1-x)"`; Lerp's inputs are `x`, `y`, `s`. A Set Attribute with `Composition=Add` is titled `|Add|_Velocity`, one in an
  output with `Composition=Multiply` `|Multiply|_Size`.
- A Set Attribute block's value input is `_<Attribute>` (`set Init "_Lifetime" _Lifetime=4`), or `A` and `B` with
  `Random=Uniform` or `PerComponent`. Its name nicifies the attribute: a custom `SparkSeedX` makes
  `|Set|_Spark Seed X|Random Uniform`.
- `script eval` times out after 30 s unless `--timeout` raises it: give a long script a longer timeout, or use
  `ApplyToFile` and poll for its report.
- `script eval --result-only` prints the result as a JSON string, its line breaks escaped: decode it before reading.
