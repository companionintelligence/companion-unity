using System;
using System.Runtime.InteropServices;
using System.Threading;
using AOT;
using UnityEditor;
using UnityEditor.XR.OpenXR.Features;
using UnityEngine;
using UnityEngine.XR.OpenXR.Features;

namespace Companion.Build.XrSimulator
{
    /// <summary>
    /// Lets Unity's Meta AR providers (com.unity.xr.meta-openxr 2.7.0) read the room of the Meta XR Simulator in the
    /// Editor. Two things stop them. This feature answers both, between the provider and the runtime:
    /// <list type="number">
    /// <item><c>xrGetSpaceComponentStatusFB</c> is called with a status structure whose <c>type</c> was never set. The
    /// OpenXR specification requires <c>XR_TYPE_SPACE_COMPONENT_STATUS_FB</c> there, and the simulator checks it, so every
    /// call fails, no space is reported locatable and no plane or bounding box is created. The feature sets <c>type</c>
    /// (and <c>next</c>) before the call goes on.</item>
    /// <item>A plane whose space has a bounding rectangle but no boundary polygon (two of the living room's 18 have
    /// none) makes <c>MetaOpenXRPlaneProvider.GetBoundary</c> throw, and AR Foundation drops the rest of that update. The
    /// feature answers <c>xrGetSpaceBoundary2DFB</c> with the plane's bounding rectangle, as four vertices, where the
    /// runtime returns none.</item>
    /// </list>
    /// <para>
    /// It is for the Editor's Play mode only. Its assembly is Editor-only (so no player contains it), it declares only the
    /// Standalone build target group, <see cref="SimulatorRoomBuildGuard"/> fails a build that has it switched on, and it
    /// acts only when the OpenXR runtime's name (from <c>xrGetInstanceProperties</c>) contains
    /// <see cref="RuntimeNameMarker"/>. On any other runtime it forwards every call untouched.
    /// </para>
    /// <para>
    /// How it hooks in: <c>OpenXRLoader</c> sorts the features by priority, highest first, and hooks
    /// <c>xrGetInstanceProcAddr</c> in reverse, so the highest priority is called first. Meta's lifecycle feature is at
    /// <see cref="int.MaxValue"/> (Android XR's, one less), and every other feature in the project's packages is at 0 or
    /// below. Meta's managed features convert the pointer below them with <c>Marshal.GetDelegateForFunctionPointer</c>, which
    /// throws when it is a thunk made from a delegate of another type, and then XR does not start. <see cref="HookPriority"/>
    /// puts this feature directly under the lifecycle features and above all the others, so they never receive its thunk.
    /// A test keeps it so: nothing but the lifecycle features may sit at or above it.
    /// </para>
    /// <para>Its log line starts with <c>[sim-room]</c>; <see cref="Report"/> gives the counts.</para>
    /// </summary>
    [OpenXRFeature(UiName = "Companion: Meta XR Simulator room (Editor only)",
        BuildTargetGroups = new[] { BuildTargetGroup.Standalone },
        Company = "Companion Intelligence",
        Desc = "Editor only. Lets Unity's Meta AR providers read the Meta XR Simulator's room: sets the type of a status " +
               "structure they leave unset, and gives a plane with no boundary its bounding rectangle. Acts only when the " +
               "OpenXR runtime's name contains \"Simulator\".",
        OpenxrExtensionStrings = "",
        Version = "1.0.0",
        Category = FeatureCategory.Feature,
        Priority = HookPriority,
        FeatureId = FeatureId)]
    public sealed class SimulatorRoomFeature : OpenXRFeature
    {
        /// <summary>The feature's id, which the simulator's build profile lists.</summary>
        public const string FeatureId = "com.companionintelligence.openxr.feature.simulator-room";

        /// <summary>
        /// The feature's priority: below Meta's lifecycle feature (<see cref="int.MaxValue"/>), above every other feature
        /// (see the class description).
        /// </summary>
        public const int HookPriority = 1_000_000;

