#if COMPANION_ULIPSYNC
using Companion.AI.Avatar;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Companion.Avatar.EditorTools
{
    /// <summary>
    /// The uLipSync profile the avatar's phoneme lip sync uses: uLipSync's own female sample profile, for the female Kokoro
    /// voice the speech server speaks with (backend/avatar-backends.sh). companion-agent-unity used the male sample. The
    /// scene builder sets it; this hook also sets it on any AvatarLipSync without one while a build processes a scene, for
    /// a build that adds uLipSync to the manifest only for itself (the Editor then never saw the field).
    /// </summary>
    public sealed class AvatarLipSyncProfile : IProcessSceneWithReport
    {
        public const string ProfilePath = "Packages/com.hecomi.ulipsync/Assets/Profiles/uLipSync-Profile-Sample-Female.asset";

        public int callbackOrder => 0;

        public static uLipSync.Profile Load() => AssetDatabase.LoadAssetAtPath<uLipSync.Profile>(ProfilePath);

        /// <summary>Sets the profile on a lip sync that has none; true when it changed.</summary>
        public static bool Apply(AvatarLipSync lipSync, uLipSync.Profile profile)
        {
            if (lipSync == null || profile == null) return false;
            using (var serialized = new SerializedObject(lipSync))
            {
                var property = serialized.FindProperty("profile");
                if (property == null || property.objectReferenceValue != null) return false;
                property.objectReferenceValue = profile;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                return true;
            }
        }

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            if (report == null) return; // play mode in the Editor: the scene keeps what it has
            var profile = Load();
            if (profile == null)
            {
                Debug.LogWarning("[AvatarLipSyncProfile] " + ProfilePath + " is missing. The avatar will use amplitude fallback if it has no saved profile.");
                return;
            }
            foreach (var root in scene.GetRootGameObjects())
            {
                foreach (var lipSync in root.GetComponentsInChildren<AvatarLipSync>(true)) Apply(lipSync, profile);
            }
        }
    }
}
#endif
