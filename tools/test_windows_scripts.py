#!/usr/bin/env python3
"""Tests of what a Windows PC needs of this repository's tools:

    python tools/test_windows_scripts.py

The PowerShell scripts run in Windows PowerShell 5.1, which every Windows PC has, and two release checks start the Android
SDK's .bat files, all with stand-ins for Unity, adb, aapt2, apksigner and metavr: nothing is built and no emulator starts.
These skip themselves on other systems. On every system, Git must check shell scripts out with LF line endings.
"""
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
import unittest
import zipfile
from pathlib import Path

TOOLS = Path(__file__).resolve().parent
POWERSHELL = shutil.which('powershell')
# Git's own bash: a plain "bash" can be the one of the Windows Subsystem for Linux, which knows no Windows paths.
GIT = shutil.which('git')
BASH = next((str(p) for p in ([folder / 'bin/bash.exe' for folder in Path(GIT).resolve().parents] if GIT else []) if p.exists()), None)

# One program for every stand-in: it notes its arguments as Windows parsed them, and acts by its own file name.
STAND_IN = r'''
using System; using System.Diagnostics; using System.IO; using System.Linq; using System.Threading;
static class StandIn {
  static string Env(string name) { return Environment.GetEnvironmentVariable("STAND_IN_" + name) ?? ""; }
  static int Main(string[] a) {
    if (a.Length == 1 && a[0] == "--linger") { Thread.Sleep(15000); return 0; }
    string exe = Process.GetCurrentProcess().MainModule.FileName, me = Path.GetFileNameWithoutExtension(exe).ToLowerInvariant();
    int run = File.Exists(Env("LOG")) ? File.ReadAllLines(Env("LOG")).Count(l => l.StartsWith(me + "|")) : 0;
    File.AppendAllText(Env("LOG"), me + "|" + string.Join("|", a) + "|server=" + Environment.GetEnvironmentVariable("COMPANION_BUILD_SCAN_SERVER_URL") + "\n");
    string all = string.Join(" ", a);
    if (me == "aapt2") { Console.Error.WriteLine("warn: a note on the error stream"); Console.WriteLine(all.Contains("badging") ? "package: name='app' versionCode='1' versionName='1.0'" : "E: manifest"); return 0; }
    if (me == "metavr") {
      if (all.Contains("device list")) Console.WriteLine("[{\"serial\":\"one\"}]");
      else if (all.Contains("app info")) Console.WriteLine("null");
      else Console.Error.WriteLine("a note on the error stream");
      return 0;
    }
    if (me == "adb") {
      if (all.EndsWith("sys.boot_completed")) { if (run < 2) { Console.Error.WriteLine("adb.exe: device not found"); return 1; } Console.WriteLine("1"); }
      if (all.Contains(" install ") && Env("INSTALL") == "refused") { Console.Error.WriteLine("adb.exe: failed to install app.apk: Failure [INSTALL_FAILED_NO_MATCHING_ABIS]"); return 1; }
      if (all.Contains(" am start ") && Env("START") == "refused") { Console.WriteLine("Error type 3\nError: Activity class does not exist."); return 0; }
      if (all.EndsWith("companion-screen.xml") && all.Contains(" cat ")) Console.WriteLine("<node index=\"0\" text=\"Compass\" bounds=\"[0,0][100,100]\" /><node text=\"CONTINUE\" class=\"Button\" bounds=\"[800,1200][1000,1300]\" />");
      if (all.Contains("logcat -d") && Env("QUIET") != "1") Console.WriteLine("[CompanionRig] Built\n[scan] Companion Scan\n[PhoneTrackingFallback] ThreeDof");
      return 0;
    }
    if (me != "unity") return 0;
    string outDir = a[Array.IndexOf(a, "-out") + 1], stem = "companion-" + a[Array.IndexOf(a, "-product") + 1] + "-" + a[Array.IndexOf(a, "-device") + 1];
    if (Env("SAYS") != "") File.WriteAllText(a[Array.IndexOf(a, "-logFile") + 1], Env("SAYS"));
    if (Env("RECORD") == "1") File.WriteAllText(Path.Combine(outDir, stem + ".build.json"), "{\"result\":\"Succeeded\",\"sizeBytes\":1,\"sha256\":\"abc\",\"version\":\"0.2.4\",\"buildNumber\":\"32\",\"signing\":\"release\",\"signerSha256\":\"cafe\"}");
    if (Env("PACKAGES") == "1" && run == 0) { // the builder's first pass: it keeps the manifest, lists the files and puts an SDK in
      string project = a[Array.IndexOf(a, "-projectPath") + 1], manifest = Path.Combine(project, "Packages/manifest.json"), backup = Path.Combine(project, "Library/CompanionBuild/packages");
      Directory.CreateDirectory(backup);
      File.Copy(manifest, Path.Combine(backup, "manifest.json"));
      File.WriteAllText(Path.Combine(backup, "inventory.txt"), "Assets/Kept.txt\nProjectSettings/ProjectVersion.txt\n");
      File.WriteAllText(manifest, "with a vendor SDK");
    }
    if (Env("VENDOR_FILE") != "") { Directory.CreateDirectory(Path.GetDirectoryName(Env("VENDOR_FILE"))); File.WriteAllText(Env("VENDOR_FILE"), "written by a vendor SDK"); }
    if (Env("LINGER") == "1") Process.Start(new ProcessStartInfo(exe.Replace("Unity.exe", "other.exe"), "--linger") { UseShellExecute = false, CreateNoWindow = true });
    string[] codes = Env("CODES").Split(',');
    return int.Parse(codes[Math.Min(run, codes.Length - 1)]);
  }
}
'''


