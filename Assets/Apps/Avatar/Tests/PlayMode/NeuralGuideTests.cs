#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using Companion.Core.Devices;
using Companion.Core.Tests.PlayMode;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Companion.Avatar.Tests.PlayMode
{
    public sealed class NeuralGuideTests : InputTestFixture
    {
        [UnityTest] public IEnumerator QuestGuidePicker() => Check(CompanionDevice.Quest3);
        [UnityTest] public IEnumerator AuraGuidePicker() => Check(CompanionDevice.XrealAura);

        static void Capture(Camera camera, string name)
        {
            string folder = Environment.GetEnvironmentVariable("AVATAR_SCREENSHOT_DIR");
            if (string.IsNullOrEmpty(folder)) return;
            Directory.CreateDirectory(folder);
            var old = RenderTexture.active;
            var previous = camera.targetTexture;
            var rt = RenderTexture.GetTemporary(900, 900, 24);
            var image = new Texture2D(900, 900, TextureFormat.RGB24, false);
            try
            {
                camera.targetTexture = rt;
                camera.Render();
                RenderTexture.active = rt;
                image.ReadPixels(new Rect(0, 0, 900, 900), 0, 0);
                image.Apply();
                File.WriteAllBytes(Path.Combine(folder, name + ".png"), image.EncodeToPNG());
            }
            finally
            {
                camera.targetTexture = previous;
                RenderTexture.active = old;
                Object.DestroyImmediate(image);
                RenderTexture.ReleaseTemporary(rt);
            }
        }

        IEnumerator Check(CompanionDevice device)
        {
            var driver = new QuestInputDriver(this);
            driver.RegisterOpenXrLayouts();
            var rig = QuestInputDriver.BuildRig(device, out var root);
            var cam = rig.Camera;
            const string scene = "Assets/Apps/Avatar/Scenes/ComputerMuseum.unity";
            const string library = "Assets/Apps/Avatar/Neural/Guides.asset";
            Scene loaded = default;
            try
            {
                var catalog = AssetDatabase.LoadAssetAtPath<NeuralGuides>(library);
                Assert.IsNotNull(catalog);
                Assert.AreEqual(4, catalog.guides.Length);
                Assert.IsFalse(ShaderUtil.ShaderHasError(catalog.projection));
                cam.transform.SetPositionAndRotation(new Vector3(0, 1.55f, 2.6f), Quaternion.Euler(0, 180, 0));
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(scene, new LoadSceneParameters(LoadSceneMode.Additive));
                loaded = SceneManager.GetSceneByPath(scene);
                yield return null;
                var app = Object.FindAnyObjectByType<MuseumGuide>();
                Assert.IsTrue(app.InHeadset);
                Assert.AreEqual(cam, app.Viewer);
                Assert.AreSame(catalog, app.portraits);
                var controls = app.GetComponent<MuseumControls>();
                var picker = controls.Display.transform.Find("Selection/Guide").GetComponent<Button>();
                for (int slot = 1; slot <= 4; slot++)
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    picker.onClick.Invoke();
                    watch.Stop();
                    Assert.AreEqual(slot, app.PortraitSlot);
                    var name = catalog.NameOf(slot);
                    Debug.Log($"[Portrait] {device} {name} selector to mesh {watch.Elapsed.TotalMilliseconds:F1} ms");
                    app.Play(0);
                    yield return null;
                    yield return null;
                    var head = app.june.Head;
                    var cloud = head.GetComponentInChildren<NeuralPortrait>();
                    Assert.IsTrue(app.june.HasBodyBones && cloud && cloud.isActiveAndEnabled);
                    Assert.IsTrue(cloud.GetComponent<MeshRenderer>().enabled);
                    var parts = app.june.GetComponentsInChildren<SkinnedMeshRenderer>();
                    var collar = Array.Find(parts, r => r.sharedMaterial == catalog.guides[slot - 1].skin);
                    Assert.IsTrue(collar && collar.enabled, "Missing the skinned collar on " + name);
                    Assert.Greater(collar.sharedMesh.GetIndexCount(0), 300u);
                    Assert.IsTrue(Array.Exists(parts, r => r.sharedMaterial == catalog.guides[slot - 1].costume));
                    var mesh = cloud.GetComponent<MeshFilter>().sharedMesh;
                    Assert.Greater(mesh.vertexCount, 20000);
                    Assert.AreEqual(mesh.vertexCount * 1.5, mesh.GetIndexCount(0));
                    Assert.AreEqual(1, app.june.GetComponentsInChildren<NeuralPortrait>().Length);
                    var at = head.position + Vector3.up * .035f;
                    cam.fieldOfView = 50;
                    cam.transform.SetPositionAndRotation(at + Vector3.forward * .6f, Quaternion.Euler(0,180,0));
                    Capture(cam, device + "-" + name);
                    cam.transform.SetPositionAndRotation(new Vector3(0, 1.4f, 2.6f), Quaternion.Euler(11,180,0));
                    if (slot == 1) Capture(cam, device + "-museum");
                }
                picker.onClick.Invoke();
                yield return null;
                Assert.IsTrue(app.june.Face && app.june.Face.enabled);
                Assert.AreEqual(0, app.PortraitSlot);
                Assert.IsNull(app.june.GetComponentInChildren<NeuralPortrait>());
                app.Stop();
            }
            finally
            {
                if (loaded.IsValid()) SceneManager.UnloadSceneAsync(loaded);
                if (root) Object.DestroyImmediate(root);
                QuestInputDriver.DestroyEventSystems();
            }
            yield return null;
        }
    }
}
#endif
