using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Companion.Build.XrSimulator;
using Companion.Core.Devices;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Compilation;
using UnityEditor.XR.OpenXR.Features;
using UnityEngine;
using UnityEngine.XR.OpenXR.Features;

namespace Companion.Build.Tests
{
    /// <summary>
    /// The Editor-only feature that lets Unity's Meta providers read Meta XR Simulator's room (Companion.Build.XrSimulator):
    /// that it cannot reach a player, that it acts only on a simulator, and what it does to the two calls it wraps.
    /// </summary>
    public class SimulatorRoomTests
    {
        const string AssemblyName = "Companion.Build.XrSimulator";
        const string AsmdefPath = "Assets/Build/XrSimulator/Companion.Build.XrSimulator.asmdef";
        const int StatusType = 1000113001;

        [Serializable]
        class AsmdefFile
        {
            public string name;
            public string[] includePlatforms;
            public string[] excludePlatforms;
        }

        [Test]
        public void TheAssembly_IsDefinedForTheEditorAlone()
        {
            var asmdef = JsonUtility.FromJson<AsmdefFile>(File.ReadAllText(AsmdefPath));
            Assert.AreEqual(AssemblyName, asmdef.name);
            CollectionAssert.AreEqual(new[] { "Editor" }, asmdef.includePlatforms);
            CollectionAssert.IsEmpty(asmdef.excludePlatforms);
            Assert.AreEqual(AssemblyName, typeof(SimulatorRoomFeature).Assembly.GetName().Name);
        }

        [Test]
        public void TheAssembly_IsInTheEditorAndInNoPlayer()
        {
            var inEditor = CompilationPipeline.GetAssemblies(AssembliesType.Editor).Select(a => a.name).ToList();
            var inPlayers = CompilationPipeline.GetAssemblies(AssembliesType.PlayerWithoutTestAssemblies).Select(a => a.name).ToList();
            CollectionAssert.Contains(inEditor, AssemblyName);
            CollectionAssert.DoesNotContain(inPlayers, AssemblyName);
        }

        [Test]
        public void TheFeature_DeclaresTheStandaloneGroupAlone()
        {
            var attribute = (OpenXRFeatureAttribute)Attribute.GetCustomAttribute(typeof(SimulatorRoomFeature), typeof(OpenXRFeatureAttribute), false);
            Assert.IsNotNull(attribute);
            CollectionAssert.AreEqual(new[] { BuildTargetGroup.Standalone }, attribute.BuildTargetGroups);
            Assert.AreEqual(SimulatorRoomFeature.FeatureId, attribute.FeatureId);
            Assert.AreEqual(SimulatorRoomFeature.HookPriority, attribute.Priority);
        }

        [Test]
        public void ThePriority_IsBelowTheLifecycleFeaturesAndAboveEveryOtherFeature()
        {
            var atOrAbove = TypeCache.GetTypesDerivedFrom<OpenXRFeature>()
                .Where(t => t != typeof(SimulatorRoomFeature))
                .Select(t => (type: t, attribute: (OpenXRFeatureAttribute)Attribute.GetCustomAttribute(t, typeof(OpenXRFeatureAttribute), false)))
                .Where(p => p.attribute != null && p.attribute.Priority >= SimulatorRoomFeature.HookPriority)
                .Select(p => p.type.Name)
                .ToList();
            Assert.IsNotEmpty(atOrAbove, "Meta's lifecycle feature is the one above");
            foreach (var name in atOrAbove) Assert.AreEqual("OpenXRLifeCycleFeature", name);
            Assert.Greater(SimulatorRoomFeature.HookPriority, 0);
            Assert.Less(SimulatorRoomFeature.HookPriority, int.MaxValue - 1);
        }

