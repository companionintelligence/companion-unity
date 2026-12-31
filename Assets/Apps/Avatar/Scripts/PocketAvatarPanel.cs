using System;
using Companion.Core.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem.UI;
#endif

namespace Companion.Avatar
{
    /// <summary>
    /// Optional screen or world panel for a dedicated Pocket scene. Add to an empty GameObject,
    /// configure an explicit local HTTP port, and press Connect. No automatic camera access.
    /// </summary>
    [AddComponentMenu("Companion Avatar/Pocket portrait panel")]
    [RequireComponent(typeof(PocketAvatarClient), typeof(PocketStillCamera))]
    public sealed class PocketAvatarPanel : MonoBehaviour
    {
        [SerializeField, Tooltip("For example http://127.0.0.1:61773 on this device. No discovery or external URLs.")]
        string localOrigin = "";
        [SerializeField, Tooltip("Optional. Use the Companion rig's XR camera for a world panel at this transform.")]
        internal Camera worldCamera;
        internal System.Action returnToMuseum;

        static readonly Color Ink = new Color32(9, 24, 27, 255);
        static readonly Color Jade = new Color32(145, 237, 211, 255);
        static readonly Color Slate = new Color32(32, 58, 65, 255);
        static readonly Color Muted = new Color32(177, 201, 206, 255);
        PocketAvatarClient _client;
        PocketStillCamera _camera;
        Canvas _canvas;
        CanvasScaler _scaler;
        RectTransform _stage, _tools;
        RawImage _portrait, _preview;
        InputField _message;
        Text _title, _status, _caption, _person, _action, _notice, _credit;
        Button _chat, _reset, _ask, _take, _speak, _forget, _stop, _go, _back, _next, _choose;
        Button _intro, _followUp, _device, _voiceChoice;
        Text _voiceLabel;
#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_POCKET_DEVICE
        const string PrepareKey = "Companion.Avatar.Pocket.PrepareOnOpen";
        Button _preload;
        bool _prepareOnOpen;
        string PreloadLabel => _prepareOnOpen ? "Preload on open · On" : "Preload on open · Off";

        void PrepareVisit()
        {
            PocketDevice.PrepareAndroid();
#if COMPANION_POCKET_EARS
            PrepareDictation(); // Warm the recognizer only. Capture still requires Dictate.
#endif
        }

        void TogglePreload()
        {
            _prepareOnOpen = !_prepareOnOpen;
            PlayerPrefs.SetInt(PrepareKey, _prepareOnOpen ? 1 : 0);
            PlayerPrefs.Save();
            _preload.GetComponentInChildren<Text>().text = PreloadLabel;
            if (_prepareOnOpen) PrepareVisit();
            else DiscardDictation();
        }
#endif
#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_POCKET_EARS
        PocketDictation _dictation;
        Button _dictate;
        Text _dictateLabel;
#endif
        Font _font;
        int _index;
        bool _selected, _upright, _badAddress;
        string _hint = "";
        PocketAvatarClient.Character[] _lastCatalog;
        string _lastId;
        int _currentPerson = -1, _shownIndex = -1;

