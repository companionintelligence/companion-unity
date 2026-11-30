using System.Collections;
using Companion.Core.Devices;
using Companion.Core.Tests.PlayMode;
using Companion.Core.XR;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Companion.Apps.Scan.Tests.PlayMode
{
    /// <summary>Loads the scan app's own scene as on a given device and finds its panel's buttons.</summary>
    public static class ScanTestScene
    {
        public const string ScenePath = "Assets/Apps/Scan/Scenes/Scan.unity";

        /// <summary>Loads Scan.unity with the rig built for <paramref name="device"/>, through the rig's own Awake.</summary>
        public static IEnumerator Load(CompanionDevice device)
        {
            // No /health requests to the committed server's address from a test run.
            ScanApp.HealthChecksOffForTests = true;
            CompanionRig.TraitsOverrideForTests = DeviceCatalog.Traits(device);
            try
            {
#if UNITY_EDITOR
                yield return UnityEditor.SceneManagement.EditorSceneManager.LoadSceneAsyncInPlayMode(
                    ScenePath, new LoadSceneParameters(LoadSceneMode.Single));
#else
                Assert.Ignore("Loads the scene by its asset path, which only the Editor can do.");
#endif
            }
            finally
            {
                CompanionRig.TraitsOverrideForTests = null;
            }
            Assert.IsNotNull(CompanionRig.Instance, "the scene has a rig");
            Assert.AreEqual(device, CompanionRig.Instance.Traits.Device);
        }

        /// <summary>Removes the scene's objects and every EventSystem, so the next test starts clean.</summary>
        public static void Unload()
        {
            CompanionRig.TraitsOverrideForTests = null;
            foreach (GameObject go in SceneManager.GetActiveScene().GetRootGameObjects()) Object.DestroyImmediate(go);
            QuestInputDriver.DestroyEventSystems();
        }

        public static IEnumerator WaitForButton(string name, float seconds = 10f)
        {
            float until = Time.realtimeSinceStartup + seconds;
            while (FindButton(name) == null && Time.realtimeSinceStartup < until) yield return null;
            Assert.IsNotNull(FindButton(name), "the scan panel never showed its " + name + " button");
            // One more frame: the panel places itself in front of the viewer in LateUpdate.
            yield return null;
        }

        public static Button FindButton(string name)
        {
            var go = GameObject.Find(name);
            return go != null ? go.GetComponent<Button>() : null;
        }

        /// The scene's scan app, once its panel is built.
        public static ScanApp App()
        {
            var app = Object.FindAnyObjectByType<ScanApp>();
            Assert.IsNotNull(app, "the scene has a ScanApp");
            return app;
        }
    }
}
