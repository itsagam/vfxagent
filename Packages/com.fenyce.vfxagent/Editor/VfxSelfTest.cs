// Regression self-test for the VFX authoring tool. Runs the known-good op scripts, checks the
// log / Describe strings they must produce, and writes a markdown report. Call from
// `unity command eval`: return VfxSelfTest.Run(@"C:/.../report.md");
// Its graphs go in one folder of the project, deleted once every check passes; a failing run leaves them to look at.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.VFX;
using UnityEngine;
using UnityEngine.VFX;

public static class VfxSelfTest
{
    const string Dir = "Assets/VfxSelfTest";
    const string Root = Dir + "/";
    const string Src = "Packages/com.unity.visualeffectgraph/Editor/Templates/Simple_Loop.vfx";

    sealed class Check
    {
        public string From;    // "log" or "describe"
        public string Asset;   // describe target
        public string Want;
        public bool Not;
        public int Count = -1; // >= 0: exact number of occurrences
    }

    sealed class Case
    {
        public string Name;
        public string Script;
        public Check[] Checks;
        public Func<string> Code;   // instead of Script: C# that returns the "log" to check
    }

    public static string Run(string reportPath)
    {
        AssetDatabase.DeleteAsset(Dir);
        EnsureFolder(Dir);

        var body = new StringBuilder();
        int passed = 0, total = 0, casesPassed = 0;
        var cases = BuildCases();
        foreach (var c in cases)
        {
            string log;
            try { log = c.Code != null ? c.Code() : VfxGraphOps.Apply(c.Script); }
            catch (Exception e) { log = "EXCEPTION: " + e; }

            var describes = new Dictionary<string, string>();
            var lines = new List<string>();
            int ok = 0;
            foreach (var chk in c.Checks)
            {
                total++;
                string text;
                try { text = chk.From == "log" ? log : DescribeCached(describes, chk.Asset); }
                catch (Exception e) { text = "EXCEPTION: " + e; }

                bool pass;
                string detail = "";
                if (chk.Count >= 0)
                {
                    int n = Occurrences(text, chk.Want);
                    pass = n == chk.Count;
                    detail = $"{n} occurrence(s)";
                }
                else
                {
                    bool has = text.IndexOf(chk.Want, StringComparison.Ordinal) >= 0;
                    pass = chk.Not ? !has : has;
                }
                if (pass) { passed++; ok++; }

                string where = chk.From == "log" ? "log" : "describe(" + chk.Asset + ")";
                string verb = chk.Not ? "does not contain" : chk.Count >= 0 ? $"has {chk.Count}x" : "contains";
                lines.Add($"- [{(pass ? "x" : " ")}] {where} {verb} `{Flat(chk.Want)}`{(pass ? "" : "  (" + detail + ")")}");
            }

            bool caseOk = ok == c.Checks.Length;
            if (caseOk) casesPassed++;
            body.AppendLine($"## {c.Name} - {(caseOk ? "PASS" : "FAIL")} ({ok}/{c.Checks.Length})");
            foreach (var line in lines) body.AppendLine(line);
            if (!caseOk)
            {
                body.AppendLine().AppendLine("op log:");
                body.AppendLine("```text").AppendLine(log.TrimEnd()).AppendLine("```");
            }
            body.AppendLine();
        }

        string summary = $"selftest: {passed}/{total} checks passed";
        var report = new StringBuilder();
        report.AppendLine("# VFX self-test report").AppendLine();
        report.AppendLine(summary).AppendLine();
        report.AppendLine($"cases: {casesPassed}/{cases.Length} passed").AppendLine();
        if (passed < total) report.AppendLine($"The graphs it made are left in {Dir}.").AppendLine();
        report.Append(body);

        var folder = Path.GetDirectoryName(reportPath);
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        File.WriteAllText(reportPath, report.ToString());
        if (passed == total) AssetDatabase.DeleteAsset(Dir);
        return summary;
    }