        [Test]
        public void TheOptions_AreSerializedFields_OnByDefault()
        {
            var feature = ScriptableObject.CreateInstance<SimulatorRoomFeature>();
            try
            {
                Assert.IsTrue(feature.SetStatusType);
                Assert.IsTrue(feature.PadEmptyBoundaries);
                var serialized = new SerializedObject(feature);
                Assert.IsTrue(serialized.FindProperty("m_SetStatusType").boolValue);
                Assert.IsTrue(serialized.FindProperty("m_PadEmptyBoundaries").boolValue);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(feature);
            }
        }

        [Test]
        public void NoBuildProfileListsTheFeature_ExceptTheSimulatorRoomProfile()
        {
            foreach (var product in DeviceCatalog.Products)
            foreach (var device in DeviceCatalog.BuildDevices)
            foreach (var development in new[] { false, true })
            foreach (var route in new[] { XrRoute.KhronosOpenXR, XrRoute.PicoIntegration })
            {
                var profile = BuildMatrix.Create(product, device, route, development);
                CollectionAssert.DoesNotContain(profile.Features, SimulatorRoomFeature.FeatureId, profile.Id + " " + route + (development ? " development" : ""));
            }
            foreach (var profile in BuildMatrix.All())
                CollectionAssert.DoesNotContain(profile.Features, BuildMatrix.SimulatorRoomFeatureId, profile.Id);
            CollectionAssert.DoesNotContain(BuildMatrix.MetaXrSimulator(CompanionProduct.Scan).Features, BuildMatrix.SimulatorRoomFeatureId);
            CollectionAssert.Contains(BuildMatrix.MetaXrSimulatorRoom(CompanionProduct.Scan).Features, BuildMatrix.SimulatorRoomFeatureId);
        }

        [Test]
        public void TheRoomProfile_IsTheSimulatorProfileAndWhatReadsARoom()
        {
            var simulator = BuildMatrix.MetaXrSimulator(CompanionProduct.Scan);
            var room = BuildMatrix.MetaXrSimulatorRoom(CompanionProduct.Scan);
            Assert.AreEqual(BuildTarget.StandaloneOSX, room.Target);
            Assert.AreEqual(XrRoute.KhronosOpenXR, room.Route);
            CollectionAssert.AreEqual(simulator.Loaders, room.Loaders);
            CollectionAssert.IsSubsetOf(simulator.Features, room.Features);
            foreach (var id in new[]
                     {
                         BuildMatrix.MetaSessionFeature, BuildMatrix.MetaPlaneFeature, BuildMatrix.MetaBoundingBoxFeature,
                         BuildMatrix.MetaMeshFeature, BuildMatrix.MetaRaycastFeature, BuildMatrix.SimulatorRoomFeatureId,
                     })
                CollectionAssert.Contains(room.Features, id);
            Assert.AreEqual(room.Features.Count, room.Features.Distinct().Count(), "each feature once");
            CollectionAssert.DoesNotContain(room.Features, BuildMatrix.MetaCameraFeature, "the simulator offers no camera images");
            CollectionAssert.DoesNotContain(room.Features, "com.unity.openxr.feature.arfoundation-meta-anchor", "as on a Scan build for Quest");
            var provider = room.FeatureSettings.Single(s => s.Member == "m_PlaneProviderType");
            Assert.AreEqual(BuildMatrix.MetaPlaneFeature, provider.FeatureId);
            Assert.AreEqual("XrFbScene", provider.EnumValue);
            StringAssert.Contains("simulation only", room.Notes.ToLowerInvariant());
        }

