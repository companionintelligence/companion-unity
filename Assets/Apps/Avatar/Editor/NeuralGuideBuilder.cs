using System;
using UnityEditor;
using UnityEngine;

namespace Companion.Avatar.EditorTools
{
    public static class NeuralGuideBuilder
    {
        const string Folder = AvatarSceneBuilder.AppFolder + "/Neural/";
        const string Path = Folder + "Guides.asset";
        public static NeuralGuides Library => AssetDatabase.LoadAssetAtPath<NeuralGuides>(Path);

        static T Required<T>(string name) where T : UnityEngine.Object =>
            AssetDatabase.LoadAssetAtPath<T>(Folder + name) ?? throw new InvalidOperationException("Missing " + name);

        [MenuItem("Companion/Avatar/Rebuild neural guides")]
        public static void Build()
        {
            var library = Library;
            if (!library)
            {
                library = ScriptableObject.CreateInstance<NeuralGuides>();
                AssetDatabase.CreateAsset(library, Path);
            }
            library.projection = Required<Shader>("Portrait.shader");
            if (ShaderUtil.ShaderHasError(library.projection)) throw new InvalidOperationException("Portrait shader failed");
            library.notice = Required<TextAsset>("NOTICE.txt");
            library.guides = new[]
            {
                Guide("Jane", .89f, "#C99070", "#362420"),
                Guide("John", .98f, "#B3795A", "#30231C"),
                Guide("Sasha", .89f, "#CB896A", "#39251E"),
                Guide("Jack", .98f, "#C08160", "#362920")
            };
            EditorUtility.SetDirty(library);
            AssetDatabase.SaveAssets();
        }

        static NeuralGuides.Guide Guide(string name, float scale, string skin, string hair)
        {
            string id = name.ToLowerInvariant();
            var body = Required<GameObject>(id + ".glb");
            var parts = body.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            var source = Array.Find(parts, r => r.sharedMaterial.name.EndsWith("_body", StringComparison.Ordinal)).sharedMaterial;
            if (!Array.Exists(parts, r => r.sharedMaterial.name == "Neck"))
                throw new InvalidOperationException("Missing skinned collar for " + name);
            var map = source.HasProperty("baseColorTexture") ? source.GetTexture("baseColorTexture") : source.mainTexture;
            if (!map) throw new InvalidOperationException("Missing diffuse texture for " + name);
            return new NeuralGuides.Guide {
                label = name, scale = scale, body = body, costume = Finish(name, "#FFFFFF", map),
                skin = Finish(name + "Skin", skin), hair = Finish(name + "Hair", hair),
                cloud = Required<TextAsset>(id + ".splat.bytes"), fields = Required<TextAsset>(id + ".face.bytes")
            };
        }

        static Material Finish(string name, string hex, Texture map = null)
        {
            string path = Folder + name + ".mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (!mat)
            {
                mat = new Material(Shader.Find("Universal Render Pipeline/Simple Lit"));
                AssetDatabase.CreateAsset(mat, path);
            }
            ColorUtility.TryParseHtmlString(hex, out var color);
            mat.SetColor("_BaseColor", color);
            mat.SetTexture("_BaseMap", map ? map : Texture2D.whiteTexture);
            mat.SetFloat("_Smoothness", .22f);
            mat.SetColor("_SpecColor", new Color(.03f,.03f,.03f));
            EditorUtility.SetDirty(mat);
            return mat;
        }
    }
}
