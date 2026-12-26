// Repeatable, editor-only comparison in the museum. No physical inputs or network requests.
using System;
using System.Collections;
using System.IO;
using Companion.AI.Avatar;
using UnityEditor;
using UnityEngine;

namespace Companion.Avatar.EditorTools
{
    public static class MuseumHairCapture
    {
        static string Output => Environment.GetEnvironmentVariable("COMPANION_HAIR_CAPTURE");
        static int Style => int.TryParse(Environment.GetEnvironmentVariable("COMPANION_HAIR_STYLE"), out int setting) ? setting : 0;
        static bool Stills => Environment.GetEnvironmentVariable("COMPANION_HAIR_STILLS") == "1";
        const int Rate = 24;
        const int Width = 864;
        const int Height = 864;

        public static void Run()
        {
            if (!Application.isBatchMode || string.IsNullOrEmpty(Output))
                throw new InvalidOperationException("Set COMPANION_HAIR_CAPTURE to an empty directory.");
            Directory.CreateDirectory(Output);
            if (Directory.GetFileSystemEntries(Output).Length > 0)
                throw new IOException("Use an empty capture directory.");
            UnityEditor.SceneManagement.EditorSceneManager.OpenScene(MuseumSceneBuilder.Path);
            EditorApplication.EnterPlaymode();
        }

        [InitializeOnLoadMethod]
        static void Watch()
        {
            if (!Application.isBatchMode || string.IsNullOrEmpty(Output)) return;
            EditorApplication.playModeStateChanged += state => {
                if (state != PlayModeStateChange.EnteredPlayMode) return;
                var app = UnityEngine.Object.FindAnyObjectByType<MuseumGuide>();
                if (!app) EditorApplication.Exit(10);
                else app.StartCoroutine(Render(app));
            };
            double deadline = EditorApplication.timeSinceStartup + 600;
            EditorApplication.update += () => {
                if (EditorApplication.timeSinceStartup > deadline) EditorApplication.Exit(11);
            };
        }

        static IEnumerator Render(MuseumGuide app)
        {
            Time.captureFramerate = Rate;
            yield return null;
            yield return null;
            var viewer = app.Viewer;
            if (!viewer || app.InHeadset) throw new InvalidOperationException("Requires the desktop Play Mode simulator.");
            app.GetComponent<MuseumControls>().Display.enabled = false;
            app.Hair.enabled = false; // Advance once per frame, after applying the comparison pose.
            var target = new RenderTexture(Width,Height,24) { antiAliasing = 4 };
            viewer.targetTexture = target;
            viewer.fieldOfView = 33;
            var pixels = new Texture2D(Width,Height,TextureFormat.RGB24,false);
            var rig = app.june;
            var head = rig.Head;
            var face = rig.Face;
            var gaze = rig.GetComponent<GazeController>();
            gaze.enabled = false;
            rig.GetComponent<BlinkController>().enabled = false;
            // Preserve the model's bind-frame orientation, even if the idle mixer is active.
            var bind = head.rotation;
            Debug.Log("GROOM rig " + head.name + " position=" + head.position.ToString("F5") +
                " scale=" + head.lossyScale + " head.rotation=" + bind.eulerAngles + " body=" + rig.transform.rotation.eulerAngles);
            foreach (var renderer in rig.GetComponentsInChildren<SkinnedMeshRenderer>())
                Debug.Log("GROOM body " + renderer.name + " material=" + renderer.sharedMaterial.name +
                    " count=" + renderer.sharedMesh.vertexCount + " read=" + renderer.sharedMesh.isReadable +
                    " bounds=" + renderer.bounds);
            void Save(string key)
            {
                viewer.Render();
                var old = RenderTexture.active;
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0,0,Width,Height),0,0);
                pixels.Apply();
                RenderTexture.active = old;
                File.WriteAllBytes(Path.Combine(Output,key + ".jpg"),pixels.EncodeToJPG(95));
            }
            for (int clip = 0; clip < 3; clip++)
            {
                app.OpenRoom(clip);
                app.Hair.Select(Style == 0 ? 0 : clip+1);
                Debug.Log("GROOM cut " + app.Hair.Label);
                app.Stop();
                for (var frame = 0; frame < Rate * 10; frame++)
                {
                    yield return null;
                    float t = frame / (float) Rate;
                    float look = 43*Ease(.45f,1.35f,t)-78*Ease(1.95f,2.8f,t)+35*Ease(3.3f,4.35f,t);
                    float pitch = 16*Ease(2.5f,3f,t)-16*Ease(3.3f,4.25f,t)+8*Ease(8.4f,8.7f,t)-8*Ease(8.7f,9.2f,t);
                    head.rotation = Quaternion.Euler(pitch,look,3.6f*Mathf.Sin(t*1.8f))*bind;
                    float orbit = 12*Ease(1,3,t) + 348*Ease(3.55f,9.5f,t);
                    var focus = new Vector3(0f, 1.572f, 0);
                    var offset=Quaternion.Euler(5,orbit,0)*Vector3.forward;
                    viewer.transform.SetPositionAndRotation(focus + offset*.934f,Quaternion.LookRotation(-offset));
                    float blink = Blink(t-.63f) + Blink(t-2.31f) + Blink(t-7.78f);
                    SetLids(face,blink,t);
                    app.Hair.Breeze = t >= 4.25f && t < 8.5f;
                    app.Hair.Tick(1f/Rate,true,true);
                    if (Stills && frame % 24 != 0) continue;
                    Save($"{clip}-{frame:D4}");
                }
            }
            // Show real interactive controls in the fourth room at normal field of view.
            viewer.fieldOfView = 50;
            app.Hair.enabled = true;
            app.Hair.Breeze = true;
            app.Hair.Select(Style == 0 ? 0 : 1);
            app.OpenRoom(3);
            app.ShowPortrait();
            var display = app.GetComponent<MuseumControls>().Display;
            display.enabled = true;
            for (int i=0; i<24; i++) yield return null;
            Save("controls");
            viewer.targetTexture = null;
            target.Release();
            UnityEngine.Object.Destroy(target);
            UnityEngine.Object.Destroy(pixels);
            Time.captureFramerate = 0;
            Debug.Log("GROOM capture done at " + Rate);
            EditorApplication.Exit(0);
        }

        static float Ease(float from, float to, float t) => Mathf.SmoothStep(0,1,Mathf.InverseLerp(from,to,t));
        static float Blink(float t) => Mathf.Sin(Mathf.PI * Mathf.Clamp01(t/.19f));
        static void SetLids(SkinnedMeshRenderer mesh, float blink, float time)
        {
            for (int i = 0; i < mesh.sharedMesh.blendShapeCount; i++)
                {
                    var name=mesh.sharedMesh.GetBlendShapeName(i);
                    if (name.StartsWith("eyeBlink",StringComparison.OrdinalIgnoreCase))
                        mesh.SetBlendShapeWeight(i,blink*100*AvatarLipSync.PercentScale(mesh.sharedMesh,i));
                    if (name.StartsWith("mouthSmile",StringComparison.OrdinalIgnoreCase))
                        mesh.SetBlendShapeWeight(i,(18 + 14*Mathf.Cos(.68f*time))*AvatarLipSync.PercentScale(mesh.sharedMesh,i));
                }
        }
    }
}
