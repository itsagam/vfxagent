---
name: vfx-graph
description: Inspect, diagnose, fix and author Unity VFX Graph (.vfx) assets in this project through the VFX Graph package's own editor API (VfxGraphTool), driven from `unity command script eval`. Use for any VFX Graph work - "particles don't show", compile problems, building or editing graphs. Never hand-edit .vfx YAML.
---

# VFX Graph via vfxagent

Code run by `unity command script eval` cannot see VFX Graph's internal editor API (VFXGraph, VFXContext, VFXBlock,
VFXSlot, VFXParameter, compile, error reporter): anything that needs it belongs in the package (`VfxGraphOps.cs`,
`VfxGraphTool.cs`). Engine-internal types are hidden even there (VisualEffectResource, VisualEffectObject,
VFXCompilationMode, VisualEffectAssetDesc): reach them through reflection, as `LoadGraph` and `CompileReportToFile` do.

A project loads vfxagent from a clone of its repository (a git submodule, say), through
`"com.fenyce.vfxagent": "file:<clone>/Packages/com.fenyce.vfxagent"` in `Packages/manifest.json`, so the package can be
changed in place; installed as a git package instead, it is a read-only copy in `Library/PackageCache/`.

## How to work

1. **Read the graph first.** `describe` it: contexts and flow links, blocks with their settings, real slot names, values
   and links, exposed parameters, operators, validation errors. A wrong name in a script lists the valid ones, but
   reading first saves the round trip.
2. **Start from something that works.** `copy` a template or a working effect, once; later scripts `open` the copy.
   Before building a new effect, read [RECIPES.md](RECIPES.md).
3. **Make the whole change one script** (op reference below) and end it with `save`. A failing line stops the script
   and rolls the graph back to its last checkpoint (after `copy`, `open`, `newsubgraph` or `save`), so a fixed script
   can be run again as it is; edits made after the last `save` are discarded when the script ends, and the report says
   so. A `save` earlier in the script has already written its edits to disk.
