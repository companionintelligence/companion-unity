#!/usr/bin/env python3
"""Checks that code stripping leaves every start-up method of ours in the players that list it:

    python3 tools/test_start_up_assemblies.py

Unity lists each [RuntimeInitializeOnLoadMethod] in the package, but managed code stripping first drops an assembly that no
scene, no asset and no other code uses, start-up method and all, and says nothing: Scan's Quest release had no Space Setup
button that way (2026-12-30). Such an assembly needs [assembly: AlwaysLinkAssembly]
(https://docs.unity3d.com/ScriptReference/Scripting.AlwaysLinkAssemblyAttribute.html).

This reads the sources for all 21 builds and needs no Unity. A reference in an .asmdef counts as a use, so an assembly that
is named but never called passes here; the builder then finds it in the finished package (Companion.Build.StartUpCode). The
attribute itself counts only outside every #if.
"""
import json
import os
import re
import sys
import tempfile
import unittest

sys.dont_write_bytecode = True  # no __pycache__ beside the tools
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

# DeviceCatalog's product and device ids, as each build's two defines name them, and the devices' platforms as .asmdef
# files do.
PRODUCTS = ("SCAN", "AVATAR", "COMPASS")
DEVICES = {"QUEST3": "Android", "PICO4PRO": "Android", "AURA": "Android", "STEAMFRAME": "Android", "ANDROID": "Android",
           "IOS": "iOS", "MACOS": "macOSStandalone"}

# Both are looked for in the code alone (code_of).
START_UP = re.compile(r"\[[^\]]*\bRuntimeInitializeOnLoadMethod(?:Attribute)?\b")
ALWAYS_LINKED = re.compile(r"\[\s*assembly\s*:[^\]]*\bAlwaysLinkAssembly(?:Attribute)?\b")
STRING_OR_COMMENT = re.compile(r"""(\$?@\$?"(?:[^"]|"")*"|"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])+')|//[^\n]*|/\*.*?\*/""", re.S)
CONDITION = re.compile(r"\s*#\s*(if|endif)\b")
SCRIPT = re.compile(rb"m_Script: \{fileID: 11500000, guid: ([0-9a-f]{32})")
GUID = re.compile(r"^guid: ([0-9a-f]{32})", re.M)


def code_of(text):
    """C# without its comments, and with every string empty."""
    return STRING_OR_COMMENT.sub(lambda found: '""' if found.group(1) else " ", text)


def unconditional(code):
    """The lines outside every #if: one inside may be for the Editor only, and then the player lacks what it says."""
    depth, lines = 0, []
    for line in code.splitlines():
        condition = CONDITION.match(line)
        if condition:
            depth += 1 if condition.group(1) == "if" else -1
        elif depth == 0:
            lines.append(line)
    return "\n".join(lines)


class Assembly:
    """One .asmdef, and what its scripts say."""

    def __init__(self, definition):
        self.definition = definition
        self.name = definition["name"]
        self.starts_up = self.always_linked = False
        self.scripts = set()

    def in_player(self, product, device):
        """Whether this build compiles the assembly, with the packages its version defines ask for installed."""
        platforms, excluded = self.definition.get("includePlatforms"), self.definition.get("excludePlatforms")
        if platforms and DEVICES[device] not in platforms or excluded and DEVICES[device] in excluded:
            return False
        defines = {"COMPANION_PRODUCT_" + product, "COMPANION_DEVICE_" + device}
        defines.update(v["define"] for v in self.definition.get("versionDefines") or [])
        return all(any((term.strip().lstrip("!") in defines) != term.strip().startswith("!") for term in constraint.split("||"))
                   for constraint in self.definition.get("defineConstraints") or [])


def read(root):
    """The project's own assemblies, and the ids of the scripts that its scenes, prefabs and assets hold."""
    assemblies, used, owners = [], set(), {}
    for top in ("Assets", "Packages"):
        for folder, folders, files in os.walk(os.path.join(root, top)):
            folders[:] = [f for f in folders if not f.endswith("~") and not f.startswith(".")]  # as Unity does
            owner = owners.get(os.path.dirname(folder))  # the nearest .asmdef at or above a script owns it
            for name in files:
                if name.endswith(".asmdef"):
                    with open(os.path.join(folder, name), encoding="utf-8-sig") as f:
                        owner = Assembly(json.load(f))
                    assemblies.append(owner)
            owners[folder] = owner
            for name in files:
                path = os.path.join(folder, name)
                if owner and name.endswith((".cs", ".cs.meta")):
                    with open(path, encoding="utf-8-sig") as f:
                        text = f.read()
                    owner.scripts.update(GUID.findall(text) if name.endswith(".meta") else ())
                    if "RuntimeInitializeOnLoadMethod" in text or "AlwaysLinkAssembly" in text:
                        code = code_of(text)
                        owner.starts_up = owner.starts_up or bool(START_UP.search(code))
                        owner.always_linked = owner.always_linked or bool(ALWAYS_LINKED.search(unconditional(code)))
                elif name.endswith((".unity", ".prefab", ".asset")):
                    with open(path, "rb") as f:
                        used.update(guid.decode() for guid in SCRIPT.findall(f.read()))
    return assemblies, used