@unittest.skipUnless(shutil.which('git') and (TOOLS.parent / '.git').exists(), 'a Git checkout only')
class ShellScriptTests(unittest.TestCase):
    def git(self, *args):
        return subprocess.run(['git', '-C', str(TOOLS.parent), *args], check=True, capture_output=True, text=True).stdout.splitlines()

    def test_git_checks_shell_scripts_out_with_lf_line_endings(self):
        scripts = self.git('ls-files', '*.sh')
        self.assertGreater(len(scripts), 5)
        self.assertEqual([f'{path}: eol: lf' for path in scripts], self.git('check-attr', 'eol', '--', *scripts))


@unittest.skipUnless(os.name == 'nt', 'Windows only')
class ReleaseCheckTests(unittest.TestCase):
    """Two release checks read a signed APK with the SDK's tools, of which Windows has apksigner as a .bat file."""
    CERTIFICATE = 'ab' * 32

    def setUp(self):
        self._folder = tempfile.TemporaryDirectory(prefix='companion checks ')
        self.addCleanup(self._folder.cleanup)
        self.folder = Path(self._folder.name)
        self.sdk = self.folder / 'build-tools'
        self.sdk.mkdir()
        self.tool('zipalign', '')
        self.tool('apksigner', f'Signer #1 certificate SHA-256 digest: {self.CERTIFICATE}')
        self.tool('aapt2', "package: name='com.companionintelligence.compass.unity'\nminSdkVersion:'29'\nnative-code: 'arm64-v8a'\n"
                           '"android.intent.category.LAUNCHER" "pvr.app.type" "pvr.sdk.version"')

    def tool(self, name, answer):
        (self.sdk / f'{name}.txt').write_text(answer + '\n', encoding='ascii')
        (self.sdk / f'{name}.bat').write_text(f'@type "%~dp0{name}.txt"\n', encoding='ascii')

    def check(self, script, device, record, *args):
        apk = self.folder / f'companion-compass-{device}.apk'
        with zipfile.ZipFile(apk, 'w') as package:
            for name in ('assets/Valve-OpenXR-LICENSE.txt', 'lib/arm64-v8a/libil2cpp.so'):
                package.writestr(name, '')
        everywhere = {'product': 'compass', 'device': device, 'applicationId': 'com.companionintelligence.compass.unity', 'development': False,
                      'result': 'Succeeded', 'errorCount': 0, 'manifestProblems': [], 'overridesInPackage': False, 'xrOperator': 'absent',
                      'sha256': hashlib.sha256(apk.read_bytes()).hexdigest()}
        apk.with_suffix('.build.json').write_text(json.dumps({**everywhere, **record}), encoding='utf-8')
        env = {**os.environ, 'PATH': f"{self.sdk}{os.pathsep}{os.environ['PATH']}"}
        return subprocess.run([sys.executable, '-B', str(TOOLS / script), *args, '--certificate-sha256', self.CERTIFICATE],
                              env=env, capture_output=True, text=True, timeout=120)

    def test_the_pico_store_check_reads_the_signer(self):
        result = self.check('check_compass_pico.py', 'pico4pro', {'route': 'PicoIntegration', 'scenes': ['Assets/Apps/Compass/Scenes/Compass.unity']},
                            str(self.folder / 'companion-compass-pico4pro.apk'))
        self.assertIn('checks passed', result.stdout, result.stderr)

    def test_the_steam_frame_staging_reads_the_signer(self):
        result = self.check('stage-compass-frame.py', 'steamframe',
                            {'route': 'KhronosOpenXR', 'buildTarget': 'Android', 'minSdk': 29, 'keystorePlugin': 'bundled',
                             'defines': ['COMPANION_DEVICE_STEAMFRAME']}, str(self.folder), str(self.folder / 'depot'))
        self.assertIn('Publisher certificate matched', result.stdout, result.stderr)


