// Where ScanCapture keeps the keyframes it could not send (KeyframeQueue) while the PlayMode tests run: a folder under
// the system's temporary folder for the whole run, deleted at its end, so no test writes to the Editor's own data
// folder. A test that counts what waits there gives itself a folder of its own (ScanCaptureQueueTests).

using System;
using System.IO;
using NUnit.Framework;

namespace Companion.Capture.Tests.PlayMode
{
    [SetUpFixture]
    public class ScanQueueFolderFixture
    {
        private string _root;

        [OneTimeSetUp]
        public void KeepTheQueueInATemporaryFolder()
        {
            _root = Path.Combine(Path.GetTempPath(), "companion-capture-playmode-" + Guid.NewGuid().ToString("N"));
            ScanCapture.QueueFolderForTests = Path.Combine(_root, KeyframeQueue.FolderName);
        }

        [OneTimeTearDown]
        public void DeleteIt()
        {
            ScanCapture.QueueFolderForTests = null;
            try
            {
                if (Directory.Exists(_root)) Directory.Delete(_root, true);
            }
            catch (IOException)
            {
                // A file still open: the system empties its temporary folder in time.
            }
        }
    }
}