        [Test]
        public void TheRoomConfiguration_SwitchesOnMetaXrFeature_OnlyWhenTheCoreSdkOffersIt()
        {
            var asked = new System.Collections.Generic.List<string>();
            var with = XrConfigurator.SimulatorRoomProfile(id =>
            {
                asked.Add(id);
                return true;
            });
            CollectionAssert.AreEqual(new[] { BuildMatrix.MetaXrFeature }, asked, "asked once, about that feature alone");
            CollectionAssert.Contains(with.Features, BuildMatrix.MetaXrFeature);
            Assert.AreEqual(with.Features.Count, with.Features.Distinct().Count(), "each feature once");

            var without = XrConfigurator.SimulatorRoomProfile(id => false);
            CollectionAssert.DoesNotContain(without.Features, BuildMatrix.MetaXrFeature, "no SDK: nothing listed that cannot be found");
            CollectionAssert.AreEqual(without.Features, with.Features.Where(id => id != BuildMatrix.MetaXrFeature).ToList(), "otherwise the same");
            CollectionAssert.AreEqual(without.FeatureSettings.Select(s => s.ToString()), with.FeatureSettings.Select(s => s.ToString()));
            CollectionAssert.DoesNotContain(BuildMatrix.MetaXrSimulatorRoom(CompanionProduct.Scan).Features, BuildMatrix.MetaXrFeature, "off unless asked");
            CollectionAssert.DoesNotContain(BuildMatrix.MetaXrSimulator(CompanionProduct.Avatar).Features, BuildMatrix.MetaXrFeature);
        }

