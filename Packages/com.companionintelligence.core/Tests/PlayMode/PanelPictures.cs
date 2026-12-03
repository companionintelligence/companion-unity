using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Companion.Core.Tests.PlayMode
{
    /// <summary>
    /// Pictures of the apps' panels for a development contact sheet (tools/contact-sheet.ps1): a world panel seen from the
    /// viewer's eye by a camera of its own, turned to the panel and fitted to it, or a phone's screen test surface as the
    /// rig's camera drew it. Each picture is checked to show something, and written as a PNG under the folder an
    /// environment variable names, when it is set. Compass's screenshot tests take theirs the same way.
    /// </summary>
    public static class PanelPictures
    {
        /// <summary>The dark room the pictures are taken in.</summary>
        public static readonly Color Background = new Color(0.10f, 0.11f, 0.13f, 1f);

        /// <summary>A world panel from <paramref name="eye"/>: the camera looks at the panel's centre with a field of view that fits it.</summary>
        public static Texture2D RenderPanel(Canvas canvas, Vector3 eye, int width = 1600, int height = 1200)
        {
            var corners = new Vector3[4];
            ((RectTransform)canvas.transform).GetWorldCorners(corners);
            Vector3 centre = (corners[0] + corners[2]) / 2f;
            Quaternion look = Quaternion.LookRotation(centre - eye, Vector3.up);
            float across = 0f, up = 0f;
            foreach (Vector3 corner in corners)
            {
                Vector3 local = Quaternion.Inverse(look) * (corner - eye);
                if (local.z <= 0.01f) continue;
                across = Mathf.Max(across, Mathf.Abs(Mathf.Atan2(local.x, local.z)));
                up = Mathf.Max(up, Mathf.Abs(Mathf.Atan2(local.y, local.z)));
            }
            float aspect = (float)width / height;
            float fromAcross = 2f * Mathf.Atan(Mathf.Tan(across) / aspect) * Mathf.Rad2Deg;
            float fieldOfView = Mathf.Clamp(Mathf.Max(2f * up * Mathf.Rad2Deg, fromAcross) * 1.12f, 10f, 100f);

            var go = new GameObject("Panel picture camera");
            try
            {
                var camera = go.AddComponent<Camera>();
                camera.enabled = false;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Background;
                camera.fieldOfView = fieldOfView;
                camera.nearClipPlane = 0.02f;
                camera.farClipPlane = 100f;
                go.transform.SetPositionAndRotation(eye, look);
                var target = new RenderTexture(width, height, 24) { antiAliasing = 4 };
                camera.targetTexture = target;
                camera.Render();
                camera.targetTexture = null;
                Texture2D picture = Read(target);
                target.Release();
                UnityEngine.Object.Destroy(target);
                return picture;
            }
            finally
            {
                UnityEngine.Object.Destroy(go);
            }
        }

        /// <summary>What a camera drew into <paramref name="target"/>, as a texture that can be checked and encoded.</summary>
        public static Texture2D Read(RenderTexture target)
        {
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = target;
            var picture = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
            picture.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
            picture.Apply();
            RenderTexture.active = previous;
            return picture;
        }

        /// <summary>
        /// Checks the picture shows something (more than a 200th of it differs from its first pixel), and writes it as
        /// <c>&lt;folder&gt;/&lt;device&gt;/&lt;name&gt;.png</c> when <paramref name="variable"/> names a folder. Destroys the
        /// texture either way. Returns the path written, or null.
        /// </summary>
        public static string Keep(string variable, string device, string name, Texture2D picture)
        {
            try
            {
                Color32[] pixels = picture.GetPixels32();
                int differing = pixels.Count(p => Mathf.Abs(p.r - pixels[0].r) + Mathf.Abs(p.g - pixels[0].g) + Mathf.Abs(p.b - pixels[0].b) > 24);
                Assert.Greater(differing, pixels.Length / 200, name + " on " + device + " shows nothing but one colour");
                string directory = Environment.GetEnvironmentVariable(variable);
                if (string.IsNullOrEmpty(directory)) return null;
                string folder = Path.Combine(directory, device);
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, name + ".png");
                File.WriteAllBytes(path, picture.EncodeToPNG());
                return path;
            }
            finally
            {
                UnityEngine.Object.Destroy(picture);
            }
        }
    }
}
