#!/usr/bin/env python3
"""Runs the shell of the workflows' steps, and checks what the workflows declare.

    python3 -I -B -m unittest discover -s tools/ci -p 'test_*.py'
"""
import os
import re
import shutil
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import stubs  # noqa: E402
from test_android import BADGING, SECRETS, elf, package, player  # noqa: E402

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
WORKFLOWS = os.path.join(ROOT, ".github", "workflows")
# macOS runners and Macs run the steps with bash 3.2.
BASH = "/bin/bash"
CHECK = "Check 16 KB pages, store rules and the signature"


def indent(line):
    return len(line) - len(line.lstrip())


def read_workflow(workflow):
    with open(os.path.join(WORKFLOWS, workflow), encoding="utf-8") as f:
        return f.read().splitlines()


def job_names(workflow):
    lines = read_workflow(workflow)
    under_jobs = lines[lines.index("jobs:") + 1:]
    return [l.strip()[:-1] for l in under_jobs if indent(l) == 2 and l.endswith(":") and not l.lstrip().startswith("#")]


def job(workflow, name):
    """The lines of job NAME of WORKFLOW."""
    lines = read_workflow(workflow)
    if "  %s:" % name not in lines:
        raise AssertionError("%s has no job %s" % (workflow, name))
    start = lines.index("  %s:" % name)
    end = start + 1
    while end < len(lines) and (not lines[end].strip() or indent(lines[end]) >= 4):
        end += 1
    return lines[start:end]


def condition(workflow, name):
    """A job's own `if:`; empty when it has none, and GitHub's success() decides."""
    return next((l.strip()[4:] for l in job(workflow, name) if indent(l) == 4 and l.strip().startswith("if: ")), "")


def steps(job_lines):
    """The lines of each step of a job."""
    found, inside = [], False
    for line in job_lines:
        if line.startswith("      - "):
            found.append([line])
            inside = True
        elif inside and (not line.strip() or indent(line) >= 8):
            found[-1].append(line)
        else:
            inside = False
    return found


def step(workflow, job_name, step_name):
    for lines in steps(job(workflow, job_name)):
        if lines[0].strip() == "- name: " + step_name:
            return lines
    raise AssertionError("job %s of %s has no step %r" % (job_name, workflow, step_name))


def uploads(workflow, name):
    """The upload-artifact steps of a job."""
    return [s for s in steps(job(workflow, name)) if "actions/upload-artifact@" in s[0]]


def permissions(job_lines):
    """The scopes of a job's own `permissions:` block."""
    found = []
    for line in job_lines[job_lines.index("    permissions:") + 1:]:
        if line.strip() and indent(line) <= 4:
            break
        if line.strip() and not line.lstrip().startswith("#"):
            found.append(line.strip())
    return found


def script(step_lines):
    """The script of a step's `run: |` block, as the runner writes it to a file."""
    for number, line in enumerate(step_lines):
        if line.strip() == "run: |":
            body = []
            for following in step_lines[number + 1:]:
                if following.strip() and indent(following) <= indent(line):
                    break
                body.append(following)
            width = min(indent(l) for l in body if l.strip())
            return "\n".join(l[width:] for l in body) + "\n"
    raise AssertionError("no run block in " + step_lines[0].strip())


class Shell(unittest.TestCase):
    """Runs a step's script as the runner does (bash -e), with its environment, in a temporary folder."""

    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.dir = tmp.name

    def path(self, *parts):
        return os.path.join(self.dir, *parts)

    def write(self, relative, data="x"):
        path = self.path(relative)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as f:
            f.write(data)
        return path

    def read(self, relative):
        path = self.path(relative)
        if not os.path.exists(path):
            return ""
        with open(path, encoding="utf-8") as f:
            return f.read()

    def run_script(self, text, env, search="/usr/bin:/bin"):
        file = self.write("step.sh", text)
        environ = {"PATH": search, "HOME": self.dir, "RUNNER_TEMP": self.dir, "GITHUB_OUTPUT": self.path("output"),
                   "GITHUB_STEP_SUMMARY": self.path("summary")}
        environ.update(env)
        result = subprocess.run([BASH, "-e", file], env=environ, cwd=self.dir, stdout=subprocess.PIPE,
                                stderr=subprocess.STDOUT)
        return result.returncode, result.stdout.decode("utf-8", "replace")