4. **Check it compiled.** `compile` lists the compiled systems: `success=True` with 0 systems means every system was
   skipped ([When something is wrong](#when-something-is-wrong)). After any Custom HLSL, `save` then `gpucheck`: GPU
   shader errors never reach the compile report (they are also in `Logs/shadercompiler-*.log`).
5. **Judge it running, in Play mode.** Edit mode tells nothing about a running effect (`Simulate()` plus a manual
   render show nothing). Scripts are refused during Play.
6. **Expose every tuning value** as a parameter (`param` + `link`), so it is tuned in the VisualEffect inspector
   without editing the graph.

## Calling it

From `unity command script eval --file <file>.cs --project-path <repository root>`. The eval times out after 30 s
unless `--timeout <seconds>` raises it; with `--result-only` its result is a JSON string, line breaks escaped: decode it.
- `vfxops.py` in this folder applies scripts, describes and checks a graph, from Python or the shell (header).
- `VfxGraphOps.Apply(script)` runs a script at once and returns its per-line report.
  `VfxGraphOps.ApplyToFile(@"<script>", "<report path>")` runs it on a later editor tick instead, for work past the
  eval's timeout, and writes the report to a file: poll until it exists. Keep script and report file names distinct.
- `VfxGraphTool.Describe(path, compile:false)` - the readable dump `describe` prints. Fast.
- `VfxGraphTool.DescribeToFile(path, outFile)` / `CompileReportToFile(path, outFile)` / `ForceReimportToFile(path, outFile)`
  run on a later editor tick and write a report file. `CompileReportToFile` compiles like the importer (Runtime mode)
  and lists the compiled systems. Use forward-slash paths (`cygpath -m`). Every job survives a domain reload and always
  writes its file (`FAILED: ...` on an exception). A report still missing after a few seconds:
  `VfxGraphTool.RunPendingJobs()` runs the pending jobs at once and says how many it ran (`no pending jobs`: they
  already ran, so check the path).

## Op reference

One op per line, `#` comments, names with spaces quoted.

**Selecting.** Contexts: `Spawn` / `Init` / `Update` / `Output` / `Event`, or `Output:<TypeName>` (e.g. `Output:VFXURPLitMeshOutput`);
`<Kind>@<name>` picks one by its label, its system's title or an event's name (e.g. `Spawn@spawn Circle U`, `"Output@Glow out"`,
`Event@OnPlay`: `linkflow Event@OnPlay #spawner` starts a new spawner from that event); `#<id>`
picks a context made earlier in the same script by `addctx`, `addvariant ctx`, `addsubgraph ctx` or `clippaste`;
`<Kind>@<name>[n]` picks the n-th (0-based) context it names, such as a system's second output, and `<Kind>[n]` the
n-th context of that kind, titled or not. Contexts
made by a script have no label or title once it ends, and two outputs of one system differ only by label: give them
one with `label` and `title` so later scripts can select them. Blocks: the block's name (substring ok); `"name#n"` = the
n-th block with that name (0-based).

**Graphs**
- `copy <src.vfx> <dst.vfx>` - copy and make dst the target, making its folder if it is missing. Copying over an
  existing graph replaces its contents and keeps its GUID, so scenes and prefabs that use it keep working; unless the
  script saves after the copy, the original file comes back.
- `open <path.vfx>` - target an existing graph.
- `newsubgraph <operator|block> <path>` - create and save an empty `.vfxoperator` / `.vfxblock` and make it the
  current target, making its folder if it is missing. The extension must match and the file must not exist; a block
  also gets its required `VFXBlockSubgraphContext`. e.g. `newsubgraph block Assets/VFX/SpawnShape.vfxblock`
- `save` / `compile` / `describe` - save; print a Runtime-mode compile report (systems compiled, and every model
  validation error as `INVALID [...]`, the badges the graph window shows); print a Describe dump into the report.
  Subgraph nodes include their `m_Subgraph` asset path. An input fed by a parameter shows `<- P:<name>` (the `link2`
  source syntax); one fed by an operator shows `<- O<n>.<slot>`. Each system shows its title and `space=Local|World`.
  A spaceable input in World space shows `[World]`, and an output shows its `cullMode` even when its Shader Graph
  hides it.
- `gpucheck` - compile the graph's compute kernels and render shaders for the editor's graphics API, Metal and Vulkan,
  and report their GPU shader errors and warnings, each with the APIs and shaders it came from.

**Contexts and blocks**
- `addctx <ContextType> <id> [setting=value ...]` - new context; select it as `#<id>` in later lines.
  e.g. `addctx VFXURPLitPlanarPrimitiveOutput lit1 uvMode=Flipbook blendMode=Opaque`
- `addblock <ctx> <BlockType> [setting=value ...] [as=<id>]` - append a new block to the context; later lines select
  it as `#<id>`.
  e.g. `addblock Init PositionMesh sourceMesh=SkinnedMeshRenderer`  |  `addblock Output Orient mode=FixedAxis`
- `addvariant <ctx|op|block> "<libraryName>" <id|ctx> [setting=value ...]` - new node from a VFXLibrary descriptor,
  picked by the EXACT name the VFX Graph node search shows (quote names with spaces or `|`; it tells apart entries that
  share a type: `Log/Log2/Log10`, `Normalize/Safe Normalize`, `Output Particle|...`). When descriptors share a name, a
  trailing `Name#k` (1-based, in library order) picks the k-th: `"And#1"` = Logic And, `"And#2"` = Bitwise And (same for
  `Or`). ctx/op: 2nd arg = name, 3rd = id; block: 2nd = ctx, 3rd = name. e.g. `addvariant op "Subtract" sub1`.
  Names carry the search's markup: `"One Minus (1-x)"`, `"Get|_Spawn Index"`, `"Output Particle|Shader Graph|Quad"`. A
  wrong name returns the closest ones. Some nodes are never found by name (Orient's modes, a custom attribute's Get):
  add those by type, `addblock <ctx> Orient mode=FixedAxis`, `addop VFXAttributeParameter <id> attribute=<name>`,
  `addop AgeOverLifetime <id>`, `addop SampleCurve <id>`.
- `label <ctx> "<text>"` - a context's label. `title <ctx> "<text>"` - the title of the particle system the context
  belongs to (a spawner has a label only). A title belongs to the system's particle data: remove or relink a system's
  Update and Output before its Init, or later selectors no longer find the title.
- `alias <id> <ctx>` - one more id for a context: later lines select it as `#<id>` too, so ids made from it (`as=`)
  stay apart when several parts of a script build into one context.
- `linkflow <fromCtx> <toCtx>` - flow link (e.g. Update -> new Output). e.g. `linkflow Update #lit1`
- `unlinkflow <fromCtx> <toCtx>` - remove that one flow link; errors if the contexts are not flow-linked. `removectx`
  already unlinks everything, so this is for rewiring a graph in place.
- `removectx <ctx>` - delete a context, its flow and data links (its blocks' too) first, then a UI sanitize (so group
  contents drop it). e.g. `removectx Output`
- `removeblock <ctx> "<block>"` - delete a block and its links. `enable` / `disable <ctx> "<block>"` - toggle one; a
  disabled block keeps its input links.
- `dataspace <ctx> <Local|World>` - coordinate space of the whole particle system (the Space setting of its contexts).
  e.g. `dataspace Init World`
- `tocomposed <ctx> asset:<path.shadergraph>` - remake an output on Shader Graph's old VFXTarget as a composed one on
  that Shader Graph, keeping its blocks, settings, flow, and each input value and link whose name and type the new one
  has. Unity 6.6
  draws no mesh output on the old VFXTarget: the compile report marks it INVALID (DeprecatedOldShaderGraph).

**Values and settings**
- `set <ctx> "<block>" <slot>=<value> ...` - block input values. Slot names, here and in `setctx` and `setop`, may be
  dotted sub-slot paths:
  `arcSphere.sphere.center` (unnamed top slot: `.center`). A position, vector or direction slot takes its value whole
  (`Force=(0,-4,0)`, `Up=(0,1,0)`); a value a slot does not take stops the script, naming its sub-slots.
- `setctx <ctx> <slot>=<value> ...` - context input values (e.g. `bounds=aabox(0,6,0;50,24,50)`).
- `setop <OperatorType>[#n] <slot>=<value> ...` - input values of the first, or n-th, operator of that type.
- `setin <dst> <value>` - a value on an operator / block / context input slot (same dst syntax as `link2`).
  e.g. `setin Op:sub1.a 2.5`
- `setting <ctx> ["<block>"] <name>=<value> ...` - model SETTINGS (not slots); enums by name, e.g. `blendMode=Additive`.
  On outputs it also sets a Shader Graph output's shader, the draw order and particle sorting ([Outputs](#outputs)).
  It also reaches a composed output's trait settings, such as a strip's `tilingMode`.
- `opsetting <OperatorType[#n]> name=value ...` - SETTINGS of an existing operator; a value may be `asset:<path>`, and a
  type setting takes a type's name (`m_Type=ShotState` on a Sample Graphics Buffer, for a `[VFXType]` struct).
  e.g. `opsetting Random[0] constant=false`. It selects by type alone: an operator the script makes takes its settings
  in its `addop` line (`addop Switch sw m_Type=Vector4 m_EntryCount=4`).
- `space <ctx> "<block>" <slot> <None|Local|World>` - a spaceable slot's space (e.g. a skinned mesh transform -> `World`).
- `slotspace <ctx> <None|Local|World>` - the space of every spaceable input of the context's blocks at once.
- A Set Attribute block's value input is `_<Attribute>` (`set Init "_Lifetime" _Lifetime=4`), or `A` and `B` with
  `Random=Uniform` or `PerComponent`.
- A Set Attribute block's name nicifies the attribute and shows its composition and randomness:
  `|Set|_Spark Seed X|Random Uniform` for a custom `SparkSeedX`; `|Add|_Velocity` with `Composition=Add`;
  `|Multiply|_Size` in an output with `Composition=Multiply`; `|Add|_Angle.XYZ` and `|Add|_Angle.Z` with `channels=`;
  `|Set|_Position|From Source` with `Source=Source`.
- A block name selects by its start, so `|Add|_Angle` picks whichever `|Add|_Angle...` block comes first: give the
  whole name.
- Position takes no `channels=`: link a value into one axis by its sub-slot, `B:<ctx>/|Set|_Position/_Position.position.x`.
- An operator's output slot is its nicified name: `addop VFXAttributeParameter rot attribute=PsRotation` gives
  `"O:rot.Ps Rotation.z"` (quoted, for the space) and `position` gives `O:pos.Position.x`.
- `Random`'s inputs are `Min` and `Max`.
- The library has no vector `Multiply`: a vector linked into its float input keeps only x, with no error, so scale a
  vector one component at a time.
- `Modulo` stays a float operator whatever is linked into it, and works out frac(a / b) b, which on the GPU can fall just
  under a whole number: (5 + 1) mod 6 gave 5. For whole numbers, use a - floor((a + 0.5) / b) b.

Values: `0.3` `12` `true` `(0,-4,0)` `(r,g,b,a)` `aabox(cx,cy,cz;sx,sy,sz)` `gradient:white-fade`
`gradient:0=r,g,b,a;0.1=r,g,b,a` (HDR allowed) `curve:0=1;0.7=0.5;1=0` (AnimationCurve keys time=value, smoothed).
`time=value/in/out` keeps those tangents; `/inWeight/outWeight` weights them.
`asset:Assets/x.png` loads a project path through the AssetDatabase (not a GUID or name); quote it whole when the path
has spaces (`"asset:Assets/VFX/My Texture.png"`). `builtin:Quad` is one of Unity's built-in meshes (Quad, Cube, Sphere,
Capsule, Cylinder, Plane), which have no asset path.

**Parameters, attributes and operators**
- `param <float|int|bool|vector3|vector4|color|mesh|texture2d|gradient|curve|skinnedmesh|transform|graphicsbuffer> "<name>" [value]` -
  create or update an exposed parameter. `vector4` / `color` values: `(r,g,b,a)` or `(r,g,b)` (a = 1), HDR > 1 allowed;
  the same syntax works in `paramset "<name>" value=(0.4,0.42,0.5)` and `set`/`setin` on Color / Vector4 slots. Set a
  Color from C# with `VisualEffect.SetVector4`. A `texture2d` parameter takes a RenderTexture at runtime.
- `paramset "<name>" key=value ...` - an exposed parameter's properties. Keys: `exposed=true|false`,
  `tooltip="text"`, `category="Cat"` (empty `""` = root), `order=<int>`, `value=<v>` (same parsing as `param`),
  `range=<min>;<max>` (float/int/uint only), `enum=A;B;C` (int/uint only), `filter=Default` (clear the filter).
  e.g. `paramset "Speed" range=0;100 tooltip="speed" category="Motion" order=1`
- `paramrename "<old>" "<new>"` - errors if `<new>` already exists. `paramdelete "<name>"` - unlinks and removes it.
- `paramlist [unused]` - log every input parameter and what it feeds (`B:<ctx>/<block>/<slot>`, `(DISABLED)` marked);
  `unused` = only those linked to nothing (leftovers of a copied graph, which also block `paramrename`).
- `paramprune [disabled]` - delete the input parameters linked to nothing; `disabled` also deletes those whose every
  link goes into a disabled block. A parameter feeding an operator is always kept. In a subgraph an unlinked interface
  input is part of its interface: do not prune there.
- `category add "<name>"` / `category rename "<old>" "<new>"` / `category delete "<name>"` - blackboard categories.
  `rename` updates the entry and every parameter in it; `delete` removes only the entry and moves its parameters to
  the root (unlike the window, it deletes no parameter).
- `attr add "<name>" <float|int|uint|bool|vector2|vector3|vector4> ["description"]` / `attr rename "<old>" "<new>"` /
  `attr delete "<name>"` / `attr order "<name>" <int>` - custom attributes.
- `addop <OperatorType> <id> [setting=value ...]` - new operator, referred to by `<id>` later in the script
  (`Subtract`, `Divide`, `Saturate`, `OneMinus`, `Multiply`, ...). An unnamed output slot appears as `(unnamed)` in the report; link one of its components as `O:<id>..x`.
- `removeop <OperatorType[#n]|#id>` - delete an operator and its data links. e.g. `removeop Subtract`  |
  `removeop Saturate#2`  |  `removeop #sub1`

**Links** - quote a spec with spaces WHOLE: `"B:Init/Dust Spawn/_Center"`, not `B:Init/"Dust Spawn"/_Center`.
- `link2 <src> <dst>` - link an output to an input. src: `P:<param>` | `O:<id>[.slot]` | `B:<ctx>/<block>/<slot>` (a
  block's output, such as a Trigger Event's `evt`); dst: `Op:<id>.<slot>` |
  `B:<ctx>/<block>/<slot>` | `C:<ctx>/<slot>` | `P:<output param>`. An `<id>` may also be an existing operator's type: `O:Multiply`, `Op:Multiply#1.b`. Subgraph operator slot names are its exposed input and
  output parameter names. Link into one component of a vector input with its sub-slot: `link2 O:age "C:Output@Spark/_Data.x"`.
  `P:<name>` as a destination must be a subgraph output parameter (`subparam out`). A block's activation input is
  `_vfx_enabled`: a per-particle bool linked there runs the block for those particles only (`describe` shows it when
  linked).
  e.g. `link2 P:Wind B:Init/Velocity/velocity`  |  `link2 O:density1.Result Op:mul1.a`  |  `link2 O:mul1 P:Result`
- `link "<param>" <ctx> "<block>" <slot>` / `linkop "<param>" <OperatorType> <slot>` / `linkctx "<param>" <ctx> <slot>` -
  link an exposed parameter to a block, operator or context input (e.g. a mesh output's mesh).
- `unlink <dst>` - remove the data links on that input (`VFXSlot.UnlinkAll`); errors if nothing is linked. `unlink <src>
  <dst>` removes only the link from that source; compound slots link per sub-slot (`arcSphere.sphere.center`), so pass
  the exact endpoint you linked. `unlink? ...` (same arguments) only logs `nothing linked` and goes on: use it to clean
  up links that may or may not exist.
- `repoint P:<param> <src>` - move every link leaving a parameter to `<src>`, such as an attribute's Get.

**Custom HLSL** ([Custom HLSL](#custom-hlsl) says how to write it)
- `hlsl <ctx> "<block name>" file=<path> function=<name> [relink=byname|none]` - add or update a Custom HLSL block using
  a .hlsl file. Its inputs are the function's parameters with a `_` prefix (`_Radius`). On an UPDATE every input is
  unlinked first; `relink=byname` (default) then relinks each old link to the input of the same name,
  `relink=none` leaves every input unlinked. The log names each input's source (`_Gain<-P:Gain, _Extra`) and lists
  the old links that found no input (`dropped old links: _Amount<-P:Amount`). Link every new input explicitly
  (`link2 P:Gain "B:Update/My Block/_Gain"`). `at=<index>` puts a new block at that place in its context: `at=0`
  first. A file written to disk in the same session is imported first. The op
  FAILS (and rolls back) when the block reports a validation error (e.g. "The attribute `stripIndex` is not writable"),
  since such a block is skipped at compile time while the compile report says success. It WARNS when the file defines
  several attribute functions.

**Copying between graphs and subgraphs**
- `clipcopy <item> [<item> ...]` - copy to a static clipboard that survives `open` and separate `Apply` calls.
  Items: `O:<id>` for an operator made earlier in this script (`addop`/`addsubgraph op`/`addvariant op`/`clippaste` id),
  `O:<OperatorType>[#n]` for an existing operator (also accepted as `Op:<OperatorType>[#n]`), `P:<exposed name>` for a
  parameter, `C:<ctx selector>` for a context with its ordered blocks and data, or `B:<ctx>/<block>` for a block (the
  same block selector as `set`, including `name#n`). `B:` items must be copied alone, from one source context. Context
  copies include block settings/values/enabled state, data settings, and copied flow/data links. Groups and stickies
  are not supported; Custom HLSL blocks and subgraph references are copied as they are.
- `clippaste [<dx> <dy>]` - paste contexts/operators/parameters into the CURRENT graph at that offset (default `40 40`),
  e.g. after `open`ing another graph. Pasted operators are registered as `paste1`, `paste2`, ... and pasted contexts as
  `#pastectx1`, `#pastectx2`, ... (in paste order). Cross-graph parameters are reused by name+type or created with a
  unique name; data links leaving the copied selection are dropped across graphs.
- `clippaste into <ctx selector>` - append a blocks-only clipboard to that context, each block checked with the target's
  `AcceptChild` rules (an incompatible block is an error, not skipped). e.g. `clipcopy "B:Init/Set Position"
  B:Init/Velocity#0` then `clippaste into Update`. Across graphs: `open Assets/VFX/A.vfx` / `clipcopy Op:Multiply#1
  P:Speed` / `open Assets/VFX/B.vfx` / `clippaste` / `link2 O:paste1 Op:sub1.a`
- `subparam <in|out> <float|int|bool|vector3|mesh|texture2d|gradient|curve|skinnedmesh|transform> "<name>" [default]` -
  an interface parameter in the current subgraph: `in` is exposed, `out` has `isOutput=true` and no output slot (link
  the internal producer into it with `link2 <src> P:<name>`). e.g. `subparam in float "Density" 0.5`
- `tosubgraph <new .vfxoperator path> <item> [<item> ...]` - move a selection of operators and parameter nodes
  (`O:<id|Type[#n]>` / `P:<param>`; anything else is an error) into a NEW subgraph operator asset and replace them with
  one `VFXSubgraphOperator` node (script id `sub1`, then `sub2`, ...). Incoming links from outside become exposed INPUT
  parameters (one per distinct source, named after the source parameter's exposed name or else the fed slot, made
  unique); outgoing links become `isOutput` OUTPUT parameters (named after the first outside input they feed, else the
  source slot, else `out`, made unique), with no spaces or parentheses. A selected parameter still used outside stays
  and feeds the matching wrapper input. The report lists the asset path, how many nodes moved, and the input/output
  names (use them with `link2`). Follow with `save` and usually `refreshparents <new asset>`. Needs at least one
  operator; custom HLSL, groups and blocks are not supported; a failure after the asset was created restores the
  current graph but leaves the new asset file on disk.
- `addsubgraph op <asset path> <id>` / `addsubgraph block <ctxSelector> <asset path>` / `addsubgraph ctx <asset path> <id>` -
  a node referencing an existing `.vfxoperator`, `.vfxblock` or `.vfx` asset; `op` registers `<id>` for `O:` / `Op:`
  and `ctx` for `#<id>`; self or cyclic references are errors.
- `refreshparents <subgraph asset path>` - after saving the subgraph, `PrepareGraph()` and force-reimport every root
  `.vfx` in `Assets/` that depends on it, logging each.

## Building an effect

### Spawning
- **A Spawn context loops** over its `LoopDuration`: a `Single Burst` fires again each loop, refilling strips or adding
  particles. To play once: `setting Spawn loopDuration=Constant loopCount=Constant` and
  `setctx Spawn LoopDuration=<s> LoopCount=1`.
- **Its times count from the current loop's start,** which is 0 on the spawner's first frame and restarts at 0 when
  `DelayBeforeLoop` or a loop ends, losing the rest of that frame: a looping spawner falls behind every loop, and a burst
  after a delay comes a frame late (measured).
- `DelayBeforeLoop` (`setting ... delayBeforeLoop=Constant`) is waited out before every loop; a burst's `Delay` and the
  `SpawnState` operator's `SpawnTotalTime` count from its loop's start.
- For a delay before the first loop only, or loops that keep time, use one endless loop (`setting Spawn
  loopDuration=Infinite`): a `Periodic Burst` (`addblock <ctx> VFXSpawnerBurst repeat=Periodic`) fires every `Delay` from
  its start without drifting.
- A rate that follows a curve along a loop: `SampleCurve` at `SpawnTotalTime / LoopDuration` (in an endless loop,
  `Fractional` of `SpawnTotalTime` / the loop's length), into `Constant Spawn Rate`'s `Rate`.
- **An element can start later than the burst that made it:** give it a negative `age` in Initialize; an output that
  fades it in by age keeps it unseen until its age passes 0 (a row of rings firing one after another from one burst).
- **Re-init from C# when a data size changes** (a burst count that depends on runtime data).
- **A burst's count can be random**: `addblock <spawn> VFXSpawnerBurst spawnMode=Random`, then `Count=(least,most)`. The
  spawn count keeps its fraction from one burst to the next, so it averages (least + most) / 2.
- **Total Time counts a prewarm:** a graph prewarmed P seconds reads P on its first frame, so time anything from the
  effect's start as Total Time − P.

### Systems started by other systems
- **One system's particles start another's through a GPU event**: a `TriggerEvent` block in the starting system
  (`addblock <ctx> TriggerEvent mode=Always|OverTime|OverDistance|OnDie|OnCollide`, named `Trigger Event|On Die` and so
  on), `addvariant ctx "GPU Event" <id>`, `link2 "B:<ctx>/Trigger Event|On Die/evt" "C:#<id>/evt"`, then `linkflow #<id>`
  to the started system's Initialize, which has no Spawn context.
- In Initialize, `Always` fires once per particle, at its birth; `OnDie` goes in Update.
- `OverTime` and `OverDistance` go in Update too and fire at most one event a frame unless `clampToOne=false`;
  `OverDistance` counts the particle's move that frame when placed after every block that moves it.
- A started particle has no index among those its event starts (`spawnIndex` counts all those started that frame).
- The block's `count` is per particle: a per-particle `Random` fed into it gives a random count (a float into it is
  truncated).
- **A GPU event's particles in a strip system join their source particle's strip** (its index), so `stripCapacity`
  must cover the source's capacity. In their Initialize, `particleCountInStrip` counts every strip's new particles, not
  only their own strip's.
- **The started particle reads the one that started it**: `Source=Source` on a Set Attribute
  (`addblock <init> SetAttribute attribute=position Source=Source`), or `addop VFXAttributeParameter <id>
  attribute=<name> location=Source`. A custom attribute travels the same way, set in the starting system first. An
  output can't: one that reads a Source attribute fails its GPU compile with "undeclared identifier 'sourceAttributes'".
- **A system with no output still simulates**: one there only to start others needs none.

### Particles and attributes
- **Size defaults to 0.1**: a quad given only Set Scale is a tenth of the size meant. Set Size as well.
- **Initialize's `bounds`** (AABox) are in system space; a graph copied from a small object keeps its tiny bounds.
- **In a World system, an operator's spaceable input is taken as Local and turned into World for you:** a World To Local
  matrix linked into Transform (Vector) cancels itself out, and Change Space with its input left Local warns that both
  its spaces are the same and changes nothing. To bring a World vector into the effect's own space, link World To Local
  into a Custom HLSL `float4x4` input, which takes its value as it is.
- **An attribute is readable or writable in a later context only if the system stores it**: set it in Initialize first
  (`addblock Init SetAttribute attribute=alpha`). `age` is stored as soon as lifetime or age is used.
- **A particle no block gives a lifetime never dies:** it stays until the effect stops.
- **Per-particle randomness**: a `Random` operator with `seed=PerParticle constant=true` fed into the input that needs it,
  Custom HLSL included. A hash of an attribute repeats on every particle when that attribute is the same on all of them
  (a constant lifetime). Two such operators give the same value unless their `seed` inputs differ.
- **A particle is drawn by its axes × its angles × size × scale**: `axisX`, `axisY` and `axisZ` are not normalised, but
  Shader Graph outputs invert that matrix as if they were orthonormal (normals, object space), so a stretch goes in
  `scale`.
- **Sample Mesh / Position Mesh** need the sampled mesh's FBX **Read/Write enabled**.
- **Per-point data from C#**: a float texture works everywhere (`param texture2d`, an RGBAFloat `Texture2D`, one texel per
  point, x = index in strip, y = strip) read in Custom HLSL with `VFXSampler2D P` and `P.t.Load(int3(x, y, 0))`; or
  `param graphicsbuffer` + `VisualEffect.SetGraphicsBuffer` and a `StructuredBuffer<T>` HLSL parameter.

### Custom HLSL
- **Only attributes the system stores**: reading or writing one it does not store (a seed via VFXRAND, particleId, a size
  or colour that is a graph constant) fails in the GPU compile with "invalid subscript '<attr>'". Store it first
  ([Particles and attributes](#particles-and-attributes)).
- **Only the attributes the block's own function touches**: VFX Graph reads them from that function's body alone, so a
  helper function that writes `attributes.position` leaves it out of the context's attributes, and the GPU compile fails
  with "invalid subscript". Have a helper return values (`out` parameters) for the block function to write.
- **An output's Custom HLSL cannot test a uint custom attribute:** it read `Element`, which Initialize wrote, as neither
  of its values, so the test failed for every particle. Carry what an output needs in a float attribute.
- **Name no local variable after an HLSL keyword or intrinsic** (`out`, `length`, `round`): the GPU compile fails.
- **One function per .hlsl file**, unless every system using it stores every attribute its functions touch: each block
  includes the WHOLE file in its own context, so a second function that touches an attribute that context does not
  store breaks the other block's GPU compile ("invalid subscript").
- **One context reads a GraphicsBuffer one way:** a Sample Graphics Buffer and a Custom HLSL `StructuredBuffer<T>`
  reading the same buffer in one context fail the import with "Diverging type usage for GraphicsBuffer".
- **Custom HLSL takes a variadic attribute by its components:** `angleX`/`angleY`/`angleZ`, never `angle`; the same for
  `scale`.
- **A Shader Graph output's Custom HLSL cannot read a StructuredBuffer of a [VFXType] struct:** its shader fails with
  "unrecognized identifier", which gpucheck does not report. Give the output what it needs in attributes set in Update.
- **Return once, at a function's end:** after an early return, the compile for Metal and Vulkan warns of a potentially
  uninitialized variable named after the function. Set a local in each branch and return it.
- **An output's Custom HLSL can read the camera that draws it:** its position from `VFXGetViewWorldPosition()`, and
  whether it is a perspective one from `IsPerspectiveProjection()`.

### Outputs
- **A quad output with no Orient block lies in its system's XY plane,** edge-on to a camera that looks along Y: add
  `addblock <out> Orient mode=FaceCameraPlane`.
- **A Shader Graph is drawn by its own outputs**, `addvariant ctx "Output Particle|Shader Graph|Quad"` (or `|Mesh`); an
  ordinary output given one errors with WrongOutputShaderGraph. Give it its shader with
  `setting <out> shaderGraph=asset:<path.shadergraph>` (the Shader Graph needs VFX Graph support on): its exposed
  properties become the output's inputs, named by reference (`_BaseColor`).
- **Such an output passes its shader only uv0.xy and a white vertex colour from a quad**, and the mesh's own attributes
  from a mesh. Anything else per particle goes in through those inputs: link an operator into the input, or into one
  component of it.
- **A Shader Graph keyword becomes an input of the output** (a bool, or an enum, named by its display name) only when it
  is exposed and in a Blackboard category; a graph of an older format has none until its Blackboard opens. A constant
  input builds only that variant.
- **A Color input takes linear values** and passes them to the shader as they are; a material colour is stored gamma
  (`Color.linear` converts it).
- **An output oriented along velocity still turns each quad by its `angleZ`:** a random angle given in Initialize spins
  a streak or flame off its way, so a spray of them reads as a starburst. Give such elements angle 0.
- **An output's depth test** is `setting <out> zTestMode=<Default|Less|Greater|LEqual|GEqual|Equal|NotEqual|Always>`;
  `Always` draws a brief flash that sits on a surface whole, where lifting it clear would leave it floating.
- **Soft particles** (`useSoftParticle=true`) fade each element out as it nears a surface, over the output's
  `softParticleFadeDistance`, which an operator can give per particle: a share of its `size` fades big and small
  elements over their own scale. A camera with no depth texture draws them unfaded.
- **Draw order between the outputs of one effect** is the asset's Output Render Order: each output's
  `vfxSystemSortPriority`, lowest first, 0 for all by default (`setting <out> vfxSystemSortPriority=<n>`). In URP a
  Shader Graph output's own `sortingPriority` is hidden and taken from its material's queue offset.
- **Particle sorting within an output**: `setting <out> sort=Off` spares the GPU sort when order does not matter;
  `sort=On sortMode=DistanceToCamera`, or `sortMode=YoungestInFront` (with `revertSorting=true`, oldest in front).
- **Lit outputs** need `useNormalMap=true` (via `setting` or `addctx`) before their normal slot exists.
- **The Flipbook Player never wraps `texIndex`**: past the last cell the output samples outside the atlas, so a particle
  that lives longer than one loop goes black. Wrap it in a Custom HLSL block (`fmod`), as the flipbook recipe does.
- **Gradient Mapped colour** samples the gradient at the texture's alpha, which is linear, while its colour is decoded
  from sRGB: a gradient keyed by eye on the colour reads far too bright in the faint parts.
- **The package's `DefaultParticle.tga` is a debug texture** with coloured axes, and `DefaultDot.tga` a hard-edged disc:
  neither makes a soft glow.

### Strips
- **A particle's strip comes from Initialize's own `stripIndex` INPUT**, fed per particle: no block sets it (a
  `Set Strip Index` block only gives a constant, and Custom HLSL cannot write it). e.g. `addvariant op "Get|_Spawn Index" si`
  + `addvariant op "Divide" div` + `link2 O:si Op:div.a` + `link2 P:PointsPerStrip Op:div.b` + `link2 O:div C:Init/stripIndex`.
  `particleIndexInStrip` then follows spawn order, and both are readable in the strip system's Update (Custom HLSL).
  Feed it through an operator: linked straight from Get Spawn Index, it is never loaded, and the GPU compile fails with
  "undeclared identifier 'stripIndex'". A particle killed in Initialize still takes its place in its strip; one whose
  strip index is past `stripCapacity` is skipped before it takes one.
- **A strip whose particles are spawned every frame but live only on some** (killed in Initialize) draws a stray piece
  from its last particle back to its first: the killed ones still take places. Give those a strip index past
  `stripCapacity` instead, from operators (a `Sample Graphics Buffer` of the feed, `And#2`, `Compare`, `Branch`), with
  no Custom HLSL in that Initialize reading the same buffer.
- **A strip's width is its particles' `size` as Update leaves it:** an output block that changes `size` does not widen
  it. Two strips of one path at two widths are two systems.
- **A strip draws nothing when two or more of its particles are born at one point in one frame**, as a Constant Spawn
  Rate above the frame rate does to a strip that follows its GameObject (a rate of 0.95 / `Delta Time (VFX)` did not
  cure it). Lay the strip out instead (RECIPES.md: a streak that follows a moving object).

## At runtime
- **A VisualEffect added from code** and given its asset once enabled never spawns, even after `Reinit()` and `Play()`:
  add it to an inactive GameObject, set the asset, then activate it.
- **In a batch-mode Editor, a camera with no target texture renders nothing,** so every effect counts as culled and its
  spawners never run: render into a RenderTexture to judge one.
- **A VisualEffect drops values set from code** (`SetFloat`, `SetVector4`, ...) when disabled and enabled again: they
  revert to the graph defaults. The package's runtime component `VfxPropertyHold` keeps them
  (`hold.SetFloat("Gather", 0.7f)`; it re-applies every held value each LateUpdate); or set them again after enabling.
- **What an imported effect really holds**: `VisualEffect.GetParticleSystemNames` / `GetSpawnSystemNames`, and
  `GetParticleSystemInfo(name).aliveCount`, which reads back from the GPU about once a second (0 in Edit mode means
  nothing): to read it at a moment, set the effect's `pause` and wait 150 frames.
- **Emission, measured**: `GetSpawnSystemInfo(nameID)` reads a spawner's state on the CPU at once (loop state and index,
  this frame's spawn count, time in the loop); read it every frame of a Play-mode eval stepped at a fixed
  `Time.captureFramerate`. Read only names `GetSpawnSystemNames` lists: reading another crashes the editor, and a
  spawner whose systems draw nothing is compiled out.
- **Draw cost, measured**: `VFXManager.GetBatchedEffectInfo(asset)` gives a graph's instancing batches; `ProfilerRecorder`
  on `ProfilerCategory.Render` "Draw Calls Count" and "SetPass Calls Count" the draw cost. Copies of one graph stay one
  batch, and add no SetPass calls, whatever their exposed values. A texture that differs between copies can add draw
  calls: 24 copies of a three-output graph with sorting off took 24 draws alike, and 48 once any differed in a texture,
  however many textures. The same looks as three separate graphs took 3 batches, 40 draws and 40 SetPass calls.

## When something is wrong
- **`success=True` with 0 systems**: a system compiles only if its particle data's owner list starts with its Init and
  ends with an Output (`VFXDataParticle.CanBeCompiled`); otherwise it is skipped with no error anywhere.
  `FixOwnerOrder(path)` repairs the order and saves.
- **Particles simulate but nothing renders**: a disconnected Output gets its own empty particle data.
- **Nothing spawns**: a slot value referencing the wrong asset (a mesh from another model, by its triangle count) kills
  spawning silently: check the slot values.
- **An edit that does not stick**: the VFX editor keeps loaded graphs in memory. Editing the .vfx on disk does nothing
  until it reloads, and saving from the VFX window writes its in-memory version back. Edit through the ops, then save.
- **The editor log** is `Logs/Editor.log`; a VFX import line saying "[static dependencies only]" compiled nothing.
- **Copying over a graph Play mode played fails** (a null subgraph, or Windows error 1224): Play mode leaves VFX
  Graph's in-memory copies of subgraphs stale, and the graphs it played mapped. Reload the editor's scripts first.

## Editing internals
For what no op covers, from code in this package:
- Load with `LoadGraph(path)`, edit, `Save(graph)`, then `CompileReportToFile` to confirm systems > 0. A long edit
  needs its own job kind in `RunPendingJobs`, scheduled with `RunLater(kind, arg, outFile)`.
- Toggle a block: `SetEnabled(block, bool)` (writes `block.activationSlot.value`; `VFXBlock.enabled` is read-only).
- Slot values: `Input(model, "name").value = ...`; links: `inputSlot.Link(outputSlot)`. `Input` lists the real slot
  names when a name is wrong.
- New exposed parameter: `AddExposedParameter<T>(graph, name, value)`.
- Custom HLSL block: `CreateInstance<CustomHLSL>()`, `context.AddChild`, `sourceCode = code`, then
  `SelectHlslFunction(block, "Fn")`: it runs the FIRST function by default.

## Changing vfxagent, or updating it or VFX Graph
- **Give every fix a self-test case** in `VfxSelfTest.cs` that fails without it: check for the fixed result, not for a
  value the default already has (a mesh output's default mesh is the Cube), and avoid wants that also match a success
  text ("shader error" is inside "no shader errors").
- **After a change, run `VfxSelfTest.Run(@"<report path>")`** and require every check to pass, and `VfxCoverage.Run`.
- **Compute shader messages are filled lazily**: `ShaderUtil.GetComputeShaderMessages` is empty until the kernel is
  queried (`FindKernel` / `IsSupported`), and a reimport of an unchanged graph reuses cached kernels and logs nothing.
- **This skill lives only here**, in the package's `Skills~/vfx-graph/`: change it in the same commit as the code it
  describes, and fold what it teaches into the section where an agent needs it. A project loads it through a symbolic
  link to this folder, `.claude/skills/vfx-graph`, kept in its repository. On Windows, mark the link into the submodule
  `symlink=dir` in `.gitattributes`: git makes it before the submodule is filled, as a file link nothing can open, and
  the skill never loads.
