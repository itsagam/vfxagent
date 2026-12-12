// Editor-only VFX Graph authoring/diagnostics helper, meant to be driven from `unity command eval`.
// The assembly is named "Unity.Testing.VisualEffectGraph.Editor" on purpose: the VFX Graph package grants that name
// access to its internal editor API (InternalsVisibleTo in com.unity.visualeffectgraph/Editor/PackageInfo.cs), the same
// API the VFX Graph window uses. Nothing here ships in builds. Tied to VFX Graph internals: may need fixes on upgrades.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.VFX;
using UnityEngine;

public static class VfxGraphTool
{
    // the assemblies Unity has loaded (6.7+ API; AppDomain.GetAssemblies can return unloaded ones there)
    internal static IEnumerable<Assembly> LoadedAssemblies()
    {
#if UNITY_6000_7_OR_NEWER
        return UnityEngine.Assemblies.CurrentAssemblies.GetLoadedAssemblies();
#else
        return AppDomain.CurrentDomain.GetAssemblies();
#endif
    }

    // ---------- access ----------

    /// The editable graph of a .vfx asset (the same instance the VFX Graph window edits).
    internal static VFXGraph LoadGraph(string assetPath)
    {
        // VisualEffectResource is engine-internal (UnityEditor.VFXModule) and not visible to this assembly: find it by name.
        var resType = LoadedAssemblies().Select(a => a.GetType("UnityEditor.VFX.VisualEffectResource")).FirstOrDefault(t => t != null);
        var getRes = resType.GetMethod("GetResourceAtPath", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(string) }, null);
        var resource = getRes.Invoke(null, new object[] { assetPath });
        if (resource == null) throw new ArgumentException("No VFX resource at " + assetPath);
        var ext = typeof(VFXGraph).Assembly.GetType("UnityEditor.VFX.VisualEffectResourceExtensions");
        var getGraph = ext.GetMethod("GetGraph", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        var graph = getGraph.Invoke(null, new object[] { resource }) as VFXGraph;
        if (graph == null) throw new InvalidOperationException("Resource has no graph: " + assetPath);
        return graph;
    }

    // ---------- diagnostics ----------