class Conditions(unittest.TestCase):
    """signing_secrets is skipped when sign is off, and editmode when the tests are off. GitHub's default success() would
    then skip the jobs after them, the legs' jobs too, so each says itself when it runs."""

    def test_jobs_after_a_skipped_one_say_when_they_run(self):
        self.assertEqual(["signing_secrets", "plan", "editmode", "build"], job_names("unity.yml")[:4])
        later = [("unity.yml", n) for n in job_names("unity.yml") if n != "signing_secrets"]
        later += [("unity-leg.yml", n) for n in job_names("unity-leg.yml")]
        for workflow, name in later:
            self.assertRegex(condition(workflow, name), r"(!cancelled|always)\(\)", "%s %s" % (workflow, name))

    def test_what_each_waits_for(self):
        self.assertEqual("${{ !cancelled() && (needs.signing_secrets.result == 'success' || "
                         "needs.signing_secrets.result == 'skipped') }}", condition("unity.yml", "plan"))
        self.assertEqual("${{ !cancelled() && needs.plan.result == 'success' && inputs.tests }}",
                         condition("unity.yml", "editmode"))


class Pins(unittest.TestCase):
    def test_other_publishers_actions_run_at_a_commit(self):
        # A tag can be moved to other code. GitHub's own actions (actions/) are used by version tag.
        used = []
        for workflow in sorted(os.listdir(WORKFLOWS)):
            for line in read_workflow(workflow):
                found = re.match(r" *(?:- )?uses: *([^@ ]+)@(.*)$", line)
                if found and not found.group(1).startswith("actions/"):
                    used.append(found.groups())
        self.assertEqual(["game-ci/unity-builder", "game-ci/unity-test-runner"], sorted(name for name, _ in used))
        for name, ref in used:
            # The commit, then the release it was taken from.
            self.assertRegex(ref, r"^[0-9a-f]{40} # v[0-9]+\.[0-9]+\.[0-9]+$", name)

    def test_the_test_runner_runs_a_pinned_cli(self):
        # game-ci/unity-test-runner downloads the game-ci CLI and runs it with the Unity credentials; its cliVersion
        # input defaults to the newest release.
        found = [s for w in ("unity.yml", "unity-leg.yml") for n in job_names(w) for s in steps(job(w, n))
                 if "game-ci/unity-test-runner@" in s[0]]
        self.assertEqual(1, len(found))
        pins = [l.strip() for l in found[0] if l.strip().startswith("cliVersion:")]
        self.assertEqual(1, len(pins), "the test runner has no cliVersion")
        self.assertRegex(pins[0], r"^cliVersion: v[0-9]+\.[0-9]+\.[0-9]+$")


class HandOver(unittest.TestCase):
    """Unity's output goes from a leg's Unity job to its packaging job as a run artifact, and for iPhone it is the whole
    Xcode export, engine files included."""

    def test_kept_one_day(self):
        found = [s for s in uploads("unity-leg.yml", "unity") if "          name: ${{ steps.pack.outputs.artifact }}" in s]
        self.assertEqual(1, len(found))
        self.assertIn("          retention-days: 1", found[0])

    def test_only_the_cleanup_job_may_write_actions(self):
        for workflow, expected in (("unity.yml", ["actions: write"]), ("unity-leg.yml", [])):
            scopes = [l.strip() for l in read_workflow(workflow) if l.strip().startswith("actions:")]
            self.assertEqual(expected, scopes, workflow)
        cleanup = job("unity.yml", "cleanup")
        self.assertEqual(["actions: write"], permissions(cleanup))
        self.assertIn("    needs: build", cleanup)
        self.assertEqual("${{ always() && needs.build.result != 'skipped' }}", condition("unity.yml", "cleanup"))
        # It runs nothing from the repository or from an action.
        self.assertEqual([], [l for l in cleanup if "uses:" in l or "tools/" in l])


