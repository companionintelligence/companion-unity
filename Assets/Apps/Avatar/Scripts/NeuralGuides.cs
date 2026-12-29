using System;
using Companion.AI.Avatar;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Companion.Avatar
{
    /// <summary>Referenced only by Avatar scenes. Never place the bodies under shared Resources.</summary>
    public sealed class NeuralGuides : ScriptableObject
    {
        [Serializable]
        public class Guide
        {
            public string label;
            public GameObject body;
            public Material costume, skin, hair;
            public TextAsset cloud, fields;
            public float scale;
        }

        public Shader projection;
        public TextAsset notice;
        public Guide[] guides;

        public string NameOf(int slot) => slot == 0 ? "Default" : guides[slot-1].label;

        public int Step(int slot, int direction) => (slot + direction + guides.Length + 1) % (guides.Length + 1);

        public bool Show(int slot, AvatarRig rig, AudioSource voice, Camera camera)
        {
            if (!rig || slot < 0 || slot > guides.Length) return false;
            // Build away from the current avatar. Leave it in place if the paired data is malformed.
            if (slot == 0)
            {
                if (rig.AvatarRoot) rig.AvatarRoot.gameObject.SetActive(false);
                rig.RestoreDefaultAvatar();
                return true;
            }
            var guide = guides[slot - 1];
            GameObject model = null;
            try
            {
                model = Instantiate(guide.body);
                model.name = guide.label;
                Transform head = AvatarRig.FindHead(model.transform);
                if (!head) throw new InvalidOperationException("Body has no head joint");
                foreach (var renderer in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    renderer.sharedMaterial = renderer.sharedMaterial.name == "Neck" ? guide.skin : guide.costume;
                var anchor = new GameObject("Neural head").transform;
                anchor.SetParent(head, false);
                // Align in rest space before gaze and the body mixer animate the bone.
                anchor.rotation = model.transform.rotation;
                anchor.position = head.position + anchor.rotation * new Vector3(0, -.007f, .024f);
                anchor.localScale = Vector3.one * guide.scale;
                var portrait = anchor.gameObject.AddComponent<NeuralPortrait>();
                portrait.Build(guide.cloud.bytes, guide.fields.bytes, projection, voice, camera);

                Backing(anchor, "Scalp", guide.hair, new Vector3(0,.09f,-.069f), new Vector3(.147f,.193f,.121f));
            }
            catch (Exception e)
            {
                if (model) Destroy(model);
                Debug.LogWarning("Could not load " + guide.label + ": " + e.Message);
                return false;
            }
            if (rig.AvatarRoot) rig.AvatarRoot.gameObject.SetActive(false);
            return rig.UseRuntimeAvatar(model);
        }

        static void Backing(Transform anchor, string name, Material material, Vector3 at, Vector3 size)
        {
            var node = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            node.name = name;
            Object.Destroy(node.GetComponent<SphereCollider>());
            node.transform.SetParent(anchor, false);
            node.transform.localPosition = at;
            node.transform.localScale = size;
            node.GetComponent<Renderer>().sharedMaterial = material;
        }
    }
}