        [TestCase("Meta XR Simulator", true)]
        [TestCase("Meta XR Simulator 207.1.0", true)]
        [TestCase("Oculus", false)]
        [TestCase("SteamVR/OpenXR", false)]
        [TestCase("simulator", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void OnlyARuntimeWhoseNameHasSimulatorInIt_IsActedOn(string runtimeName, bool expected)
        {
            Assert.AreEqual(expected, SimulatorRoomFeature.IsSimulatorRuntime(runtimeName));
        }

        // A stand-in for the simulator's xrGetSpaceComponentStatusFB: it checks the structure's type, as the OpenXR
        // specification requires, and rejects the call otherwise.
        static int StrictStatus(ulong space, int componentType, IntPtr status)
        {
            if (status == IntPtr.Zero || Marshal.ReadInt32(status, 0) != StatusType) return -1;
            Marshal.WriteInt32(status, 16, 1);
            Marshal.WriteInt32(status, 20, 0);
            return 0;
        }

        // A status structure as the provider passes it: not initialised.
        static IntPtr UninitialisedStatus()
        {
            IntPtr status = Marshal.AllocHGlobal(24);
            for (int i = 0; i < 24; i++) Marshal.WriteByte(status, i, 0xAA);
            return status;
        }

        [Test]
        public void TheStatusType_IsSetBeforeTheCall_AndWithoutItTheStrictRuntimeRejectsTheCall()
        {
            IntPtr status = UninitialisedStatus();
            try
            {
                SimulatorRoomFeature.GetSpaceComponentStatus strict = StrictStatus;
                Assert.AreEqual(-1, SimulatorRoomFeature.CallStatus(strict, 1, 0, status, setType: false), "as Unity's providers meet the simulator");

                Assert.AreEqual(0, SimulatorRoomFeature.CallStatus(strict, 1, 0, status, setType: true));
                Assert.AreEqual(StatusType, Marshal.ReadInt32(status, 0));
                Assert.AreEqual(IntPtr.Zero, Marshal.ReadIntPtr(status, 8), "next is cleared");
                Assert.AreEqual(1, Marshal.ReadInt32(status, 16), "the runtime answered: enabled");
            }
            finally
            {
                Marshal.FreeHGlobal(status);
            }
        }

        [Test]
        public void TheStatusCall_ForwardsItsArguments_AndLeavesARightTypeAlone()
        {
            IntPtr status = Marshal.AllocHGlobal(24);
            try
            {
                Marshal.WriteInt32(status, 0, StatusType);
                Marshal.WriteInt64(status, 8, 0x1234);
                ulong seenSpace = 0;
                int seenComponent = -1;
                IntPtr seenStatus = IntPtr.Zero;
                SimulatorRoomFeature.ClearCounts();
                SimulatorRoomFeature.GetSpaceComponentStatus spy = (space, component, s) =>
                {
                    seenSpace = space;
                    seenComponent = component;
                    seenStatus = s;
                    return 7;
                };
                Assert.AreEqual(7, SimulatorRoomFeature.CallStatus(spy, 42UL, 3, status, setType: true));
                Assert.AreEqual(42UL, seenSpace);
                Assert.AreEqual(3, seenComponent);
                Assert.AreEqual(status, seenStatus);
                Assert.AreEqual(0x1234L, Marshal.ReadInt64(status, 8), "a structure with the right type is not touched");
                StringAssert.Contains("type set on 0", SimulatorRoomFeature.Report());

                Assert.AreEqual(7, SimulatorRoomFeature.CallStatus(spy, 1UL, 0, IntPtr.Zero, setType: true), "no structure: forwarded as is");
                Assert.AreEqual(IntPtr.Zero, seenStatus);
            }
            finally
            {
                Marshal.FreeHGlobal(status);
            }
        }

        static object s_Sink;

        // Unity's Mono reports no per-thread allocation counts, so this counts the collections of a million calls. A control
        // loop that allocates 48 bytes a time must show some, or this runtime cannot tell and the test says so.
        [Test]
        public void TheStatusCall_AllocatesNothing()
        {
            const int calls = 1000000;
            int before = GC.CollectionCount(0);
            for (int i = 0; i < calls; i++) s_Sink = new byte[48];
            int control = GC.CollectionCount(0) - before;
            s_Sink = null;
            if (control < 3) Assert.Ignore("The collections of 48 MB of garbage did not show: " + control + ".");

            IntPtr status = UninitialisedStatus();
            try
            {
                SimulatorRoomFeature.GetSpaceComponentStatus strict = StrictStatus;
                SimulatorRoomFeature.CallStatus(strict, 1, 0, status, setType: true);
                GC.Collect();
                before = GC.CollectionCount(0);
                for (int i = 0; i < calls; i++)
                {
                    Marshal.WriteInt32(status, 0, 0);
                    SimulatorRoomFeature.CallStatus(strict, 1, 0, status, setType: true);
                }
                int collections = GC.CollectionCount(0) - before;
                Assert.LessOrEqual(collections, 1, "collections during a million calls that each set the type and forward the call (the control loop had " + control + ")");
            }
            finally
            {
                Marshal.FreeHGlobal(status);
            }
        }

        // A runtime that holds no polygon for a space (polygonVertices 0) or one of that many vertices, answering the
        // two-call idiom as the specification describes it.
        static SimulatorRoomFeature.GetSpaceBoundary2D Runtime(uint polygonVertices, int failWith = 0) =>
            (session, space, boundary) =>
            {
                if (failWith != 0) return failWith;
                uint capacity = (uint)Marshal.ReadInt32(boundary, 16);
                Marshal.WriteInt32(boundary, 20, (int)polygonVertices);
                if (capacity == 0 || polygonVertices == 0) return 0;
                if (capacity < polygonVertices) return -11;
                IntPtr vertices = Marshal.ReadIntPtr(boundary, 24);
                for (int i = 0; i < polygonVertices * 2; i++) Marshal.WriteInt32(vertices, i * 4, BitConverter.SingleToInt32Bits(9f));
                return 0;
            };

        static SimulatorRoomFeature.GetSpaceBoundingBox2D Box(float x, float y, float width, float height, int result = 0) =>
            (session, space, rect) =>
            {
                if (result != 0) return result;
                Marshal.WriteInt32(rect, 0, BitConverter.SingleToInt32Bits(x));
                Marshal.WriteInt32(rect, 4, BitConverter.SingleToInt32Bits(y));
                Marshal.WriteInt32(rect, 8, BitConverter.SingleToInt32Bits(width));
                Marshal.WriteInt32(rect, 12, BitConverter.SingleToInt32Bits(height));
                return 0;
            };

        static readonly SimulatorRoomFeature.GetSpaceBoundingBox2D NoBoxExpected = (session, space, rect) =>
            throw new AssertionException("The bounding box was asked for, although the runtime gave a polygon or an error.");

        // XrBoundary2DFB with room for `capacity` vertices (a null vertex pointer for capacity 0).
        static IntPtr Boundary(uint capacity, out IntPtr vertices)
        {
            vertices = capacity == 0 ? IntPtr.Zero : Marshal.AllocHGlobal((int)capacity * 8);
            IntPtr boundary = Marshal.AllocHGlobal(32);
            Marshal.WriteInt32(boundary, 0, 1000175002);
            Marshal.WriteInt64(boundary, 8, 0);
            Marshal.WriteInt32(boundary, 16, (int)capacity);
            Marshal.WriteInt32(boundary, 20, 0);
            Marshal.WriteIntPtr(boundary, 24, vertices);
            return boundary;
        }

        static float[] Read(IntPtr vertices, int floats) =>
            Enumerable.Range(0, floats).Select(i => BitConverter.Int32BitsToSingle(Marshal.ReadInt32(vertices, i * 4))).ToArray();

        [Test]
        public void ARuntimePolygon_IsLeftAlone()
        {
            IntPtr boundary = Boundary(8, out var vertices);
            try
            {
                Assert.AreEqual(0, SimulatorRoomFeature.CallBoundary2D(Runtime(3), NoBoxExpected, 1, 2, boundary));
                Assert.AreEqual(3, Marshal.ReadInt32(boundary, 20));
                CollectionAssert.AreEqual(new[] { 9f, 9f, 9f, 9f, 9f, 9f }, Read(vertices, 6));
            }
            finally
            {
                Marshal.FreeHGlobal(vertices);
                Marshal.FreeHGlobal(boundary);
            }
        }

        [Test]
        public void ARuntimeError_IsReturnedAsItIs()
        {
            IntPtr boundary = Boundary(4, out var vertices);
            try
            {
                Assert.AreEqual(-12, SimulatorRoomFeature.CallBoundary2D(Runtime(0, failWith: -12), NoBoxExpected, 1, 2, boundary));
            }
            finally
            {
                Marshal.FreeHGlobal(vertices);
                Marshal.FreeHGlobal(boundary);
            }
        }

        [Test]
        public void ASpaceWithNoPolygon_GetsItsRectangleAsFourVertices_InBothCallsOfTheTwoCallIdiom()
        {
            var box = Box(-0.5f, -0.25f, 1f, 0.5f);

            IntPtr counting = Boundary(0, out _);
            IntPtr filling = Boundary(4, out var vertices);
            try
            {
                Assert.AreEqual(0, SimulatorRoomFeature.CallBoundary2D(Runtime(0), box, 1, 2, counting));
                Assert.AreEqual(4, Marshal.ReadInt32(counting, 20), "the count call says four");

                SimulatorRoomFeature.ClearCounts();
                Assert.AreEqual(0, SimulatorRoomFeature.CallBoundary2D(Runtime(0), box, 1, 2, filling));
                Assert.AreEqual(4, Marshal.ReadInt32(filling, 20));
                CollectionAssert.AreEqual(new[] { -0.5f, -0.25f, 0.5f, -0.25f, 0.5f, 0.25f, -0.5f, 0.25f }, Read(vertices, 8),
                    "counter-clockwise from the minimum corner");
                StringAssert.Contains("boundaries padded 1", SimulatorRoomFeature.Report());
            }
            finally
            {
                Marshal.FreeHGlobal(counting);
                Marshal.FreeHGlobal(vertices);
                Marshal.FreeHGlobal(filling);
            }
        }

        [Test]
        public void ABufferTooSmallForTheFourVertices_GetsSizeInsufficientAndTheCount()
        {
            IntPtr boundary = Boundary(2, out var vertices);
            try
            {
                Assert.AreEqual(-11, SimulatorRoomFeature.CallBoundary2D(Runtime(0), Box(0f, 0f, 1f, 1f), 1, 2, boundary));
                Assert.AreEqual(4, Marshal.ReadInt32(boundary, 20));
            }
            finally
            {
                Marshal.FreeHGlobal(vertices);
                Marshal.FreeHGlobal(boundary);
            }
        }

        [TestCase(0f, 1f, 0)]
        [TestCase(1f, 0f, 0)]
        [TestCase(1f, 1f, -9)]
        public void WithoutARectangleToUse_TheEmptyBoundaryStaysEmpty(float width, float height, int boxResult)
        {
            IntPtr boundary = Boundary(4, out var vertices);
            try
            {
                Assert.AreEqual(0, SimulatorRoomFeature.CallBoundary2D(Runtime(0), Box(0f, 0f, width, height, boxResult), 1, 2, boundary));
                Assert.AreEqual(0, Marshal.ReadInt32(boundary, 20));
            }
            finally
            {
                Marshal.FreeHGlobal(vertices);
                Marshal.FreeHGlobal(boundary);
            }
        }

        [Test]
        public void WithPaddingOff_TheEmptyBoundaryStaysEmpty()
        {
            IntPtr boundary = Boundary(4, out var vertices);
            try
            {
                Assert.AreEqual(0, SimulatorRoomFeature.CallBoundary2D(Runtime(0), null, 1, 2, boundary));
                Assert.AreEqual(0, Marshal.ReadInt32(boundary, 20));
            }
            finally
            {
                Marshal.FreeHGlobal(vertices);
                Marshal.FreeHGlobal(boundary);
            }
        }

        // The hook as the OpenXR loader meets it, in front of a fake runtime that names itself and offers the three functions.
        sealed class FakeChain : IDisposable
        {
            public readonly IntPtr StatusPointer, BoundaryPointer, BoxPointer;
            public readonly IntPtr Pointer;
            readonly SimulatorRoomFeature.GetInstanceProcAddr _delegate;
            readonly SimulatorRoomFeature.GetInstanceProperties _properties;
            readonly SimulatorRoomFeature.GetSpaceComponentStatus _status = StrictStatus;
            readonly SimulatorRoomFeature.GetSpaceBoundary2D _boundary = Runtime(0);
            readonly SimulatorRoomFeature.GetSpaceBoundingBox2D _box = Box(0f, 0f, 2f, 1f);
            readonly IntPtr _propertiesPointer;
            public int Lookups;

            public FakeChain(string runtimeName)
            {
                _properties = (instance, properties) =>
                {
                    byte[] text = System.Text.Encoding.ASCII.GetBytes(runtimeName);
                    Marshal.Copy(text, 0, IntPtr.Add(properties, SimulatorRoomFeature.RuntimeNameOffset), text.Length);
                    return 0;
                };
                _propertiesPointer = Marshal.GetFunctionPointerForDelegate(_properties);
                StatusPointer = Marshal.GetFunctionPointerForDelegate(_status);
                BoundaryPointer = Marshal.GetFunctionPointerForDelegate(_boundary);
                BoxPointer = Marshal.GetFunctionPointerForDelegate(_box);
                _delegate = (instance, name, function) =>
                {
                    Lookups++;
                    string asked = Marshal.PtrToStringAnsi(name);
                    IntPtr found = asked == "xrGetInstanceProperties" ? _propertiesPointer
                        : asked == "xrGetSpaceComponentStatusFB" ? StatusPointer
                        : asked == "xrGetSpaceBoundary2DFB" ? BoundaryPointer
                        : asked == "xrGetSpaceBoundingBox2DFB" ? BoxPointer
                        : IntPtr.Zero;
                    if (found == IntPtr.Zero) return -7;
                    Marshal.WriteIntPtr(function, found);
                    return 0;
                };
                Pointer = Marshal.GetFunctionPointerForDelegate(_delegate);
            }

            public IntPtr Lookup(SimulatorRoomFeature.GetInstanceProcAddr hook, string name)
            {
                IntPtr text = Marshal.StringToHGlobalAnsi(name);
                IntPtr slot = Marshal.AllocHGlobal(IntPtr.Size);
                try
                {
                    Marshal.WriteIntPtr(slot, IntPtr.Zero);
                    return hook(1UL, text, slot) == 0 ? Marshal.ReadIntPtr(slot) : IntPtr.Zero;
                }
                finally
                {
                    Marshal.FreeHGlobal(text);
                    Marshal.FreeHGlobal(slot);
                }
            }

            public void Dispose() => GC.KeepAlive(this);
        }

        static SimulatorRoomFeature.GetInstanceProcAddr HookIn(SimulatorRoomFeature feature, FakeChain chain)
        {
            var method = typeof(SimulatorRoomFeature).GetMethod("HookGetInstanceProcAddr", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(method);
            var pointer = (IntPtr)method.Invoke(feature, new object[] { chain.Pointer });
            return Marshal.GetDelegateForFunctionPointer<SimulatorRoomFeature.GetInstanceProcAddr>(pointer);
        }

        static void Leave(SimulatorRoomFeature feature)
        {
            typeof(SimulatorRoomFeature).GetMethod("OnInstanceDestroy", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(feature, new object[] { 1UL });
        }

        [Test]
        public void OnASimulator_TheHookHandsOutItsWrappers_AndTheWrappedCallsWork()
        {
            var feature = ScriptableObject.CreateInstance<SimulatorRoomFeature>();
            using (var chain = new FakeChain("Meta XR Simulator"))
            {
                try
                {
                    var hook = HookIn(feature, chain);
                    IntPtr status = chain.Lookup(hook, "xrGetSpaceComponentStatusFB");
                    IntPtr boundary = chain.Lookup(hook, "xrGetSpaceBoundary2DFB");
                    Assert.IsTrue(SimulatorRoomFeature.Active);
                    Assert.AreNotEqual(chain.StatusPointer, status, "wrapped");
                    Assert.AreNotEqual(chain.BoundaryPointer, boundary, "wrapped");
                    Assert.AreEqual(chain.BoxPointer, chain.Lookup(hook, "xrGetSpaceBoundingBox2DFB"), "other functions pass through");
                    Assert.AreEqual(IntPtr.Zero, chain.Lookup(hook, "xrNoSuchFunction"), "an unknown name is the runtime's answer");

                    IntPtr uninitialised = UninitialisedStatus();
                    IntPtr empty = Boundary(4, out var vertices);
                    try
                    {
                        var statusCall = Marshal.GetDelegateForFunctionPointer<SimulatorRoomFeature.GetSpaceComponentStatus>(status);
                        Assert.AreEqual(0, statusCall(1, 0, uninitialised), "the strict runtime accepts the call once the type is set");
                        var boundaryCall = Marshal.GetDelegateForFunctionPointer<SimulatorRoomFeature.GetSpaceBoundary2D>(boundary);
                        Assert.AreEqual(0, boundaryCall(1, 2, empty));
                        Assert.AreEqual(4, Marshal.ReadInt32(empty, 20));
                        CollectionAssert.AreEqual(new[] { 0f, 0f, 2f, 0f, 2f, 1f, 0f, 1f }, Read(vertices, 8));
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(uninitialised);
                        Marshal.FreeHGlobal(vertices);
                        Marshal.FreeHGlobal(empty);
                    }
                }
                finally
                {
                    Leave(feature);
                    UnityEngine.Object.DestroyImmediate(feature);
                }
            }
            Assert.IsFalse(SimulatorRoomFeature.Active, "when the instance goes, so does the activity");
        }

        [TestCase("Oculus")]
        [TestCase("SteamVR/OpenXR")]
        [TestCase("")]
        public void OnAnyOtherRuntime_TheHookForwardsEveryLookupUntouched(string runtimeName)
        {
            var feature = ScriptableObject.CreateInstance<SimulatorRoomFeature>();
            using (var chain = new FakeChain(runtimeName))
            {
                try
                {
                    var hook = HookIn(feature, chain);
                    Assert.AreEqual(chain.StatusPointer, chain.Lookup(hook, "xrGetSpaceComponentStatusFB"));
                    Assert.AreEqual(chain.BoundaryPointer, chain.Lookup(hook, "xrGetSpaceBoundary2DFB"));
                    Assert.AreEqual(chain.BoxPointer, chain.Lookup(hook, "xrGetSpaceBoundingBox2DFB"));
                    Assert.IsFalse(SimulatorRoomFeature.Active);
                    StringAssert.Contains("left alone", SimulatorRoomFeature.Report());
                }
                finally
                {
                    Leave(feature);
                    UnityEngine.Object.DestroyImmediate(feature);
                }
            }
        }

        [Test]
        public void TheGuard_FailsABuildWithTheFeatureOn_AndNamesTheFeatureAndTheGroup()
        {
            var e = Assert.Throws<BuildFailedException>(() => SimulatorRoomBuildGuard.Require(BuildTargetGroup.Standalone, true));
            StringAssert.Contains(SimulatorRoomFeature.FeatureId, e.Message);
            StringAssert.Contains("Standalone", e.Message);
            Assert.DoesNotThrow(() => SimulatorRoomBuildGuard.Require(BuildTargetGroup.Standalone, false));
        }

        [Test]
        public void ForTheLengthOfABuild_TheEntryIsMarkedToStayOutOfThePlayer_AndTheFlagsComeBackAsTheyWere()
        {
            var feature = ScriptableObject.CreateInstance<SimulatorRoomFeature>();
            try
            {
                feature.hideFlags = HideFlags.NotEditable;
                SimulatorRoomPlayerExclusion.Exclude(feature);
                Assert.AreEqual(HideFlags.NotEditable | HideFlags.DontSaveInBuild, feature.hideFlags);
                SimulatorRoomPlayerExclusion.Restore();
                Assert.AreEqual(HideFlags.NotEditable, feature.hideFlags);
                SimulatorRoomPlayerExclusion.Restore();
                Assert.AreEqual(HideFlags.NotEditable, feature.hideFlags, "a second restore changes nothing");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(feature);
            }
        }

        [Test]
        public void WithNoEntryInTheGroupsSettings_TheExclusionHasNothingToDo()
        {
            Assert.DoesNotThrow(() => SimulatorRoomPlayerExclusion.Exclude(null));
            Assert.DoesNotThrow(SimulatorRoomPlayerExclusion.Restore);
        }

        [Test]
        public void TheExclusion_RunsAfterTheGuard_AndBeforeTheOpenXRPackagePutsItsSettingsIntoThePlayer()
        {
            var exclusion = new SimulatorRoomPlayerExclusion();
            Assert.IsInstanceOf<IPostprocessBuildWithReport>(exclusion);
            Assert.Greater(exclusion.callbackOrder, new SimulatorRoomBuildGuard().callbackOrder, "a feature that is on fails the build first");
            Assert.Less(exclusion.callbackOrder, 0, "the OpenXR package's build step has order 0");
        }

        [Test]
        public void TheGuard_IsAPreprocessStepThatRunsEarly_AndAnAndroidBuildHasNothingForItToFind()
        {
            var guard = new SimulatorRoomBuildGuard();
            Assert.IsInstanceOf<IPreprocessBuildWithReport>(guard);
            Assert.Less(guard.callbackOrder, 0);
            Assert.IsFalse(SimulatorRoomBuildGuard.IsEnabledFor(BuildTargetGroup.Android), "the feature is not offered to Android");
        }
    }
}
