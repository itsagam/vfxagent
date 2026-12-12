"""Op scripts and graph checks from Python, for scripts that build VFX Graphs with vfxagent. `editor` is anything whose
eval(code, timeout) runs C# statements in the editor (`unity command script eval`) and gives the string they return,
such as the unity-editor skill's unity.Editor.

    report = vfxops.apply(editor, script)        # VfxGraphOps.Apply: the per-line report
    report = vfxops.apply_later(editor, script)  # the same on a later editor tick, for a script longer than an eval
    vfxops.failures(report)                      # its lines that failed or stopped it
    vfxops.describe(editor, graph)               # VfxGraphTool.Describe's dump
    compiled, gpu = vfxops.check(editor, graph)  # a compile like the importer's, and gpucheck

From the shell, on the running editor of the Unity project PROJECT (the unity CLI's script eval):

    python vfxops.py apply SCRIPT --project PROJECT [--later]
    python vfxops.py describe GRAPH --project PROJECT
    python vfxops.py check GRAPH --project PROJECT

Standard library only.
"""
import argparse
import json
import os
import shutil
import subprocess
import sys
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


def apply_later(editor, script, seconds=1800):
    """apply on a later editor tick (VfxGraphOps.ApplyToFile), for a script that runs longer than an eval may: its
    report, or "no report" when none came within `seconds`."""
    with tempfile.NamedTemporaryFile("w", suffix=".ops", delete=False, encoding="utf-8") as f:
        f.write(script)
    try:
        return _later(editor, 'return VfxGraphOps.ApplyToFile(System.IO.File.ReadAllText(@"%s"), @"%%s");' % _forward(f.name), seconds)
    finally:
        _remove(f.name)


def describe(editor, graph):
    """VfxGraphTool.Describe's readable dump of a graph (an asset path), uncompiled."""
    return editor.eval('return VfxGraphTool.Describe(@"%s", compile:false);' % graph, 300)


def _later(editor, call, seconds):
    """Schedules a job that writes its report on a later editor tick (call, its report's path at %s) and waits for the
    report: its text, or "no report" when none came within `seconds`."""
    report = os.path.join(tempfile.gettempdir(), "vfxops_%d_%d.txt" % (os.getpid(), time.monotonic_ns()))
    _remove(report)
    editor.eval(call % _forward(report), 120)
    for _ in range(seconds):
        if os.path.exists(report):
            break
        time.sleep(1)
    try:
        with open(report, encoding="utf-8") as f:
            return f.read()
    except FileNotFoundError:
        return "no report"
    finally:
        _remove(report)


def failures(report):
    """The lines of a report that failed or stopped its script."""
    return [line for line in report.splitlines() if "ERROR" in line or "stopped" in line]


def check(editor, graph, seconds=90):
    """Compiles a graph as its importer does, then checks its GPU shaders: the compile report (or "no report" when
    none came within `seconds`) and gpucheck's report."""
    compiled = _later(editor, 'VfxGraphTool.CompileReportToFile("%s", @"%%s"); return "scheduled";' % graph, seconds)
    return compiled, apply(editor, 'open "%s"\ngpucheck\n' % graph)


class UnityCli:
    """The editor for the command line: the running editor of a Unity project, through the unity CLI's script eval."""

    def __init__(self, project):
        self.cli = shutil.which("unity") or sys.exit("the unity CLI is not on PATH")
        self.project = project

    def eval(self, code, timeout):
        with tempfile.NamedTemporaryFile("w", suffix=".cs", delete=False, encoding="utf-8") as f:
            f.write(code)
        try:
            done = subprocess.run([self.cli, "command", "script", "eval", "--file", _forward(f.name), "--result-only", "--timeout",
                                   str(timeout), "--project-path", self.project], capture_output=True, encoding="utf-8",
                                  errors="replace", timeout=timeout + 60)
        finally:
            _remove(f.name)
        out = (done.stdout or "") + (done.stderr or "")
        try:
            return json.loads(out)
        except ValueError:
            return out


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("cmd", choices=["apply", "describe", "check"])
    ap.add_argument("target", help="apply: an op script file; describe and check: a graph's asset path")
    ap.add_argument("--project", required=True, help="the Unity project whose running editor does it")
    ap.add_argument("--later", action="store_true", help="apply on a later editor tick, for a script longer than an eval")
    a = ap.parse_args()
    editor = UnityCli(a.project)
    if a.cmd == "apply":
        with open(a.target, encoding="utf-8") as f:
            report = (apply_later if a.later else apply)(editor, f.read())
        print(report)
        sys.exit(1 if failures(report) else 0)
    if a.cmd == "describe":
        print(describe(editor, a.target))
    else:
        print(*check(editor, a.target), sep=chr(10) * 2)


if __name__ == "__main__":
    main()