        void Awake()
        {
            _client = GetComponent<PocketAvatarClient>();
            _camera = GetComponent<PocketStillCamera>();
            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (worldCamera)
            {
                // The existing Companion rig owns the XR event system and its interactors.
                _canvas = WorldUi.CreateCanvas("Pocket portrait", new Vector2(1080, 610), worldCamera,
                    transform, WorldUi.PixelsPerMm(1.2f));
            }
            else
            {
                var screen = new GameObject("Pocket portrait", typeof(RectTransform), typeof(Canvas),
                    typeof(CanvasScaler), typeof(GraphicRaycaster));
                screen.transform.SetParent(transform, false);
                _canvas = screen.GetComponent<Canvas>();
                _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                _scaler = screen.GetComponent<CanvasScaler>();
                _scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                _scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
                if (!EventSystem.current)
                {
                    var events = new GameObject("Portrait input", typeof(EventSystem));
                    events.transform.SetParent(screen.transform, false);
#if ENABLE_INPUT_SYSTEM
                    events.AddComponent<InputSystemUIInputModule>();
#else
                    events.AddComponent<StandaloneInputModule>();
#endif
                }
            }

            var bg = Image<Image>(_canvas.transform, "Gallery", Ink);
            Stretch(bg.rectTransform);
            _stage = Rect(bg.transform, "Portrait", 0, 0, 560, 560);
            _portrait = Image<RawImage>(_stage, "Live frame", Color.white);
            Stretch(_portrait.rectTransform);
            _credit = Label(_stage, "Talking avatar by Steve Darlow · darlow.me", 0, 0, 448, 20, 15, Muted);
            _credit.alignment = TextAnchor.MiddleCenter;
            _tools = Rect(bg.transform, "Controls", 0, 0, 448, 560);
            _title = Label(_tools, "Pocket portrait", 0, 0, 268, 46, 29, Color.white);
            _go = Action(returnToMuseum == null ? "Connect" : "Back to tour", 286, 0, 162, Toggle, true);
            _action = _go.GetComponentInChildren<Text>();
            _status = Label(_tools, "", 0, 49, 448, 30, 17, Muted);
            _back = Action("<", 0, 86, 46, () => Browse(-1));
            _next = Action(">", 402, 86, 46, () => Browse(1));
            _choose = Action("Choose", 55, 86, 338, Choose);
            _person = _choose.GetComponentInChildren<Text>();
            _caption = Label(_tools, "", 0, 143, 448, 79, 19, Color.white);
            _caption.resizeTextForBestFit = true;
            _caption.resizeTextMinSize = 11;
            _caption.resizeTextMaxSize = 19;
            _message = Field();
            _chat = Action("Ask local", 0, 301, 120, () => _client.AskLocal(_message.text), true);
            _speak = Action("Speak", 128, 301, 92, () => _client.Speak(_message.text));
            _stop = Action("Stop", 228, 301, 82, () =>
            {
                if (_client.OnDevice) Clear();
                _client.Stop();
            });
            _reset = Action("Reset chat", 318, 301, 130, () =>
            {
                if (!_client.ResetChat()) return;
                _message.text = "";
                Clear();
            });
            if (worldCamera)
            {
                // A two-turn demo with ray or poke alone. Filling the field never sends a command.
                _intro = Draft("What can you do?", 0);
                _followUp = Draft("Give me an example.", 257);
            }
            _take = Action("Take one photo", 0, 366, 214, () => { _hint = ""; _camera.Capture(); });
            _forget = Action("Discard", 224, 366, 224, Clear);
            if (PocketDevice.Available)
            {
                int startWidth = 448;
#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_POCKET_DEVICE
                if (returnToMuseum != null)
                {
                    _prepareOnOpen = PlayerPrefs.GetInt(PrepareKey, 0) == 1;
                    _preload = Action(PreloadLabel, 224, 366, 224, TogglePreload);
                    startWidth = 214;
                }
#endif
                _device = Action("Start on this device", 0, 366, startWidth, StartDevice, true);
                _voiceChoice = Action("Voice", 0, 366, 448, () => _client.SetVoice(1 - _client.VoiceIndex));
                _voiceLabel = _voiceChoice.GetComponentInChildren<Text>();
                _voiceChoice.gameObject.SetActive(false);
#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_POCKET_EARS
                _dictate = Action("Dictate", 0, 429, 132, ToggleDictation);
                _dictateLabel = _dictate.GetComponentInChildren<Text>();
                _dictate.gameObject.SetActive(false);
#endif
            }
            _preview = Image<RawImage>(_tools, "Review photo", Color.white);
            Position(_preview.rectTransform, 0, 423, 123, 123);
            _preview.gameObject.AddComponent<AspectRatioFitter>().aspectMode = AspectRatioFitter.AspectMode.WidthControlsHeight;
            _notice = Label(_tools, "", 140, 420, 308, 70, 16, Muted);
            _ask = Action("Send photo + question", 140, 500, 308, Ask, true);
            Layout();
        }

