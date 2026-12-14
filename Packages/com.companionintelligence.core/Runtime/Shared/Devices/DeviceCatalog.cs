using System;

namespace Companion.Core.Devices
{
    /// <summary>The three Companion apps built from this project.</summary>
    public enum CompanionProduct
    {
        Unknown,
        /// <summary>Companion Scan: capture a room and send it to the Scan server.</summary>
        Scan,
        /// <summary>Companion Avatar: talk to the companion.</summary>
        Avatar,
        /// <summary>Companion Compass: places and memories around you, placed in the world.</summary>
        Compass,
    }

    /// <summary>Every device the project builds for, plus the Editor.</summary>
    public enum CompanionDevice
    {
        Unknown,
        Editor,
        MacOS,
        Quest3,
        Pico4Pro,
        XrealAura,
        AndroidPhone,
        IPhone,
        SteamFrame,
    }

    /// <summary>How the device shows the world behind the app.</summary>
    public enum DisplayKind
    {
        /// <summary>A flat screen: a phone with its camera feed behind the scene, or a desktop window.</summary>
        Screen,
        /// <summary>A headset that shows camera passthrough (Quest 3, PICO 4 Pro).</summary>
        VideoPassthrough,
        /// <summary>See-through glasses with an additive display: black draws as transparent (XREAL Aura).</summary>
        OpticalSeeThrough,
    }

    /// <summary>The XR runtime a build uses.</summary>
    public enum XrStack
    {
        None,
        ARCore,
        ARKit,
        OpenXR,
    }

    [Flags]
    public enum InputKinds
    {
        None = 0,
        Controllers = 1,
        Hands = 2,
        Touch = 4,
        Mouse = 8,
        Keyboard = 16,
    }

    /// <summary>What the app can rely on for one device.</summary>
    public readonly struct DeviceTraits
    {
        public CompanionDevice Device { get; }
        public string Id { get; }
        public string DisplayName { get; }
        public bool IsHeadset { get; }
        public DisplayKind Display { get; }
        public XrStack Stack { get; }
        public InputKinds Inputs { get; }

        public DeviceTraits(CompanionDevice device, string id, string displayName, bool isHeadset, DisplayKind display,
                            XrStack stack, InputKinds inputs)
        {
            Device = device;
            Id = id;
            DisplayName = displayName;
            IsHeadset = isHeadset;
            Display = display;
            Stack = stack;
            Inputs = inputs;
        }

        public bool Has(InputKinds kind) => (Inputs & kind) != 0;
        public bool UsesArFoundation => Stack == XrStack.ARCore || Stack == XrStack.ARKit;
        public override string ToString() => DisplayName;
    }

    /// <summary>
    /// The device table, and the ids and scripting defines that the builder and the runtime share.
    /// The builder passes one product define and one device define to every player build
    /// (<c>COMPANION_PRODUCT_SCAN</c>, <c>COMPANION_DEVICE_QUEST3</c>, ...).
    /// </summary>
    public static class DeviceCatalog
    {
        public static readonly CompanionProduct[] Products = { CompanionProduct.Scan, CompanionProduct.Avatar, CompanionProduct.Compass };

        /// <summary>The seven build devices, in the order of the build matrix.</summary>
        public static readonly CompanionDevice[] BuildDevices =
        {
            CompanionDevice.Quest3, CompanionDevice.Pico4Pro, CompanionDevice.XrealAura, CompanionDevice.SteamFrame,
            CompanionDevice.AndroidPhone, CompanionDevice.IPhone, CompanionDevice.MacOS,
        };

        public static DeviceTraits Traits(CompanionDevice device)
        {
            const InputKinds xrInputs = InputKinds.Controllers | InputKinds.Hands;
            switch (device)
            {
                case CompanionDevice.Quest3:
                    return new DeviceTraits(device, "quest3", "Meta Quest 3", true, DisplayKind.VideoPassthrough, XrStack.OpenXR, xrInputs);
                case CompanionDevice.Pico4Pro:
                    return new DeviceTraits(device, "pico4pro", "PICO 4 Pro", true, DisplayKind.VideoPassthrough, XrStack.OpenXR, xrInputs);
                case CompanionDevice.XrealAura:
                    return new DeviceTraits(device, "aura", "XREAL Aura", true, DisplayKind.OpticalSeeThrough, XrStack.OpenXR, InputKinds.Hands | InputKinds.Controllers);
                case CompanionDevice.SteamFrame:
                    // [VERIFY] Valve's Steam Frame docs name no camera passthrough and no hand tracking. VideoPassthrough gives the
                    // headset's opaque card theme here; confirm on a device and correct the display kind and the inputs.
                    return new DeviceTraits(device, "steamframe", "Steam Frame", true, DisplayKind.VideoPassthrough, XrStack.OpenXR, InputKinds.Controllers);
                case CompanionDevice.AndroidPhone:
                    return new DeviceTraits(device, "android", "Android phone or tablet", false, DisplayKind.Screen, XrStack.ARCore, InputKinds.Touch);
                case CompanionDevice.IPhone:
                    return new DeviceTraits(device, "ios", "iPhone", false, DisplayKind.Screen, XrStack.ARKit, InputKinds.Touch);
                case CompanionDevice.MacOS:
                    return new DeviceTraits(device, "macos", "macOS", false, DisplayKind.Screen, XrStack.None, InputKinds.Mouse | InputKinds.Keyboard);
                case CompanionDevice.Editor:
                    return new DeviceTraits(device, "editor", "Unity Editor", false, DisplayKind.Screen, XrStack.None, InputKinds.Mouse | InputKinds.Keyboard);
                default:
                    return new DeviceTraits(CompanionDevice.Unknown, "unknown", "Unknown device", false, DisplayKind.Screen, XrStack.None, InputKinds.Touch | InputKinds.Mouse);
            }
        }

        public static string ProductId(CompanionProduct product) =>
            product == CompanionProduct.Unknown ? "unknown" : product.ToString().ToLowerInvariant();

        /// <summary>Display names: "Companion Scan", "Companion Avatar", "Companion Compass".</summary>
        public static string ProductName(CompanionProduct product) =>
            product == CompanionProduct.Unknown ? "Companion" : "Companion " + product;

        public static string DeviceId(CompanionDevice device) => Traits(device).Id;

        public static bool TryParseProduct(string id, out CompanionProduct product)
        {
            foreach (var p in Products)
            {
                if (string.Equals(ProductId(p), id?.Trim(), StringComparison.OrdinalIgnoreCase)) { product = p; return true; }
            }
            product = CompanionProduct.Unknown;
            return false;
        }

        public static bool TryParseDevice(string id, out CompanionDevice device)
        {
            foreach (var d in BuildDevices)
            {
                if (string.Equals(DeviceId(d), id?.Trim(), StringComparison.OrdinalIgnoreCase)) { device = d; return true; }
            }
            device = CompanionDevice.Unknown;
            return false;
        }

        public static string ProductDefine(CompanionProduct product) => "COMPANION_PRODUCT_" + ProductId(product).ToUpperInvariant();
        public static string DeviceDefine(CompanionDevice device) => "COMPANION_DEVICE_" + DeviceId(device).ToUpperInvariant();
    }
}
