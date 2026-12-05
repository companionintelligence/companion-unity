#!/usr/bin/env python3
"""Runs the shell of the workflows' steps, and checks what the workflows declare.

    python3 -I -B -m unittest discover -s tools/ci -p 'test_*.py'
"""
import os
import subprocess
import tempfile
import unittest

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
WORKFLOWS = os.path.join(ROOT, ".github", "workflows")
# macOS runners and Macs run the steps with bash 3.2.
BASH = "/bin/bash"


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
    def test_the_test_runner_runs_a_pinned_cli(self):
        # game-ci/unity-test-runner downloads the game-ci CLI and runs it with the Unity credentials; its cliVersion
        # input defaults to the newest release.
        found = [s for w in ("unity.yml", "unity-leg.yml") for n in job_names(w) for s in steps(job(w, n))
                 if "game-ci/unity-test-runner@" in s[0]]
        self.assertEqual(1, len(found))
        pins = [l.strip() for l in found[0] if l.strip().startswith("cliVersion:")]
        self.assertEqual(1, len(pins), "the test runner has no cliVersion")
        self.assertRegex(pins[0], r"^cliVersion: v[0-9]+\.[0-9]+\.[0-9]+$")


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
        label, files = self.label("true", "failure", "skipped", "false")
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


if __name__ == "__main__":
    unittest.main()