        void StartDevice()
        {
            _badAddress = false;
            _message.text = "";
            Clear();
            if (!_client.ConnectDevice()) { _hint = "The installed Pocket pack could not open."; return; }
#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_POCKET_EARS
            PrepareDictation();
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_POCKET_EARS
        void PrepareDictation()
        {
            try { _dictation ??= new PocketDictation(); }
            catch (Exception) { _hint = "Offline dictation unavailable. Type a question."; }
        }

        void ToggleDictation()
        {
            if (_dictation == null || !_client.CanAskLocal) return;
            try { _hint = _dictation.Toggle(); }
            catch (Exception)
            {
                _dictation.Cancel();
                _hint = "Microphone unavailable. Type a question.";
            }
        }

        void RefreshDictation()
        {
            if (!_dictate) return;
            _dictate.gameObject.SetActive(_dictation != null && _client.OnDevice);
            if (_dictation == null) return;
            string notice = _dictation.Tick(out string text);
            if (notice != null) _hint = notice;
            if (!string.IsNullOrWhiteSpace(text))
                _message.text = text.Substring(0, Math.Min(text.Length, _message.characterLimit));
            _dictateLabel.text = _dictation.Listening ? "Finish" : "Dictate";
            _dictate.interactable = _client.CanAskLocal && !_dictation.Waiting;
            if (!_dictation.Busy) return;
            _chat.interactable = _speak.interactable = _choose.interactable = _message.interactable = false;
            if (_intro) _intro.interactable = _followUp.interactable = false;
        }
#endif
        void DiscardDictation()
        {
#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_POCKET_EARS
            _dictation?.Dispose();
            _dictation = null;
#endif
        }

        void Layout()
        {
            if (_canvas.renderMode == RenderMode.WorldSpace)
            {
                _stage.sizeDelta = new Vector2(502, 502);
                Position(_credit.rectTransform, 0, 561, 502, 20);
                _stage.anchoredPosition = new Vector2(-250, 30);
                _tools.anchoredPosition = new Vector2(292, 0);
                return;
            }
            _upright = Screen.height > Screen.width;
            _scaler.referenceResolution = _upright ? new Vector2(480, 1060) : new Vector2(1080, 610);
            _stage.sizeDelta = _upright ? new Vector2(448, 448) : new Vector2(560, 560);
            Position(_credit.rectTransform, 0, _upright ? 448 : 560, _upright ? 448 : 560, 20);
            _stage.anchoredPosition = _upright ? new Vector2(0, 292) : new Vector2(-250, 0);
            _tools.anchoredPosition = _upright ? new Vector2(0, -234) : new Vector2(292, 0);
        }

        void Toggle()
        {
            if (returnToMuseum != null) { returnToMuseum(); return; }
            if (_client.Connected) Close();
            else _badAddress = !_client.Connect(localOrigin);
        }

        void Browse(int step)
        {
            int n = _client.Characters.Length;
            if (n == 0) return;
            _index = (_index + n + step) % n;
            _selected = true;
        }

        void Choose()
        {
            if (_index >= _client.Characters.Length) return;
            Clear();
            if (_client.Select(_client.Characters[_index].id))
            {
                _selected = false;
                if (_client.OnDevice) _message.text = "";
            }
        }

        void Ask()
        {
            if (!_camera.Still) return;
            byte[] frame = _camera.Still.EncodeToJPG(82);
            if (_client.Ask(_message.text, frame)) Clear();
            else _hint = "Check the question or retake the photo.";
            Array.Clear(frame, 0, frame.Length);
        }

        void Clear()
        {
#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_POCKET_EARS
            _dictation?.Cancel();
#endif
            _camera.Clear();
            _preview.texture = null;
            _hint = "";
        }

        /// <summary>Also call this before hiding the parent view with a custom navigation system.</summary>
        public void Close()
        {
            Clear();
            DiscardDictation();
            _client.Disconnect();
            _portrait.texture = null;
            _message.text = "";
            _selected = false;
            _index = 0;
        }

        void Update()
        {
            if (!_canvas.enabled)
            {
                if (_client.Connected || _camera.Busy || _camera.Still) Close();
                return;
            }
            if (_scaler && (Screen.height > Screen.width) != _upright) Layout();
            bool open = _client.Connected, ready = _client.Ready && !_client.CommandPending;
            _action.text = returnToMuseum != null ? "Back to tour" : open ? "Disconnect" : "Connect";
            if (!_client.OnDevice) _status.text = !open ? (_badAddress ? "Set a local HTTP port in the inspector." : "Offline. Camera off.") :
                !string.IsNullOrEmpty(_client.Notice) ? _client.Notice :
                !_client.LocalChat && _client.Ready ? _client.Phase + " · Local chat unavailable" :
                _client.Phase ?? "Connecting…";
            _portrait.enabled = open && _client.FramesReceived > 0;
            _portrait.texture = _client.Portrait;
            if (!_client.OnDevice) _caption.text = open ? _client.Transcript : "Use a local portrait bridge. Camera access is optional.";
            var options = _client.Characters;
            bool refresh = _lastCatalog != options || _lastId != _client.CurrentId;
            if (refresh)
            {
                _lastCatalog = options;
                _lastId = _client.CurrentId;
                _currentPerson = Array.FindIndex(options, c => c.id == _lastId);
            }
            int current = _currentPerson;
            if (!_selected && current >= 0) _index = current;
            if (_index >= options.Length) _index = 0;
            if (refresh || _shownIndex != _index)
            {
                _shownIndex = _index;
                _title.text = current >= 0 ? options[current].name : "Pocket portrait";
                _person.text = options.Length == 0 ? "Characters" :
                    (_index == current ? "" : "Choose ") + options[_index].name + "   " + (_index + 1) + " / " + options.Length;
            }
            _next.interactable = _back.interactable = ready && options.Length > 1;
            _choose.interactable = ready && options.Length > 0 && _index != current &&
                (!_client.OnDevice || _client.CanAskLocal);
            _message.interactable = open;
            _stop.interactable = open;
            bool hasText = PocketAvatarClient.ValidText(_message.text);
            bool available = ready && (_client.Phase == "idle" || _client.Phase == "error");
            _speak.interactable = available && hasText;
            _chat.interactable = _client.CanAskLocal && hasText;
            _reset.interactable = _client.CanResetChat;
            if (_intro) _intro.interactable = _followUp.interactable = _client.CanAskLocal;
            bool showDevice = _device && !open;
            if (_device)
            {
                _device.gameObject.SetActive(showDevice);
#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_POCKET_DEVICE
                if (_preload) _preload.gameObject.SetActive(showDevice);
#endif
                _voiceChoice.gameObject.SetActive(_client.BundledVoice);
                _voiceChoice.interactable = _client.CanAskLocal;
                _voiceLabel.text = _client.VoiceIndex == 0 ? "Voice 1 · Switch to voice 2" : "Voice 2 · Switch to voice 1";
            }
#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_POCKET_EARS
            RefreshDictation();
#endif
            bool allowPhoto = !_client.OnDevice && !showDevice;
            _take.gameObject.SetActive(allowPhoto);
            _forget.gameObject.SetActive(allowPhoto);
            _ask.gameObject.SetActive(allowPhoto);
            if (!allowPhoto)
            {
                _preview.enabled = false;
                _status.text = !string.IsNullOrEmpty(_client.Notice) ? _client.Notice :
                    !showDevice ? _client.Phase :
                    returnToMuseum != null ? "Museum · On-device chat" : "Choose on-device chat or a local bridge.";
                _caption.text = showDevice ? "Chat with a still portrait and a local voice. No server required." :
                    _client.Transcript;
#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_POCKET_DEVICE
                if (showDevice && _preload && _prepareOnOpen)
                    _caption.text = "Pocket prepares local chat each time you open this panel. Press Start to chat.";
#endif
                _notice.text = _hint != "" ? _hint : "On-device AI can make mistakes. Camera and microphone off.";
                return;
            }
            _take.interactable = ready && !_camera.Busy;
            _forget.interactable = _camera.Busy || _camera.Still;
            _preview.enabled = _camera.Still;
            _preview.texture = _camera.Still;
            if (_camera.Still)
            {
                float aspect = _camera.Still.width / (float)_camera.Still.height;
                _preview.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, 123 * Mathf.Min(1, aspect));
                _preview.GetComponent<AspectRatioFitter>().aspectRatio = aspect;
            }
            _ask.interactable = _speak.interactable && _camera.Still;
            _notice.text = _hint != "" ? _hint : _camera.Message != "" ? _camera.Message :
                "Take one photo for review. Send it only to a local bridge you trust.";
        }