class Cleanup(Shell):
    """The run's last job deletes a leg's hand-over once a package of that leg exists."""

    def clean(self, names, expired=(), **config):
        jq = shutil.which("jq", path=os.pathsep.join(("/usr/bin", "/bin", os.environ.get("PATH", ""))))
        if not jq:
            self.skipTest("no jq")
        artifacts = [{"id": number, "name": name, "expired": name in expired} for number, name in enumerate(names, 1)]
        env = stubs.install(self.path("bin"), dict(config, jq=jq, artifacts=artifacts))
        env.update(PATH=self.path("bin") + ":/usr/bin:/bin", GH_TOKEN="token", GITHUB_REPOSITORY="owner/repository",
                   GITHUB_RUN_ID="1234")
        code, out = self.run_script(script(step("unity.yml", "cleanup", "Delete the consumed Unity outputs")), env)
        listed, deleted = [], []
        for call in stubs.calls(env):
            if "--method" not in call["args"]:
                listed.append(call["args"][call["args"].index("--paginate") + 1])
                continue
            self.assertEqual("DELETE", stubs.after(call["args"], "--method"))
            number = int(call["args"][-1].rsplit("/", 1)[1])
            self.assertEqual("repos/owner/repository/actions/artifacts/%d" % number, call["args"][-1])
            deleted.append(names[number - 1])
        self.assertEqual(["repos/owner/repository/actions/runs/1234/artifacts?per_page=100"], listed)
        return code, out, deleted

    def test_deletes_what_a_package_consumed(self):
        names = [
            "unity-scan-quest3-1234-1", "companion-scan-quest3-apk-debug-signed-no-burst-1",
            # Packaging failed, so the job can still be run again.
            "unity-scan-ios-1234-1", "companion-scan-ios-unsigned-failed-1",
            # No package at all.
            "unity-avatar-macos-1234-1",
            # The packaging job run again on the first attempt's hand-over, and this time it worked.
            "unity-compass-aura-1234-1", "companion-compass-aura-aab-debug-signed-signing-failed-no-burst-1",
            "companion-compass-aura-aab-signed-2",
            # The whole leg run again, and its packaging failed: an earlier attempt's package did not consume this one.
            "unity-avatar-quest3-1234-2", "companion-avatar-quest3-apk-signed-1",
            "companion-avatar-quest3-apk-signed-failed-checks-2",
            # Not hand-overs.
            "editmode-results-1", "unity-failure-scan-quest3-1",
            # Expired already.
            "unity-scan-pico4pro-1234-1", "companion-scan-pico4pro-apk-debug-signed-1",
        ]
        # Pages of four: the list is read to its end.
        code, out, deleted = self.clean(names, expired=("unity-scan-pico4pro-1234-1",), page_size=4)
        self.assertEqual(0, code, out)
        self.assertEqual(["unity-scan-quest3-1234-1", "unity-compass-aura-1234-1"], deleted, out)
        for kept in ("unity-scan-ios-1234-1", "unity-avatar-macos-1234-1", "unity-avatar-quest3-1234-2"):
            self.assertIn("kept " + kept, out)

    def test_a_refused_deletion_fails_the_job_after_trying_the_rest(self):
        names = ["unity-scan-quest3-1234-1", "companion-scan-quest3-apk-signed-1",
                 "unity-scan-ios-1234-1", "companion-scan-ios-unsigned-1"]
        code, out, deleted = self.clean(names, undeletable=["unity-scan-quest3-1234-1"])
        self.assertEqual(1, code, out)
        self.assertEqual(["unity-scan-quest3-1234-1", "unity-scan-ios-1234-1"], deleted, out)
        self.assertIn("::warning::", out)

    def test_a_failed_listing_fails_the_job(self):
        code, out, deleted = self.clean([], list_fails=True)
        self.assertNotEqual(0, code, out)
        self.assertEqual([], deleted)

    def test_knows_the_names_the_legs_give(self):
        def name_of(lines, key, values):
            found = [l.strip()[len(key):] for l in lines if l.strip().startswith(key)]
            self.assertEqual(1, len(found), key)
            return re.sub(r"\$\{\{ (.+?) \}\}", lambda m: values[m.group(1)], found[0])

        pack = step("unity-leg.yml", "unity", "Check the build record and pack the output")
        names = []
        for job_name, device, label in (("android", "quest3", "debug-signed-no-burst"), ("ios", "ios", "unsigned"),
                                        ("macos", "macos", "adhoc")):
            values = {"inputs.product": "compass", "inputs.device": device, "inputs.format": "apk",
                      "github.run_id": "1234", "github.run_attempt": "1", "steps.label.outputs.label": label}
            packages = uploads("unity-leg.yml", job_name)
            self.assertEqual(1, len(packages), job_name)
            names += [name_of(pack, "NAME: ", values), name_of(packages[0], "name: ", values)]
        code, out, deleted = self.clean(names)
        self.assertEqual(0, code, out)
        self.assertEqual(names[::2], deleted, out)


class Records(Shell):
    """An Android artifact says which package each record in it describes."""

    def test_unity_record_is_named_as_unitys(self):
        self.write("unity/out/companion-scan-quest3.apk", "debug signed")
        self.write("unity/out/companion-scan-quest3.build.json", "{}")
        code, out = self.run_script(script(step("unity-leg.yml", "android", "Keep Unity's debug-signed package")),
                                    {"PRODUCT": "scan", "DEVICE": "quest3", "FORMAT": "apk"})
        self.assertEqual(0, code, out)
        self.assertEqual(["companion-scan-quest3-debug-signed.apk", "companion-scan-quest3.unity.build.json"],
                         sorted(os.listdir(self.path("package"))))


