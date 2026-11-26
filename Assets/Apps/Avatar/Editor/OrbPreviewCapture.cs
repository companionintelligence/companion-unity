using System;
using System.IO;
using Companion.AI;
using Companion.AI.Avatar;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Companion.Avatar.EditorTools
{
    /// <summary>
    /// Renders the Green Orb (<see cref="OrbAvatar"/>) at rest, listening, thinking and speaking to PNG files, for review
    /// and docs, without a device:
    ///   Unity -batchmode -quit -projectPath . -executeMethod Companion.Avatar.EditorTools.OrbPreviewCapture.Capture -orbPreviewOut Builds/orb-preview
    /// or Companion > Avatar > Capture orb preview. It drives the orb with made-up signals (a syllable pattern for speech),
    /// in a scratch scene that is never saved. Needs a graphics device: do not pass -nographics.
    /// </summary>
    public static class OrbPreviewCapture
    {
        private const string DefaultOut = "Builds/orb-preview";
        private const int Size = 720;
        private const float FrameTime = 1f / 60f;

        [MenuItem("Companion/Avatar/Capture orb preview")]
        public static void CaptureFromMenu() => Capture(DefaultOut);

        /// <summary>The batch-mode entry point.</summary>
        public static void Capture() => Capture(ArgValue("-orbPreviewOut") ?? DefaultOut);

        public static void Capture(string outDir)
        {
            Directory.CreateDirectory(outDir);
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(AvatarSceneBuilder.OrbShaderPath);
            if (shader == null) throw new InvalidOperationException("[OrbPreviewCapture] No shader at " + AvatarSceneBuilder.OrbShaderPath);

            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var camera = new GameObject("Preview camera").AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.039f, 0.078f, 0.086f, 1f);
            camera.fieldOfView = 30f;
            camera.nearClipPlane = 0.05f;
            var centre = new Vector3(0f, OrbAvatar.DefaultHeight, 0f);
            camera.transform.position = centre + new Vector3(0f, 0f, 1.0f);
            camera.transform.LookAt(centre);

            var host = new GameObject("Orb");
            host.transform.position = centre;
            var orb = host.AddComponent<OrbAvatar>();
            orb.Configure(shader, null);
            orb.EnsureBuilt();
            if (!orb.IsBuilt) throw new InvalidOperationException("[OrbPreviewCapture] The orb did not build: is the shader supported here?");

            var target = new RenderTexture(Size, Size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
            camera.targetTexture = target;
            var pixels = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
            try
            {
                Run(orb, 3f, _ => Mood(OrbMood.Idle));
                Save(camera, target, pixels, Path.Combine(outDir, "orb-idle.png"));
                Run(orb, 1.5f, _ => Mood(OrbMood.Listening));
                Save(camera, target, pixels, Path.Combine(outDir, "orb-listening.png"));
                Run(orb, 1.5f, _ => Mood(OrbMood.Thinking));
                Save(camera, target, pixels, Path.Combine(outDir, "orb-thinking.png"));
                float t = 0f;
                for (int i = 0; i < 3; i++)
                {
                    t = Run(orb, 0.35f + 0.1f * i, s => Syllables(t + s), t);
                    Save(camera, target, pixels, Path.Combine(outDir, "orb-speaking-" + i + ".png"));
                }
                Debug.Log("[OrbPreviewCapture] Wrote the orb's states to " + Path.GetFullPath(outDir));
            }
            finally
            {
                camera.targetTexture = null;
                UnityEngine.Object.DestroyImmediate(target);
                UnityEngine.Object.DestroyImmediate(pixels);
                UnityEngine.Object.DestroyImmediate(host);
            }
        }

        private static OrbInput Mood(OrbMood mood) => new OrbInput { Status = mood };

        /// <summary>Syllables: loud for 0.15 s, quiet for 0.15 s, as in the motion tests.</summary>
        private static OrbInput Syllables(float t)
        {
            float energy = (int)Math.Floor(t / 0.15f) % 2 == 0 ? 0.8f : 0.08f;
            return new OrbInput { Status = OrbMood.Speaking, Speaking = true, Energy = energy, High = energy / 2f };
        }

        /// <summary>Ticks the orb for <paramref name="seconds"/> of frames; returns the time reached.</summary>
        private static float Run(OrbAvatar orb, float seconds, Func<float, OrbInput> input, float start = 0f)
        {
            int frames = Mathf.RoundToInt(seconds / FrameTime);
            for (int i = 0; i < frames; i++) orb.Tick(input(i * FrameTime), FrameTime);
            return start + frames * FrameTime;
        }

        private static void Save(Camera camera, RenderTexture target, Texture2D pixels, string path)
        {
            camera.Render();
            var previous = RenderTexture.active;
            RenderTexture.active = target;
            pixels.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
            pixels.Apply();
            RenderTexture.active = previous;
            File.WriteAllBytes(path, pixels.EncodeToPNG());
        }

        private static string ArgValue(string name)
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == name) return args[i + 1];
            return null;
        }
    }
}
