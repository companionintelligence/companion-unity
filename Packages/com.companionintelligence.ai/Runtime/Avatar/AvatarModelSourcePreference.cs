using System;
using System.IO;
using UnityEngine;

namespace Companion.AI.Avatar
{
    public enum AvatarModelFormat
    {
        GltfBinary,
        Vrm
    }

    /// <summary>Stores a user-selected HTTPS GLB/VRM source. An empty value selects the bundled CI Companion model.</summary>
    public static class AvatarModelSourcePreference
    {
        public const string PreferenceKey = "companion.avatar.modelUrl";
        public static event Action<string> Changed;

        public static string Url => PlayerPrefs.GetString(PreferenceKey, string.Empty);

        public static bool TrySetUrl(string value, out string message)
        {
            string normalized = (value ?? string.Empty).Trim();
            if (!TryValidateUrl(normalized, Application.isEditor, out _, out message)) return false;
            if (string.Equals(normalized, Url, StringComparison.Ordinal))
            {
                Changed?.Invoke(normalized);
                message = string.IsNullOrEmpty(normalized) ? "Using the bundled CI Companion model." : "Loading avatar…";
                return true;
            }

            PlayerPrefs.SetString(PreferenceKey, normalized);
            PlayerPrefs.Save();
            Changed?.Invoke(normalized);
            message = string.IsNullOrEmpty(normalized) ? "Using the bundled CI Companion model." : "Loading avatar…";
            return true;
        }

        public static bool TryValidateUrl(string value, bool allowEditorFile, out AvatarModelFormat format, out string message)
        {
            format = default;
            if (string.IsNullOrWhiteSpace(value))
            {
                message = string.Empty;
                return true;
            }

            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
            {
                message = "Enter an absolute HTTPS URL ending in .glb or .vrm.";
                return false;
            }

            bool editorFile = allowEditorFile && uri.IsFile;
            if (!editorFile && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                message = "Avatar links must use HTTPS.";
                return false;
            }

            string extension = Path.GetExtension(uri.AbsolutePath);
            if (string.Equals(extension, ".glb", StringComparison.OrdinalIgnoreCase))
            {
                format = AvatarModelFormat.GltfBinary;
                message = string.Empty;
                return true;
            }
            if (string.Equals(extension, ".vrm", StringComparison.OrdinalIgnoreCase))
            {
                format = AvatarModelFormat.Vrm;
                message = string.Empty;
                return true;
            }

            message = "Avatar links must end in .glb or .vrm.";
            return false;
        }
    }
}