class KeyMaterial(Shell):
    """The steps that hold signing secrets unset them before starting a tool that does not need them."""

    def test_only_the_signing_scripts_see_the_secrets(self):
        holding = []
        for job_name in job_names("unity-leg.yml"):
            for lines in steps(job("unity-leg.yml", job_name)):
                secrets = [n for n in stubs.WATCHED if any(l.startswith("          %s: " % n) for l in lines)]
                if secrets:
                    holding.append((job_name, lines, secrets))
        self.assertEqual(["android", "ios", "macos"], [h[0] for h in holding])
        for job_name, lines, secrets in holding:
            env = stubs.install(self.path(job_name), {}, extra=("python3", "rm"))
            # Nothing but the stubs on PATH, so every program the step starts is recorded.
            env.update({name: "value of " + name for name in secrets}, PATH=self.path(job_name), PRODUCT="scan",
                       DEVICE="quest3", FORMAT="apk", SIGN="true", BUILD_NUMBER="7")
            code, out = self.run_script(script(lines), env)
            self.assertEqual(0, code, out)
            calls = stubs.calls(env)
            signing = [c for c in calls if c["tool"] == "python3"]
            self.assertEqual(1, len(signing), calls)
            self.assertEqual(sorted(secrets), sorted(signing[0]["env"]), job_name)
            for call in calls:
                if call is not signing[0]:
                    self.assertEqual([], call["env"], "%s starts %s with them" % (job_name, call["tool"]))


class Burst(Shell):
    """An Android package built without Burst is named so, and its signing refusal is told."""

    def label(self, sign, sign_outcome, check_outcome, burst, name="companion-scan-quest3-debug-signed.apk"):
        self.write("package/" + name)
        code, out = self.run_script(script(step("unity-leg.yml", "android", "Label the package")), {
            "PRODUCT": "scan", "DEVICE": "quest3", "FORMAT": "apk", "SIGN": sign, "SIGN_OUTCOME": sign_outcome,
            "CHECK_OUTCOME": check_outcome, "BURST": burst})
        self.assertEqual(0, code, out)
        files = sorted(os.listdir(self.path("package")))
        return self.read("output").strip().split("=", 1)[1], files

    def test_labels(self):
        self.assertEqual(("debug-signed", ["companion-scan-quest3-debug-signed.apk"]),
                         self.label("false", "skipped", "success", "true"))

    def test_unsigned_without_burst(self):
        os.makedirs(self.path("package"), exist_ok=True)
        self.assertEqual(("debug-signed-no-burst", ["companion-scan-quest3-debug-signed-no-burst.apk"]),
                         self.label("false", "skipped", "success", "false"))

    def test_signing_refused_without_burst(self):
        label, files = self.label("true", "failure", "success", "false")
        self.assertEqual("debug-signed-signing-failed-no-burst", label)
        self.assertEqual(["companion-scan-quest3-debug-signed-no-burst.apk"], files)

    def test_label_and_summary_hear_from_signing_and_checks(self):
        told = "BURST: ${{ steps.sign.outputs.burst || steps.check.outputs.burst }}"
        for name in ("Label the package", "Summary"):
            self.assertIn(told, [l.strip() for l in step("unity-leg.yml", "android", name)], name)

    def test_summary_says_why(self):
        code, out = self.run_script(script(step("unity-leg.yml", "android", "Summary")), {
            "PRODUCT": "scan", "DEVICE": "quest3", "FORMAT": "apk", "BUILD_NUMBER": "7", "SIGNING": "debug signed",
            "REASON": "sign is off", "SIGN_OUTCOME": "", "CHECK_OUTCOME": "success", "LABEL": "debug-signed-no-burst",
            "BURST": "false"})
        self.assertEqual(0, code, out)
        self.assertIn("built without Burst", self.read("summary"))


