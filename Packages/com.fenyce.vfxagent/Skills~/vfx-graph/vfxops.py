"""Op scripts and graph checks from Python, for scripts that build VFX Graphs with vfxagent. `editor` is anything whose
eval(code, timeout) runs C# statements in the editor (`unity command script eval`) and gives the string they return,
such as the unity-editor skill's unity.Editor.

    report = vfxops.apply(editor, script)        # VfxGraphOps.Apply: the per-line report
    vfxops.failures(report)                      # its lines that failed or stopped it
    compiled, gpu = vfxops.check(editor, graph)  # a compile like the importer's, and gpucheck

Standard library only.
"""
import os
import tempfile
import time

APPLY = ('if (UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode) return "ERROR play mode"; '
         'return VfxGraphOps.Apply(System.IO.File.ReadAllText(@"%s"));')


def _forward(path):
    return os.path.abspath(path).replace("\\", "/")


def _remove(path):
    """Deletes a temporary file; Windows may hold it a moment after the editor reads it, and a leftover does no harm."""
    for _ in range(10):
        try:
            os.unlink(path)
            return
        except FileNotFoundError:
            return
        except OSError:
            time.sleep(0.2)


def apply(editor, script, timeout=900):
    """Applies an op script and gives its per-line report. A failing line stops it and rolls the graph back to its last
    checkpoint; the editor refuses it in Play mode."""
    with tempfile.NamedTemporaryFile("w", suffix=".ops", delete=False, encoding="utf-8") as f:
        f.write(script)
    try:
        return editor.eval(APPLY % _forward(f.name), timeout)
    finally:
        _remove(f.name)


def failures(report):
    """The lines of a report that failed or stopped its script."""
    return [line for line in report.splitlines() if "ERROR" in line or "stopped" in line]


def check(editor, graph, seconds=90):
    """Compiles a graph as its importer does, then checks its GPU shaders: the compile report (or "no compile report"
    when none came within `seconds`) and gpucheck's report."""
    report = os.path.join(tempfile.gettempdir(), "vfxops_compile_%d.txt" % os.getpid())
    _remove(report)
    editor.eval('VfxGraphTool.CompileReportToFile("%s", @"%s"); return "scheduled";' % (graph, _forward(report)), 120)
    for _ in range(seconds):
        if os.path.exists(report):
            break
        time.sleep(1)
    try:
        with open(report, encoding="utf-8") as f:
            compiled = f.read()
    except FileNotFoundError:
        compiled = "no compile report"
    _remove(report)
    return compiled, apply(editor, 'open "%s"\ngpucheck\n' % graph)