        void OnEnable()
        {
            if (_canvas) _canvas.enabled = true;
#if UNITY_ANDROID && !UNITY_EDITOR && COMPANION_POCKET_DEVICE
            if (_preload && _prepareOnOpen && !_client.Connected) PrepareVisit();
#endif
        }
        void OnDisable() { if (_canvas) { Close(); _canvas.enabled = false; } }
        void OnApplicationPause(bool paused) { if (paused && _canvas) Close(); }

        InputField Field()
        {
            var bg = Image<Image>(_tools, "Question", Slate);
            Position(bg.rectTransform, 0, 230, 448, 60);
            var field = bg.gameObject.AddComponent<InputField>();
            field.textComponent = Label(bg.transform, "", 13, 0, 422, 60, 19, Color.white);
            field.placeholder = Label(bg.transform, "Ask a question or type a line to speak", 13, 0, 422, 60, 17, Muted);
            field.characterLimit = PocketAvatarClient.TextLimit;
            return field;
        }

        Button Draft(string question, int x) =>
            Action(question, x, 514, 245, () => _message.text = question, parent: _stage);

        Button Action(string name, int x, int y, int width, UnityEngine.Events.UnityAction pressed,
            bool primary = false, Transform parent = null)
        {
            var bg = Image<Image>(parent ? parent : _tools, name, primary ? Jade : Slate);
            Position(bg.rectTransform, x, y, width, 46);
            var button = bg.gameObject.AddComponent<Button>();
            button.targetGraphic = bg;
            button.onClick.AddListener(pressed);
            Label(bg.transform, name, 4, 0, width - 8, 46, 18, primary ? Ink : Color.white).alignment = TextAnchor.MiddleCenter;
            return button;
        }