        /// <summary>The feature acts only on a runtime whose name contains this.</summary>
        public const string RuntimeNameMarker = "Simulator";

        [SerializeField, Tooltip("Set the type of the status structure that Unity's Meta providers pass to " +
                                 "xrGetSpaceComponentStatusFB unset. Without it the simulator rejects every call and the " +
                                 "room is empty.")]
        bool m_SetStatusType = true;

        [SerializeField, Tooltip("Answer xrGetSpaceBoundary2DFB with the plane's bounding rectangle, as four vertices, where " +
                                 "the runtime returns no polygon. Without it a plane with no boundary stops the plane update.")]
        bool m_PadEmptyBoundaries = true;

        /// <summary>Whether the status structure's type is set before <c>xrGetSpaceComponentStatusFB</c> goes on.</summary>
        public bool SetStatusType => m_SetStatusType;

        /// <summary>Whether a plane with no boundary polygon gets its bounding rectangle as one.</summary>
        public bool PadEmptyBoundaries => m_PadEmptyBoundaries;

        /// <summary>True while the OpenXR runtime of the running session is a simulator and the fixes are on.</summary>
        public static bool Active => s_Active;

        // OpenXR (Khronos' openxr.h; XR_FB_spatial_entity, XR_FB_scene). The structures are read and written in place.
        internal const int XrSuccess = 0;
        internal const int XrErrorFunctionUnsupported = -7;
        internal const int XrErrorSizeInsufficient = -11;
        internal const int TypeInstanceProperties = 32;
        internal const int TypeSpaceComponentStatus = 1000113001;
        internal const int PropertiesSize = 152;          // type, next, runtimeVersion, runtimeName[XR_MAX_RUNTIME_NAME_SIZE = 128]
        internal const int RuntimeNameOffset = 24;
        internal const int TypeOffset = 0;                // the first field of every structure
        internal const int NextOffset = 8;
        internal const int BoundaryCapacityOffset = 16;   // XrBoundary2DFB: type, next, vertexCapacityInput,
        internal const int BoundaryCountOffset = 20;      //   vertexCountOutput, vertices
        internal const int BoundaryVerticesOffset = 24;
        internal const int RectSize = 16;                 // XrRect2Df: offset.x, offset.y, extent.width, extent.height
        internal const int CornerCount = 4;

        const string PropertiesFunction = "xrGetInstanceProperties";
        const string StatusFunction = "xrGetSpaceComponentStatusFB";
        const string BoundaryFunction = "xrGetSpaceBoundary2DFB";
        const string BoxFunction = "xrGetSpaceBoundingBox2DFB";

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int GetInstanceProcAddr(ulong instance, IntPtr name, IntPtr function);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int GetInstanceProperties(ulong instance, IntPtr properties);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int GetSpaceComponentStatus(ulong space, int componentType, IntPtr status);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int GetSpaceBoundary2D(ulong session, ulong space, IntPtr boundary);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int GetSpaceBoundingBox2D(ulong session, ulong space, IntPtr rect);

        // The chain below this feature, and what this feature hands to the code above it. The delegates are kept in fields
        // because native code holds only their function pointers.
        static GetInstanceProcAddr s_Next;
        static GetInstanceProcAddr s_ProcAddrDelegate;
        static GetSpaceComponentStatus s_StatusDelegate;
        static GetSpaceBoundary2D s_BoundaryDelegate;
        static IntPtr s_ProcAddrPointer, s_StatusPointer, s_BoundaryPointer;

        // The real functions, found when the provider looks them up, and the instance that was last identified.
        static GetSpaceComponentStatus s_RealStatus;
        static GetSpaceBoundary2D s_RealBoundary;
        static GetSpaceBoundingBox2D s_RealBox;
        static ulong s_Identified;
        static string s_RuntimeName = "";

