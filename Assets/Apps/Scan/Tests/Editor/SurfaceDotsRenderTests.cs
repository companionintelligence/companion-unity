using System.Collections.Generic;
using System.IO;
using Companion.Perception;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace Companion.Apps.Scan.Tests
{
    /// The surface dots as the GPU draws them, in the Editor over black (what an additive display shows as clear). A plane
    /// seen head on is a regular grid of small round dots a dot spacing apart, each about the same few pixels wide at any
    /// distance, and nothing else. A dot is round at a slant too, and the grid is the room's: turning or moving the plane's
    /// own pose, as a runtime does while the plane grows, moves no dot. Skipped where there is no graphics device.
    ///
    /// Set COMPANION_SHOT_DIR to a folder to also write the pictures there (dots over grey, for a look).
    public class SurfaceDotsRenderTests
    {
        private const int Size = 512;
        private const float FieldOfView = 60f;

        private readonly List<Object> _made = new List<Object>();

        [TearDown]
        public void Clean()
        {
            foreach (Object made in _made)
            {
                if (made != null) Object.DestroyImmediate(made);
            }
            _made.Clear();
        }

        private struct Blob
        {
            public int Area;
            public float X;
            public float Y;
            public int MinX, MaxX, MinY, MaxY;
            public double SumXX, SumYY, SumXY;
            public float Aspect => (MaxX - MinX + 1) / (float)(MaxY - MinY + 1);

            /// How much longer the blob is than wide, from its second moments: 1 for a round blob, and the same whichever way a
            /// stretched one lies (the box round a dash along a diagonal is square, so Aspect cannot see it). A pixel is a square,
            /// a twelfth of a pixel of variance each way, so even a dash one pixel wide has a width. Read it once Blobs() has
            /// divided X and Y by the area.
            public float Eccentricity
            {
                get
                {
                    double vxx = SumXX / Area - (double)X * X + 1.0 / 12.0;
                    double vyy = SumYY / Area - (double)Y * Y + 1.0 / 12.0;
                    double vxy = SumXY / Area - (double)X * Y;
                    double middle = (vxx + vyy) * 0.5;
                    double spread = System.Math.Sqrt((vxx - vyy) * 0.5 * ((vxx - vyy) * 0.5) + vxy * vxy);
                    return (float)System.Math.Sqrt((middle + spread) / System.Math.Max(middle - spread, 1e-9));
                }
            }
        }

        private static int Peak(Color32 colour) => Mathf.Max(colour.r, Mathf.Max(colour.g, colour.b));

        private static int Brightest(Color32[] pixels)
        {
            int brightest = 0;
            foreach (Color32 pixel in pixels) brightest = Mathf.Max(brightest, Peak(pixel));
            return brightest;
        }

        private static List<Blob> Blobs(Color32[] pixels, int threshold)
        {
            var seen = new bool[pixels.Length];
            var blobs = new List<Blob>();
            var stack = new Stack<int>();
            for (int start = 0; start < pixels.Length; start++)
            {
                if (seen[start] || Peak(pixels[start]) < threshold) continue;
                var blob = new Blob { MinX = int.MaxValue, MinY = int.MaxValue, MaxX = int.MinValue, MaxY = int.MinValue };
                seen[start] = true;
                stack.Push(start);
                while (stack.Count > 0)
                {
                    int at = stack.Pop();
                    int x = at % Size, y = at / Size;
                    blob.Area++;
                    blob.X += x;
                    blob.Y += y;
                    blob.SumXX += (double)x * x;
                    blob.SumYY += (double)y * y;
                    blob.SumXY += (double)x * y;
                    blob.MinX = Mathf.Min(blob.MinX, x);
                    blob.MaxX = Mathf.Max(blob.MaxX, x);
                    blob.MinY = Mathf.Min(blob.MinY, y);
                    blob.MaxY = Mathf.Max(blob.MaxY, y);
                    for (int side = 0; side < 4; side++)
                    {
                        int nx = x + (side == 0 ? 1 : side == 1 ? -1 : 0);
                        int ny = y + (side == 2 ? 1 : side == 3 ? -1 : 0);
                        if (nx < 0 || ny < 0 || nx >= Size || ny >= Size) continue;
                        int next = ny * Size + nx;
                        if (seen[next] || Peak(pixels[next]) < threshold) continue;
                        seen[next] = true;
                        stack.Push(next);
                    }
                }
                blob.X /= blob.Area;
                blob.Y /= blob.Area;
                blobs.Add(blob);
            }
            return blobs;
        }

        /// The distance from each blob to the nearest other one, in pixels, sorted.
        private static List<float> NearestNeighbours(List<Blob> blobs)
        {
            var distances = new List<float>();
            for (int a = 0; a < blobs.Count; a++)
            {
                float nearest = float.MaxValue;
                for (int b = 0; b < blobs.Count; b++)
                {
                    if (a == b) continue;
                    float dx = blobs[a].X - blobs[b].X, dy = blobs[a].Y - blobs[b].Y;
                    nearest = Mathf.Min(nearest, Mathf.Sqrt(dx * dx + dy * dy));
                }
                distances.Add(nearest);
            }
            distances.Sort();
            return distances;
        }

        /// Renders a square plane as the dots material draws it, over black. The plane is laid as AR Foundation lays one:
        /// its mesh in its object's x-z plane, so its normal is the object's y axis. The corners are given in the world, in
        /// order around the square, and the object is put at the given pose, so one surface can be drawn from different
        /// poses (a runtime re-centres a plane, and may turn its pose about its normal, as the plane grows).
        private Color32[] Render(Vector3 cameraPosition, Quaternion cameraRotation, Vector3 planePosition, Quaternion planeRotation,
            Vector3[] worldCorners, string shot)
        {
            Material material = SurfaceDots.CreateMaterial();
            Assert.That(material, Is.Not.Null, "the dots shader is in the project and supported here");
            _made.Add(material);

            var vertices = new Vector3[4];
            Quaternion inverse = Quaternion.Inverse(planeRotation);
            for (int i = 0; i < 4; i++) vertices[i] = inverse * (worldCorners[i] - planePosition);
            var mesh = new Mesh { name = "Test plane" };
            mesh.vertices = vertices;
            mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            _made.Add(mesh);

            var plane = new GameObject("Test plane", typeof(MeshFilter), typeof(MeshRenderer));
            _made.Add(plane);
            plane.transform.SetPositionAndRotation(planePosition, planeRotation);
            plane.GetComponent<MeshFilter>().sharedMesh = mesh;
            plane.GetComponent<MeshRenderer>().sharedMaterial = material;

            var cameraObject = new GameObject("Test camera", typeof(Camera));
            _made.Add(cameraObject);
            cameraObject.transform.SetPositionAndRotation(cameraPosition, cameraRotation);
            Camera camera = cameraObject.GetComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            camera.fieldOfView = FieldOfView;
            camera.nearClipPlane = 0.1f;
            camera.farClipPlane = 80f;
            camera.enabled = false;

            RenderTexture target = RenderTexture.GetTemporary(Size, Size, 24, RenderTextureFormat.ARGB32);
            RenderTexture previous = RenderTexture.active;
            Color32[] pixels;
            try
            {
                camera.targetTexture = target;
                camera.Render();
                RenderTexture.active = target;
                var picture = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
                _made.Add(picture);
                picture.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
                pixels = picture.GetPixels32();
                string folder = System.Environment.GetEnvironmentVariable("COMPANION_SHOT_DIR");
                if (!string.IsNullOrEmpty(folder))
                {
                    Directory.CreateDirectory(folder);
                    var grey = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
                    _made.Add(grey);
                    var lit = new Color32[pixels.Length];
                    for (int i = 0; i < pixels.Length; i++)
                    {
                        // The dots add light over a wall of mid grey, as on an additive display.
                        lit[i] = new Color32((byte)Mathf.Min(255, pixels[i].r + 90), (byte)Mathf.Min(255, pixels[i].g + 90), (byte)Mathf.Min(255, pixels[i].b + 90), 255);
                    }
                    grey.SetPixels32(lit);
                    File.WriteAllBytes(Path.Combine(folder, shot), grey.EncodeToPNG());
                }
            }
            finally
            {
                camera.targetTexture = null;
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                // One plane in each picture: the next render must not draw over this one.
                Clean();
            }
            return pixels;
        }

        private static Vector3[] FloorCorners(float half) =>
            new[] { new Vector3(-half, 0f, -half), new Vector3(half, 0f, -half), new Vector3(half, 0f, half), new Vector3(-half, 0f, half) };

        private static Vector3[] WallCorners(float distance, float half) =>
            new[] { new Vector3(-half, -half, distance), new Vector3(half, -half, distance), new Vector3(half, half, distance), new Vector3(-half, half, distance) };

        /// An 8 m square floor at y = 0, from <paramref name="height"/> metres above its middle, looking straight down.
        private Color32[] RenderFloor(float height, string shot) =>
            Render(new Vector3(0f, height, 0f), Quaternion.Euler(90f, 0f, 0f), Vector3.zero, Quaternion.identity, FloorCorners(4f), shot);

        /// An 8 m square wall <paramref name="distance"/> metres ahead of a camera that looks straight at it (its normal
        /// points back at the camera: the object's y axis is the world's -z, its z axis is up).
        private Color32[] RenderWall(float distance, string shot) =>
            Render(Vector3.zero, Quaternion.identity, new Vector3(0f, 0f, distance), Quaternion.Euler(-90f, 0f, 0f), WallCorners(distance, 4f), shot);

        /// The eye 1.6 m above the floor, looking at it 2.5 m ahead and turned <paramref name="yaw"/> degrees from along the
        /// room's z axis: the floor is seen at about 33 degrees in the middle of the picture. A dot drawn as a circle on the
        /// floor would be a dash there, twice as wide as tall.
        private Color32[] RenderFloorAtASlant(float yaw, string shot)
        {
            float pitch = Mathf.Atan2(1.6f, 2.5f) * Mathf.Rad2Deg;
            return Render(new Vector3(0f, 1.6f, 0f), Quaternion.Euler(pitch, yaw, 0f), Vector3.zero, Quaternion.identity, FloorCorners(15f), shot);
        }

        /// A wall 3 m off that the eye, level, looks at from <paramref name="yaw"/> degrees to one side of its normal.
        private Color32[] RenderObliqueWall(float yaw, string shot) =>
            Render(Vector3.zero, Quaternion.Euler(0f, yaw, 0f), new Vector3(0f, 0f, 3f), Quaternion.Euler(-90f, 0f, 0f), WallCorners(3f, 30f), shot);

        /// The dots in the middle of the picture, where they are far enough apart to be told apart: how many, and how round
        /// they are on average, by the width over the height of the box round each, and by its eccentricity.
        private static void MeasureRoundness(Color32[] pixels, string what, out int counted, out float meanAspect, out float meanEccentricity)
        {
            int brightest = Brightest(pixels);
            Assert.That(brightest, Is.GreaterThanOrEqualTo(150), what + ": dots are drawn");
            float aspects = 0f, eccentricities = 0f;
            counted = 0;
            foreach (Blob blob in Blobs(pixels, brightest / 3))
            {
                if (blob.Area < 4 || blob.Y < 150 || blob.Y > 360 || blob.X < 100 || blob.X > 412) continue;
                aspects += blob.Aspect;
                eccentricities += blob.Eccentricity;
                counted++;
            }
            meanAspect = counted > 0 ? aspects / counted : 0f;
            meanEccentricity = counted > 0 ? eccentricities / counted : 0f;
            TestContext.WriteLine(what + ": " + counted + " dots, mean width over height " + meanAspect + ", mean eccentricity " + meanEccentricity);
        }

        /// Dots that are round on the screen. A round dot is a few pixels, so the pixels make it a little long one way or the
        /// other: about 1.15 by eccentricity on a floor, 1.27 on a wall seen from the side, where the dots are closer. The
        /// bound for each picture is set between that and the least a wrong dot reaches there: a dot measured as a circle on
        /// the plane (a dash, 2 or more), or by a wrongly built inverse of the grid's slope on the screen (1.4 to 4.2).
        private static void AssertRound(Color32[] pixels, string what, float eccentricityBound)
        {
            MeasureRoundness(pixels, what, out int counted, out float aspect, out float eccentricity);
            Assert.That(counted, Is.GreaterThanOrEqualTo(30), what + ": dots counted");
            Assert.That(aspect, Is.InRange(0.75f, 1.3f), what + ": a dot is round on the screen, not a dash");
            Assert.That(eccentricity, Is.LessThanOrEqualTo(eccentricityBound), what + ": and no longer one way than the other, whichever way it lies");
        }

        private static void NeedsAGraphicsDevice()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("no graphics device here (batch mode without graphics)");
        }

        /// Two pictures of one surface from one camera are the same picture, to the rounding of the GPU's arithmetic.
        private static void AssertSamePicture(Color32[] expected, Color32[] actual, string what)
        {
            Assert.AreEqual(expected.Length, actual.Length);
            int worst = 0, differing = 0;
            for (int i = 0; i < expected.Length; i++)
            {
                int difference = Mathf.Max(Mathf.Abs(expected[i].r - actual[i].r), Mathf.Max(Mathf.Abs(expected[i].g - actual[i].g), Mathf.Abs(expected[i].b - actual[i].b)));
                worst = Mathf.Max(worst, difference);
                if (difference > 8) differing++;
            }
            Assert.That(Brightest(expected), Is.GreaterThanOrEqualTo(150), "the picture has its dots");
            TestContext.WriteLine(what + ": " + differing + " pixels differ by more than 8 levels, the worst by " + worst);
            Assert.That(differing, Is.EqualTo(0), what + ": " + differing + " pixels differ by more than 8 levels (the worst by " + worst + ")");
        }

        private static void AssertAGridOfSmallDots(Color32[] pixels)
        {
            int brightest = Brightest(pixels);
            Assert.That(brightest, Is.GreaterThanOrEqualTo(150), "a dot is bright: an additive display shows it as its colour times its alpha");

            List<Blob> blobs = Blobs(pixels, brightest / 3);
            // The camera is over a dot: dots at every multiple of the spacing out to 0.84 m, 15 each way.
            Assert.That(blobs.Count, Is.InRange(215, 235), "dots in view");
            foreach (Blob blob in blobs) Assert.That(blob.Area, Is.InRange(2, 24), "a dot is a few pixels, never a filled patch");

            List<float> neighbours = NearestNeighbours(blobs);
            float metresPerPixel = 2f * 1.5f * Mathf.Tan(FieldOfView * 0.5f * Mathf.Deg2Rad) / Size;
            float spacingInPixels = SurfaceDots.Spacing / metresPerPixel;
            Assert.AreEqual(spacingInPixels, neighbours[neighbours.Count / 2], 0.6f, "the dots are a spacing apart");
        }

        [Test]
        public void AFloorFromAboveIsAGridOfSmallDots_ASpacingApart()
        {
            NeedsAGraphicsDevice();
            AssertAGridOfSmallDots(RenderFloor(1.5f, "surface-dots-1.5m.png"));
        }

        [Test]
        public void AWallHeadOnIsTheSameGridOfSmallDots()
        {
            NeedsAGraphicsDevice();
            AssertAGridOfSmallDots(RenderWall(1.5f, "surface-dots-wall-1.5m.png"));
        }

        [Test]
        public void TheDotsKeepTheirSizeOnScreen_AtAnyDistance()
        {
            NeedsAGraphicsDevice();
            List<Blob> near = Blobs(RenderFloor(1.5f, "surface-dots-1.5m.png"), 60);
            List<Blob> far = Blobs(RenderFloor(3f, "surface-dots-3m.png"), 60);
            float nearArea = 0f, farArea = 0f;
            foreach (Blob blob in near) nearArea += blob.Area;
            foreach (Blob blob in far) farArea += blob.Area;
            nearArea /= near.Count;
            farArea /= far.Count;
            Assert.That(far.Count, Is.GreaterThan(near.Count * 3), "twice as far, four times the dots in view");
            Assert.That(farArea / nearArea, Is.InRange(0.8f, 1.25f), "a dot is the same few pixels wide, near or far");
        }

        [Test]
        public void ADotIsRound_OnAFloorSeenAtASlant()
        {
            NeedsAGraphicsDevice();
            AssertRound(RenderFloorAtASlant(0f, "surface-dots-slant.png"), "a floor looked at along the grid", 1.3f);
        }

        [Test]
        public void ADotIsRound_OnAFloorSeenAtASlantAndTurnedAgainstTheGrid()
        {
            NeedsAGraphicsDevice();
            // The room's grid runs along x and z; a person looks along any way at all. Turned 35 degrees, the grid's rows
            // lie diagonally on the screen, and only a dot that is measured right (both ways, and across) stays round.
            AssertRound(RenderFloorAtASlant(35f, "surface-dots-slant-yawed.png"), "a floor looked at across the grid", 1.45f);
        }

        [Test]
        public void ADotIsRound_OnAWallSeenAtAnAngle()
        {
            NeedsAGraphicsDevice();
            // 55 degrees off the wall's normal, a circle on the wall is a dash standing up, about half as wide as tall.
            AssertRound(RenderObliqueWall(55f, "surface-dots-wall-oblique.png"), "a wall looked at from the side", 1.4f);
        }

        [Test]
        public void MovingAFloorsPose_OrTurningItAboutItsNormal_MovesNoDot()
        {
            NeedsAGraphicsDevice();
            Color32[] reference = RenderFloor(1.5f, "surface-dots-1.5m.png");
            // The same floor from the same camera, its object put elsewhere and turned: what a runtime does to a plane's pose
            // as the plane grows (its centre moves, and the pose may turn in the plane).
            Color32[] moved = Render(new Vector3(0f, 1.5f, 0f), Quaternion.Euler(90f, 0f, 0f), new Vector3(0.37f, 0f, -0.21f),
                Quaternion.Euler(0f, 33f, 0f), FloorCorners(4f), "surface-dots-1.5m-moved.png");
            AssertSamePicture(reference, moved, "the floor's dots stayed where they were");
        }

        [Test]
        public void MovingAWallsPose_OrTurningItAboutItsNormal_MovesNoDot()
        {
            NeedsAGraphicsDevice();
            Color32[] reference = RenderWall(1.5f, "surface-dots-wall-1.5m.png");
            Color32[] moved = Render(Vector3.zero, Quaternion.identity, new Vector3(0.5f, 0.3f, 1.5f),
                Quaternion.Euler(-90f, 0f, 0f) * Quaternion.Euler(0f, 33f, 0f), WallCorners(1.5f, 4f), "surface-dots-wall-1.5m-moved.png");
            AssertSamePicture(reference, moved, "the wall's dots stayed where they were");
        }

        [Test]
        public void APlaneWhoseNormalPointsDown_HasTheSameDotsAsTheFloorBelowIt()
        {
            NeedsAGraphicsDevice();
            Color32[] up = RenderFloor(1.5f, "surface-dots-1.5m.png");
            // Android XR gives a ceiling a pose whose y axis points down: the same surface, the other sign of its normal.
            Color32[] down = Render(new Vector3(0f, 1.5f, 0f), Quaternion.Euler(90f, 0f, 0f), Vector3.zero, Quaternion.Euler(180f, 0f, 0f),
                FloorCorners(4f), "surface-dots-1.5m-normal-down.png");
            AssertSamePicture(up, down, "a plane with its normal down keeps the dots");
        }

        [Test]
        public void AWallWhoseNormalPointsAwayFromTheCamera_HasTheSameDotsAsOneFacingIt()
        {
            NeedsAGraphicsDevice();
            Color32[] facing = RenderWall(1.5f, "surface-dots-wall-1.5m.png");
            Color32[] away = Render(Vector3.zero, Quaternion.identity, new Vector3(0f, 0f, 1.5f), Quaternion.Euler(90f, 0f, 0f),
                WallCorners(1.5f, 4f), "surface-dots-wall-1.5m-normal-away.png");
            AssertSamePicture(facing, away, "a wall with its normal away from the camera keeps the dots");
        }

        [Test]
        public void ADistantPlane_ShowsNoHazeOfCrowdedDots()
        {
            NeedsAGraphicsDevice();
            // Six metres up the dots are nine pixels apart and plain to see: the picture is full of them, at full strength.
            Color32[] nearPixels = RenderFloor(6f, "surface-dots-6m.png");
            // Twelve metres up they are four pixels apart, the same all over a picture of a floor seen from straight above: the
            // fade is about half, so every dot is drawn, faint.
            Color32[] middlePixels = RenderFloor(12f, "surface-dots-12m.png");
            // From 40 m the dots are under two pixels apart: they would smear into a haze, so the shader leaves them out.
            Color32[] farPixels = RenderFloor(40f, "surface-dots-40m.png");
            int near = CountLit(nearPixels), far = CountLit(farPixels);
            float nearLight = Radiance(Brightest(nearPixels)), middleLight = Radiance(Brightest(middlePixels));
            TestContext.WriteLine("lit pixels: 6 m " + near + " (brightest light " + nearLight + "), 12 m " + CountLit(middlePixels) + " (brightest light " + middleLight + "), 40 m " + far);
            Assert.That(near, Is.GreaterThan(25000), "a dot field in view");
            // A dot counts as lit from a faint glow, so how many are lit says little of how bright they are: the brightest does.
            Assert.That(nearLight, Is.GreaterThan(0.5f), "nine pixels apart, a dot is at full strength");
            // Four and a half pixels apart the fade is about half (3 pixels apart is none, 6 is all).
            Assert.That(middleLight, Is.GreaterThan(nearLight * 0.15f).And.LessThan(nearLight * 0.75f), "dots fade out as they crowd: faint, not full strength and not gone");
            Assert.That(far, Is.LessThanOrEqualTo(4), "no haze");
        }

        /// The light a pixel value stands for. An additive display adds light, and in a linear-colour-space project the picture's
        /// bytes are the light encoded as sRGB, so half the light reads as about 0.73 of the bytes.
        private static float Radiance(int encoded)
        {
            float value = encoded / 255f;
            return QualitySettings.activeColorSpace == ColorSpace.Linear ? Mathf.GammaToLinearSpace(value) : value;
        }

        private static int CountLit(Color32[] pixels)
        {
            int lit = 0;
            foreach (Color32 pixel in pixels)
            {
                if (Peak(pixel) > 20) lit++;
            }
            return lit;
        }
    }
}