    /// Human-readable dump of a graph: systems/contexts, flow links, blocks with settings and inputs, operators,
    /// exposed parameters, data links, and the errors the VFX Graph window would show (validation + compilation).
    public static string Describe(string assetPath, bool compile = true)
    {
        var graph = LoadGraph(assetPath);
        var sb = new StringBuilder();
        sb.AppendLine($"# {assetPath}");

        var ids = new Dictionary<VFXModel, string>();
        string Id(VFXModel m)
        {
            if (m == null) return "null";
            if (!ids.TryGetValue(m, out var s)) { s = (m is VFXContext ? "C" : m is VFXParameter ? "P" : "O") + ids.Count; ids[m] = s; }
            return s;
        }

        var contexts = graph.children.OfType<VFXContext>().ToList();
        var parameters = graph.children.OfType<VFXParameter>().ToList();
        var operators = graph.children.Where(c => !(c is VFXContext) && !(c is VFXParameter)).ToList();
        foreach (var c in contexts) Id(c);
        foreach (var p in parameters) Id(p);
        foreach (var o in operators) Id(o);

        // compile first so compile errors are available below
        var compileErrors = new Dictionary<VFXModel, List<string>>();
        bool? compiled = null;
        if (compile)
        {
            try
            {
                graph.errorManager.RefreshCompilationReport();
                var output = graph.Compile();
                compiled = output.success;
            }
            catch (Exception e) { sb.AppendLine("COMPILE EXCEPTION: " + e.GetType().Name + ": " + e.Message); }
        }

        sb.AppendLine($"compiled: {(compiled.HasValue ? (compiled.Value ? "OK" : "FAILED") : "skipped")}");
        sb.AppendLine();
        sb.AppendLine("## Contexts (flow)");
        foreach (var c in contexts)
        {
            var data = c.GetData();
            string dataDesc = data == null ? "-" : $"{data.GetType().Name}#{data.GetHashCode() % 10000}" + (data is VFXDataParticle dp ? $" title='{dp.title}' space={dp.space}" : "");
            sb.AppendLine($"[{Id(c)}] {c.GetType().Name} \"{c.label}\" type={c.contextType} data={dataDesc}{SubgraphDescription(c)}");
            sb.AppendLine("    flow in : " + FlowList(c.inputFlowSlot, Id) + "   flow out: " + FlowList(c.outputFlowSlot, Id));
            AppendSettings(sb, c, "    ");
            AppendInputs(sb, c, Id, "    ");
            AppendErrors(sb, c, "    ");
            foreach (var b in c.children)
            {
                sb.AppendLine($"    - block {b.GetType().Name} \"{b.name}\"{(b.enabled ? "" : " (DISABLED)")}{SubgraphDescription(b)}");
                AppendSettings(sb, b, "        ");
                AppendInputs(sb, b, Id, "        ");
                AppendErrors(sb, b, "        ");
            }
        }

        sb.AppendLine();
        sb.AppendLine("## Exposed / graph parameters");
        foreach (var p in parameters)
        {
            string kind = p.isOutput ? "output" : p.exposed ? "EXPOSED" : "";
            sb.AppendLine($"[{Id(p)}] {(kind.Length > 0 ? kind + " " : "")}'{p.exposedName}' : {p.type?.Name} = {Short(p.value)}"
                          + (p.isOutput ? InputLink(p.inputSlots.FirstOrDefault(), Id) : ""));
            var meta = new List<string>
            {
                $"exposed={p.exposed}",
                $"category='{p.category ?? ""}'",
                $"order={p.order}"
            };
            if (!string.IsNullOrEmpty(p.tooltip)) meta.Add($"tooltip='{p.tooltip}'");
            meta.Add($"filter={p.valueFilter}");
            if (p.valueFilter == VFXValueFilter.Range) meta.Add($"min={Short(p.min)} max={Short(p.max)}");
            else if (p.valueFilter == VFXValueFilter.Enum) meta.Add($"enum=[{string.Join(", ", p.enumValues ?? new List<string>())}]");
            sb.AppendLine("    " + string.Join("  ", meta));
            foreach (var o in p.outputSlots) AppendLinks(sb, o, Id, "    out");
        }

        sb.AppendLine();
        sb.AppendLine("## Custom attributes");
        var attrs = graph.customAttributes.ToList();
        if (attrs.Count == 0) sb.AppendLine("  (none)");
        foreach (var a in attrs)
            sb.AppendLine($"  '{a.attributeName}' : {a.type}{(string.IsNullOrEmpty(a.description) ? "" : " '" + a.description + "'")}");

        sb.AppendLine();
        sb.AppendLine("## Operators");
        foreach (var o in operators)
        {
            sb.AppendLine($"[{Id(o)}] {o.GetType().Name} \"{o.name}\"{SubgraphDescription(o)}");
            AppendSettings(sb, o, "    ");
            if (o is IVFXSlotContainer sc) AppendInputs(sb, sc, Id, "    ");
            AppendErrors(sb, o, "    ");
        }

        // compile errors per model
        var reporter = graph.errorManager.compileReporter;
        if (reporter != null)
        {
            var lines = new List<string>();
            foreach (var m in new VFXModel[] { graph }.Concat(contexts).Concat(contexts.SelectMany(c => c.children)).Concat(operators).Concat(parameters))
                foreach (var e in reporter.GetDirtyModelErrors(m))
                    lines.Add($"  [{(ids.ContainsKey(m) ? ids[m] : m.GetType().Name)}] {e.type}: {e.error} {e.description}");
            sb.AppendLine();
            sb.AppendLine("## Compilation errors");
            sb.AppendLine(lines.Count == 0 ? "  (none)" : string.Join("\n", lines));
        }
        return sb.ToString();
    }

    /// Same as Describe(compile: true), but runs on a later editor tick and writes the report to a file, so a slow
    /// compile doesn't hit the CLI's 5 s main-thread limit. Poll for the file.
    public static string DescribeToFile(string assetPath, string outFile) => RunLater("describe", assetPath, outFile);

    /// Forces a real import compile: drops the VFX window's cached "authoring" compile result for the asset (the importer
    /// reuses it instead of compiling, so a stale/empty cache keeps producing an empty asset), then reimports.
    /// Runs on a later editor tick and writes a report (incl. compiled system counts on scene VisualEffects) to outFile.
    public static string ForceReimportToFile(string assetPath, string outFile) => RunLater("reimport", assetPath, outFile);

    /// Compiles the graph the way the importer does (Runtime mode, PrepareGraph) and reports what came out:
    /// success flag, number of compiled systems (and their names/types), plus compile errors. Writes to outFile.
    public static string CompileReportToFile(string assetPath, string outFile) => RunLater("compile", assetPath, outFile);

