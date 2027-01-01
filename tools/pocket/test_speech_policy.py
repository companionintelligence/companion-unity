"""JDK test of optional Java speech-pack compatibility. Set ANDROID_JAR first."""
import os
from pathlib import Path
import subprocess
import tempfile
import unittest


@unittest.skipUnless(os.environ.get('ANDROID_JAR'), 'set ANDROID_JAR to an Android SDK android.jar')
class SpeechPolicyTest(unittest.TestCase):
    def test_optional_and_legacy_packs(self):
        # A null Context lets the test use Android signatures without running Android stubs.
        with tempfile.TemporaryDirectory() as directory:
            temp = Path(directory)
            src = Path(__file__).with_name('PocketDevice.java')
            sdk = os.environ['ANDROID_JAR']
            harness = temp / 'TestPolicy.java'
            harness.write_text('''package computer.ci.avatar;
public class TestPolicy {
    public static void main(String[] args) {
        for (int threads : new int[]{-1, 0, 4}) {
            try {
                PocketDevice.prepareWithReadAhead(null, threads, 0);
                throw new AssertionError("accepted invalid thread count");
            } catch (IllegalArgumentException expected) { }
        }
        for (int delay : new int[]{-1, 0, 300, 5000})
            PocketDevice.prepareRecognition(null, delay);
    }
}
''')
            subprocess.run(['javac', '-cp', sdk, '-d', directory, str(src), str(harness)], check=True)
            def verify(path, output):
                cp = os.pathsep.join([str(path), directory, sdk])
                self.assertEqual(subprocess.check_output(
                    ['java', '-cp', cp, 'computer.ci.avatar.TestPolicy'], text=True), output)
            verify(temp, '')
            for variant, method, want in [
                ('old', '', 'IIII'),
                ('current', 'System.out.print(ms);', 'II300350'),
                ('broken', 'throw new RuntimeException();', 'II'),
            ]:
                with self.subTest(pack=variant):
                    extra = 'public static void prepare(Context app, int ms) {' + method + '}' if method else ''
                    ear = temp / 'OfflineEar.java'
                    ear.write_text('''package computer.ci.avatar;
import android.content.Context;
public class OfflineEar {
    public static void prepare(Context app) { System.out.print("I"); }
''' + extra + '}')
                    classes = temp / variant
                    classes.mkdir()
                    subprocess.run(['javac', '-cp', sdk, '-d', str(classes), str(ear)], check=True)
                    verify(classes, want)


if __name__ == '__main__':
    unittest.main()
