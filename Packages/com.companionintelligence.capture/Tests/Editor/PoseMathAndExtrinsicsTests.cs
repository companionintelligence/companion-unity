// Pose arithmetic, and the lens extrinsics ported from Companion-Scan meta/ (CoordinateConversionsTest.kt): the same
// cases with the same expectations, so the Unity port and the Quest app agree on where a headset camera's frame is.

using System;
using System.Collections.Generic;
using NUnit.Framework;
using static Companion.Capture.Tests.TestMath;

namespace Companion.Capture.Tests
{
    public class PoseMathTests
    {
        [Test]
        public void AQuarterTurnAboutY_TakesForwardToRight()
        {
            // Unity's Quaternion.Euler(0, 90, 0) * Vector3.forward is Vector3.right.
            AssertNear(new V3(1, 0, 0), Rotate(Yaw(90), new V3(0, 0, 1)), 1e-6, "+Z to +X");
        }

        [Test]
        public void ComposeWithTheInverse_IsTheIdentity()
        {
            var random = new Random(7);
            for (int i = 0; i < 100; i++)
            {
                PoseF p = RandomPose(random);
                PoseF identity = PoseMath.Compose(p, PoseMath.Inverse(p));
                AssertNear(new V3(0, 0, 0), Position(identity), 1e-5, "position");
                AssertSameRotation(PoseF.Identity, identity, 1e-5, "rotation");
            }
        }

        [Test]
        public void Compose_AppliesTheInnerPoseFirst()
        {
            var a = new PoseF(1, 0, 0, Yaw(90).Qx, Yaw(90).Qy, Yaw(90).Qz, Yaw(90).Qw);
            PoseF b = At(0, 0, 2);
            // b's origin, 2 m along a's forward, which is world +X: (1 + 2, 0, 0).
            AssertNear(new V3(3, 0, 0), Position(PoseMath.Compose(a, b)), 1e-6, "position");
            V3 point = Transform(PoseMath.Compose(a, b), new V3(0, 0, 1));
            AssertNear(Transform(a, Transform(b, new V3(0, 0, 1))), point, 1e-6, "a point goes through b, then a");
        }

        [Test]
        public void Interpolate_HalfWay_IsHalfTheTurnAndHalfTheWay()
        {
            PoseF a = Still();
            var b = new PoseF(2, 0, 0, Yaw(90).Qx, Yaw(90).Qy, Yaw(90).Qz, Yaw(90).Qw);
            PoseF half = PoseMath.Interpolate(a, b, 0.5);
            AssertNear(new V3(1, 0, 0), Position(half), 1e-6, "position");
            Assert.AreEqual(45.0, PoseMath.AngleDegrees(a, half), 1e-3, "rotation");
        }

        [Test]
        public void Interpolate_TakesTheShorterArc()
        {
            PoseF q = Yaw(170);
            var negated = new PoseF(0, 0, 0, -q.Qx, -q.Qy, -q.Qz, -q.Qw);
            PoseF half = PoseMath.Interpolate(Yaw(150), negated, 0.5);
            Assert.AreEqual(160.0, PoseMath.AngleDegrees(Still(), half), 1e-2);
        }

        [Test]
        public void UsablePoses_AreFiniteWithAUnitishQuaternion()
        {
            Assert.IsTrue(PoseMath.IsUsable(Still()));
            Assert.IsFalse(PoseMath.IsUsable(new PoseF(float.NaN, 0, 0, 0, 0, 0, 1)), "NaN");
            Assert.IsFalse(PoseMath.IsUsable(new PoseF(0, 0, 0, 0, 0, 0, 0)), "a zero quaternion");
            Assert.IsFalse(PoseMath.IsUsable(new PoseF(0, 0, 0, 0, 0, 0, float.PositiveInfinity)), "infinity");
        }