@unittest.skipUnless(POWERSHELL and os.name == 'nt', 'Windows PowerShell only')
class WindowsScriptTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls._folder = tempfile.TemporaryDirectory(prefix='companion scripts ')
        cls.programs = Path(cls._folder.name) / 'programs'
        cls.programs.mkdir()
        source = cls.programs / 'StandIn.cs'
        source.write_text(STAND_IN, encoding='utf-8')
        subprocess.run([POWERSHELL, '-NoProfile', '-Command',
                        f"Add-Type -Path '{source}' -OutputType ConsoleApplication -OutputAssembly '{cls.programs / 'Unity.exe'}'"], check=True)
        for name in ('other', 'metavr'):
            shutil.copyfile(cls.programs / 'Unity.exe', cls.programs / f'{name}.exe')
        # An Android SDK with only what the scripts call.
        cls.sdk = Path(cls._folder.name) / 'sdk'
        for name in ('platform-tools/adb.exe', 'emulator/emulator.exe', 'build-tools/36.0.0/aapt2.exe'):
            (cls.sdk / name).parent.mkdir(parents=True)
            shutil.copyfile(cls.programs / 'Unity.exe', cls.sdk / name)

    @classmethod
    def tearDownClass(cls):
        cls._folder.cleanup()

    def setUp(self):
        # A project with a space in its path, holding the real scripts.
        self.folder = Path(tempfile.mkdtemp(dir=self._folder.name))
        self.project = self.folder / 'my project'
        shutil.copytree(TOOLS, self.project / 'tools', ignore=shutil.ignore_patterns('*.py', '__pycache__'))
        for name, text in {'ProjectSettings/ProjectVersion.txt': 'm_EditorVersion: 6000.6.10f1\n', 'Packages/manifest.json': 'committed',
                           'Assets/Kept.txt': 'kept'}.items():
            (self.project / name).parent.mkdir(exist_ok=True)
            (self.project / name).write_text(text, encoding='utf-8')
        self.log = self.folder / 'log.txt'

    def powershell(self, script, *args, **environment):
        env = {**os.environ, 'UNITY': str(self.programs / 'Unity.exe'), 'STAND_IN_LOG': str(self.log), 'STAND_IN_CODES': '0', **environment}
        if 'COMPANION_HEAVY_GATE' not in environment:
            env.pop('COMPANION_HEAVY_GATE', None)
        return subprocess.run([POWERSHELL, '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', str(self.project / 'tools' / script), *args],
                              env=env, capture_output=True, text=True, timeout=120, stdin=subprocess.DEVNULL)

    def build(self, out, *args, **environment):
        return self.powershell('build.ps1', '-Product', 'scan', '-Device', 'aura', '-Out', str(out), *args, **environment)

    def calls(self, program='unity'):
        lines = self.log.read_text(encoding='utf-8').splitlines() if self.log.exists() else []
        return [line.split('|')[1:] for line in lines if line.startswith(program + '|')]

    def test_an_output_folder_with_a_space_and_a_last_backslash(self):
        out = self.folder / 'my builds'
        result = self.build(f'{out}\\', STAND_IN_RECORD='1')
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        call = self.calls()[0]
        self.assertEqual(str(out), call[call.index('-out') + 1])
        self.assertEqual(str(out / 'companion-scan-aura.unity-1.log'), call[call.index('-logFile') + 1])
        self.assertIn('Succeeded', result.stdout)
        self.assertIn('version 0.2.4 (32), signed with the release key, certificate SHA-256 cafe', result.stdout)

    def test_success_without_a_build_record_is_a_failure(self):
        result = self.build(self.folder / 'out')
        self.assertIn('no build record', result.stdout)
        self.assertEqual(1, result.returncode)

    # Unity's log starts with its command line, which holds the access token of the signed-in account.
    REFUSED = ('COMMAND LINE ARGUMENTS:\n-accessToken secret-one\n[Licensing] -hubSessionId secret-two\nInitialize engine\n'
               '[Companion.Build] with an accessToken secret-three\n'
               '[Companion.Build] A release build for Android needs the key that signs it.\nUnityEngine.Debug:LogError (object)\n')

    def test_a_refused_build_says_why_and_shows_no_token(self):
        result = self.build(self.folder / 'out', STAND_IN_CODES='2', STAND_IN_SAYS=self.REFUSED)
        self.assertEqual(2, result.returncode)
        self.assertIn('A release build for Android needs the key that signs it.', result.stdout)
        self.assertNotIn('secret', result.stdout + result.stderr)

    @unittest.skipUnless(BASH, "Git for Windows' bash only")
    def test_the_shell_script_says_why_too(self):
        env = {**os.environ, 'UNITY': str(self.programs / 'Unity.exe'), 'STAND_IN_LOG': str(self.log), 'STAND_IN_CODES': '2',
               'STAND_IN_SAYS': self.REFUSED}
        result = subprocess.run([BASH, str(self.project / 'tools/build.sh'), 'scan', 'android', str(self.folder / 'out')],
                                env=env, capture_output=True, text=True, timeout=120, stdin=subprocess.DEVNULL)
        self.assertEqual(2, result.returncode, result.stdout + result.stderr)
        self.assertIn('A release build for Android needs the key that signs it.', result.stdout)
        self.assertNotIn('secret', result.stdout + result.stderr)

    def test_success_with_only_an_older_record_is_a_failure_that_says_so(self):
        out = self.folder / 'out'
        out.mkdir()
        record = out / 'companion-scan-aura.build.json'
        record.write_text('{"result": "Succeeded"}', encoding='utf-8')
        os.utime(record, (1_000_000_000, 1_000_000_000))
        result = self.build(out)
        self.assertEqual(1, result.returncode)
        self.assertIn('Unity exited with 0 without writing a build record', result.stdout)

    def test_a_package_set_that_changes_twice_is_a_failure(self):
        result = self.build(self.folder / 'out', STAND_IN_CODES='3,3')
        self.assertEqual(1, result.returncode)
        self.assertEqual(2, len(self.calls()))
        self.assertEqual(1, result.stdout.count('running again'))
        self.assertIn('changed twice', result.stdout)

    def test_a_process_the_build_leaves_behind_does_not_hold_the_script(self):
        began = time.monotonic()
        with open(self.folder / 'output.txt', 'w') as output:  # a pipe would stay open as long as that process lives
            env = {**os.environ, 'UNITY': str(self.programs / 'Unity.exe'), 'STAND_IN_LOG': str(self.log), 'STAND_IN_CODES': '0',
                   'STAND_IN_RECORD': '1', 'STAND_IN_LINGER': '1'}
            code = subprocess.run([POWERSHELL, '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', str(self.project / 'tools/build.ps1'),
                                   '-Product', 'scan', '-Device', 'aura', '-Out', str(self.folder / 'out')],
                                  env=env, stdout=output, stderr=output, stdin=subprocess.DEVNULL, timeout=120).returncode
        self.assertEqual(0, code)
        self.assertLess(time.monotonic() - began, 12)
        time.sleep(max(0, 16 - (time.monotonic() - began)))  # it ends by itself after 15 s; its file can be deleted then

    def test_the_callers_server_address_stays(self):
        script = self.project / 'tools/build.ps1'
        command = (f"$env:COMPANION_BUILD_SCAN_SERVER_URL = 'https://mine'; $null = & '{script}' -Product scan -Device aura -Out '{self.folder / 'out'}' "
                   "-ScanServerUrl https://this-build; \"after: $env:COMPANION_BUILD_SCAN_SERVER_URL\"")
        env = {**os.environ, 'UNITY': str(self.programs / 'Unity.exe'), 'STAND_IN_LOG': str(self.log), 'STAND_IN_CODES': '0', 'STAND_IN_RECORD': '1'}
        result = subprocess.run([POWERSHELL, '-NoProfile', '-ExecutionPolicy', 'Bypass', '-Command', command],
                                env=env, capture_output=True, text=True, timeout=120, stdin=subprocess.DEVNULL)
        self.assertEqual('server=https://this-build', self.calls()[0][-1])
        self.assertIn('after: https://mine', result.stdout)

    def test_more_arguments_reach_the_builder(self):
        result = self.build(self.folder / 'out', '-ExtraArgs', '-versionName 0.2.4 -versionCode 32 -appBundle', STAND_IN_RECORD='1')
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        self.assertEqual(['-versionName', '0.2.4', '-versionCode', '32', '-appBundle'], self.calls()[0][-6:-1])

    def test_a_failed_run_leaves_the_project_as_it_was(self):
        result = self.build(self.folder / 'out', STAND_IN_CODES='3,1', STAND_IN_PACKAGES='1',
                            STAND_IN_VENDOR_FILE=str(self.project / 'Assets/Vendor/Deep/Settings.asset'))
        self.assertEqual(1, result.returncode)
        self.assertEqual('committed', (self.project / 'Packages/manifest.json').read_text(encoding='utf-8'))
        self.assertEqual(['Kept.txt'], [p.name for p in (self.project / 'Assets').rglob('*')], result.stdout + result.stderr)
        self.assertFalse((self.project / 'Library/CompanionBuild/packages').exists())

    def test_a_failed_run_removes_no_file_on_an_interrupted_builds_word(self):
        # The backup is from an earlier build that never ended, and Kept.txt is a person's work since then.
        backup = self.project / 'Library/CompanionBuild/packages'
        backup.mkdir(parents=True)
        (backup / 'manifest.json').write_text('committed', encoding='utf-8')
        (backup / 'inventory.txt').write_text('ProjectSettings/ProjectVersion.txt\n', encoding='utf-8')
        (self.project / 'Packages/manifest.json').write_text('with a vendor SDK', encoding='utf-8')
        result = self.build(self.folder / 'out', STAND_IN_CODES='1')
        self.assertEqual(1, result.returncode)
        self.assertEqual('kept', (self.project / 'Assets/Kept.txt').read_text(encoding='utf-8'), result.stdout + result.stderr)
        self.assertIn('check git status', result.stdout)
        self.assertEqual('committed', (self.project / 'Packages/manifest.json').read_text(encoding='utf-8'))
        self.assertFalse(backup.exists())

    def test_a_program_that_writes_to_the_error_stream_does_not_stop_a_script(self):
        gate = self.folder / 'gate.ps1'
        gate.write_text(f"param($Action, $Label)\n& '{self.sdk / 'build-tools/36.0.0/aapt2.exe'}' $Action\nexit 0\n", encoding='utf-8')
        result = self.build(self.folder / 'out', STAND_IN_RECORD='1', COMPANION_HEAVY_GATE=str(gate))
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        self.assertEqual(['acquire', 'release'], [call[0] for call in self.calls('aapt2')])

        apk = self.folder / 'app.apk'
        apk.write_bytes(b'')
        result = self.powershell('android/apk-manifest.ps1', str(apk), ANDROID_HOME=str(self.sdk))
        self.assertIn('package app 1.0', result.stdout, result.stderr)

        result = self.powershell('quest/quest-ui-test.ps1', '-Mode', 'observe', '-Out', str(self.folder / 'quest'),
                                 PATH=f"{self.programs}{os.pathsep}{os.environ['PATH']}")
        self.assertIn('is not installed; pass -Apk', result.stdout, result.stderr)

        result = self.emulator()
        self.assertEqual(1, len(self.calls('emulator')), result.stderr)
        self.assertIn('emulator-screen.png', result.stdout, result.stderr)

    def emulator(self, home='home/.android/avd', running='', **environment):
        """The emulator's start, with nothing to wait for and no look at real adb servers. The virtual device
        is there already."""
        device = self.folder / home / 'Companion_Scan_Phone_API35.avd'
        device.mkdir(parents=True)
        (device / 'config.ini').write_text('', encoding='ascii')
        apk = self.folder / 'app.apk'
        apk.write_bytes(b'')
        command = (f"function Start-Sleep {{}}; function Get-CimInstance {{ {running} }}; & '{self.project / 'tools/android/phone-emulator.ps1'}' "
                   f"-Apk '{apk}' -Out '{self.folder / 'phone'}' -Sdk '{self.sdk}' -StartupSeconds 3")
        env = {**os.environ, 'USERPROFILE': str(self.folder / 'home'), 'STAND_IN_LOG': str(self.log)}
        for name in ('ANDROID_AVD_HOME', 'ANDROID_USER_HOME'):
            env.pop(name, None)
        return subprocess.run([POWERSHELL, '-NoProfile', '-ExecutionPolicy', 'Bypass', '-Command', command],
                              env={**env, **environment}, cwd=self.folder, capture_output=True, text=True, timeout=120,
                              stdin=subprocess.DEVNULL)

    def test_the_emulators_device_is_found_where_androids_tools_keep_it(self):
        result = self.emulator(home='devices', ANDROID_AVD_HOME=str(self.folder / 'devices'))
        self.assertEqual(1, len(self.calls('emulator')), result.stdout + result.stderr)
        self.assertIn('emulator-screen.png', result.stdout, result.stderr)

    def test_the_emulator_script_stops_when_the_app_is_not_installed_or_not_started(self):
        for number, (step, reason) in enumerate({'INSTALL': 'INSTALL_FAILED_NO_MATCHING_ABIS', 'START': 'Activity class does not exist'}.items()):
            result = self.emulator(home=f'devices {number}', ANDROID_AVD_HOME=str(self.folder / f'devices {number}'), **{f'STAND_IN_{step}': 'refused'})
            self.assertNotEqual(0, result.returncode)
            self.assertIn(reason, ' '.join(result.stderr.split()))
            self.assertFalse(any('swipe' in call for call in self.calls('adb')), 'nothing is pressed in another app')
            self.log.unlink()

    def test_the_emulator_script_presses_the_systems_button_where_it_is(self):
        self.emulator()
        presses = [call for call in self.calls('adb') if 'swipe' in call]
        self.assertTrue(presses)
        self.assertEqual({('900', '1250', '900', '1250', '300')}, {tuple(call[-6:-1]) for call in presses})

    def test_the_emulator_script_writes_its_log_when_the_app_says_nothing(self):
        result = self.emulator(STAND_IN_QUIET='1')
        self.assertIn('no line of the app', result.stdout, result.stderr)
        self.assertIn('emulator-screen.png', result.stdout, result.stderr)

    def test_the_emulator_script_uses_its_own_sdks_adb_when_that_one_runs(self):
        own = self.sdk / 'platform-tools/adb.exe'
        self.emulator(running=f"[pscustomobject]@{{ ExecutablePath = 'C:\\nowhere\\adb.exe' }}; [pscustomobject]@{{ ExecutablePath = '{own}' }}")
        self.assertTrue(self.calls('adb'))


if __name__ == '__main__':
    unittest.main()
