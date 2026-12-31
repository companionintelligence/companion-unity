using System;
using System.Linq;
using System.Text;
using Companion.Core.Devices;

namespace Companion.Build
{
    /// <summary>
    /// The shaders that Avatar looks up by name while it loads a VRM or GLB file. No scene draws with most of them, so Unity
    /// leaves them out unless <c>Assets/Apps/Avatar/Config/AvatarImportMaterials.asset</c> keeps them in.
    /// </summary>
    internal static class ImportShaders
    {
        /// <summary>The player's data file that holds, among other things, the names of all shaders it can look up.</summary>
        internal const string ListFile = "globalgamemanagers";

        static readonly string[] Avatar =
        {
            "VRM10/Universal Render Pipeline/MToon10",
            "UniGLTF/UniUnlit",
            "Universal Render Pipeline/Lit",
            "Shader Graphs/glTF-pbrMetallicRoughness",
            "Shader Graphs/glTF-unlit",
        };

        internal static string[] For(CompanionProduct product) => product == CompanionProduct.Avatar ? Avatar.ToArray() : new string[0];

        /// <summary>Whether the file names the shader: Unity writes a text as its length in four bytes, then its letters.</summary>
        internal static bool IsIn(byte[] list, string shader)
        {
            byte[] name = Encoding.UTF8.GetBytes(shader);
            byte[] length = { (byte)name.Length, (byte)(name.Length >> 8), 0, 0 };
            return ApkContents.IndexOf(list, list.Length, length.Concat(name).ToArray()) >= 0;
        }
    }
}
