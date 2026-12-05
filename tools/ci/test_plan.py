#!/usr/bin/env python3
"""python3 -I -B -m unittest discover -s tools/ci -p 'test_*.py'"""
import contextlib
import io
import json
import os
import re
import sys
import tempfile
import unittest
from unittest import mock

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import ci_support  # noqa: E402
import plan  # noqa: E402
import test_workflows  # noqa: E402

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))


def inputs(**values):
    return dict({"product": "scan", "device": "quest3", "sign": "false"}, **values)


def everything():
    return {name: True for name in plan.all_secret_names()}


def read(path):
    if not os.path.exists(path):
        return ""
    with open(path, encoding="utf-8") as f:
        return f.read()


class Plan(unittest.TestCase):
    def test_one_unsigned_build(self):
        legs, refused = plan.plan(inputs(), {})
        self.assertEqual([], refused)
        self.assertEqual(1, len(legs))
        leg = legs[0]
        self.assertEqual(("scan-quest3", "Android", "apk"), (leg["id"], leg["platform"], leg["format"]))
        self.assertFalse(leg["sign"])
        self.assertEqual("", leg["keystore"])
        self.assertEqual("sign is off", leg["reason"])
        self.assertIn("debug signed", leg["signing"])

    def test_sign_needs_every_secret(self):
        present = everything()
        present["QUEST_KEY_PASSWORD"] = False
        legs, _ = plan.plan(inputs(sign="true"), present)
        self.assertFalse(legs[0]["sign"])
        self.assertEqual("", legs[0]["keystore"])
        self.assertIn("QUEST_KEY_PASSWORD", legs[0]["reason"])

    def test_sign_with_every_secret(self):
        legs, _ = plan.plan(inputs(sign="true"), everything())
        self.assertTrue(legs[0]["sign"])
        self.assertEqual("QUEST", legs[0]["keystore"])
        self.assertEqual("", legs[0]["reason"])
        self.assertIn("refused if built without Burst", legs[0]["signing"])

    def test_secrets_alone_do_not_sign(self):
        legs, _ = plan.plan(inputs(), everything())
        self.assertFalse(legs[0]["sign"])

    def test_all_products_and_devices(self):
        legs, refused = plan.plan(inputs(product="all", device="all"), {})
        self.assertEqual([], refused)
        self.assertEqual(18, len(legs))
        formats = {leg["device"]: (leg["platform"], leg["format"]) for leg in legs}
        self.assertEqual({"quest3": ("Android", "apk"), "pico4pro": ("Android", "apk"), "aura": ("Android", "aab"),
                          "android": ("Android", "aab"), "ios": ("iOS", "ipa"), "macos": ("StandaloneOSX", "app")},
                         formats)
        self.assertEqual(18, len({leg["id"] for leg in legs}))

    def test_apk_for_phones(self):
        legs, _ = plan.plan(inputs(device="android", android_format="apk"), {})
        self.assertEqual("apk", legs[0]["format"])

    def test_bundle_refused_for_headset_stores(self):
        legs, refused = plan.plan(inputs(device="all", android_format="aab"), {})
        self.assertEqual(["scan-quest3", "scan-pico4pro"], [r[0] for r in refused])
        self.assertEqual(["aura", "android", "ios", "macos"], [leg["device"] for leg in legs])
        for device in ("quest3", "pico4pro"):
            with self.assertRaisesRegex(ci_support.Failure, "APK"):
                plan.plan(inputs(device=device, android_format="aab"), {})
        with self.assertRaisesRegex(ci_support.Failure, "cannot build"):
            plan.plan(inputs(product="all", device="quest3", android_format="aab"), {})

    def test_unknown_inputs(self):
        for bad in (inputs(product="earth"), inputs(device="visionos"), inputs(android_format="ipa"),
                    inputs(xcode="25.0")):
            with self.assertRaises(ci_support.Failure):
                plan.plan(bad, {})

    def test_runners(self):
        legs, _ = plan.plan(inputs(device="ios"), {})
        self.assertEqual(("macos-26", "/Applications/Xcode_26.6.app"), (legs[0]["runner"], legs[0]["xcode"]))
        legs, _ = plan.plan(inputs(device="ios", xcode="27.2"), {})
        self.assertEqual(("xcode-27", "/Applications/Xcode_27.2.app"), (legs[0]["runner"], legs[0]["xcode"]))
        legs, _ = plan.plan(inputs(device="macos", xcode="27.2"), {})
        self.assertEqual("macos-26", legs[0]["runner"])

    def test_ios_secrets_are_per_product(self):
        present = everything()
        present["IOS_PROVISIONING_PROFILE_COMPASS_BASE64"] = False
        legs, _ = plan.plan(inputs(product="all", device="ios", sign="true"), present)
        self.assertEqual({"scan": True, "avatar": True, "compass": False}, {l["product"]: l["sign"] for l in legs})


