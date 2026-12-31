using System;
using System.Collections;
using System.Collections.Generic;
using Companion.Core.Devices;
using Companion.Core.XR;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.XR.Hands.OpenXR;
using UnityEngine.XR.OpenXR.Features;
using UnityEngine.XR.OpenXR.Features.Interactions;

namespace Companion.Core.Tests
{
    /// <summary>The headset's question about the hands: asked until it is answered, and a no stands (<see cref="HandTrackingPermission"/>).</summary>
    public class HandTrackingPermissionTests
    {
        /// <summary>A headset whose person the test plays. Every look at the clock moves it by a tenth of a second.</summary>
        private sealed class Headset : HandTrackingPermission.ISystem
        {
            public bool Granted, Refused, Front = true;
            public readonly List<string> Asked = new List<string>();
            public Action<bool?> Answer;
            private double _now = 50;

            public bool IsGranted(string permission) => Granted;
            public bool WasRefused(string permission) => Refused;
            public bool InFront => Front;
            public double Now => _now += 0.1;

            public void Ask(string permission, Action<bool?> answered)
            {
                Asked.Add(permission);
                Answer = answered;
            }
        }

        private Headset _headset;
        private int _refusedBefore;

        [SetUp]
        public void SetUp()
        {
            _refusedBefore = PlayerPrefs.GetInt(HandTrackingPermission.RefusedKey, 0);
            PlayerPrefs.DeleteKey(HandTrackingPermission.RefusedKey);
            HandTrackingPermission.SystemForTests = _headset = new Headset();
        }

        [TearDown]
        public void TearDown()
        {
            HandTrackingPermission.SystemForTests = null;
            if (_refusedBefore != 0) PlayerPrefs.SetInt(HandTrackingPermission.RefusedKey, _refusedBefore);
            else PlayerPrefs.DeleteKey(HandTrackingPermission.RefusedKey);
        }

        /// <summary>One start of the app: runs its question for some frames.</summary>
        private static IEnumerator Start(CompanionDevice device, int frames = 200)
        {
            IEnumerator question = HandTrackingPermission.AskOnce(device);
            Run(question, frames);
            return question;
        }

        private static void Run(IEnumerator question, int frames = 5)
        {
            for (int i = 0; i < frames && question.MoveNext(); i++) { }
        }

        [Test]
        public void TheAura_AsksOnce_AndANoStandsAtEveryLaterStart()
        {
            IEnumerator first = Start(CompanionDevice.XrealAura);
            CollectionAssert.AreEqual(new[] { "android.permission.HAND_TRACKING" }, _headset.Asked);
            _headset.Answer(false);
            Run(first);
            Assert.IsTrue(HandTrackingPermission.IsRefused(CompanionDevice.XrealAura));

            // Android itself forgets a refusal once it stops asking.
            _headset.Refused = false;
            Start(CompanionDevice.XrealAura);
            Assert.AreEqual(1, _headset.Asked.Count, "not asked again");
        }

        [Test]
        public void AQuestionClosedWithoutAnAnswer_IsNotANo()
        {
            IEnumerator first = Start(CompanionDevice.XrealAura);
            _headset.Answer(null);
            Run(first);
            Assert.IsFalse(HandTrackingPermission.IsRefused(CompanionDevice.XrealAura));
            Start(CompanionDevice.XrealAura);
            Assert.AreEqual(2, _headset.Asked.Count);
        }

        [Test]
        public void AllowedInTheSettingsLater_TakesTheNoBack()
        {
            _headset.Refused = true;
            Assert.IsTrue(HandTrackingPermission.IsRefused(CompanionDevice.Pico4Pro));
            _headset.Refused = false;
            Assert.IsTrue(HandTrackingPermission.IsRefused(CompanionDevice.Pico4Pro), "the app remembers it");
            _headset.Granted = true;
            Assert.IsFalse(HandTrackingPermission.IsRefused(CompanionDevice.Pico4Pro));
            Start(CompanionDevice.XrealAura);
            CollectionAssert.IsEmpty(_headset.Asked, "nothing to ask once it is allowed");
        }

        [Test]
        public void TheQuestion_WaitsUntilTheAppsOwnOnesAreAnswered()
        {
            _headset.Front = false;
            IEnumerator question = Start(CompanionDevice.XrealAura, 100);
            CollectionAssert.IsEmpty(_headset.Asked, "another question is open");
            _headset.Front = true;
            Run(question, 100);
            Assert.AreEqual(1, _headset.Asked.Count);
        }

        [Test]
        public void WithoutXr_NothingIsAsked_SoTheMessageAboutItStaysInFront()
        {
            XrStart.StartedForTests = false;
            try { Start(CompanionDevice.XrealAura); }
            finally { XrStart.StartedForTests = null; }
            CollectionAssert.IsEmpty(_headset.Asked);
        }

        [TestCase(CompanionDevice.Pico4Pro, Description = "PICO's runtime asks by itself")]
        [TestCase(CompanionDevice.Quest3)]
        [TestCase(CompanionDevice.SteamFrame)]
        [TestCase(CompanionDevice.AndroidPhone)]
        public void NoOtherDevice_IsAskedByTheApp(CompanionDevice device)
        {
            Start(device);
            CollectionAssert.IsEmpty(_headset.Asked);
        }

        [Test]
        public void HandsOff_LeavesTheControllersOn()
        {
            var features = new OpenXRFeature[]
            {
                ScriptableObject.CreateInstance<HandTracking>(),
                ScriptableObject.CreateInstance<HandInteractionProfile>(),
                ScriptableObject.CreateInstance<OculusTouchControllerProfile>(),
                ScriptableObject.CreateInstance<KHRSimpleControllerProfile>(),
            };
            try
            {
                foreach (OpenXRFeature feature in features) feature.enabled = true;
                HandTrackingPermission.TurnHandsOff(features);
                CollectionAssert.AreEqual(new[] { false, false, true, true }, Array.ConvertAll(features, f => f.enabled));
            }
            finally
            {
                foreach (OpenXRFeature feature in features) UnityEngine.Object.DestroyImmediate(feature);
            }
        }
    }
}