        Text Label(Transform p, string value, int x, int y, int w, int h, int fontSize, Color color)
        {
            var t = Image<Text>(p, "Label", color);
            Position(t.rectTransform, x, y, w, h);
            t.supportRichText = false;
            t.raycastTarget = false;
            t.alignment = TextAnchor.MiddleLeft;
            t.font = _font;
            t.fontSize = fontSize;
            t.text = value;
            return t;
        }

        static T Image<T>(Transform parent, string name, Color color) where T : Graphic
        {
            var component = Rect(parent, name, 0, 0, 0, 0).gameObject.AddComponent<T>();
            component.color = color;
            return component;
        }

        static RectTransform Rect(Transform p, string name, float x, float y, float w, float h)
        {
            var rt = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rt.SetParent(p, false);
            rt.anchoredPosition = new Vector2(x, y);
            rt.sizeDelta = new Vector2(w, h);
            return rt;
        }

        static void Position(RectTransform r, float x, float y, float w, float h)
        {
            r.anchorMin = r.anchorMax = r.pivot = Vector2.up;
            r.anchoredPosition = new Vector2(x, -y);
            r.sizeDelta = new Vector2(w, h);
        }

        static void Stretch(RectTransform r)
        {
            r.anchorMin = Vector2.zero;
            r.anchorMax = Vector2.one;
            r.offsetMin = r.offsetMax = Vector2.zero;
        }
    }
}