class BuildNumber(unittest.TestCase):
    def test_given(self):
        self.assertEqual(412, plan.build_number("412", lambda: self.fail("counted")))

    def test_counted(self):
        self.assertEqual(87, plan.build_number("  ", lambda: "87"))

    def test_refused(self):
        for bad in ("0", "007", "1.2", "-4", "abc", "2100000001", "99999999999"):
            with self.assertRaises(ci_support.Failure, msg=bad):
                plan.build_number(bad, lambda: "1")

    def test_highest(self):
        self.assertEqual(2100000000, plan.build_number("2100000000", lambda: "1"))


class Main(unittest.TestCase):
    def run_main(self, values):
        with tempfile.TemporaryDirectory() as tmp:
            paths = {"GITHUB_OUTPUT": os.path.join(tmp, "out"), "GITHUB_STEP_SUMMARY": os.path.join(tmp, "summary")}
            with mock.patch.dict(os.environ, paths), contextlib.redirect_stdout(io.StringIO()):
                code = plan.main(values)
            return code, read(paths["GITHUB_OUTPUT"]), read(paths["GITHUB_STEP_SUMMARY"])

    def values(self, **extra):
        base = {"INPUT_PRODUCT": "compass", "INPUT_DEVICE": "aura", "INPUT_SIGN": "false", "INPUT_BUILD_NUMBER": "9",
                "HAS_UNITY_LICENSE": "true", "HAS_UNITY_EMAIL": "true", "HAS_UNITY_PASSWORD": "true"}
        base.update(extra)
        return base

    def test_writes_the_matrix(self):
        code, output, summary = self.run_main(self.values())
        self.assertEqual(0, code)
        lines = dict(line.split("=", 1) for line in output.splitlines())
        self.assertEqual("9", lines["build_number"])
        self.assertEqual(["compass-aura"], [l["id"] for l in json.loads(lines["matrix"])["include"]])
        self.assertIn("compass-aura", summary)
        self.assertIn("Nothing is uploaded", summary)

    def test_stops_without_unity_secrets(self):
        code, output, summary = self.run_main(self.values(HAS_UNITY_PASSWORD="false"))
        self.assertEqual(1, code)
        self.assertNotIn("matrix=", output)
        self.assertIn("compass-aura", summary)

    def test_serial_activates_too(self):
        code, _, _ = self.run_main(self.values(HAS_UNITY_LICENSE="false", HAS_UNITY_SERIAL="true"))
        self.assertEqual(0, code)

    def test_notes_shared_version_codes(self):
        _, _, one = self.run_main(self.values())
        self.assertNotIn("version code once", one)
        _, _, both = self.run_main(self.values(INPUT_DEVICE="all"))
        self.assertIn("version code once", both)

    def test_notes_pico(self):
        _, _, summary = self.run_main(self.values(INPUT_DEVICE="pico4pro"))
        self.assertIn("Khronos loader", summary)

    def test_notes_burst_on_android_only(self):
        _, _, android = self.run_main(self.values())
        self.assertIn("lib_burst_generated.so", android)
        self.assertIn("built without Burst", android)
        for device in ("ios", "macos"):
            _, _, other = self.run_main(self.values(INPUT_DEVICE=device))
            self.assertNotIn("Burst", other)