class Checks(Shell):
    """The Android checks run whenever there is a package: on the signed one with the release rules and the expected
    certificate, and otherwise, with neither, on the debug-signed one."""

    def test_runs_after_signing_failed_too(self):
        lines = step("unity-leg.yml", "android", CHECK)
        self.assertIn("        if: ${{ !cancelled() && steps.package.outcome == 'success' }}", lines)
        self.assertIn("          SIGN_OUTCOME: ${{ steps.sign.outcome }}", lines)

    def arguments(self, sign, sign_outcome):
        """What the step gives android_check.py besides the product, device and build number."""
        env = stubs.install(self.path(sign_outcome), {}, extra=("python3",))
        env.update(PATH=self.path(sign_outcome), PRODUCT="scan", DEVICE="quest3", FORMAT="apk", BUILD_NUMBER="7",
                   SIGN=sign, SIGN_OUTCOME=sign_outcome, QUEST_CERT_SHA256="ab" * 32)
        code, out = self.run_script(script(step("unity-leg.yml", "android", CHECK)), env)
        self.assertEqual(0, code, out)
        calls = stubs.calls(env)
        self.assertEqual(1, len(calls), calls)
        args = calls[0]["args"]
        self.assertEqual(["-I", "-B", "tools/ci/android_check.py"], args[:3])
        self.assertEqual(["--product", "scan", "--device", "quest3", "--build-number", "7"], args[-6:])
        return args[3:-6]

    def test_signed(self):
        self.assertEqual([self.path("package", "companion-scan-quest3-signed.apk"), "--release", "--signer", "ab" * 32],
                         self.arguments("true", "success"))

    def test_not_signed(self):
        for sign, sign_outcome in (("false", "skipped"), ("true", "failure")):
            self.assertEqual([self.path("package", "companion-scan-quest3-debug-signed.apk")],
                             self.arguments(sign, sign_outcome), sign_outcome)


class SigningFails(Shell):
    """The android job's steps from Unity's package to the label, in turn, with the repository's scripts and stand-in
    tools, in a run with sign on whose signing fails."""

    def leg(self, check_outcome, libraries, secrets=SECRETS, **config):
        """The label and the package folder's files; CHECK_OUTCOME is what the checks must come to."""
        env = stubs.install(self.path("bin"), dict(config, badging=BADGING, dn="CN=Android Debug"))
        os.chmod(self.write("bin/python3", '#!/bin/sh\nexec "%s" "$@"\n' % sys.executable), 0o755)
        os.symlink(os.path.join(ROOT, "tools"), self.path("tools"))
        os.makedirs(self.path("unity", "out"))
        unity = package(self.path("unity", "out"), "companion-scan-quest3.apk", libraries)
        stubs.add_entry(unity, stubs.SIGNATURE, stubs.DIGEST)
        self.write("unity/out/companion-scan-quest3.build.json", "{}")
        env.update(PATH=self.path("bin") + ":/usr/bin:/bin", PRODUCT="scan", DEVICE="quest3", FORMAT="apk", SIGN="true",
                   BUILD_NUMBER="7")

        def run(name, expected, **more):
            """The outputs of step NAME, which must come to EXPECTED."""
            output = self.path(name.split()[0] + "-output")
            code, out = self.run_script(script(step("unity-leg.yml", "android", name)),
                                        dict(env, GITHUB_OUTPUT=output, **more))
            self.assertEqual(expected, "success" if code == 0 else "failure", out)
            return dict(line.split("=", 1) for line in self.read(output).splitlines())

        run("Keep Unity's debug-signed package", "success")
        signing = run("Sign with the store key", "failure", **secrets)
        checks = run(CHECK, check_outcome, SIGN_OUTCOME="failure")
        label = run("Label the package", "success", SIGN_OUTCOME="failure", CHECK_OUTCOME=check_outcome,
                    BURST=signing.get("burst") or checks.get("burst", ""))
        return label["label"], sorted(os.listdir(self.path("package")))

    def kept(self, package_name):
        return [package_name, "companion-scan-quest3.unity.build.json"]

    def test_refused_without_burst(self):
        self.assertEqual(("debug-signed-signing-failed-no-burst",
                          self.kept("companion-scan-quest3-debug-signed-no-burst.apk")),
                         self.leg("success", {"lib/arm64-v8a/libil2cpp.so": elf()}))

    def test_wrong_password(self):
        self.assertEqual(("debug-signed-signing-failed", self.kept("companion-scan-quest3-debug-signed.apk")),
                         self.leg("success", player("p.apk"), dict(SECRETS, KEYSTORE_PASSWORD="wrong")))

    def test_failed_checks_are_told_too(self):
        label, _ = self.leg("failure", player("p.apk"), dict(SECRETS, KEYSTORE_PASSWORD="wrong"), misaligned=True)
        self.assertEqual("debug-signed-signing-failed-failed-checks", label)
        summary = self.read("summary")
        self.assertIn("### companion-scan-quest3-debug-signed.apk", summary)
        self.assertIn("FAILED: zipalign -c -P 16 -v 4 fails", summary)


if __name__ == "__main__":
    unittest.main()
