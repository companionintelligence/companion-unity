using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Companion.Capture;
using Companion.Core.Devices;
using Companion.Core.UI;
using Companion.Core.XR;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Scan
{
    /// The macOS build's Scan app: a viewer, since a desktop has no camera to scan with. It lists the Scan server's capture
    /// sessions (GET /sessions) and shows four keyframes of the selected one (GET /sessions/:id for the keyframes it holds,
    /// then GET /sessions/:id/keyframes/kf-NNNNN.jpg).
    public sealed class SessionViewer : MonoBehaviour
    {
        private const int Shown = 8;
        private const int Thumbnails = 4;

        private ScanServerClient _client;
        private WorldPanel _panel;
        private readonly List<RawImage> _thumbs = new List<RawImage>();
        private readonly List<Texture2D> _textures = new List<Texture2D>();
        private List<Dictionary<string, object>> _sessions = new List<Dictionary<string, object>>();
        private int _selected;
        private string _message = "";

        public void Show(ScanServerClient client, CompanionRig rig, DeviceTraits traits)
        {
            _client = client;
            _panel = WorldPanel.Create("Companion Scan: sessions", new Vector2(980f, 720f), traits.Display, rig.Camera);
            _panel.transform.SetParent(transform, false);
            _panel.distance = 1.1f;
            _panel.follow = false;
            UiTheme theme = _panel.Theme;

            AddButton("Refresh", theme, 0, () => StartCoroutine(Load()));
            AddButton("Previous", theme, 1, () => Select(_selected - 1));
            AddButton("Next", theme, 2, () => Select(_selected + 1));
            for (int i = 0; i < Thumbnails; i++)
            {
                var go = new GameObject("Keyframe " + i, typeof(RectTransform), typeof(RawImage));
                go.transform.SetParent(_panel.Content, false);
                var image = go.GetComponent<RawImage>();
                image.color = new Color(1f, 1f, 1f, 0.08f);
                float w = 1f / Thumbnails;
                WorldUi.Stretch((RectTransform)go.transform, new Vector2(i * w, 0), new Vector2((i + 1) * w, 0),
                                new Vector2(4, 76), new Vector2(-4, 76 + 160));
                _thumbs.Add(image);
            }
            WorldUi.Stretch(_panel.Body.rectTransform, Vector2.zero, Vector2.one, new Vector2(0, 250), Vector2.zero);
            StartCoroutine(Load());
        }

        private void AddButton(string text, UiTheme theme, int slot, UnityEngine.Events.UnityAction onClick)
        {
            Button button = WorldUi.AddButton(_panel.Content, text, text, theme, 26);
            const float w = 1f / 3f;
            WorldUi.Stretch((RectTransform)button.transform, new Vector2(slot * w, 0), new Vector2((slot + 1) * w, 0),
                            new Vector2(4, 0), new Vector2(-4, 60));
            button.onClick.AddListener(onClick);
        }

        private IEnumerator Load()
        {
            _message = "loading from " + _client.Address;
            Render();
            ApiResult result = default;
            yield return _client.ListSessions(r => result = r);
            if (!result.Ok)
            {
                _message = "the session list could not be read: " + result.Describe();
                Render();
                yield break;
            }
            if (!JsonText.TryParse(result.Body, out object parsed, out string error) || !(parsed is List<object> list))
            {
                _message = "the reply is not a session list" + (error != null ? " (" + error + ")" : "") + ": is this the Scan server?";
                Render();
                yield break;
            }
            _sessions = list.OfType<Dictionary<string, object>>()
                .OrderByDescending(s => Text(s, "startedAt"), System.StringComparer.Ordinal)
                .ToList();
            _message = _sessions.Count + " sessions on " + _client.Address;
            Select(0);
        }

        private void Select(int index)
        {
            if (_sessions.Count == 0)
            {
                Render();
                return;
            }
            _selected = Mathf.Clamp(index, 0, _sessions.Count - 1);
            Render();
            StartCoroutine(LoadThumbnails(_sessions[_selected]));
        }

        /// The thumbnails, spread from the session's first keyframe to its last. The session's record (GET /sessions/:id)
        /// lists the keyframes it holds, since an upload that failed leaves a gap; from a server that lists none they are
        /// counted from keyframeCount, and a thumbnail whose keyframe answers 404 shows the next one (SessionKeyframes).
        private IEnumerator LoadThumbnails(Dictionary<string, object> session)
        {
            foreach (Texture2D t in _textures) Destroy(t);
            _textures.Clear();
            foreach (RawImage image in _thumbs)
            {
                image.texture = null;
                image.color = new Color(1f, 1f, 1f, 0.08f);
            }
            string id = Text(session, "sessionId");
            int count = (int)Number(session, "keyframeCount");
            if (string.IsNullOrEmpty(id) || count <= 0) yield break;
            ApiResult record = default;
            yield return _client.GetSession(id, r => record = r);
            if (session != _sessions[_selected]) yield break;
            SessionKeyframes keyframes = SessionKeyframes.From(record.Ok ? record.Body : null, count);
            for (int i = 0; i < Thumbnails; i++)
            {
                byte[] jpeg = null;
                foreach (int index in keyframes.Candidates(i, Thumbnails))
                {
                    long status = 0;
                    yield return _client.GetKeyframeImage(id, index, (r, bytes) =>
                    {
                        status = r.Status;
                        jpeg = r.Ok ? bytes : null;
                    });
                    if (jpeg != null || !SessionKeyframes.TriesTheNext(status) || session != _sessions[_selected]) break;
                }
                if (session != _sessions[_selected] || jpeg == null) continue;
                var texture = new Texture2D(2, 2);
                if (!texture.LoadImage(jpeg))
                {
                    Destroy(texture);
                    continue;
                }
                _textures.Add(texture);
                _thumbs[i].texture = texture;
                _thumbs[i].color = Color.white;
            }
        }

        private void Render()
        {
            if (_panel == null) return;
            var sb = new StringBuilder();
            sb.AppendLine(_message);
            for (int i = 0; i < Mathf.Min(Shown, _sessions.Count); i++)
            {
                Dictionary<string, object> s = _sessions[i];
                sb.Append(i == _selected ? "> " : "  ")
                  .Append(Text(s, "sessionId")).Append("  ")
                  .Append(((int)Number(s, "keyframeCount")).ToString(CultureInfo.InvariantCulture)).Append(" keyframes  ")
                  .Append(Text(s, "startedAt"))
                  .Append(string.IsNullOrEmpty(Text(s, "finalizedAt")) ? "  (not finalized)" : "")
                  .AppendLine();
            }
            _panel.Body.text = sb.ToString();
        }

        private static string Text(Dictionary<string, object> obj, string key)
        {
            return obj.TryGetValue(key, out object value) && value is string s ? s : "";
        }

        private static double Number(Dictionary<string, object> obj, string key)
        {
            return obj.TryGetValue(key, out object value) && value is double d ? d : 0;
        }

        private void OnDestroy()
        {
            foreach (Texture2D t in _textures) Destroy(t);
        }
    }
}
