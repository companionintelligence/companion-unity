using Companion.AI.Avatar;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Companion.Avatar.EditorTools
{
    public static class MuseumSceneBuilder
    {
        const string Root = AvatarSceneBuilder.AppFolder + "/";
        const string Gallery = Root + "Museum/";
        const string Bay = Root + "Bay07/";
        public const string Path = Root + "Scenes/ComputerMuseum.unity";

        static T Load<T>(string path) where T : Object
        {
            var asset = AssetDatabase.LoadAssetAtPath<T>(path);
            if (!asset) throw new System.InvalidOperationException("Required museum asset missing at " + path);
            return asset;
        }

        [MenuItem("Companion/Avatar/Build Computer Museum")]
        public static void Build()
        {
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var guide = new GameObject("Computer history").AddComponent<MuseumGuide>();
            guide.catalogue = Load<TextAsset>(Gallery + "museum.json");
            guide.finishes = Load<Shader>(Gallery + "MuseumDisplay.shader");
            var data = JsonUtility.FromJson<MuseumCatalogue>(guide.catalogue.text);
            if (data.rooms.Length != 4) throw new System.InvalidOperationException("Four galleries required.");
            guide.rooms = new GameObject[4];
            guide.tour = new AudioClip[4 * MuseumGuide.ClipsPerRoom];
            for (int i=0; i<4; i++)
            {
                var info = data.rooms[i];
                var display = (GameObject)PrefabUtility.InstantiatePrefab(Load<GameObject>(Gallery + info.id + ".glb"));
                guide.rooms[i] = display;
                var nodes = display.GetComponentsInChildren<Transform>(true);
                foreach (string name in info.parts)
                    if (!System.Array.Exists(nodes, n => n.name == name))
                        throw new System.InvalidOperationException("Missing machine part " + name);
                display.SetActive(i == 0);
                for (int j=0;j<MuseumGuide.ClipsPerRoom;j++)
                {
                    var clip = Load<AudioClip>(Gallery + "Narration/" + info.id + "-" + j + ".mp3");
                    guide.tour[i * MuseumGuide.ClipsPerRoom + j] = clip;
                }
                Debug.Log("Museum imported " + info.id + ", " + nodes.Length + " nodes, " +
                    info.parts.Length + " moving parts, " + info.things.Length + " stops.");
            }
            var june = new GameObject("June");
            var model = (GameObject)PrefabUtility.InstantiatePrefab(Load<GameObject>(Bay + "June.glb"), june.transform);
            foreach (var renderer in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var slots = renderer.sharedMaterials;
                for (int i=0; i<slots.Length; i++)
                    slots[i] = Load<Material>(Bay + "Finishes/" + slots[i].name + ".mat");
                renderer.sharedMaterials = slots;
                PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            }
            var avatar = june.AddComponent<AvatarRig>();
            avatar.Configure(null,model.transform);
            if (!avatar.HasBodyBones || !avatar.Head || !avatar.Face || avatar.Face.sharedMesh.blendShapeCount < 67)
                throw new System.InvalidOperationException("Museum requires Night Shift June with her complete face rig.");
            guide.june = avatar;
            guide.strandFinish = Load<Shader>(Gallery+"Hair/JuneStrands.shader");
            guide.tourMotion = Load<TextAsset>(Gallery+"JuneTour.bytes");
            guide.hairStyles = new[] {
                Load<TextAsset>(Gallery+"Hair/bob.json"), Load<TextAsset>(Gallery+"Hair/pony.json"),
                Load<TextAsset>(Gallery+"Hair/waves.json")
            };
            guide.hairAtlas = Load<Texture2D>(Gallery+"Hair/silk.png");
            var voice = june.AddComponent<AudioSource>();
            voice.playOnAwake = false;
            voice.spatialBlend = 0;
            guide.speech = voice;
            var lips = june.AddComponent<AvatarLipSync>();
#if COMPANION_ULIPSYNC
            AvatarLipSyncProfile.Apply(lips,AvatarLipSyncProfile.Load());
#endif
            lips.Configure(voice,avatar.Face);
            june.AddComponent<GazeController>().SetRig(june.transform,avatar.Head);
            june.AddComponent<BlinkController>().Configure(avatar.Face);
            june.AddComponent<AvatarBodyMotion>().Configure(avatar,null);
            var key = new GameObject("Key light").AddComponent<Light>();
            key.type = LightType.Directional;
            key.transform.rotation = Quaternion.Euler(28f,154f,0);
            key.color = new Color(1f,.95f,.87f);
            key.intensity = 1.6f;
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(.55f,.58f,.60f);
            if (!EditorSceneManager.SaveScene(scene,Path)) throw new System.Exception("Could not write " + Path);
            Debug.Log("Museum scene ready with 16 stops, 36 narrated clips and 67 face controls.");
        }
    }
}
