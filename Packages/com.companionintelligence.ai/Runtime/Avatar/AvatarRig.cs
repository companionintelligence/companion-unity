using System.Collections.Generic;
using UnityEngine;

namespace Companion.AI.Avatar
{
    /// <summary>
    /// Owns the avatar instance: either one already in the scene (<see cref="avatarRoot"/>) or an instance of
    /// <see cref="avatarPrefab"/> (the imported <c>CI_Companion.glb</c>). It finds the head bone gaze turns and the face
    /// mesh lip sync drives, so the other avatar components bind to it. Any model whose face mesh carries the Oculus
    /// <c>viseme_*</c> blend shapes works (<see cref="Visemes"/>). Ported from companion-agent-unity's
    /// <c>AvatarLoadController</c>.
    /// </summary>
    public sealed class AvatarRig : MonoBehaviour
    {
        [SerializeField] private GameObject avatarPrefab;
        [SerializeField] private Transform avatarRoot;
        [SerializeField] private Transform headOverride;

        public Transform AvatarRoot => avatarRoot;
        public Transform Head { get; private set; }
        public SkinnedMeshRenderer Face { get; private set; }
        public bool IsLoaded => avatarRoot != null;

        private void Awake() => EnsureAvatar();

        public void Configure(GameObject prefab, Transform root = null)
        {
            avatarPrefab = prefab;
            avatarRoot = root;
            EnsureAvatar();
        }

        public void EnsureAvatar()
        {
            if (avatarRoot == null && avatarPrefab != null)
            {
                var instance = Instantiate(avatarPrefab, transform);
                instance.name = avatarPrefab.name;
                avatarRoot = instance.transform;
            }
            if (avatarRoot == null) return;

            Head = headOverride != null ? headOverride : FindHead(avatarRoot);
            Face = FindFace(avatarRoot);
        }

        /// <summary>A transform named exactly "Head", else the first whose name contains "head" (not an end bone).</summary>
        public static Transform FindHead(Transform root)
        {
            Transform contains = null;
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == "Head") return t;
                string n = t.name.ToLowerInvariant();
                if (contains == null && n.Contains("head") && !n.Contains("end") && !n.Contains("top")) contains = t;
            }
            return contains != null ? contains : root;
        }

        /// <summary>Finds a named humanoid bone, including common Mixamo-prefixed exports.</summary>
        public static Transform FindBone(Transform root, params string[] names)
        {
            if (root == null || names == null || names.Length == 0) return null;
            var requested = new HashSet<string>();
            foreach (var name in names)
            {
                var key = NormalizeBoneName(name);
                if (!string.IsNullOrEmpty(key)) requested.Add(key);
            }

            var transforms = root.GetComponentsInChildren<Transform>(true);
            foreach (var name in names)
            {
                foreach (var transform in transforms)
                    if (string.Equals(transform.name, name, System.StringComparison.OrdinalIgnoreCase)) return transform;
            }

            foreach (var transform in transforms)
                if (requested.Contains(NormalizeBoneName(transform.name))) return transform;
            return null;
        }

        private static string NormalizeBoneName(string name)
        {
            return string.IsNullOrEmpty(name)
                ? string.Empty
                : name.ToLowerInvariant().Replace("mixamorig:", "").Replace("mixamorig", "")
                    .Replace("_", "").Replace(":", "").Replace(" ", "");
        }

        /// <summary>The skinned mesh lip sync should drive (<see cref="Visemes.PickFaceMesh"/>).</summary>
        public static SkinnedMeshRenderer FindFace(Transform root)
        {
            var renderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            var meshes = new List<KeyValuePair<string, int>>(renderers.Length);
            foreach (var smr in renderers)
                meshes.Add(new KeyValuePair<string, int>(smr.name, smr.sharedMesh != null ? smr.sharedMesh.blendShapeCount : 0));
            int index = Visemes.PickFaceMesh(meshes);
            return index >= 0 ? renderers[index] : null;
        }
    }
}
