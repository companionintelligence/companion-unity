using System.Collections.Generic;
using UnityEngine;

namespace Companion.AI.Avatar
{
    /// <summary>Optional expression-system blink channel used by VRM avatars.</summary>
    public interface IAvatarBlinkDriver
    {
        bool HasBlink { get; }
        void SetBlink(float normalizedWeight);
    }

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
        private Transform _defaultAvatarRoot;
        private Transform _runtimeAvatarRoot;

        public AvatarFacePlayer Expressions { get; } = new AvatarFacePlayer();
        public Transform AvatarRoot => avatarRoot;
        public Transform Head { get; private set; }
        public SkinnedMeshRenderer Face { get; private set; }
        public bool IsLoaded => avatarRoot != null;
        public bool HasHead => Head != null;
        public bool HasBodyBones => IsLoaded && FindBone(avatarRoot, "Spine") != null &&
                                    FindBone(avatarRoot, "LeftArm", "LeftUpperArm") != null &&
                                    FindBone(avatarRoot, "RightArm", "RightUpperArm") != null;
        public bool HasFaceBlendShapes => Face != null && Face.sharedMesh != null && Face.sharedMesh.blendShapeCount > 0;
        public bool HasRenderableMeshes
        {
            get
            {
                if (!IsLoaded || !avatarRoot.gameObject.activeInHierarchy) return false;
                foreach (var renderer in avatarRoot.GetComponentsInChildren<Renderer>(true))
                    if (renderer != null && renderer.enabled && renderer.gameObject.activeInHierarchy) return true;
                return false;
            }
        }
        public string Status => !IsLoaded ? "Model unavailable" :
            !HasRenderableMeshes ? "Rig loaded; avatar meshes are not active" :
            !HasHead ? "Model loaded; head joint missing" :
            !HasBodyBones ? "Head and face ready; body joints incomplete" :
            !HasFaceBlendShapes ? "Skinned body ready; facial shapes missing" :
            "Head, body and facial rig ready";

        private void Awake() => EnsureAvatar();
        private void Start() => Expressions.Bind(Face, GetComponent<AvatarLipSync>());
        private void LateUpdate() => Expressions.LateUpdate();
        private void OnDisable() => Expressions.Stop();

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
            if (avatarRoot == null)
            {
                Head = null;
                Face = null;
                Expressions.Bind(null, null);
                return;
            }

