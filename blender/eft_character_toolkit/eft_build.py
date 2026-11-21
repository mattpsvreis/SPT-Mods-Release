"""Builds the mod from Blender: runs the EFT Character Toolkit's Unity tools in batch mode (no Unity window) on the
WTT-SDK project, after installing or updating those tools in it."""
import glob
import json
import os
import re
import shutil
import subprocess
import time

ADDON_DIR = os.path.dirname(os.path.abspath(__file__))
BUNDLED_UNITY = os.path.join(ADDON_DIR, "unity_tools", "EFTCharacterToolkit")
TOOLS_IN_PROJECT = os.path.join("Assets", "EFTCharacterToolkit")
EXPORTS_IN_PROJECT = "ECT Exports"       # under Assets
UNITY_VERSION = "2022.3"

TRADERS = ("RAGMAN", "PRAPOR", "THERAPIST", "SKIER", "PEACEKEEPER", "MECHANIC", "JAEGER", "FENCE", "REF", "BADGER")


_FOUND = {}


def find_unity(refresh=False):
    """The newest Unity 2022.3 editor installed through Unity Hub (2022.3.43f1 first: the WTT-SDK's), or "".
    Cached: the panel asks on every redraw."""
    if refresh or "exe" not in _FOUND:
        _FOUND["exe"] = _find_unity()
    return _FOUND["exe"]


def _find_unity():
    roots = [os.path.join(os.environ.get(v, ""), "Unity", "Hub", "Editor") for v in ("ProgramFiles", "ProgramW6432")]
    found = []
    for r in roots:
        found += glob.glob(os.path.join(r, UNITY_VERSION + ".*", "Editor", "Unity.exe"))
    found = sorted(set(found), key=lambda p: (("2022.3.43f1" in p), p), reverse=True)
    return found[0] if found else ""


def project_problem(proj):
    """Why `proj` is not a usable WTT-SDK project, or ""."""
    if not proj:
        return "Set your WTT-SDK Unity project folder"
    pv = os.path.join(proj, "ProjectSettings", "ProjectVersion.txt")
    if not os.path.isfile(pv):
        return "Not a Unity project (no ProjectSettings): pick the WTT-SDK project folder"
    try:
        ver = open(pv, encoding="utf-8", errors="replace").read()
    except OSError as e:
        return str(e)
    if UNITY_VERSION not in ver:
        return "Not a Unity 2022.3 project: pick the WTT-SDK project folder"
    if not os.path.isdir(os.path.join(proj, "Assets", "Scripts")):
        return "No Assets/Scripts: this does not look like the WTT-SDK project"
    return ""


def project_open(proj):
    """True while the project is open in a Unity window (it holds Temp/UnityLockfile)."""
    lf = os.path.join(proj, "Temp", "UnityLockfile")
    if not os.path.exists(lf):
        return False
    tmp = lf + ".ect"
    try:
        os.rename(lf, tmp)        # fails while Unity has the file open
    except OSError:
        return True
    try:
        os.rename(tmp, lf)
    except OSError:
        pass
    return False


def _version_in(cs_file):
    try:
        m = re.search(r'Version\s*=\s*"([^"]+)"', open(cs_file, encoding="utf-8").read())
        return m.group(1) if m else ""
    except OSError:
        return ""


def tools_status(proj):
    """(installed version or "", bundled version or "")."""
    inst = _version_in(os.path.join(proj, TOOLS_IN_PROJECT, "Editor", "ECTVersion.cs")) if proj else ""
    bund = _version_in(os.path.join(BUNDLED_UNITY, "Editor", "ECTVersion.cs"))
    return inst, bund


def install_tools(proj):
    """Copies the Unity tools that come with the add-on into the project when missing or a different version.
    Returns a log line, or raises RuntimeError."""
    inst, bund = tools_status(proj)
    if not bund:
        if inst:
            return f"Unity tools v{inst} already in the project"
        raise RuntimeError("The Unity tools are not in the project and the add-on has no copy: run "
                           "INSTALL_UNITY_TOOLS.bat once (or INSTALL_BLENDER_ADDON.bat, which includes them)")
    if inst == bund:
        return f"Unity tools v{inst} up to date"
    dst = os.path.join(proj, TOOLS_IN_PROJECT)
    shutil.copytree(BUNDLED_UNITY, dst, dirs_exist_ok=True,
                    ignore=shutil.ignore_patterns(".*", "__pycache__", "*.pyc"))
    return f"Installed the Unity tools v{bund} into the project" + (f" (was v{inst})" if inst else "")


def export_dir(proj):
    return os.path.join(proj, "Assets", EXPORTS_IN_PROJECT)


class Build:
    """One Unity batch run. Poll with .poll(); .lines holds the result."""

    def __init__(self, unity, proj, model, settings):
        self.proj, self.model = proj, model
        work = os.path.join(proj, "Library", "EFTCharacterToolkit")
        os.makedirs(work, exist_ok=True)
        self.settings_file = os.path.join(work, "blender_settings.json")
        self.log_file = os.path.join(work, "blender_build_log.txt")
        self.editor_log = os.path.join(work, "blender_unity_editor.log")
        for f in (self.log_file,):
            if os.path.exists(f):
                os.remove(f)
        with open(self.settings_file, "w", encoding="utf-8") as f:
            json.dump(settings, f, indent=2)
        rel = "Assets/" + EXPORTS_IN_PROJECT + "/" + model + "/" + model + ".fbx"
        args = [unity, "-batchmode", "-projectPath", proj, "-executeMethod", "EFTCharacterToolkit.ECTWindow.BatchBuild",
                "-ectModels", rel, "-ectSettings", self.settings_file, "-ectLog", self.log_file, "-logFile", self.editor_log]
        flags = getattr(subprocess, "CREATE_NO_WINDOW", 0)
        self.proc = subprocess.Popen(args, creationflags=flags)
        self.start = time.time()
        self.lines = []
        self.ok = None

    @property
    def elapsed(self):
        return time.time() - self.start

    def running(self):
        return self.proc.poll() is None

    def cancel(self):
        if self.running():
            self.proc.kill()
        self.ok = False
        self.lines = ["Cancelled."]

    def finish(self):
        """Reads the result once Unity has exited."""
        code = self.proc.poll()
        lines = []
        if os.path.exists(self.log_file):
            lines = [l.rstrip() for l in open(self.log_file, encoding="utf-8", errors="replace") if l.strip()]
        if not lines:
            # Unity stopped before the toolkit ran: usually compile errors or a licence problem
            tail = []
            if os.path.exists(self.editor_log):
                tail = [l.rstrip() for l in open(self.editor_log, encoding="utf-8", errors="replace")]
            errs = [l for l in tail if re.search(r"error CS\d+|Scripts have compiler errors|licen[cs]e|executeMethod", l, re.I)]
            lines = ["Unity stopped before the build ran (exit code %s)." % code] + errs[:12] + \
                    ["Full Unity log: " + self.editor_log]
        self.ok = code == 0 and lines[-1] == "OK"
        self.lines = [l for l in lines if l not in ("OK", "FAILED")]
        return self.ok