        [Test]
        public void UnsetPoses_AreTheOriginUnturned_GiveOrTakeRounding()
        {
            // What the tablet's first keyframe carried in every scan from 30 Nov to 2 Dec, while ARCore said it was
            // tracking: the tags it saw were placed from the origin, in one heap.
            Assert.IsTrue(PoseMath.IsUnset(new PoseF(0, 0, 0, 0, 0, 0, 1)), "the identity (2 Dec, 18:39)");
            Assert.IsTrue(PoseMath.IsUnset(new PoseF(0, 0, 0, 1.5887387e-8f, 1.5887387e-8f, 0, 1)), "rounding (2 Dec, 18:57)");
            Assert.IsTrue(PoseMath.IsUnset(new PoseF(0, 0, 0, -2.6671056e-8f, -5.762265e-8f, 0, 1)), "rounding (1 Dec, 14:54)");
            Assert.IsTrue(PoseMath.IsUnset(new PoseF(0, 0, 0, 0, 0, 0, -1)), "the identity's other quaternion");
            Assert.IsTrue(PoseMath.IsUnset(new PoseF(-0f, 0, 0, 0, 0, 0, 1)), "negative zero is zero");

            Assert.IsFalse(PoseMath.IsUnset(new PoseF(0.0001f, 0, 0, 0, 0, 0, 1)), "a tenth of a millimetre from the origin");
            Assert.IsFalse(PoseMath.IsUnset(new PoseF(0, 0, 0, 0.0000873f, 0, 0, 1)), "turned a hundredth of a degree");
            Assert.IsFalse(PoseMath.IsUnset(new PoseF(0, 0, 0, 0.0087f, 0, 0, 0.99996f)), "turned one degree");
            // The tablet's next keyframe, 1.2 s later.
            Assert.IsFalse(PoseMath.IsUnset(new PoseF(-0.1764f, 0.1129f, 0.0416f, -0.2945f, 0.0589f, 0.0238f, -0.9535f)), "a real pose");
            Assert.IsFalse(PoseMath.IsUnset(new PoseF(0, 0, 0, 0, 0, 0, 0)), "a zero quaternion is not usable, not unset");
            Assert.IsFalse(PoseMath.IsUnset(new PoseF(float.NaN, 0, 0, 0, 0, 0, 1)), "NaN is not usable, not unset");
        }

        [Test]
        public void Normalized_ScalesTheQuaternion_AndMakesZeroTheIdentity()
        {
            PoseF n = PoseMath.Normalized(new PoseF(1, 2, 3, 0, 0, 0, 2));
            Assert.AreEqual(1.0, PoseMath.RotationNorm(n), 1e-6);
            Assert.AreEqual(1f, n.X);
            Assert.AreEqual(1.0, PoseMath.Normalized(new PoseF(0, 0, 0, 0, 0, 0, 0)).Qw, 0.0);
        }
    }

    public class CameraExtrinsicsTests
    {
        private static readonly Random Random = new Random(20261125);

        private static PoseF RandomQuat()
        {
            PoseF p = RandomPose(Random, 0);
            return new PoseF(0, 0, 0, p.Qx, p.Qy, p.Qz, p.Qw);
        }

        [Test]
        public void AHalfTurnLensRotation_MeansTheCameraLooksWhereTheHeadLooks()
        {
            // device → camera = half turn about X: optical axis along -Z_device (forward), image down along -Y_device.
            PoseF c = CameraExtrinsics.HeadFromCamera(new[] { 0.03f, -0.01f, -0.05f }, new[] { 1f, 0f, 0f, 0f }, out bool complete);
            Assert.IsTrue(complete);
            AssertSameRotation(PoseF.Identity, c, 1e-6, "rotation");
            AssertNear(new V3(0.03, -0.01, 0.05), Position(c), 1e-7, "translation");
        }

        [Test]
        public void AnIdentityLensRotation_MeansTheCameraFacesTheWearer()
        {
            // Camera axes equal to the device's: the optical axis is +Z_device, out of the display, towards the face.
            PoseF c = CameraExtrinsics.HeadFromCamera(new[] { 0f, 0f, 0f }, new[] { 0f, 0f, 0f, 1f }, out _);
            AssertNear(new V3(0, 0, -1), Rotate(c, new V3(0, 0, 1)), 1e-6, "forward");
        }

        [Test]
        public void AMissingLensPose_IsTheIdentity_AndSaysSo()
        {
            PoseF c = CameraExtrinsics.HeadFromCamera(null, new[] { 1f, 2f }, out bool complete);
            Assert.IsFalse(complete);
            AssertNear(new V3(0, 0, 0), Position(c), 0.0, "translation");
            AssertSameRotation(PoseF.Identity, c, 0.0, "rotation");
        }

        [Test]
        public void AZeroLensQuaternion_IsNotAPose()
        {
            PoseF c = CameraExtrinsics.HeadFromCamera(new[] { 0f, 0f, 0f }, new[] { 0f, 0f, 0f, 0f }, out bool complete);
            Assert.IsFalse(complete);
            AssertSameRotation(PoseF.Identity, c, 0.0, "rotation");
        }

