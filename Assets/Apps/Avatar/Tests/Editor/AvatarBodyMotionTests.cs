using Companion.AI.Avatar;
using NUnit.Framework;
using UnityEngine;

namespace Companion.Avatar.Tests
{
    public class AvatarBodyMotionTests
    {
        [Test]
        public void SpeakingGesturesMoveTorsoAndArms_AndTheMixerReportsItsRig()
        {
            var host = new GameObject("Avatar motion test");
            try
            {
                var model = new GameObject("Model");
                model.transform.SetParent(host.transform, false);
                var spine = Bone(model.transform, "Spine");
                Bone(model.transform, "Chest");
                var leftArm = Bone(model.transform, "LeftArm");
                var rightArm = Bone(model.transform, "RightArm");
                Bone(model.transform, "LeftForeArm");
                Bone(model.transform, "RightForeArm");
                var leftRest = leftArm.localRotation;
                var rightRest = rightArm.localRotation;
                var spineRest = spine.localRotation;

                var rig = host.AddComponent<AvatarRig>();
                rig.Configure(null, model.transform);
                var motion = host.AddComponent<AvatarBodyMotion>();
                motion.Configure(rig, null);

                Assert.IsTrue(motion.HasBodyRig);
                StringAssert.Contains("body and arms ready", motion.RigStatus);
                float leftMotion = 0f;
                float rightMotion = 0f;
                float spineMotion = 0f;
                for (int i = 0; i < 20; i++)
                {
                    motion.Tick(0.1f, AvatarMotionState.Speaking);
                    leftMotion = Mathf.Max(leftMotion, Quaternion.Angle(leftRest, leftArm.localRotation));
                    rightMotion = Mathf.Max(rightMotion, Quaternion.Angle(rightRest, rightArm.localRotation));
                    spineMotion = Mathf.Max(spineMotion, Quaternion.Angle(spineRest, spine.localRotation));
                }

                Assert.Greater(leftMotion, 0.1f);
                Assert.Greater(rightMotion, 0.1f);
                Assert.Greater(spineMotion, 0.1f);
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }

        private static Transform Bone(Transform parent, string name)
        {
            var bone = new GameObject(name).transform;
            bone.SetParent(parent, false);
            return bone;
        }
    }
}