            if (_runtimeAvatarRoot == null && _defaultAvatarRoot == null) _defaultAvatarRoot = avatarRoot;
            BindRig();
        }

        /// <summary>Uses a newly imported GLB/VRM model while keeping the bundled model available for reset.</summary>
        public bool UseRuntimeAvatar(GameObject model)
        {
            if (model == null) return false;
            EnsureAvatar();
            if (_defaultAvatarRoot == null && avatarRoot != null) _defaultAvatarRoot = avatarRoot;

            if (_runtimeAvatarRoot != null && _runtimeAvatarRoot != model.transform)
                Destroy(_runtimeAvatarRoot.gameObject);
            _runtimeAvatarRoot = model.transform;
            _runtimeAvatarRoot.SetParent(transform, false);
            _runtimeAvatarRoot.localPosition = Vector3.zero;
            _runtimeAvatarRoot.localRotation = Quaternion.identity;
            if (_defaultAvatarRoot != null && _defaultAvatarRoot != _runtimeAvatarRoot)
                _defaultAvatarRoot.gameObject.SetActive(false);

            avatarRoot = _runtimeAvatarRoot;
            NormalizeHeight(_runtimeAvatarRoot, 1.65f);
            BindRig();
            return true;
        }

        /// <summary>Returns to the bundled CI Companion model and releases the current runtime import.</summary>
        public void RestoreDefaultAvatar()
        {
            if (_runtimeAvatarRoot != null)
            {
                Destroy(_runtimeAvatarRoot.gameObject);
                _runtimeAvatarRoot = null;
            }
            avatarRoot = _defaultAvatarRoot;
            if (avatarRoot != null) avatarRoot.gameObject.SetActive(true);
            EnsureAvatar();
        }

        private void BindRig()
        {
            if (avatarRoot == null) return;

            Head = headOverride != null ? headOverride : FindHead(avatarRoot);
            Face = FindFace(avatarRoot);
            Expressions.Bind(Face, GetComponent<AvatarLipSync>());
            AvatarVrmLipSyncDrivers.BindBlink(avatarRoot);
        }

        private static void NormalizeHeight(Transform root, float targetHeight)
        {
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            bool hasBounds = false;
            Bounds bounds = default;
            foreach (var renderer in renderers)
            {
                if (renderer == null || !renderer.enabled) continue;
                if (!hasBounds) { bounds = renderer.bounds; hasBounds = true; }
                else bounds.Encapsulate(renderer.bounds);
            }
            if (!hasBounds || bounds.size.y < 0.05f || float.IsNaN(bounds.size.y) || float.IsInfinity(bounds.size.y)) return;

            float scale = Mathf.Clamp(targetHeight / bounds.size.y, 0.1f, 10f);
            root.localScale *= scale;
            bounds = default;
            hasBounds = false;
            foreach (var renderer in renderers)
            {
                if (renderer == null || !renderer.enabled) continue;
                if (!hasBounds) { bounds = renderer.bounds; hasBounds = true; }
                else bounds.Encapsulate(renderer.bounds);
            }
            if (hasBounds) root.position += Vector3.up * (root.parent.position.y - bounds.min.y);
        }

        /// <summary>Finds a humanoid head joint, including common prefixes. Never treats the model root or helper bones as the head.</summary>
        public static Transform FindHead(Transform root)
        {
            if (root == null) return null;
            var humanoidHead = FindHumanoidBone(root, "head");
            if (humanoidHead != null) return humanoidHead;
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t == root) continue;
                string name = NormalizeBoneName(t.name);
                if (name == "head" || name.EndsWith("head")) return t;
            }
            return null;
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

            var humanoidBone = FindHumanoidBone(root, names);
            if (humanoidBone != null) return humanoidBone;

            foreach (var transform in transforms)
                if (requested.Contains(NormalizeBoneName(transform.name))) return transform;
            return null;
        }

        private static Transform FindHumanoidBone(Transform root, params string[] names)
        {
            if (root == null || names == null || names.Length == 0) return null;
            var animators = root.GetComponentsInChildren<Animator>(true);
            foreach (var animator in animators)
            {
                if (animator == null || animator.avatar == null || !animator.avatar.isHuman) continue;
                foreach (var requested in names)
                {
                    if (!TryMapHumanoidBone(NormalizeBoneName(requested), out var humanoidBone)) continue;
                    var transform = animator.GetBoneTransform(humanoidBone);
                    if (transform != null) return transform;
                }
            }
            return null;
        }

        private static bool TryMapHumanoidBone(string name, out HumanBodyBones bone)
        {
            switch (name)
            {
                case "head": bone = HumanBodyBones.Head; return true;
                case "neck": bone = HumanBodyBones.Neck; return true;
                case "spine": bone = HumanBodyBones.Spine; return true;
                case "chest":
                case "spine1":
                case "spine2": bone = HumanBodyBones.Chest; return true;
                case "upperchest": bone = HumanBodyBones.UpperChest; return true;
                case "leftshoulder":
                case "leftclavicle": bone = HumanBodyBones.LeftShoulder; return true;
                case "rightshoulder":
                case "rightclavicle": bone = HumanBodyBones.RightShoulder; return true;
                case "leftarm":
                case "leftupperarm": bone = HumanBodyBones.LeftUpperArm; return true;
                case "rightarm":
                case "rightupperarm": bone = HumanBodyBones.RightUpperArm; return true;
                case "leftforearm":
                case "leftlowerarm": bone = HumanBodyBones.LeftLowerArm; return true;
                case "rightforearm":
                case "rightlowerarm": bone = HumanBodyBones.RightLowerArm; return true;
                case "lefthand": bone = HumanBodyBones.LeftHand; return true;
                case "righthand": bone = HumanBodyBones.RightHand; return true;
                default: bone = HumanBodyBones.LastBone; return false;
            }
        }

        private static string NormalizeBoneName(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;
            string normalized = name.ToLowerInvariant()
                .Replace("mixamorig:", "").Replace("mixamorig", "")
                .Replace("_", "").Replace("-", "").Replace(":", "").Replace(" ", "");

            // VRM 1.0 humanoid joints commonly use J_Bip_C_Head and J_Bip_L_UpperArm.
            // Normalize their center/left/right prefixes to the same aliases as Mixamo and Unity Humanoid.
            if (normalized.StartsWith("jbipc")) return normalized.Substring(5);
            if (normalized.StartsWith("jbipl")) return "left" + normalized.Substring(5);
            if (normalized.StartsWith("jbipr")) return "right" + normalized.Substring(5);
            if (normalized.StartsWith("jbip")) return normalized.Substring(4);
            return normalized;
        }

        /// <summary>The skinned mesh lip sync should drive (<see cref="Visemes.PickFaceMesh"/>).</summary>
        public static SkinnedMeshRenderer FindFace(Transform root)
        {
            if (root == null) return null;
            var renderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            var meshes = new List<KeyValuePair<string, int>>(renderers.Length);
            foreach (var smr in renderers)
                meshes.Add(new KeyValuePair<string, int>(smr.name, smr.sharedMesh != null ? smr.sharedMesh.blendShapeCount : 0));
            int index = Visemes.PickFaceMesh(meshes);
            if (index >= 0) return renderers[index];

            // Keep a face target for gaze/VRM expression discovery even when the source has no facial morph targets.
            // AvatarRig.Status reports that limitation; selecting the largest skinned mesh avoids binding to tiny
            // eye/teeth meshes when a model has only a single skinned body mesh (for example Scout.vrm).
            SkinnedMeshRenderer fallback = null;
            int bestVertexCount = -1;
            foreach (var renderer in renderers)
            {
                if (renderer == null || renderer.sharedMesh == null) continue;
                string name = renderer.name.ToLowerInvariant();
                if ((name.Contains("head") || name.Contains("face")) && !name.Contains("eye") && !name.Contains("teeth"))
                    return renderer;
                int vertexCount = renderer.sharedMesh.vertexCount;
                if (vertexCount <= bestVertexCount) continue;
                bestVertexCount = vertexCount;
                fallback = renderer;
            }
            return fallback;
        }
    }
}