    // ---------- deferred jobs (every *ToFile call) ----------
    // The reports sometimes never appeared with a bare EditorApplication.delayCall (2026-11-08, 2026-11-17, editor idle).
    // Causes that can drop a delayCall: a domain reload before the next tick, an exception thrown before the old code's
    // try (CompileReportToFile loaded the graph outside it), another delayCall subscriber throwing in the same multicast.
    // So each job is kept in SessionState (survives domain reloads), driven by EditorApplication.update AND delayCall
    // (whichever ticks first), the editor loop is woken, and the report file is written whatever the job does.

    [Serializable] class Job { public string kind, arg, outFile; }
    [Serializable] class JobList { public List<Job> jobs = new List<Job>(); }
    const string JobsKey = "com.fenyce.vfxagent.PendingJobs";

    static JobList PendingJobs()
    {
        var json = SessionState.GetString(JobsKey, "");
        return string.IsNullOrEmpty(json) ? new JobList() : JsonUtility.FromJson<JobList>(json) ?? new JobList();
    }

    internal static string RunLater(string kind, string arg, string outFile)
    {
        if (System.IO.File.Exists(outFile)) System.IO.File.Delete(outFile);
        var list = PendingJobs();
        list.jobs.Add(new Job { kind = kind, arg = arg, outFile = outFile });
        SessionState.SetString(JobsKey, JsonUtility.ToJson(list));
        HookJobs();
        return "scheduled -> " + outFile;
    }

    static void HookJobs()
    {
        EditorApplication.update -= RunPendingJobsTick;
        EditorApplication.update += RunPendingJobsTick;
        EditorApplication.delayCall += RunPendingJobsTick;
        EditorApplication.QueuePlayerLoopUpdate();   // wake an idle editor loop
    }

    [InitializeOnLoadMethod]
    static void ResumeJobs() { if (PendingJobs().jobs.Count > 0) HookJobs(); }   // jobs scheduled before a domain reload

    /// Runs every pending *ToFile job now (normally called by the editor tick; callable by hand when a report is late).
    public static string RunPendingJobs()
    {
        var list = PendingJobs();
        if (list.jobs.Count == 0) { EditorApplication.update -= RunPendingJobsTick; return "no pending jobs"; }
        if (EditorApplication.isCompiling) return "waiting: compiling";   // resumes after the reload
        SessionState.EraseString(JobsKey);   // take them before running: a job may schedule another
        foreach (var j in list.jobs)
        {
            string text;
            try
            {
                text = j.kind switch
                {
                    "apply" => VfxGraphOps.Apply(j.arg),
                    "describe" => Describe(j.arg, true),
                    "compile" => CompileReport(j.arg),
                    "reimport" => ForceReimport(j.arg),
                    _ => "FAILED: unknown job kind " + j.kind
                };
            }
            catch (Exception e) { text = "FAILED: " + e; }
            try
            {
                var dir = System.IO.Path.GetDirectoryName(j.outFile);
                if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
                System.IO.File.WriteAllText(j.outFile, text);
            }
            catch (Exception e) { Debug.LogError($"VFX Agent: could not write the report {j.outFile}: {e.Message}\n{text}"); }
        }
        return $"ran {list.jobs.Count} job(s)";
    }

    static void RunPendingJobsTick() => RunPendingJobs();

    static string ForceReimport(string assetPath)
    {
        var sb = new StringBuilder();
        var logs = new List<string>();
        Application.LogCallback cb = (m, st, t) => { if (t != LogType.Log) logs.Add(t + ": " + m); };
        Application.logMessageReceived += cb;
        try
        {
#if !VFX_GRAPH_17_7_OR_NEWER // 17.7 dropped the open-window authoring cache: a forced import always recompiles
            VFXGraph.UnregisterAuthoringCompileData(AssetDatabase.GUIDFromAssetPath(assetPath));
#endif
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            sb.AppendLine("reimported " + assetPath);
            var asset = AssetDatabase.LoadAssetAtPath<UnityEngine.VFX.VisualEffectAsset>(assetPath);
            foreach (var vfx in UnityEngine.Object.FindObjectsByType<UnityEngine.VFX.VisualEffect>())
            {
                if (vfx.visualEffectAsset != asset) continue;
                vfx.Reinit();
                var p = new List<string>(); vfx.GetParticleSystemNames(p);
                var s = new List<string>(); vfx.GetSpawnSystemNames(s);
                sb.AppendLine($"  {vfx.name}: particleSystems={p.Count} spawners={s.Count}");
            }
        }
        catch (Exception e) { sb.AppendLine("FAILED: " + e); }
        finally { Application.logMessageReceived -= cb; }
        sb.AppendLine("warnings/errors during import:" + (logs.Count == 0 ? " none" : "\n  " + string.Join("\n  ", logs)));
        return sb.ToString();
    }