        /// mq3drecon's reading of the raw lens pose (dataio/image_data_io.py), restated as in the Kotlin test:
        /// translation (x, y, -z); quaternion (-x, -y, z, w), inverted, then composed with a half turn about X;
        /// camera = head ∘ that.
        [Test]
        public void Mq3dreconsReadingOfTheRawLensPose_GivesTheSameCameraPose()
        {
            for (int i = 0; i < 200; i++)
            {
                PoseF head = RandomPose(Random);
                var t = new[] { (float)(Gaussian(Random) * 0.05), (float)(Gaussian(Random) * 0.05), (float)(Gaussian(Random) * 0.05) };
                PoseF q = RandomQuat();
                var qa = new[] { q.Qx, q.Qy, q.Qz, q.Qw };

                var flipped = new PoseF(0, 0, 0, -qa[0], -qa[1], qa[2], qa[3]);
                PoseMath.Multiply(-flipped.Qx, -flipped.Qy, -flipped.Qz, flipped.Qw, 1, 0, 0, 0, out double lx, out double ly, out double lz, out double lw);
                var local = new PoseF(t[0], t[1], -t[2], (float)lx, (float)ly, (float)lz, (float)lw);
                PoseF expected = PoseMath.Compose(head, local);

                PoseF app = CameraExtrinsics.CameraInWorld(head, CameraExtrinsics.HeadFromCamera(t, qa, out _));
                AssertNear(Position(expected), Position(app), 1e-5, "position");
                AssertSameRotation(expected, app, 1e-5, "rotation");
            }
        }

        /// End to end against Android's documented projection (the Kotlin keyframePoseProjectsLikeCamera2): a point in
        /// Camera2's camera frame is taken to the room with p_C = R·(p_D - t), and projected both by Camera2's pinhole and
        /// through the keyframe pose as the server reads it (an OpenGL camera: looks down -Z, +Y up, v down the image).
        [Test]
        public void TheKeyframePose_ProjectsLikeCamera2()
        {
            for (int i = 0; i < 300; i++)
            {
                PoseF head = RandomPose(Random);
                PoseF lensQ = RandomQuat();
                var lensT = new V3(Random.NextDouble() * 0.1 - 0.05, Random.NextDouble() * 0.1 - 0.05, Random.NextDouble() * 0.1 - 0.05);
                double fx = 400 + Random.NextDouble() * 600;
                double fy = fx * (0.95 + Random.NextDouble() * 0.1);
                double cx = 600 + Random.NextDouble() * 80;
                double cy = 440 + Random.NextDouble() * 80;
                var pCam = new V3(Gaussian(Random), Gaussian(Random), 0.5 + Random.NextDouble() * 4);

                // Camera2: p_D = Rᵀ p_C + t; the head frame is the device frame with Z flipped (assumption A2).
                var lensConjugate = new PoseF(0, 0, 0, -lensQ.Qx, -lensQ.Qy, -lensQ.Qz, lensQ.Qw);
                V3 pDevice = Rotate(lensConjugate, pCam) + lensT;
                V3 pScene = Transform(head, new V3(pDevice.X, pDevice.Y, -pDevice.Z));
                double uA = fx * pCam.X / pCam.Z + cx;
                double vA = fy * pCam.Y / pCam.Z + cy;

                PoseF lens = CameraExtrinsics.HeadFromCamera(new[] { (float)lensT.X, (float)lensT.Y, (float)lensT.Z },
                                                             new[] { lensQ.Qx, lensQ.Qy, lensQ.Qz, lensQ.Qw }, out _);
                PoseF keyframe = CameraExtrinsics.KeyframePose(head, lens);

                // The server's world point is the scene point mirrored; the camera frame is the keyframe pose's inverse.
                var world = new V3(pScene.X, pScene.Y, -pScene.Z);
                V3 local = Transform(PoseMath.Inverse(keyframe), world);
                Assert.Less(local.Z, 0.0, "in front of the OpenGL camera");
                double uB = cx + fx * local.X / -local.Z;
                double vB = cy - fy * local.Y / -local.Z;
                // Float poses limit the agreement to a few thousandths of a pixel.
                Assert.AreEqual(uA, uB, 2e-2, "u");
                Assert.AreEqual(vA, vB, 2e-2, "v");
            }
        }
    }
}
