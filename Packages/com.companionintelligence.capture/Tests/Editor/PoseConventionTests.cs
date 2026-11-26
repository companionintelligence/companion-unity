// The Aura scaffold's pose-convention checks (Tests/CoreHarness, Program.cs), one NUnit test per check, and the 500
// random rotations as 500 cases.

using System;
using System.Collections.Generic;
using NUnit.Framework;
using static Companion.Capture.Tests.TestMath;

namespace Companion.Capture.Tests
{
    public class PoseConventionTests
    {
        private static readonly PoseF Sample = new PoseF(1f, 2f, 3f, 0.1f, 0.2f, 0.3f, 0.9f);

        [Test]
        public void Position_ZIsMirrored()
        {
            PoseF converted = PoseConvention.ToRightHanded(Sample);
            Assert.IsTrue(Near(converted.X, 1) && Near(converted.Y, 2) && Near(converted.Z, -3));
        }

        [Test]
        public void Rotation_XAndYAreNegated_ZAndWAreKept()
        {
            PoseF converted = PoseConvention.ToRightHanded(Sample);
            Assert.IsTrue(Near(converted.Qx, -0.1) && Near(converted.Qy, -0.2) && Near(converted.Qz, 0.3) && Near(converted.Qw, 0.9));
        }

        [Test]
        public void TheConversion_IsItsOwnInverse()
        {
            PoseF back = PoseConvention.ToRightHanded(PoseConvention.ToRightHanded(Sample));
            Assert.IsTrue(Near(back.X, Sample.X, 1e-6) && Near(back.Y, Sample.Y, 1e-6) && Near(back.Z, Sample.Z, 1e-6) &&
                          Near(back.Qx, Sample.Qx, 1e-6) && Near(back.Qy, Sample.Qy, 1e-6) &&
                          Near(back.Qz, Sample.Qz, 1e-6) && Near(back.Qw, Sample.Qw, 1e-6));
            PoseF fromServer = PoseConvention.FromRightHanded(PoseConvention.ToRightHanded(Sample));
            Assert.AreEqual(Sample.Z, fromServer.Z, 1e-6, "FromRightHanded undoes ToRightHanded");
        }

        private static IEnumerable<TestCaseData> RandomPoses()
        {
            var random = new Random(20261124); // the harness's seed
            for (int i = 0; i < 500; i++)
            {
                yield return new TestCaseData(RandomPose(random)).SetName("RandomPose_" + i.ToString("000"));
            }
        }

        /// A Unity forward vector (+Z), mirrored, must be the converted pose's -Z forward, and the quaternion stays unit.
        [TestCaseSource(nameof(RandomPoses))]
        public void AMirroredUnityForward_IsTheConvertedMinusZ(PoseF unity)
        {
            PoseF rightHanded = PoseConvention.ToRightHanded(unity);
            Assert.IsTrue(Near(QuatLength(rightHanded), 1, 1e-5), "the converted quaternion stays unit length");

            V3 unityForward = Rotate(unity, new V3(0, 0, 1));
            var mirrored = new V3(unityForward.X, unityForward.Y, -unityForward.Z);
            AssertNear(mirrored, Rotate(rightHanded, new V3(0, 0, -1)), 1e-5, "the converted -Z forward");
        }
    }
}