        // Read by the wrappers on every call: plain flags, no locks.
        static volatile bool s_Active;
        static volatile bool s_SetType;
        static volatile bool s_Pad;

        static long s_StatusCalls, s_TypesSet, s_BoundariesPadded;
        static readonly object s_Lock = new object();

        /// <summary>True when an OpenXR runtime of this name is one the feature acts on.</summary>
        internal static bool IsSimulatorRuntime(string runtimeName) =>
            !string.IsNullOrEmpty(runtimeName) && runtimeName.IndexOf(RuntimeNameMarker, StringComparison.Ordinal) >= 0;

        /// <summary>One line: the runtime, whether the feature acts on it, and what it has done since the counts were cleared.</summary>
        public static string Report() =>
            "OpenXR runtime \"" + s_RuntimeName + "\", " + (s_Active ? "fixes on" : "left alone") +
            "; xrGetSpaceComponentStatusFB calls " + Interlocked.Read(ref s_StatusCalls) +
            " (type set on " + Interlocked.Read(ref s_TypesSet) + ")" +
            "; empty plane boundaries padded " + Interlocked.Read(ref s_BoundariesPadded);

        /// <summary>Sets the counts to zero.</summary>
        public static void ClearCounts()
        {
            Interlocked.Exchange(ref s_StatusCalls, 0);
            Interlocked.Exchange(ref s_TypesSet, 0);
            Interlocked.Exchange(ref s_BoundariesPadded, 0);
        }

        protected override IntPtr HookGetInstanceProcAddr(IntPtr func)
        {
            if (func == IntPtr.Zero) return func;
            try
            {
                s_Next = Marshal.GetDelegateForFunctionPointer<GetInstanceProcAddr>(func);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[sim-room] left out of the OpenXR call chain: " + e.Message);
                return func;
            }

            s_SetType = m_SetStatusType;
            s_Pad = m_PadEmptyBoundaries;
            Forget();
            if (s_ProcAddrDelegate == null)
            {
                s_ProcAddrDelegate = ProcAddrHook;
                s_StatusDelegate = StatusHook;
                s_BoundaryDelegate = BoundaryHook;
                s_ProcAddrPointer = Marshal.GetFunctionPointerForDelegate(s_ProcAddrDelegate);
                s_StatusPointer = Marshal.GetFunctionPointerForDelegate(s_StatusDelegate);
                s_BoundaryPointer = Marshal.GetFunctionPointerForDelegate(s_BoundaryDelegate);
            }
            return s_ProcAddrPointer;
        }

        protected override void OnInstanceDestroy(ulong xrInstance) => Forget();

        static void Forget()
        {
            s_Active = false;
            s_Identified = 0;
            s_RealStatus = null;
            s_RealBoundary = null;
            s_RealBox = null;
        }

        [MonoPInvokeCallback(typeof(GetInstanceProcAddr))]
        static int ProcAddrHook(ulong instance, IntPtr name, IntPtr function)
        {
            int result = s_Next(instance, name, function);
            if (result != XrSuccess || function == IntPtr.Zero || name == IntPtr.Zero) return result;
            try
            {
                if (instance != 0 && instance != s_Identified) Identify(instance);
                if (!s_Active) return result;
                if (NameIs(name, StatusFunction))
                {
                    if (!s_SetType) return result;
                    IntPtr real = Marshal.ReadIntPtr(function);
                    if (real == IntPtr.Zero || real == s_StatusPointer) return result;
                    s_RealStatus = Marshal.GetDelegateForFunctionPointer<GetSpaceComponentStatus>(real);
                    Marshal.WriteIntPtr(function, s_StatusPointer);
                }
                else if (NameIs(name, BoundaryFunction))
                {
                    if (!s_Pad) return result;
                    IntPtr real = Marshal.ReadIntPtr(function);
                    if (real == IntPtr.Zero || real == s_BoundaryPointer) return result;
                    IntPtr box = Resolve(instance, BoxFunction);
                    s_RealBox = box == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<GetSpaceBoundingBox2D>(box);
                    s_RealBoundary = Marshal.GetDelegateForFunctionPointer<GetSpaceBoundary2D>(real);
                    Marshal.WriteIntPtr(function, s_BoundaryPointer);
                }
            }
            catch (Exception e)
            {
                // A lookup that cannot be wrapped is answered as the runtime gave it.
                Debug.LogWarning("[sim-room] left a function as the runtime gave it: " + e.Message);
            }
            return result;
        }