class Workflow(unittest.TestCase):
    """The workflow tells the plan which secrets exist, and names a signing secret only for a run that will sign."""

    signing = {n for n in plan.all_secret_names() if n not in plan.UNITY_SECRETS}

    def setUp(self):
        with open(os.path.join(ROOT, ".github", "workflows", "unity.yml"), encoding="utf-8") as f:
            self.text = f.read()

    def job(self, name):
        return [line.strip() for line in test_workflows.job("unity.yml", name)]

    def named(self, lines):
        """The signing secrets that LINES name: GitHub sends a job's runner every secret the job names."""
        return self.signing.intersection(re.findall(r"secrets\.([A-Za-z0-9_]+)", "\n".join(lines)))

    def test_every_secret_is_reported(self):
        planning, looking = self.job("plan"), self.job("signing_secrets")
        for name in plan.all_secret_names():
            if name in plan.UNITY_SECRETS:
                self.assertIn("HAS_%s: ${{ secrets.%s != '' }}" % (name, name), planning)
            else:
                self.assertIn("%s: ${{ secrets.%s != '' }}" % (name, name), looking)
                self.assertIn("HAS_%s: ${{ needs.signing_secrets.outputs.%s }}" % (name, name), planning)

    def test_only_a_signing_run_names_a_signing_secret(self):
        self.assertEqual(set(), self.named(self.job("plan")))
        for name in test_workflows.job_names("unity.yml"):
            if name not in ("signing_secrets", "build"):
                self.assertEqual(set(), self.named(self.job(name)), name)
        looking = self.job("signing_secrets")
        self.assertIn("if: ${{ inputs.sign }}", looking)
        self.assertEqual(self.signing, self.named(looking))
        for line in looking:
            if self.named([line]):
                self.assertRegex(line, r"^([A-Z0-9_]+): \$\{\{ secrets\.\1 != '' \}\}$")
        # It runs nothing from the repository, and hands on only those true or false answers.
        self.assertEqual([], [l for l in looking if "uses:" in l or "tools/" in l])
        self.assertIn("permissions: {}", looking)

    def test_no_job_names_every_secret(self):
        for name in ("unity.yml", "unity-leg.yml"):
            with open(os.path.join(ROOT, ".github", "workflows", name), encoding="utf-8") as f:
                text = f.read()
            for whole in ("toJSON(secrets", "secrets[", "secrets: inherit"):
                self.assertNotIn(whole, text, name)

    def test_signing_secrets_are_gated_on_the_leg(self):
        uses = 0
        for line in self.text.splitlines():
            if "!= ''" in line or not self.named([line]):
                continue
            uses += 1
            self.assertRegex(line, r": \$\{\{ matrix\.sign && ", line)
        self.assertGreaterEqual(uses, 8, "the build job passes no signing secrets")

    def test_nothing_is_interpolated_into_run_blocks(self):
        for name in ("unity.yml", "unity-leg.yml"):
            with open(os.path.join(ROOT, ".github", "workflows", name), encoding="utf-8") as f:
                lines = f.read().splitlines()
            column = None
            for line in lines:
                if column is not None and (not line.strip() or len(line) - len(line.lstrip()) > column):
                    self.assertNotIn("${{", line, name)
                    continue
                run = re.match(r"(\s*(?:- )?)run: *(.*)", line)
                column = len(run.group(1)) if run and run.group(2).startswith(("|", ">")) else None
                if run and column is None:
                    self.assertNotIn("${{", line, name)


if __name__ == "__main__":
    unittest.main()