    static Case[] BuildCases()
    {
        string bb = Root + "Blackboard.vfx", err = Root + "BlackboardErr.vfx";
        string sub = Root + "SubDouble.vfxoperator", parent = Root + "SubParent.vfx";
        string block = Root + "SubBlock.vfxblock", parent2 = Root + "SubParent2.vfx";
        string t21 = Root + "T21.vfx";
        string clipA = Root + "ClipA.vfx", clipB = Root + "ClipB.vfx";
        string clip2A = Root + "Clip2A.vfx", clip2B = Root + "Clip2B.vfx";
        string conv = Root + "Conv.vfx", convSub = Root + "Conv.vfxoperator";
        string hl = Root + "Hlsl.vfx", hl2 = Root + "HlslBad.vfx", hl3 = Root + "HlslGpu.vfx", hl4 = Root + "HlslEarly.vfx";
        // HLSL test files are written to disk WITHOUT importing them: hlsl must import them itself (0.1.2)
        string hOk = Root + "SelfTestOk.hlsl", hTwo = Root + "SelfTestTwo.hlsl", hBad = Root + "SelfTestBad.hlsl", hGpu = Root + "SelfTestGpu.hlsl",
            hEarly = Root + "SelfTestEarly.hlsl";
        File.WriteAllText(hOk, "void SelfTestOk(inout VFXAttributes attributes, float Amount)\n{\n    attributes.size *= Amount;\n}\n");
        File.WriteAllText(hTwo, "void SelfTestTwoA(inout VFXAttributes attributes)\n{\n    attributes.size *= 1.0;\n}\n\nvoid SelfTestTwoB(inout VFXAttributes attributes)\n{\n    attributes.size *= 2.0;\n}\n");
        File.WriteAllText(hBad, "void SelfTestBad(inout VFXAttributes attributes)\n{\n    attributes.stripIndex = 1;\n}\n");
        File.WriteAllText(hGpu, "void SelfTestGpu(inout VFXAttributes attributes)\n{\n    attributes.size = undeclaredThing;\n}\n");
        // an early return before a loop: compiles everywhere, but warns on Metal and Vulkan
        File.WriteAllText(hEarly, "/// Hidden\nfloat SelfTestEarlySum(float a, uint n)\n{\n    if (a < 0.0)\n        return 0.0;\n    float total = a;\n"
            + "    for (uint i = 0u; i < n; i++)\n        total += a;\n    return total;\n}\n\n"
            + "void SelfTestEarly(inout VFXAttributes attributes)\n{\n    attributes.size = SelfTestEarlySum(attributes.size, (uint)(attributes.size * 8.0)) * 0.1;\n}\n");

        string hr = Root + "HlslRelink.vfx", hSig = Root + "SelfTestSig.hlsl", hSig2 = Root + "SelfTestSig2.hlsl";
        File.WriteAllText(hSig, "void SelfTestSig(inout VFXAttributes attributes, float Amount, float Gain)\n{\n    attributes.size *= Amount * Gain;\n}\n");
        // same function, new signature: Gain moved to position 0 (where Amount was), Extra is new
        File.WriteAllText(hSig2, "void SelfTestSig(inout VFXAttributes attributes, float Gain, float Extra)\n{\n    attributes.size *= Gain + Extra;\n}\n");
        string colors = Root + "Colors.vfx", lenient = Root + "Lenient.vfx";

        string blackboard = S(
            $"copy {Src} {bb}", "param float \"Rate\" 64", "link \"Rate\" Spawn \"Constant Spawn Rate\" Rate",
            "category add \"Spawn\"", "paramset \"Rate\" tooltip=\"Spawn rate per second\" range=0;500 category=\"Spawn\" order=0",
            "param float \"Size\" 1", "category add \"Look\"", "paramset \"Size\" category=\"Look\"",
            "category rename \"Look\" \"Visual\"", "paramrename \"Size\" \"Scale\"", "param float \"Tmp\" 2", "paramdelete \"Tmp\"",
            "paramset \"Rate\" exposed=false", "paramset \"Rate\" exposed=true value=120",
            "param int \"Mode\" 0", "paramset \"Mode\" enum=A;B;C",
            "attr add \"Heat\" float \"temperature\"", "attr rename \"Heat\" \"Warmth\"",
            "attr add \"Tag\" int", "attr order \"Tag\" 0", "attr delete \"Tag\"",
            "param float \"Gone\" 3", "category add \"Temp\"", "paramset \"Gone\" category=\"Temp\"",
            "category delete \"Temp\"", "save");

        string errors = S($"copy {Src} {err}", "param float \"A\" 1", "param float \"B\" 2", "paramrename \"A\" \"B\"");

        string subgraph = S(
            $"newsubgraph operator {sub}", "subparam in float \"X\" 10", "subparam out float \"Y\"", "addop Add a1",
            "link2 P:X Op:a1.a", "link2 P:X Op:a1.b", "link2 O:a1 P:Y", "save",
            $"copy {Src} {parent}", $"addsubgraph op {sub} S1", "setin Op:S1.X 40",
            "link2 O:S1.Y \"B:Spawn/Constant Spawn Rate/Rate\"", "save",
            $"newsubgraph block {block}", "subparam in float \"Amt\" 2", "save",
            $"copy {Src} {parent2}", $"addsubgraph block Update {block}", "save",
            $"open {sub}", $"addsubgraph op {sub} Self");

        string t21Build = S(
            $"copy {Src} {t21}", "param float \"K\" 3", "addop Multiply m1", "link2 P:K Op:m1.a",
            "link2 O:m1 \"B:Spawn/Constant Spawn Rate/Rate\"", "unlink \"B:Spawn/Constant Spawn Rate/Rate\"",
            "link2 O:m1 \"B:Spawn/Constant Spawn Rate/Rate\"", "unlink P:K Op:m1.a", "removeop #m1", "save", "");

        string clipOps = S(
            $"copy {Src} {clipA}", "param float \"K\" 3", "addop Multiply m1", "link2 P:K Op:m1.a",
            "setin Op:m1.b 5", "clipcopy P:K O:m1", "clippaste 60 0",
            "link2 O:paste1 \"B:Spawn/Constant Spawn Rate/Rate\"", "save",
            $"copy {Src} {clipB}", "clippaste", "link2 O:paste1 \"B:Spawn/Constant Spawn Rate/Rate\"", "save");

        string clipContexts = S(
            $"copy {Src} {clip2A}", "set Init \"Lifetime\" A=2 B=3", "clipcopy C:Init C:Update C:Output",
            "clippaste 0 -600", "save",
            $"copy {Src} {clip2B}", "clipcopy \"B:Update/Gravity\"", "save");

        string clipBlocks = S(
            $"open {clip2B}", "set Update \"Linear Drag\" dragCoefficient=2.5", "clipcopy \"B:Update/Linear Drag\"",
            $"open {clip2A}", "clippaste into \"Update@Update Particles\"", "save");

        string toSubgraph = S(
            $"copy {Src} {conv}", "param float \"K\" 3", "addop Multiply m1", "addop Add a1",
            "link2 P:K Op:m1.a", "setin Op:m1.b 5", "link2 O:m1 Op:a1.a", "setin Op:a1.b 10",
            "link2 O:a1 \"B:Spawn/Constant Spawn Rate/Rate\"", $"tosubgraph {convSub} O:m1 O:a1", "save");

        // the fixes of 0.1.4: each case checks what used to go wrong silently
        string fix = Root + "Fixes.vfx", fix2 = Root + "Fixes2.vfx", keepA = Root + "KeepA.vfx", keepB = Root + "KeepB.vfx";
        var fixes = new List<Case>
        {
            C("set_compound_slot", S($"copy {Src} {fix}", "addblock Update Gravity", "set Update \"Gravity\" Force=(0,-4,0)", "save"),
                Log("ERROR", not: true),
                Desc(fix, "-4.00")),
            C("label_and_title", S($"open {fix}", "label Output \"Glow out\"", "title Init \"Glow\"",
                    "setting \"Output@Glow out\" sort=Off", "setting Init@Glow capacity=64", "save"),
                Log("ERROR", not: true),
                Desc(fix, "\"Glow out\"")),
            C("render_order_setting", S($"open {fix}", "setting Output vfxSystemSortPriority=2", "save"),
                Log("ERROR", not: true)),
            C("builtin_mesh", S($"open {fix}", "addctx VFXMeshOutput mo", "linkflow Update #mo", "setctx #mo mesh=builtin:Sphere", "save"),
                Log("ERROR", not: true),
                Desc(fix, "Mesh'pSphere1'")),   // the built-in Sphere's mesh name; the output's default mesh is the Cube
            C("nth_context_by_title", S($"open {fix}", "label \"Output@Glow[1]\" \"Second out\"", "save"),
                Log("ERROR", not: true),
                Desc(fix, "\"Second out\""),
                Desc(fix, "\"Glow out\"")),   // [1] named the system's second output, not its first
            C("repoint_param", S($"copy {Src} {fix2}", "param float \"Old\" 3", "param float \"New\" 4",
                    "link \"Old\" Spawn \"Constant Spawn Rate\" Rate", "repoint P:Old P:New", "save"),
                Log("repointed 1 link(s)"),
                Desc(fix2, "<- P:New")),
            C("nth_context_of_kind", S($"copy {Src} {fix2}", "title \"Init[0]\" \"Numbered\"", "save"),
                Log("ERROR", not: true),
                Desc(fix2, "title='Numbered'")),
            C("describe_space", S($"open {fix}"),
                Desc(fix, "title='Glow' space=")),
            C("unsaved_edits_discarded", S($"open {fix}", "param float \"Probe\" 1"),
                Log("unsaved edits discarded"),
                Desc(fix, "'Probe'", not: true)),
            C("remove_then_prune", S($"copy {Src} {fix2}", "param float \"Orphan\" 1", "link \"Orphan\" Spawn \"Constant Spawn Rate\" Rate",
                    "removectx Spawn", "paramprune", "save"),
                Log("removed 1 parameter(s): 'Orphan'")),
            C("copy_into_new_folder", S($"copy {Src} {Root}New/Deeper/Made.vfx", "save"),
                Log("ERROR", not: true),
                Log("saved " + Root + "New/Deeper/Made.vfx")),
            C("link_block_output", S($"copy {Src} {Root}GpuEvent.vfx", "addblock Update TriggerEvent mode=OnDie",
                    "addvariant ctx \"GPU Event\" ge", "link2 \"B:Update/Trigger Event|On Die/evt\" \"C:#ge/evt\"",
                    "addvariant ctx \"Initialize Particle\" gi", "linkflow #ge #gi", "save"),
                Log("ERROR", not: true),
                Log("linked B:Update/Trigger Event|On Die/evt -> C:#ge/evt")),
            new Case { Name = "copy_over_resets_custom_attributes", Code = () =>
                {   // rebuilding a graph that has a custom attribute: the second copy-over left the old attribute registered
                    string empty = "Packages/com.unity.visualeffectgraph/Editor/Templates/Empty.vfx", attrG = Root + "Attr.vfx";
                    var script = S($"copy {empty} {attrG}", "attr add \"Foo\" float \"test\"", "save");
                    return VfxGraphOps.Apply(script) + VfxGraphOps.Apply(script);
                },
                Checks = new[] { Log("ERROR", not: true), new Check { From = "log", Want = "attr add 'Foo'", Count = 2 } } },
            C("link_block_activation", S($"copy {Src} {Root}Activation.vfx", "addblock Update Gravity", "addvariant op \"Compare\" cmp",
                    "link2 O:cmp \"B:Update/Gravity/_vfx_enabled\"", "save"),   // a block run for some particles only
                Log("ERROR", not: true),
                Desc(Root + "Activation.vfx", "_vfx_enabled : Boolean  <- O")),
            C("context_alias", S($"copy {Src} {Root}Alias.vfx", "alias up2 Update", "addblock #up2 Gravity as=g2", "save"),
                Log("ERROR", not: true),
                Desc(Root + "Alias.vfx", "Gravity")),
            C("sample_buffer_struct_type", S($"copy {Src} {Root}Sample.vfx", "addvariant op \"Sample Graphics Buffer\" smp m_Type=Vector3", "save"),
                Log("ERROR", not: true),
                Desc(Root + "Sample.vfx", "Sample Graphics Buffer")),
            new Case { Name = "copy_over_after_a_failed_copy_over", Code = () =>
                {   // a script that copied a graph over one made from it, edited it and failed left the next copy over it loading
                    // only part of the graph: the reimport reused in-memory objects the rollback had disturbed
                    string g = Root + "Again.vfx";
                    var log = VfxGraphOps.Apply(S($"copy {Src} {g}", "removectx Output", "removectx Update", "removectx Init", "removectx Spawn",
                        "addctx VFXBasicSpawner sp", "param float \"Kept\" 1", "save"));
                    log += VfxGraphOps.Apply(S($"copy {Src} {g}", "removectx Output", "removectx Update", "param float \"Lost\" 2",
                        "addctx VFXBasicSpawner sp2", "set Init \"No Such Block\" A=1"));
                    int Contexts(string p) => VfxGraphTool.LoadGraph(p).children.OfType<VFXContext>().Count();
                    log += VfxGraphOps.Apply(S($"copy {Src} {g}", "save"));
                    return log + $"\ncontexts after the last copy: {Contexts(g)} of {Contexts(Src)}";
                },
                Checks = new[] { Log("put back the original"), Log("contexts after the last copy: 4 of 4") } },
            new Case { Name = "event_context_by_name", Code = () =>
                {   // an event context is selected by its event's name, so a new spawner can start from it
                    string g = Root + "EventLink.vfx";
                    var log = VfxGraphOps.Apply(S($"copy {Src} {g}", "addctx VFXBasicEvent ev eventName=OnShot", "addctx VFXBasicSpawner sp",
                        "linkflow Event@OnShot #sp", "save"));
                    var graph = VfxGraphTool.LoadGraph(g);
                    var ev = graph.children.OfType<VFXBasicEvent>().First(e => e.eventName == "OnShot");
                    return log + "\nevent starts " + ev.outputFlowSlot[0].link.Count + " context(s)";
                },
                Checks = new[] { Log("ERROR", not: true), Log("event starts 1 context(s)") } },
            new Case { Name = "copied_graph_registers_its_custom_attributes", Code = () =>
                {   // a graph copied to a new path, or re-imported, came with its custom attributes declared but not registered in
                    // its attribute manager, so a Custom HLSL block using one was refused as "not found"
                    string g = Root + "AttrSource.vfx", copied = Root + "AttrCopied.vfx", file = Root + "SelfTestAttr.hlsl";
                    System.IO.File.WriteAllText(file, "void SelfTestAttr(inout VFXAttributes attributes)\n{\n    attributes.size *= attributes.Foo;\n}\n");
                    AssetDatabase.ImportAsset(file);
                    var log = VfxGraphOps.Apply(S($"copy {Src} {g}", "attr add \"Foo\" float \"test\"", "addblock Init SetAttribute attribute=Foo", "save"));
                    AssetDatabase.ImportAsset(g, ImportAssetOptions.ForceUpdate);
                    return log + VfxGraphOps.Apply(S($"copy {g} {copied}", $"hlsl Output \"Uses Foo\" file={file} function=SelfTestAttr", "save"));
                },
                Checks = new[] { Log("ERROR", not: true), Log("hlsl 'Uses Foo'") } },
            new Case { Name = "copy_over_puts_original_back", Code = () =>
                {   // a copy over a graph counts only once the script saves after it
                    string orig = Root + "Original.vfx";
                    return VfxGraphOps.Apply(S($"copy {Src} {orig}", "param float \"Keep\" 1", "save"))
                        + VfxGraphOps.Apply(S($"copy {Src} {orig}", "set Init \"No Such Block\" A=1"))   // stops after the copy
                        + VfxGraphOps.Apply(S($"copy {Src} {orig}", "param float \"Other\" 2"));         // ends without a save
                },
                Checks = new[] { new Check { From = "log", Want = "put back the original", Count = 2 },
                                 Desc(Root + "Original.vfx", "'Keep'"), Desc(Root + "Original.vfx", "'Other'", not: true) } },
            new Case { Name = "hlsl_at_index", Code = () =>
                {   // at=0 puts a new Custom HLSL block before the context's own blocks
                    string atGraph = Root + "HlslAt.vfx", atFile = Root + "SelfTestAt.hlsl";
                    System.IO.File.WriteAllText(atFile, "void SelfTestAt(inout VFXAttributes attributes, in float Gain)\n{\n    attributes.size *= Gain;\n}\n");
                    AssetDatabase.ImportAsset(atFile);
                    var log = VfxGraphOps.Apply(S($"copy {Src} {atGraph}", $"hlsl Output \"At First\" file={atFile} function=SelfTestAt at=0", "save"));
                    var output = VfxGraphTool.LoadGraph(atGraph).children.OfType<VFXContext>().First(c => c.contextType == VFXContextType.Output);
                    return log + "\nfirst block: " + output.children.First().name + " of " + output.children.Count();
                },
                Checks = new[] { Log("ERROR", not: true), Log("first block: At First of ") } },
            new Case { Name = "copy_keeps_guid", Code = () =>
                {
                    var log = VfxGraphOps.Apply(S($"copy {Src} {keepA}", "addctx VFXBasicSpawner extra", "save", $"copy {Src} {keepB}", "save"));
                    string guid = AssetDatabase.AssetPathToGUID(keepB);
                    log += VfxGraphOps.Apply(S($"copy {keepA} {keepB}", "save"));
                    int Spawners(string p) => VfxGraphTool.LoadGraph(p).children.OfType<VFXBasicSpawner>().Count();
                    return log + "\n" + $"copy over: guid kept={guid == AssetDatabase.AssetPathToGUID(keepB)} content replaced={Spawners(keepB) == Spawners(keepA)}";
                },
                Checks = new[] { Log("guid kept=True content replaced=True") } },
        };
        // a Shader Graph with VFX Graph support, if the project has one, to check the shaderGraph setting
        string vfxShader = AssetDatabase.FindAssets("t:Shader").Select(AssetDatabase.GUIDToAssetPath)
            .Where(x => x.EndsWith(".shadergraph", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault(x => AssetDatabase.LoadAllAssetsAtPath(x).Any(o => o != null && o.GetType().Name == "ShaderGraphVfxAsset"));
        if (vfxShader != null)
            fixes.Add(C("shadergraph_output", S($"open {fix}", "addvariant ctx \"Output Particle|Shader Graph|Quad\" sgo", "linkflow Update #sgo",
                    $"setting #sgo shaderGraph=asset:{vfxShader}", "save"),
                Log("ERROR", not: true),
                Desc(fix, "shaderGraph=ShaderGraphVfxAsset")));
        if (vfxShader != null)
            fixes.Add(C("old_sg_output_to_composed", S($"open {fix}", "addctx VFXMeshOutput oldsg", "linkflow Update #oldsg", "label #oldsg \"Old SG\"",
                    $"setting #oldsg shaderGraph=asset:{vfxShader}", $"tocomposed \"Output@Old SG\" asset:{vfxShader}", "save"),
                Log("ERROR", not: true),
                Desc(fix, "VFXComposedParticleOutput \"Old SG\"")));   // remade in place, label kept

        return new[]
        {
            C("param_color_vector4", S($"copy {Src} {colors}", "param color \"Tint\" (2,0.5,0.25,1)", "param vector4 \"V\" (1,2,3)",
                    "param color \"Plain\"", "paramset \"Plain\" value=(0.4,0.42,0.5)", "save"),
                Log("ERROR", not: true),
                Desc(colors, "EXPOSED 'Tint' : Color = RGBA(2.000, 0.500, 0.250, 1.000)"),
                Desc(colors, "EXPOSED 'V' : Vector4 = (1.00, 2.00, 3.00, 1.00)"),
                Desc(colors, "EXPOSED 'Plain' : Color = RGBA(0.400, 0.420, 0.500, 1.000)")),
            C("hlsl_relink", S($"copy {Src} {hr}", "param float \"Amount\" 2", "param float \"Gain\" 3",
                    $"hlsl Update \"Sig\" file={hSig} function=SelfTestSig",
                    "link2 P:Amount \"B:Update/Sig/_Amount\"", "link2 P:Gain \"B:Update/Sig/_Gain\"",
                    $"hlsl Update \"Sig\" file={hSig2} function=SelfTestSig", "save"),
                Log("(relink=byname); inputs: _Gain<-P:Gain, _Extra; dropped old links: _Amount<-P:Amount"),
                Desc(hr, "in  _Gain : Single = 0  <- P:Gain"),
                Desc(hr, "in  _Extra : Single = 0  <-", not: true)),
            C("hlsl_relink_none_paramprune", S($"open {hr}", $"hlsl Update \"Sig\" file={hSig2} function=SelfTestSig relink=none",
                    "paramlist unused", "param float \"Off\" 1", "link \"Off\" Update \"Linear Drag\" dragCoefficient",
                    "disable Update \"Linear Drag\"", "paramprune", "paramlist", "paramprune disabled", "save"),
                Log("inputs: _Gain, _Extra; dropped old links: _Gain<-P:Gain"),
                Log("'Amount' : Single -> (nothing)"),
                Log("paramprune: removed 2 parameter(s): 'Amount', 'Gain'"),
                Log("'Off' : Single -> B:"),
                Log("paramprune disabled: removed 1 parameter(s): 'Off'"),
                Desc(hr, "'Off'", not: true)),
            C("unlink_lenient", S($"copy {Src} {lenient}", "unlink? \"B:Spawn/Constant Spawn Rate/Rate\"", "param float \"After\" 1", "save",
                    "unlink \"B:Spawn/Constant Spawn Rate/Rate\""),
                Log("unlink? nothing linked into B:Spawn/Constant Spawn Rate/Rate"),
                Log("use unlink? to skip"),
                Desc(lenient, "'After' : Single = 1")),
            new Case { Name = "tofile_jobs", Code = () =>
                {
                    string a = Path.GetFullPath("Temp/VfxSelfTest_apply.txt"), b = Path.GetFullPath("Temp/VfxSelfTest_compile.txt");
                    VfxGraphOps.ApplyToFile(S($"copy {Src} {Root}Job.vfx", "save"), a);
                    VfxGraphTool.CompileReportToFile(Root + "NoSuchGraph.vfx", b);   // used to throw before writing any report
                    string ran = VfxGraphTool.RunPendingJobs();
                    return ran + "\n" + (File.Exists(a) ? File.ReadAllText(a) : "NO APPLY REPORT") + "\n" + (File.Exists(b) ? File.ReadAllText(b) : "NO COMPILE REPORT")
                        + "\nagain: " + VfxGraphTool.RunPendingJobs();
                },
                Checks = new[] { Log("ran 2 job(s)"), Log("saved " + Root + "Job.vfx"), Log("FAILED"), Log("NO ", not: true), Log("again: no pending jobs") } },
            C("hlsl_checks", S($"copy {Src} {hl}", "param graphicsbuffer \"Buf\"",
                    $"hlsl Update \"Ok\" file={hOk} function=SelfTestOk", $"hlsl Update \"Two\" file={hTwo} function=SelfTestTwoA", "save"),
                Log("hlsl 'Ok'"),
                Log("WARNING"),
                Desc(hl, "'Buf' : GraphicsBuffer")),
            C("hlsl_invalid", S($"copy {Src} {hl2}", $"hlsl Update \"Bad\" file={hBad} function=SelfTestBad"),
                Log("is invalid"),
                Log("not writable")),
            C("gpucheck", S($"copy {Src} {hl3}", $"hlsl Update \"Gpu\" file={hGpu} function=SelfTestGpu", "save", "gpucheck"),
                Log("shader error(s) in")),
            C("gpucheck_clean", S($"open {hl}", "gpucheck"),
                Log("no shader errors")),
            C("gpucheck_warning", S($"copy {Src} {hl4}", $"hlsl Update \"Early\" file={hEarly} function=SelfTestEarly", "save", "gpucheck"),
                Log("no shader errors, "),
                Log("warning: use of potentially uninitialized variable (SelfTestEarlySum)"),
                Log("on Metal, Vulkan")),
            C("blackboard", blackboard,
                Desc(bb, "EXPOSED 'Rate' : Single = 120"),
                Desc(bb, "<- P:Rate"),
                Desc(bb, "category='Spawn'"),
                Desc(bb, "tooltip='Spawn rate per second'"),
                Desc(bb, "filter=Range  min=0 max=500"),
                Desc(bb, "EXPOSED 'Scale' : Single = 1"),
                Desc(bb, "category='Visual'"),
                Desc(bb, "'Tmp'", not: true),
                Desc(bb, "EXPOSED 'Mode' : Int32 = 0"),
                Desc(bb, "enum=[A, B, C]"),
                Desc(bb, "'Warmth' : Float"),
                Desc(bb, "EXPOSED 'Gone' : Single = 3"),
                Desc(bb, "exposed=True  category=''  order=0  filter=Default"),
                Desc(bb, "## Compilation errors" + Environment.NewLine + "  (none)")),
            C("errors", errors,
                Log("already exists")),
            C("subgraph", subgraph,
                Log("addsubgraph block"),
                Log("cannot reference itself"),
                Desc(parent, "in  Rate : Single = 64  <- O"),
                Desc(parent, ".Y")),
            C("unlink_removeop", t21Build,
                Desc(t21, "in  Rate : Single = 64"),
                Desc(t21, "in  Rate : Single = 64  <-", not: true)),
            C("rollback", t21Build + S($"set Spawn \"Constant Spawn Rate\" Rate=999", "param float \"Junk\" 1", "set Spawn \"NoSuchBlock\" Rate=1"),
                Log("rolled back"),
                Desc(t21, "in  Rate : Single = 64"),
                Desc(t21, "'Junk'", not: true)),
            C("flow", t21Build + S("addctx VFXPlanarPrimitiveOutput o2", "linkflow Update #o2", "unlinkflow Update #o2", "removectx #o2", "save"),
                Log("unlinked flow"),
                Log("removed context")),
            C("clipboard_operators", clipOps,
                DescCount(clipA, "b : Single = 5", 2),
                Desc(clipB, "'K' : Single = 3")),
            C("clipboard_contexts", clipContexts,
                DescCount(clip2A, "type=Init", 2),
                Desc(clip2A, "A : Single = 2")),
            C("clipboard_blocks", clipBlocks,
                Desc(clip2A, "dragCoefficient : Single = 2.5")),
            C("tosubgraph", toSubgraph,
                Log("inputs=[K] outputs=[Rate]"),
                Desc(conv, "in  Rate : Single = 64  <- O"),
                Desc(conv, ".Rate"),
                Desc(convSub, "output 'Rate' : Single"),
                Desc(convSub, "<- O")),
            C("dataspace_and_op_by_type", S($"copy {Src} {Dir}/Space.vfx", "dataspace Init World", "addop Multiply m1",
                    "setin Op:Multiply.b 3", "link2 O:Multiply \"B:Spawn/Constant Spawn Rate/Rate\"", "save"),
                Log("dataspace Init = World"),
                Log("ERROR", not: true),
                Desc($"{Dir}/Space.vfx", "in  Rate : Single = 64  <- O"),
                Desc($"{Dir}/Space.vfx", "b : Single = 3")),
            C("describe_cull_mode", S($"copy {Src} {Dir}/Cull.vfx", "setting Output cullMode=Off", "save"),
                Desc($"{Dir}/Cull.vfx", "cullMode=Off")),
            C("describe_world_slot", S($"copy {Src} {Dir}/WorldSlot.vfx", "addblock Update Gravity", "space Update \"Gravity\" Force World", "save"),
                Desc($"{Dir}/WorldSlot.vfx", "Force : Vector [World]")),
            new Case { Name = "property_hold", Code = () =>
                {
                    var go = new GameObject("VfxSelfTestHold");
                    try
                    {
                        var vfx = go.AddComponent<VisualEffect>();
                        vfx.visualEffectAsset = AssetDatabase.LoadAssetAtPath<VisualEffectAsset>(bb);
                        var hold = go.AddComponent<VfxPropertyHold>();
                        hold.SetFloat("Rate", 7);
                        float set = vfx.GetFloat("Rate");
                        vfx.ResetOverride("Rate");   // what disabling + enabling the VisualEffect does to a runtime value
                        float dropped = vfx.GetFloat("Rate");
                        hold.Apply();                // what LateUpdate does every frame
                        return $"hold: set={set} dropped={dropped} after={vfx.GetFloat("Rate")}";
                    }
                    finally { UnityEngine.Object.DestroyImmediate(go); }
                },
                Checks = new[] { Log("set=7 dropped=120 after=7") } }
        }.Concat(fixes).ToArray();
    }

    static string S(params string[] lines) => string.Join("\n", lines);
    static Check Log(string want, bool not = false) => new Check { From = "log", Want = want, Not = not };
    static Check Desc(string asset, string want, bool not = false) => new Check { From = "describe", Asset = asset, Want = want, Not = not };
    static Check DescCount(string asset, string want, int count) => new Check { From = "describe", Asset = asset, Want = want, Count = count };
    static Case C(string name, string script, params Check[] checks) => new Case { Name = name, Script = script, Checks = checks };

    static string DescribeCached(Dictionary<string, string> cache, string asset)
    {
        if (!cache.TryGetValue(asset, out var text))
        {
            text = VfxGraphTool.Describe(asset, true);
            cache[asset] = text;
        }
        return text;
    }

    static int Occurrences(string text, string want)
    {
        int n = 0, i = 0;
        while (i < text.Length && (i = text.IndexOf(want, i, StringComparison.Ordinal)) >= 0)
        {
            n++;
            i += Math.Max(1, want.Length);
        }
        return n;
    }

    static string Flat(string s) => s.Replace("\r", "").Replace("\n", "\\n");

    static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        int slash = path.LastIndexOf('/');
        if (slash > 0) EnsureFolder(path.Substring(0, slash));
        AssetDatabase.CreateFolder(path.Substring(0, slash), path.Substring(slash + 1));
    }
}
