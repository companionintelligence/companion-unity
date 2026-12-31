using System;
using System.Collections;
using System.IO;
using System.Threading.Tasks;
using GLTFast;
using UnityEngine;
using UnityEngine.Networking;

namespace Companion.AI.Avatar
{
    /// <summary>Loads self-contained GLB and VRM avatar files selected in Settings.</summary>
    public sealed class AvatarModelUrlLoader : MonoBehaviour
    {
        private const long MaximumAssetBytes = 64L * 1024L * 1024L;
        private UnityWebRequest _activeRequest;
        private int _generation;

        public void CancelPending()
        {
            _generation++;
            if (_activeRequest != null)
            {
                _activeRequest.Abort();
                _activeRequest = null;
            }
        }

        public IEnumerator Load(string url, Action<GameObject> onLoaded, Action<string> onError)
        {
            int generation = ++_generation;
            if (_activeRequest != null) _activeRequest.Abort();
            if (!AvatarModelSourcePreference.TryValidateUrl(url, Application.isEditor, out var format, out var validationError))
            {
                onError?.Invoke(validationError);
                yield break;
            }

            using (var request = UnityWebRequest.Get(url))
            {
                _activeRequest = request;
                var operation = request.SendWebRequest();
                while (!operation.isDone)
                {
                    if (generation != _generation)
                    {
                        request.Abort();
                        yield break;
                    }
                    if (request.downloadedBytes > MaximumAssetBytes)
                    {
                        request.Abort();
                        if (generation == _generation) onError?.Invoke("Avatar file is larger than the 64 MB limit.");
                        yield break;
                    }
                    yield return null;
                }

                if (generation != _generation) yield break;
                _activeRequest = null;
                if (request.result != UnityWebRequest.Result.Success)
                {
                    onError?.Invoke(DownloadProblem(request.responseCode));
                    yield break;
                }

                byte[] bytes = request.downloadHandler?.data;
                if (bytes == null || bytes.Length == 0)
                {
                    onError?.Invoke("The avatar file is empty.");
                    yield break;
                }
                if (bytes.LongLength > MaximumAssetBytes)
                {
                    onError?.Invoke("Avatar file is larger than the 64 MB limit.");
                    yield break;
                }

                if (format == AvatarModelFormat.Vrm)
                {
                    var loadTask = UniVRM10.Vrm10.LoadBytesAsync(bytes, canLoadVrm0X: true);
                    yield return new WaitUntil(() => loadTask.IsCompleted);
                    if (generation != _generation) yield break;
                    if (loadTask.IsFaulted || loadTask.IsCanceled)
                    {
                        onError?.Invoke("This VRM could not be imported. Try a valid VRM 0.x or 1.0 file.");
                        yield break;
                    }

                    GameObject model = loadTask.Result != null ? loadTask.Result.gameObject : null;
                    if (model == null)
                    {
                        onError?.Invoke("This VRM file did not contain a loadable avatar.");
                        yield break;
                    }
                    model.name = DisplayName(url);
                    AvatarImportMaterials.UseShippedVariants(model);
                    onLoaded?.Invoke(model);
                    yield break;
                }

                var importer = new GltfImport();
                var uri = new Uri(url);
                Task<bool> importTask = importer.Load(bytes, uri);
                yield return new WaitUntil(() => importTask.IsCompleted);
                if (generation != _generation)
                {
                    importer.Dispose();
                    yield break;
                }
                if (importTask.IsFaulted || importTask.IsCanceled || !importTask.Result)
                {
                    importer.Dispose();
                    onError?.Invoke("This GLB could not be imported. Try a self-contained Ready Player Me GLB.");
                    yield break;
                }

                var root = new GameObject(DisplayName(url));
                Task<bool> instantiateTask = importer.InstantiateMainSceneAsync(root.transform);
                yield return new WaitUntil(() => instantiateTask.IsCompleted);
                if (generation != _generation)
                {
                    importer.Dispose();
                    Destroy(root);
                    yield break;
                }
                if (instantiateTask.IsFaulted || instantiateTask.IsCanceled || !instantiateTask.Result)
                {
                    importer.Dispose();
                    Destroy(root);
                    onError?.Invoke("The GLB loaded but its scene could not be created.");
                    yield break;
                }

                root.AddComponent<AvatarGltfImportLifetime>().Configure(importer);
                onLoaded?.Invoke(root);
            }
        }

        /// <summary>
        /// What to tell the person when the file did not come: <paramref name="status"/> is the server's answer, or 0 when
        /// none came.
        /// </summary>
        public static string DownloadProblem(long status)
        {
            if (status == 404 || status == 410) return "This avatar is not available: its file is no longer on the server.";
            if (status >= 400) return "This avatar is not available: the server refused its file (error " + status + ").";
            return "This avatar is not available right now: its file could not be downloaded. Check the connection and the link, then try again.";
        }

        private static string DisplayName(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "Imported Avatar";
            string name = Path.GetFileNameWithoutExtension(Uri.UnescapeDataString(uri.AbsolutePath));
            return string.IsNullOrWhiteSpace(name) ? "Imported Avatar" : name;
        }
    }

    /// <summary>Keeps glTFast-owned meshes/materials alive for the imported scene's lifetime.</summary>
    internal sealed class AvatarGltfImportLifetime : MonoBehaviour
    {
        private GltfImport _importer;

        public void Configure(GltfImport importer) => _importer = importer;

        private void OnDestroy()
        {
            _importer?.Dispose();
            _importer = null;
        }
    }
}