def stripped(root):
    """The builds that lose each assembly with a start-up method: {assembly: ["scan/quest3", ...]}."""
    assemblies, used = read(root)
    lost = {}
    for product in PRODUCTS:
        for device in DEVICES:
            player = {a.name: a for a in assemblies if a.in_player(product, device)}
            # What the linker starts from, then everything that refers to.
            waiting = [a.name for a in player.values() if a.always_linked or a.scripts & used]
            kept = set()
            while waiting:
                name = waiting.pop()
                if name in player and name not in kept:
                    kept.add(name)
                    waiting += player[name].definition.get("references") or []
            for name in player:
                if player[name].starts_up and name not in kept:
                    lost.setdefault(name, []).append((product + "/" + device).lower())
    return lost


class ProjectTests(unittest.TestCase):
    def test_every_start_up_method_is_in_the_players_that_list_it(self):
        self.assertEqual({}, stripped(ROOT), "nothing in these builds uses the assembly, so code stripping drops it with its "
                                             "start-up method: add [assembly: AlwaysLinkAssembly] to it")

    def test_the_projects_start_up_methods_are_found(self):
        # Core's, which every app needs: were none found, the test above would pass for nothing.
        assemblies, used = read(ROOT)
        core = next(a for a in assemblies if a.name == "Companion.Core")
        self.assertTrue(core.starts_up)
        self.assertTrue(core.scripts & used, "the scenes hold Core's scripts")
        self.assertTrue(all(core.in_player(p, d) for p in PRODUCTS for d in DEVICES))


class StrippedTests(unittest.TestCase):
    """A made-up project: Scan's app, whose script the scene holds, and an Extras assembly with a start-up method."""

    def lost(self, extras="", app=(), extra_files=None, **definition):
        files = {
            "Assets/Scan.unity": "  m_Script: {fileID: 11500000, guid: " + "a" * 32 + ", type: 3}\n",
            "Assets/App/App.asmdef": json.dumps({"name": "App", "references": list(app)}),
            "Assets/App/App.cs": "class App {}",
            "Assets/App/App.cs.meta": "fileFormatVersion: 2\nguid: " + "a" * 32,
            "Packages/p/Extras/Extras.asmdef": json.dumps({"name": "Extras", **definition}),
            "Packages/p/Extras/Inner/Extras.cs": "class Extras\n{\n    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType"
                                                 ".AfterSceneLoad)]\n    static void Register() {}\n}\n",
            "Packages/p/Extras/AssemblyInfo.cs": extras,
        }
        files.update(extra_files or {})
        with tempfile.TemporaryDirectory() as root:
            for path, text in files.items():
                os.makedirs(os.path.dirname(os.path.join(root, path)), exist_ok=True)
                with open(os.path.join(root, path), "w", encoding="utf-8") as f:
                    f.write(text)
            return stripped(root)

    def test_an_assembly_nothing_uses_is_dropped_from_every_build(self):
        self.assertEqual(21, len(self.lost()["Extras"]))

    def test_a_line_that_the_player_does_not_compile_does_not_keep_it(self):
        line = "[assembly: AlwaysLinkAssembly]\n"
        for extras in ("// Needs " + line, "/*\n" + line + "*/\n", 'class A { const string Hint = @"\n' + line + '"; }\n',
                       "#if UNITY_EDITOR\n" + line + "#endif\n", "#if A\n#if B\n#endif\n" + line + "#endif\n"):
            with self.subTest(extras=extras):
                self.assertIn("Extras", self.lost(extras=extras))

    def test_only_the_builds_that_compile_it_count(self):
        quest = ["COMPANION_PRODUCT_SCAN || UNITY_EDITOR", "COMPANION_DEVICE_QUEST3 || UNITY_EDITOR"]
        self.assertEqual({"Extras": ["scan/quest3"]}, self.lost(includePlatforms=["Android", "Editor"], defineConstraints=quest))
        self.assertEqual({}, self.lost(includePlatforms=["iOS"], defineConstraints=quest))
        self.assertEqual({}, self.lost(includePlatforms=["Editor"]))
        self.assertEqual({}, self.lost(defineConstraints=["UNITY_INCLUDE_TESTS"]))
        self.assertEqual(18, len(self.lost(defineConstraints=["!COMPANION_DEVICE_IOS"])["Extras"]))
        # One that needs an optional package counts as if the package were there.
        self.assertIn("Extras", self.lost(defineConstraints=["SDK"], versionDefines=[{"name": "sdk", "define": "SDK"}]))

    def test_the_attribute_or_a_use_keeps_it(self):
        self.assertEqual({}, self.lost(extras="using UnityEngine.Scripting;\n\n[assembly: AlwaysLinkAssembly]\n"))
        self.assertEqual({}, self.lost(extras="[assembly: UnityEngine.Scripting.AlwaysLinkAssembly]\n"))
        # Behind another attribute or a comment, and after a condition that has ended.
        self.assertEqual({}, self.lost(extras='[assembly: AssemblyTitle("https://a.example/*")] [assembly: AlwaysLinkAssembly]\n'))
        self.assertEqual({}, self.lost(extras="[assembly: Preserve,\n    AlwaysLinkAssembly]\n"))
        self.assertEqual({}, self.lost(extras="#if A\nusing B;\n#endif\n/* Kept. */ [assembly: AlwaysLinkAssembly] // Extras\n"))
        self.assertEqual({}, self.lost(app=["Extras"]))

    def test_a_use_by_an_assembly_that_is_dropped_itself_does_not(self):
        bridge = {"Packages/p/Bridge/Bridge.asmdef": json.dumps({"name": "Bridge", "references": ["Extras"]})}
        self.assertIn("Extras", self.lost(extra_files=bridge))
        self.assertEqual({}, self.lost(extra_files=bridge, app=["Bridge"]))


if __name__ == "__main__":
    unittest.main()