    static string CompileReport(string assetPath)
    {
        var sb = new StringBuilder();
        var logs = new List<string>();
        Application.LogCallback cb = (m, st, t) => { if (t != LogType.Log) logs.Add(t + ": " + m + (t == LogType.Exception ? "\n" + st : "")); };
        Application.logMessageReceived += cb;
        VFXGraph graph = null;
        object oldMode = null;
        // VFXCompilationMode is engine-internal (not visible here): get/set it through reflection.
        var getMode = typeof(VFXGraph).GetMethod("GetCompilationMode", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        var setMode = typeof(VFXGraph).GetMethod("SetCompilationMode", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        try
        {
            graph = LoadGraph(assetPath);
            oldMode = getMode.Invoke(graph, null);
            setMode.Invoke(graph, new[] { Enum.Parse(oldMode.GetType(), "Runtime") });
            sb.AppendLine($"compilation mode was {oldMode}, compiling as Runtime");
            graph.PrepareGraph();
            graph.errorManager.RefreshCompilationReport();
            var output = graph.Compile();
            sb.AppendLine($"runtime compile success={output.success}");
            object desc = output.assetDesc;
            foreach (var f in desc.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                var v = f.GetValue(desc);
                if (v is Array arr)
                {
                    sb.AppendLine($"  {f.Name}: {arr.Length}");
                    if (f.Name.ToLower().Contains("system"))
                        foreach (var s in arr)
                        {
                            var t = s.GetType();
                            string Get(string n) => (t.GetField(n, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(s) ?? t.GetProperty(n)?.GetValue(s))?.ToString() ?? "?";
                            sb.AppendLine($"     - name={Get("name")} type={Get("type")} capacity={Get("capacity")}");
                        }
                }
            }
            var rep = graph.errorManager.compileReporter;
            foreach (var m in new VFXModel[] { graph }.Concat(graph.children).Concat(graph.children.OfType<VFXContext>().SelectMany(c => c.children)))
                foreach (var e in rep.GetDirtyModelErrors(m)) sb.AppendLine($"  ERR [{m.GetType().Name} {m.name}] {e.type}: {e.error} {e.description}");
        }
        catch (Exception e) { sb.AppendLine("FAILED: " + e); }
        finally
        {
            if (graph != null && oldMode != null) setMode.Invoke(graph, new[] { oldMode });
            Application.logMessageReceived -= cb;
        }
        sb.AppendLine("log warnings/errors:" + (logs.Count == 0 ? " none" : "\n  " + string.Join("\n  ", logs)));
        return sb.ToString();
    }

    /// Particle systems only compile when their data's owner list is ordered Init ... Update ... Output
    /// (VFXDataParticle.CanBeCompiled checks m_Owners[0] is Init and the last is Output); otherwise the system is
    /// silently skipped (compile "succeeds" with 0 systems). Reorders every particle data's owners and saves the asset.
    public static string FixOwnerOrder(string assetPath)
    {
        var graph = LoadGraph(assetPath);
        var sb = new StringBuilder();
        var ownersField = typeof(VFXData).GetField("m_Owners", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        int Rank(VFXContext c) => c.contextType == VFXContextType.Init ? 0 : c.contextType == VFXContextType.Update ? 1 : c.contextType == VFXContextType.Output ? 2 : 3;
        foreach (var data in graph.children.OfType<VFXContext>().Select(c => c.GetData()).OfType<VFXDataParticle>().Distinct())
        {
            var owners = (List<VFXContext>)ownersField.GetValue(data);
            string before = string.Join(", ", owners.Select(o => o.label));
            var sorted = owners.Select((o, i) => (o, i)).OrderBy(t => Rank(t.o)).ThenBy(t => t.i).Select(t => t.o).ToList();
            owners.Clear(); owners.AddRange(sorted);
            sb.AppendLine($"'{data.title}': [{before}] -> [{string.Join(", ", owners.Select(o => o.label))}] canCompile={data.CanBeCompiled()}");
            EditorUtility.SetDirty(data);
        }
        graph.SetExpressionGraphDirty();
        Save(graph);
        return sb.ToString();
    }

    /// Writes the graph back to its .vfx (same path the VFX Graph window's Save uses).
    internal static void Save(VFXGraph graph)
    {
        var ext = typeof(VFXGraph).Assembly.GetType("UnityEditor.VFX.VisualEffectResourceExtensions");
        var write = ext.GetMethod("WriteAssetWithSubAssets", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        write.Invoke(null, new object[] { graph.visualEffectResource });
    }

    // ---------- editing primitives ----------

    internal static VFXContext FindContext(VFXGraph g, VFXContextType type) => g.children.OfType<VFXContext>().First(c => c.contextType == type && c.GetData() is VFXDataParticle dp && dp.title == "Sparks" || c.contextType == type && type == VFXContextType.Spawner);
    internal static VFXBlock FindBlock(VFXContext c, string nameContains) => c.children.First(b => b.name.Contains(nameContains));
    /// "name" or a dotted sub-slot path, e.g. "arcSphere.sphere.center" (an unnamed top slot: ".center").
    internal static VFXSlot Input(IVFXSlotContainer m, string name)
    {
        var parts = name.Split('.');
        var inputs = m.activationSlot != null ? m.inputSlots.Append(m.activationSlot) : m.inputSlots;  // a block's activation, _vfx_enabled
        var slot = inputs.FirstOrDefault(s => s.property.name == parts[0])
            ?? throw new ArgumentException($"no input '{parts[0]}' on {m.GetType().Name}; inputs: [{string.Join(", ", inputs.Select(s => s.property.name))}]");
        for (int i = 1; i < parts.Length; i++)
        {
            var parent = slot;
            slot = parent.children.FirstOrDefault(s => s.property.name == parts[i])
                ?? throw new ArgumentException($"no sub-slot '{parts[i]}' in '{parent.property.name}'; sub-slots: [{string.Join(", ", parent.children.Select(s => s.property.name))}]");
        }
        return slot;
    }
    /// Blocks are switched on/off through their activation slot (that's what the block's toggle in the graph does).
    internal static void SetEnabled(VFXBlock b, bool on) => b.activationSlot.value = on;

    /// New exposed parameter of type T on the graph (returned so its output can be linked).
    internal static VFXParameter AddExposedParameter<T>(VFXGraph g, string name, T value)
    {
        // same as VFXLibrary's parameter descriptors / VFXPaste: CreateInstance + Init(type)
        var p = ScriptableObject.CreateInstance<VFXParameter>();
        p.Init(typeof(T));
        g.AddChild(p);
        p.SetSettingValue("m_ExposedName", name);
        p.SetSettingValue("m_Exposed", true);
        p.value = value;
        return p;
    }

    /// A Custom HLSL block runs ONE function of its code (the first by default). Selects it by name, like the block's
    /// function dropdown in the graph, and rebuilds the block's input slots from that function's parameters.
    internal static void SelectHlslFunction(UnityEditor.VFX.Block.CustomHLSL block, string functionName)
    {
        _ = block.inputSlots.Count;   // make sure the code has been parsed (fills the function list)
        block.ResyncSlots(true);
        var field = typeof(UnityEditor.VFX.Block.CustomHLSL).GetField("m_AvailableFunction", BindingFlags.Instance | BindingFlags.NonPublic);
        object choice = field.GetValue(block);
        choice.GetType().GetMethod("SetSelection").Invoke(choice, new object[] { functionName });
        field.SetValue(block, choice);
        block.Invalidate(VFXModel.InvalidationCause.kSettingChanged);
        block.ResyncSlots(true);
    }

    static string FlowList(VFXContextSlot[] slots, Func<VFXModel, string> id)
    {
        if (slots == null || slots.Length == 0) return "[]";
        return "[" + string.Join(" | ", slots.Select((s, i) => i + ":" + string.Join(",", s.link.Select(l => id(l.context) + "." + l.slotIndex)))) + "]";
    }

    static string SubgraphDescription(VFXModel m)
    {
        UnityEngine.Object subgraph;
        if (m is VFXSubgraphOperator op) subgraph = op.subgraph;
        else if (m is VFXSubgraphBlock block) subgraph = block.subgraph;
        else if (m is VFXSubgraphContext context) subgraph = context.subgraph;
        else return "";
        return $" m_Subgraph={(subgraph == null ? "(null)" : AssetDatabase.GetAssetPath(subgraph))}";
    }

    static void AppendSettings(StringBuilder sb, VFXModel m, string indent)
    {
        var settings = m.GetSettings(false).ToList();
        // An output on a Shader Graph hides its cull mode, which still decides the sides it draws.
        if (m is VFXAbstractRenderedOutput && settings.All(s => s.name != "cullMode") && m.GetSetting("cullMode").valid)
            settings.Add(m.GetSetting("cullMode"));
        if (settings.Count == 0) return;
        sb.AppendLine(indent + "settings: " + string.Join(", ", settings.Select(s => s.name + "=" + Short(s.value))));
    }

    static void AppendInputs(StringBuilder sb, IVFXSlotContainer m, Func<VFXModel, string> id, string indent)
    {
        foreach (var s in m.inputSlots)
        {
            string link = InputLink(s, id);
            string space = s.spaceable && s.space == UnityEngine.VFX.VFXSpace.World ? " [World]" : "";
            sb.AppendLine($"{indent}in  {s.property.name} : {s.property.type?.Name}{space} = {Short(s.value)}{link}");
        }
        if (m.activationSlot != null && m.activationSlot.HasLink(true))
            sb.AppendLine($"{indent}in  {m.activationSlot.property.name} : Boolean{InputLink(m.activationSlot, id)}");
    }

    // "<- O<n>.<slot>" for an input slot's incoming link(s), "<- P:<name>" for a parameter (empty when nothing is wired).
    static string InputLink(VFXSlot s, Func<VFXModel, string> id)
    {
        if (s == null || !s.HasLink(true)) return "";
        return "  <- " + string.Join(", ", AllLinks(s).Select(l => OwnerModel(l) is VFXParameter ? SourceName(l) : id(OwnerModel(l)) + "." + l.path));
    }

    /// An output slot as the op scripts name it: P:<param> (sub-slot in parentheses), else <OperatorType>.<slot path>.
    internal static string SourceName(VFXSlot l)
    {
        if (OwnerModel(l) is VFXParameter p && !string.IsNullOrEmpty(p.exposedName))
            return "P:" + p.exposedName + (l.IsMasterSlot() ? "" : "(" + l.path + ")");
        return OwnerModel(l)?.GetType().Name + "." + l.path;
    }

    static void AppendLinks(StringBuilder sb, VFXSlot s, Func<VFXModel, string> id, string label)
    {
        var links = AllLinks(s).ToList();
        if (links.Count > 0) sb.AppendLine($"    {label} {s.path} -> " + string.Join(", ", links.Select(l => id(OwnerModel(l)) + "." + l.path)));
    }

    internal static IEnumerable<VFXSlot> AllLinks(VFXSlot s)
    {
        foreach (var l in s.LinkedSlots) yield return l;
        foreach (var c in s.children) foreach (var l in AllLinks(c)) yield return l;
    }

    static VFXModel OwnerModel(VFXSlot s) => s.owner as VFXModel;

    /// <summary>The model's own validation messages ("type: error description"), the same Describe prints after "!!".</summary>
    internal static List<string> ModelErrors(VFXModel m)
    {
        var list = new List<string>();
        try
        {
            var rep = new VFXErrorReporter(VFXErrorOrigin.Invalidate);
            m.GenerateErrors(rep);
            foreach (var e in rep.GetDirtyModelErrors(m)) list.Add($"{e.type}: {e.error} {e.description}".Trim());
        }
        catch (Exception e) { list.Add("(error check failed: " + e.GetType().Name + ")"); }
        return list;
    }

    /// <summary>
    /// Returns the GPU shader errors and warnings of the graph's compute kernels and render (output) shaders, compiled for
    /// the editor's graphics API, Metal and Vulkan. A Custom HLSL that touches an attribute the context does not store
    /// ("invalid subscript"), or a syntax error, only shows up here: the compile report still says success, and a broken
    /// output draws magenta. Some messages come on one API alone, such as an early return's warning on Metal and Vulkan.
    /// </summary>
    public static string GpuCheck(string path)
    {
        // Compile the graph like the importer (Runtime mode) and take its generated shader sources; each is compiled again
        // in memory for every API, which gives the compiler's messages (the VFX sub-assets keep none, and a reimport of an
        // unchanged graph reuses cached kernels and logs nothing).
        var g = LoadGraph(path);
        var getMode = typeof(VFXGraph).GetMethod("GetCompilationMode", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        var setMode = typeof(VFXGraph).GetMethod("SetCompilationMode", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        object old = getMode.Invoke(g, null);
        var sources = new List<(string name, string source, bool compute)>();
        try
        {
            setMode.Invoke(g, new[] { Enum.Parse(old.GetType(), "Runtime") });
            g.PrepareGraph();
            var output = g.Compile();
            object desc = output.assetDesc;
            var shaders = desc.GetType().GetField("shaderSourceDesc", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(desc) as Array;
            if (shaders != null)
                foreach (var sd in shaders)
                {
                    var t = sd.GetType();
                    sources.Add(((string)t.GetField("name")?.GetValue(sd), (string)t.GetField("source")?.GetValue(sd), (bool)(t.GetField("compute")?.GetValue(sd) ?? false)));
                }
        }
        finally { setMode.Invoke(g, new[] { old }); }

        var targets = GpuTargets();
        var found = new GpuFindings();
        foreach (var (name, source, compute) in sources)
        {
            if (compute) GpuCheckKernel(name, source, targets, found);
            else GpuCheckRender(name, source, targets, found);
        }

        int kernels = sources.Count(s => s.compute);
        string checkedOnes = $"{kernels} compute kernel(s) and {sources.Count - kernels} render shader(s) on {string.Join(", ", targets.Select(t => t.name))}";
        int errors = found.Count("error"), warnings = found.Count("warning");
        string head = errors > 0 ? $"gpucheck: {errors} shader error(s) in {checkedOnes}, {warnings} warning(s)"
            : warnings > 0 ? $"gpucheck: {checkedOnes}, no shader errors, {warnings} warning(s)"
            : $"gpucheck: {checkedOnes}, no shader errors or warnings";
        return errors + warnings == 0 ? head : head + "\n  " + string.Join("\n  ", found.Lines());
    }

    // The graphics APIs gpucheck compiles for: the editor's own, then Metal and Vulkan. An API the editor's has no shader
    // compiler platform for (none here) compiles its kernels only.
    static List<(string name, UnityEngine.Rendering.GraphicsDeviceType api, UnityEditor.Rendering.ShaderCompilerPlatform? platform, BuildTarget build)> GpuTargets()
    {
        var editor = SystemInfo.graphicsDeviceType;
        UnityEditor.Rendering.ShaderCompilerPlatform? editorPlatform =
            editor == UnityEngine.Rendering.GraphicsDeviceType.Direct3D11 || editor == UnityEngine.Rendering.GraphicsDeviceType.Direct3D12 ? UnityEditor.Rendering.ShaderCompilerPlatform.D3D
            : editor == UnityEngine.Rendering.GraphicsDeviceType.Metal ? UnityEditor.Rendering.ShaderCompilerPlatform.Metal
            : editor == UnityEngine.Rendering.GraphicsDeviceType.Vulkan ? UnityEditor.Rendering.ShaderCompilerPlatform.Vulkan
            : editor == UnityEngine.Rendering.GraphicsDeviceType.OpenGLCore ? UnityEditor.Rendering.ShaderCompilerPlatform.OpenGLCore
            : (UnityEditor.Rendering.ShaderCompilerPlatform?)null;
        var list = new List<(string, UnityEngine.Rendering.GraphicsDeviceType, UnityEditor.Rendering.ShaderCompilerPlatform?, BuildTarget)>
        {
            (editor.ToString(), editor, editorPlatform, EditorUserBuildSettings.activeBuildTarget),
        };
        if (editor != UnityEngine.Rendering.GraphicsDeviceType.Metal)
            list.Add(("Metal", UnityEngine.Rendering.GraphicsDeviceType.Metal, UnityEditor.Rendering.ShaderCompilerPlatform.Metal, BuildTarget.StandaloneOSX));
        if (editor != UnityEngine.Rendering.GraphicsDeviceType.Vulkan)
            list.Add(("Vulkan", UnityEngine.Rendering.GraphicsDeviceType.Vulkan, UnityEditor.Rendering.ShaderCompilerPlatform.Vulkan, BuildTarget.StandaloneLinux64));
        return list;
    }

    // Each kernel of a compute shader's source, compiled for every target. ShaderUtil's in-memory compute shader and its
    // per-API compile are engine-internal: reached through reflection.
    static void GpuCheckKernel(string name, string source, List<(string name, UnityEngine.Rendering.GraphicsDeviceType api, UnityEditor.Rendering.ShaderCompilerPlatform? platform, BuildTarget build)> targets, GpuFindings found)
    {
        const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var create = typeof(ShaderUtil).GetMethod("CreateComputeShaderAsset", Static, null, new[] { typeof(string) }, null);
        var compile = typeof(ShaderUtil).GetMethod("CompileComputeShaderVariant", Static);
        var cs = create.Invoke(null, new object[] { source }) as ComputeShader;
        if (cs == null) { found.Add("error", name, "did not make a compute shader", "", 0, "all"); return; }
        try
        {
            int kernelCount = System.Text.RegularExpressions.Regex.Matches(source, @"#pragma\s+kernel\s+\w+").Count;
            foreach (var target in targets)
                for (int k = 0; k < kernelCount; k++)
                {
                    var info = (UnityEditor.ShaderData.VariantCompileInfo)compile.Invoke(null, new object[] { cs, k, new string[0], target.api, target.build });
                    found.Add(name, target.name, info);
                }
        }
        finally { UnityEngine.Object.DestroyImmediate(cs); }
    }

    // Each pass's vertex and fragment programs of a render shader's source, as VFX Graph draws them (instanced), compiled
    // for every target that has a shader compiler platform.
    static void GpuCheckRender(string name, string source, List<(string name, UnityEngine.Rendering.GraphicsDeviceType api, UnityEditor.Rendering.ShaderCompilerPlatform? platform, BuildTarget build)> targets, GpuFindings found)
    {
        var shader = ShaderUtil.CreateShaderAsset(source, false);
        if (shader == null) { found.Add("error", name, "did not make a shader", "", 0, "all"); return; }
        try
        {
            var data = ShaderUtil.GetShaderData(shader);
            var keywords = new[] { "INSTANCING_ON" };
            for (int s = 0; s < data.SubshaderCount; s++)
            {
                var subshader = data.GetSubshader(s);
                for (int p = 0; p < subshader.PassCount; p++)
                {
                    var pass = subshader.GetPass(p);
                    foreach (var stage in new[] { UnityEditor.Rendering.ShaderType.Vertex, UnityEditor.Rendering.ShaderType.Fragment })
                    {
                        if (!pass.HasShaderStage(stage)) continue;
                        foreach (var target in targets)
                            if (target.platform.HasValue)
                                found.Add(name, target.name, pass.CompileVariant(stage, keywords, target.platform.Value, target.build));
                    }
                }
            }
        }
        finally { UnityEngine.Object.DestroyImmediate(shader); }
    }

    // gpucheck's messages, each once with the APIs and shaders it came from, errors first.
    sealed class GpuFindings
    {
        sealed class Finding
        {
            public string Severity, Text;
            public readonly List<string> Apis = new List<string>(), Shaders = new List<string>();
        }

        readonly Dictionary<string, Finding> byKey = new Dictionary<string, Finding>();
        readonly List<Finding> order = new List<Finding>();

        public void Add(string shader, string api, UnityEditor.ShaderData.VariantCompileInfo info)
        {
            foreach (var m in info.Messages)
            {
                string severity = m.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error ? "error" : "warning";
                string message = System.Text.RegularExpressions.Regex.Replace(m.message, @"\s+at kernel \w+$", "");
                Add(severity, shader, message, m.file, m.line, api);
            }
            if (!info.Success && !info.Messages.Any(m => m.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error))
                Add("error", shader, "does not compile (no message text)", "", 0, api);
        }

        public void Add(string severity, string shader, string message, string file, int line, string api)
        {
            string where = string.IsNullOrEmpty(file) ? (line > 0 ? $"line {line}" : "") : $"{file} line {line}";
            string text = where.Length > 0 ? $"{message} ({where})" : message;
            string key = severity + "|" + text;
            if (!byKey.TryGetValue(key, out var f))
            {
                f = new Finding { Severity = severity, Text = text };
                byKey[key] = f;
                order.Add(f);
            }
            if (!f.Apis.Contains(api)) f.Apis.Add(api);
            if (!f.Shaders.Contains(shader)) f.Shaders.Add(shader);
        }

        public int Count(string severity) => order.Count(f => f.Severity == severity);

        public IEnumerable<string> Lines() => order.OrderBy(f => f.Severity == "error" ? 0 : 1)
            .Select(f => $"{f.Severity}: {f.Text} on {string.Join(", ", f.Apis)}, in {string.Join("; ", f.Shaders)}");
    }


    static void AppendErrors(StringBuilder sb, VFXModel m, string indent)
    {
        try
        {
            var rep = new VFXErrorReporter(VFXErrorOrigin.Invalidate);
            m.GenerateErrors(rep);
            foreach (var e in rep.GetDirtyModelErrors(m))
                sb.AppendLine($"{indent}!! {e.type}: {e.error} {e.description}");
        }
        catch (Exception e) { sb.AppendLine($"{indent}!! (error check failed: {e.GetType().Name})"); }
    }

    static string Short(object v)
    {
        if (v == null) return "null";
        if (v is UnityEngine.Object o) return o ? $"{o.GetType().Name}'{o.name}'({AssetDatabase.GetAssetPath(o)})" : "None";
        var s = v is IFormattable f ? f.ToString(null, System.Globalization.CultureInfo.InvariantCulture) : v.ToString();
        s = s.Replace("\n", " ");
        return s.Length > 120 ? s.Substring(0, 120) + "…" : s;
    }
}