        // The first lookup that carries an instance: ask the runtime its name. Not tied to a callback order, so it holds
        // whichever feature (or Meta's native code) looks a function up first.
        static void Identify(ulong instance)
        {
            lock (s_Lock)
            {
                if (instance == s_Identified) return;
                s_Identified = instance;
                s_Active = false;
                string name = null;
                try
                {
                    name = RuntimeName(instance);
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[sim-room] could not read the OpenXR runtime's name: " + e.Message);
                }
                s_RuntimeName = name ?? "";
                s_Active = IsSimulatorRuntime(name);
                Debug.Log("[sim-room] OpenXR runtime \"" + s_RuntimeName + "\": " + (s_Active
                    ? "setting the status type " + OnOff(s_SetType) + ", padding empty plane boundaries " + OnOff(s_Pad)
                    : "not a simulator, left alone"));
            }
        }

        static string OnOff(bool on) => on ? "on" : "off";

        static string RuntimeName(ulong instance)
        {
            IntPtr function = Resolve(instance, PropertiesFunction);
            if (function == IntPtr.Zero) return null;
            var getProperties = Marshal.GetDelegateForFunctionPointer<GetInstanceProperties>(function);
            IntPtr properties = Marshal.AllocHGlobal(PropertiesSize);
            try
            {
                for (int offset = 0; offset < PropertiesSize; offset += 8) Marshal.WriteInt64(properties, offset, 0);
                Marshal.WriteInt32(properties, TypeOffset, TypeInstanceProperties);
                return getProperties(instance, properties) == XrSuccess
                    ? Marshal.PtrToStringAnsi(IntPtr.Add(properties, RuntimeNameOffset))
                    : null;
            }
            finally
            {
                Marshal.FreeHGlobal(properties);
            }
        }

        // A function pointer, asked of the chain below this feature.
        static IntPtr Resolve(ulong instance, string name)
        {
            IntPtr text = Marshal.StringToHGlobalAnsi(name);
            IntPtr slot = Marshal.AllocHGlobal(IntPtr.Size);
            try
            {
                Marshal.WriteIntPtr(slot, IntPtr.Zero);
                return s_Next(instance, text, slot) == XrSuccess ? Marshal.ReadIntPtr(slot) : IntPtr.Zero;
            }
            finally
            {
                Marshal.FreeHGlobal(text);
                Marshal.FreeHGlobal(slot);
            }
        }

        // Compares a C string with a name without making a managed string; never reads past the terminator.
        static bool NameIs(IntPtr name, string expected)
        {
            for (int i = 0; i < expected.Length; i++)
                if (Marshal.ReadByte(name, i) != (byte)expected[i]) return false;
            return Marshal.ReadByte(name, expected.Length) == 0;
        }

        // The provider calls this about a thousand times a second: no allocation, no lock, no logging.
        [MonoPInvokeCallback(typeof(GetSpaceComponentStatus))]
        static int StatusHook(ulong space, int componentType, IntPtr status)
        {
            var real = s_RealStatus;
            if (real == null) return XrErrorFunctionUnsupported;
            Interlocked.Increment(ref s_StatusCalls);
            return CallStatus(real, space, componentType, status, s_Active && s_SetType);
        }

        internal static int CallStatus(GetSpaceComponentStatus real, ulong space, int componentType, IntPtr status, bool setType)
        {
            if (setType && status != IntPtr.Zero && Marshal.ReadInt32(status, TypeOffset) != TypeSpaceComponentStatus)
            {
                Marshal.WriteInt32(status, TypeOffset, TypeSpaceComponentStatus);
                Marshal.WriteIntPtr(status, NextOffset, IntPtr.Zero);
                Interlocked.Increment(ref s_TypesSet);
            }
            return real(space, componentType, status);
        }

        [MonoPInvokeCallback(typeof(GetSpaceBoundary2D))]
        static int BoundaryHook(ulong session, ulong space, IntPtr boundary)
        {
            var real = s_RealBoundary;
            if (real == null) return XrErrorFunctionUnsupported;
            return CallBoundary2D(real, s_Active && s_Pad ? s_RealBox : null, session, space, boundary);
        }

        /// <summary>
        /// <c>xrGetSpaceBoundary2DFB</c>, then, when the runtime answers success with no vertices and <paramref name="box"/>
        /// is given, the space's bounding rectangle as the polygon: four vertices, counter-clockwise from the rectangle's
        /// minimum corner. The two-call idiom holds: capacity 0 gets the count, a buffer of four or more is filled, and a
        /// smaller one gets <c>XR_ERROR_SIZE_INSUFFICIENT</c> and the count.
        /// </summary>
        internal static int CallBoundary2D(GetSpaceBoundary2D real, GetSpaceBoundingBox2D box, ulong session, ulong space, IntPtr boundary)
        {
            int result = real(session, space, boundary);
            if (box == null || boundary == IntPtr.Zero || result != XrSuccess) return result;
            if (Marshal.ReadInt32(boundary, BoundaryCountOffset) != 0) return result;
            try
            {
                IntPtr rect = Marshal.AllocHGlobal(RectSize);
                try
                {
                    if (box(session, space, rect) != XrSuccess) return result;
                    float x = ReadSingle(rect, 0), y = ReadSingle(rect, 4), width = ReadSingle(rect, 8), height = ReadSingle(rect, 12);
                    if (!(width > 0f) || !(height > 0f)) return result;

                    uint capacity = (uint)Marshal.ReadInt32(boundary, BoundaryCapacityOffset);
                    if (capacity == 0)
                    {
                        Marshal.WriteInt32(boundary, BoundaryCountOffset, CornerCount);
                        return XrSuccess;
                    }
                    if (capacity < CornerCount)
                    {
                        Marshal.WriteInt32(boundary, BoundaryCountOffset, CornerCount);
                        return XrErrorSizeInsufficient;
                    }
                    IntPtr vertices = Marshal.ReadIntPtr(boundary, BoundaryVerticesOffset);
                    if (vertices == IntPtr.Zero) return result;
                    WriteCorner(vertices, 0, x, y);
                    WriteCorner(vertices, 1, x + width, y);
                    WriteCorner(vertices, 2, x + width, y + height);
                    WriteCorner(vertices, 3, x, y + height);
                    Marshal.WriteInt32(boundary, BoundaryCountOffset, CornerCount);
                    Interlocked.Increment(ref s_BoundariesPadded);
                    return XrSuccess;
                }
                finally
                {
                    Marshal.FreeHGlobal(rect);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[sim-room] left an empty plane boundary as the runtime gave it: " + e.Message);
                return result;
            }
        }

        static float ReadSingle(IntPtr pointer, int offset) => BitConverter.Int32BitsToSingle(Marshal.ReadInt32(pointer, offset));

        static void WriteCorner(IntPtr vertices, int index, float x, float y)
        {
            Marshal.WriteInt32(vertices, index * 8, BitConverter.SingleToInt32Bits(x));
            Marshal.WriteInt32(vertices, index * 8 + 4, BitConverter.SingleToInt32Bits(y));
        }
    }
}
