using System.Text;
using Companion.AI;
using Companion.AI.Avatar;
using Companion.AI.Unity;
using Companion.Core.Devices;
using Companion.Core.UI;
using Companion.Core.XR;
using Companion.AI.Net;
using Companion.Core.Net;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Companion.Avatar
{
    /// <summary>
    /// Companion Avatar's start-up and main screen, on every device: the transport policy, the first-run AI notice, the
    /// avatar placed in front of the user and turned toward them, push-to-talk, and a panel with what the companion is
    /// doing and its last checked reply. The settings panel opens from the panel, the left controller's menu button or F1,
    /// and by itself while the LLM or speech server is not usable. On phones and tablets the controls are on the screen
    /// (<see cref="AvatarPhoneDock"/>) and the notice and Settings fill it while open; elsewhere they are cards in the world.
    /// <para>Talk: hold either controller's grip (or a hand's pinch on the Hold to talk button), the button on a phone, or
    /// Space on a desktop. A typed question works on phones and desktops.</para>
    /// </summary>
    [DefaultExecutionOrder(-500)]
    public sealed class AvatarApp : MonoBehaviour
    {
        [Header("AI")]
        [SerializeField] private AiConfig config;
        [SerializeField] private ConversationRunner conversation;

        [Header("Avatar")]
        [SerializeField] private AvatarRig avatar;
        [SerializeField] private AvatarLipSync lipSync;
        [SerializeField] private GazeController gaze;
        [SerializeField] private BlinkController blink;
        [SerializeField] private AvatarBodyMotion bodyMotion;
        [Tooltip("The Green Orb, shown in place of the model when it is chosen in Settings.")]
        [SerializeField] private OrbAvatar orb;
        [Tooltip("Keeps the shaders of downloaded avatars in the build. Nothing draws these materials.")]
        [SerializeField] private AvatarImportMaterials importMaterials;
        [Tooltip("Metres in front of the user the avatar stands.")]
        [SerializeField] private float avatarDistance = 1.6f;

        [Header("Panels")]
        [SerializeField] private AvatarSettingsPanel settings;

        private WorldPanel _main;
        // The phone's and tablet's controls on the screen; null elsewhere, where the main panel holds them.
        private AvatarPhoneDock _dock;
        private Text _status;
        private Text _transcript;
        private InputField _typed;
        private WorldPanel _notice;
        private InputAction _talk;
        private InputAction _menu;
        private PhoneBack _back;
        private bool _talking;
        private bool _placed;
        // Without AR a phone's view turns with its own heading some time after the start; see FollowTheFallback.
        private bool _placedWithoutAr;
        private float _withoutArSince = -1f;
        private float _turnedAt = -1f;
        private AvatarModelUrlLoader _avatarModelLoader;
        // Why the latest question got no reply, for the transcript; null while it waits and once a reply has come.
        private string _noAnswer;
        private string _toast;
        private float _toastUntil;
        // What the headset's hands held when the status line was last written: its hint names their control.
        private CompanionRig.HeldInput _heldLeft;
        private CompanionRig.HeldInput _heldRight;

        public AiConfig Config => config;
        public ConversationRunner Conversation => conversation;

        /// <summary>Tests only: the AI config and the conversation, given before the app wakes (on an inactive object).</summary>
        internal void ConfigureForTests(AiConfig aiConfig, ConversationRunner runner)
        {
            config = aiConfig;
            conversation = runner;
        }

        /// <summary>Tests only: the main panel's status line and transcript, as shown.</summary>
        internal string StatusShown => _status != null ? _status.text : null;
        internal string TranscriptShown => _transcript != null ? _transcript.text : null;

        /// <summary>Tests only: the main panel, the phone's dock (null elsewhere), the notice and the settings panel.</summary>
        internal WorldPanel MainPanel => _main;
        internal AvatarPhoneDock Dock => _dock;
        internal WorldPanel NoticePanel => _notice;
        internal AvatarSettingsPanel SettingsPanel => settings;

        /// <summary>Phones and tablets: a flat touch screen with AR through AR Foundation. Their UI is on the screen.</summary>
        internal static bool UsesScreenLayout(DeviceTraits traits) =>
            !traits.IsHeadset && traits.Display == DisplayKind.Screen && traits.UsesArFoundation;

        private void Awake()
        {
            AiRuntime.Install();
            if (config != null)
            {
                config.ApplyTransportPolicy();
                Debug.Log("[AvatarApp] " + (CleartextPolicy.IsDevelopmentBuild ? "Development" : "Release") + " build on " + BuildIdentity.Describe());
                foreach (var line in config.Configuration.DescribeEndpoints(CleartextPolicy.IsDevelopmentBuild, CleartextPolicy.DevAllowlist))
                    Debug.Log("[AvatarApp] " + line);
            }
            else
            {
                Debug.LogError("[AvatarApp] No AiConfig: the companion has no servers.");
            }

            _talk = new InputAction("Companion Talk", InputActionType.Button);
            _talk.AddBinding("<XRController>{LeftHand}/grip");
            _talk.AddBinding("<XRController>{RightHand}/grip");
            _talk.AddBinding("<XRController>{LeftHand}/gripPressed");
            _talk.AddBinding("<XRController>{RightHand}/gripPressed");
            _talk.AddBinding("<Keyboard>/space");

            _menu = new InputAction("Companion Settings", InputActionType.Button);
            _menu.AddBinding("<XRController>{LeftHand}/menu");
            _menu.AddBinding("<XRController>{LeftHand}/menuButton");
            _menu.AddBinding("<Keyboard>/f1");
            _back = new PhoneBack();
        }

        private void OnEnable()
        {
            _talk.Enable();
            _menu.Enable();
            _menu.performed += OnMenu;
            UserNotices.Posted += OnPosted;
            ReplySafety.Changed += OnChecked;
            AiReplies.Recorded += OnReply;
            AiReplies.HideRequested += OnReply;
            if (conversation != null) conversation.Changed += RefreshStatus;
            if (conversation != null && conversation.LanguageModel != null) conversation.LanguageModel.WarmedUp += OnWarmUp;
            AvatarStylePreference.Changed += ApplyAvatarStyle;
            AvatarModelSourcePreference.Changed += LoadAvatarSource;
        }

        private void OnDisable()
        {
            _menu.performed -= OnMenu;
            _talk.Disable();
            _menu.Disable();
            UserNotices.Posted -= OnPosted;
            ReplySafety.Changed -= OnChecked;
            AiReplies.Recorded -= OnReply;
            AiReplies.HideRequested -= OnReply;
            if (conversation != null) conversation.Changed -= RefreshStatus;
            if (conversation != null && conversation.LanguageModel != null) conversation.LanguageModel.WarmedUp -= OnWarmUp;
            AvatarStylePreference.Changed -= ApplyAvatarStyle;
            AvatarModelSourcePreference.Changed -= LoadAvatarSource;
        }

        private void OnDestroy()
        {
            _avatarModelLoader?.CancelPending();
            _talk.Dispose();
            _menu.Dispose();
            _back.Dispose();
        }

        private void Start()
        {
            WorldUi.EnsureEventSystem();
            BindAvatar();
            // -companionAvatar orb (or model) chooses the avatar from the command line, as Settings would.
            string style = CommandLineValue("-companionAvatar");
            if (!string.IsNullOrWhiteSpace(style)) AvatarStylePreference.Current = AvatarStyles.Parse(style);
            ApplyAvatarStyle(AvatarStylePreference.Current);
            BuildMainPanel();

            string modelUrl = CommandLineValue("-companionAvatarUrl");
            if (!string.IsNullOrWhiteSpace(modelUrl))
            {
                bool alreadySelected = string.Equals(modelUrl.Trim(), AvatarModelSourcePreference.Url, System.StringComparison.Ordinal);
                if (!AvatarModelSourcePreference.TrySetUrl(modelUrl, out string urlMessage)) OnNotice(urlMessage);
                else if (alreadySelected) LoadAvatarSource(AvatarModelSourcePreference.Url);
            }
            else if (!string.IsNullOrWhiteSpace(AvatarModelSourcePreference.Url))
                LoadAvatarSource(AvatarModelSourcePreference.Url);

            // The AI notice comes first, whatever the server settings are.
            if (AiDisclosure.NoticeNeeded) ShowNotice();
            else OpenSettingsIfNeeded();
            RefreshStatus();

            string question = CommandLineValue("-companionAsk");
            if (!string.IsNullOrWhiteSpace(question)) StartCoroutine(AskFromCommandLine(question));
        }

        /// <summary>
        /// A test of the whole loop in a player, from the command line (<c>-companionAsk "question"</c>): after any launch
        /// warm-up the question goes through the same conversation and reply check as a spoken one, and the outcome
        /// is logged. Nothing else changes: the AI notice stays as it is.
        /// </summary>
        private System.Collections.IEnumerator AskFromCommandLine(string question)
        {
            var llm = conversation != null ? conversation.LanguageModel : null;
            float until = Time.realtimeSinceStartup + 150f;
            while (llm != null && !llm.WarmUpOnSpeech && llm.WarmUpProblem == WarmUpRetry.NotYet &&
                   Time.realtimeSinceStartup < until) yield return null;

            ReplySafety.Changed += () => Debug.Log("[AvatarApp] Reply check: " + ReplySafety.Last);
            AiReplies.Recorded += reply => Debug.Log("[AvatarApp] Spoken reply (" + reply.Model + "): " + reply.Reply);
            float started = Time.realtimeSinceStartup;
            bool sent = conversation != null && conversation.Ask(question);
            Debug.Log("[AvatarApp] Asked from the command line (" + (sent ? "sent" : "not sent") + "): " + question);
            while (sent && conversation.State != ConversationState.Idle && Time.realtimeSinceStartup - started < 120f) yield return null;
            Debug.Log("[AvatarApp] The question took " + (Time.realtimeSinceStartup - started).ToString("0.0") + " s to answer and check.");
        }

        private static string CommandLineValue(string name)
        {
            var args = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == name) return args[i + 1];
            }
            return null;
        }

        private static DeviceTraits Traits => CompanionRig.Instance != null ? CompanionRig.Instance.Traits : BuildIdentity.Traits;
        private static Camera Viewer => CompanionRig.Instance != null && CompanionRig.Instance.Camera != null ? CompanionRig.Instance.Camera : Camera.main;

        private void BindAvatar()
        {
            if (avatar == null) return;
            avatar.EnsureAvatar();
            var player = conversation != null ? conversation.SpeechPlayer : null;
            if (lipSync != null && player != null) lipSync.Configure(player.Source, avatar.Face);
            if (blink != null) blink.Configure(avatar.Face);
            if (bodyMotion != null) bodyMotion.Configure(avatar, conversation);
            if (gaze != null) gaze.SetRig(avatar.AvatarRoot != null ? avatar.AvatarRoot : avatar.transform, avatar.Head);
        }

        private void LoadAvatarSource(string url)
        {
            if (avatar == null) return;
            if (settings != null) settings.ModelLoadStarted();
            if (string.IsNullOrWhiteSpace(url))
            {
                _avatarModelLoader?.CancelPending();
                avatar.RestoreDefaultAvatar();
                BindAvatar();
                ApplyAvatarStyle(AvatarStylePreference.Current);
                return;
            }

            if (_avatarModelLoader == null)
                _avatarModelLoader = GetComponent<AvatarModelUrlLoader>() ?? gameObject.AddComponent<AvatarModelUrlLoader>();
            OnNotice("Loading avatar model over HTTPS…");
            StartCoroutine(_avatarModelLoader.Load(url, OnAvatarModelLoaded, OnAvatarModelLoadFailed));
        }

        private void OnAvatarModelLoaded(GameObject model)
        {
            if (model == null) return;
            if (avatar == null || !avatar.UseRuntimeAvatar(model))
            {
                Destroy(model);
                TellOfTheModel("The avatar loaded, but the scene has no avatar rig to display it.", true);
                return;
            }

            AvatarStylePreference.Current = AvatarStyle.Model;
            BindAvatar();
            if (bodyMotion != null && bodyMotion.isActiveAndEnabled) bodyMotion.TriggerGreeting();
            TellOfTheModel(model.name + " ready. " + avatar.Status, false);
        }

        private void OnAvatarModelLoadFailed(string message)
        {
            TellOfTheModel(message + " The current avatar is still active.", true);
        }

        /// <summary>
        /// Says how loading a model ended: in the status line, and in Settings. That covers the whole screen on a phone, and
        /// its own line would go on saying that the model is loading; its avatar row keeps the reason of a failure.
        /// </summary>
        private void TellOfTheModel(string message, bool failed)
        {
            OnNotice(message);
            if (settings != null) settings.ModelLoadEnded(message, failed);
        }

        /// <summary>
        /// Shows the chosen avatar: the model with its lip sync, gaze and blinks, or the Green Orb in its place. Speech keeps
        /// playing either way, from the Avatar object's AudioSource, which the orb reads.
        /// </summary>
        private void ApplyAvatarStyle(AvatarStyle style)
        {
            bool useOrb = style == AvatarStyle.GreenOrb && orb != null;
            if (avatar != null && avatar.AvatarRoot != null) avatar.AvatarRoot.gameObject.SetActive(!useOrb);
            if (lipSync != null) lipSync.enabled = !useOrb;
            if (gaze != null) gaze.enabled = !useOrb;
            if (blink != null) blink.enabled = !useOrb;
            if (bodyMotion != null) bodyMotion.enabled = !useOrb;
            if (orb == null) return;
            orb.Mood = OrbMoodNow;
            orb.gameObject.SetActive(useOrb);
        }

        /// <summary>What the orb shows: listening while the user talks, speaking while the reply plays, thinking in between.</summary>
        private OrbMood OrbMoodNow()
        {
            if (conversation == null) return OrbMood.Idle;
            if (conversation.IsListening) return OrbMood.Listening;
            if (conversation.IsSpeaking) return OrbMood.Speaking;
            if (conversation.IsTranscribing || conversation.State != ConversationState.Idle) return OrbMood.Thinking;
            return OrbMood.Idle;
        }

        /// <summary>Stands the avatar on the floor in front of the user, facing them, once the camera has a pose.</summary>
        private void PlaceAvatar()
        {
            var viewer = Viewer;
            if (avatar == null || viewer == null) return;
            var traits = Traits;
            Vector3 forward = viewer.transform.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 1e-4f) forward = Vector3.forward;
            forward.Normalize();

            Vector3 position = viewer.transform.position + forward * (traits.IsHeadset ? avatarDistance : avatarDistance * 0.8f);
            // Headsets track from the floor (the XR Origin is at floor level); a phone's AR session starts at the phone,
            // and the desktop camera stands at eye height, so the floor is about 1.4 m under the camera there.
            position.y = traits.IsHeadset ? 0f : viewer.transform.position.y - 1.4f;
            var root = avatar.transform;
            root.SetPositionAndRotation(position, Quaternion.LookRotation(-forward, Vector3.up));
            if (gaze != null) gaze.SetViewer(viewer.transform);
            _placed = true;
        }

        /// <summary>Seconds from the attitude sensor's first reading, whose heading can still swing, to the placing.</summary>
        private const float HeadingSettlesIn = 0.5f;
        /// <summary>Seconds to wait for that first reading; the view's height has changed even when none comes.</summary>
        private const float ReadingComesIn = 3f;

        /// <summary>
        /// On a phone without AR the view follows the phone's attitude sensor once <see cref="PhoneTrackingFallback"/>
        /// has taken over, shortly after AR failed to start. Its heading is another than the one the avatar was placed for, so
        /// the avatar was then out of view until Recenter: it is placed once more. After that it stays where it is.
        /// </summary>
        private void FollowTheFallback()
        {
            if (_placedWithoutAr || !_placed || CompanionRig.Instance == null) return;
            PhoneTrackingFallback fallback = CompanionRig.Instance.Fallback;
            if (fallback == null || fallback.Current != PhoneTrackingFallback.Mode.ThreeDof) return;
            AttitudeSensor sensor = AttitudeSensor.current;
            if (sensor != null && sensor.enabled)
            {
                Quaternion attitude = sensor.attitude.ReadValue();
                bool read = attitude.x != 0f || attitude.y != 0f || attitude.z != 0f || attitude.w != 0f;
                float now = Time.unscaledTime;
                if (_withoutArSince < 0f) _withoutArSince = now;
                if (read && _turnedAt < 0f) _turnedAt = now;
                if (read ? now - _turnedAt < HeadingSettlesIn : now - _withoutArSince < ReadingComesIn) return;
            }
            _placedWithoutAr = true;
            PlaceAvatar();
        }

        private void BuildMainPanel()
        {
            var traits = Traits;
            if (UsesScreenLayout(traits))
            {
                BuildPhoneScreen(traits);
                return;
            }
            bool aura = traits.Display == DisplayKind.OpticalSeeThrough;
            var size = aura ? new Vector2(560f, 440f) : new Vector2(720f, 520f);
            _main = WorldPanel.Create(DeviceCatalog.ProductName(CompanionProduct.Avatar), size, traits.Display, Viewer);
            _main.transform.SetParent(transform, false);
            _main.distance = aura ? 1.3f : traits.IsHeadset ? 1.1f : 0.8f;
            _main.drop = aura ? 0.1f : traits.IsHeadset ? 0.35f : 0.15f;

            var content = _main.Content;
            WorldUi.Stretch(_main.Body.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -60), Vector2.zero);
            _status = _main.Body;
            _status.fontStyle = FontStyle.Bold;
            // Two lines at full size; a longer text, such as what is wrong with a server, is drawn smaller, not cut off.
            _status.resizeTextForBestFit = true;
            _status.resizeTextMaxSize = _status.fontSize;
            _status.resizeTextMinSize = 13;

            _transcript = WorldUi.AddText(content, "Transcript", string.Empty, 24, _main.Theme.Body);
            WorldUi.Stretch(_transcript.rectTransform, new Vector2(0, 0), new Vector2(1, 1), new Vector2(0, 150), new Vector2(0, -70));

            bool typing = traits.Display == DisplayKind.Screen;
            if (typing)
            {
                _typed = AddInputField(content, "Ask", "Type a question and press Enter", _main.Theme);
                WorldUi.Stretch((RectTransform)_typed.transform, new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 76), new Vector2(0, 136));
                _typed.onEndEdit.AddListener(OnTyped);
            }

            var talk = WorldUi.AddButton(content, "Talk", "Hold to talk", _main.Theme, 28);
            WorldUi.Stretch((RectTransform)talk.transform, new Vector2(0, 0), new Vector2(0.5f, 0), new Vector2(0, 0), new Vector2(-8, 64));
            AddHold(talk.gameObject);

            var settingsButton = WorldUi.AddButton(content, "Settings", "Settings", _main.Theme, 28);
            WorldUi.Stretch((RectTransform)settingsButton.transform, new Vector2(0.5f, 0), new Vector2(0.78f, 0), new Vector2(8, 0), new Vector2(-4, 64));
            settingsButton.onClick.AddListener(ToggleSettings);

            var recenter = WorldUi.AddButton(content, "Recenter", "Recenter", _main.Theme, 28);
            WorldUi.Stretch((RectTransform)recenter.transform, new Vector2(0.78f, 0), new Vector2(1, 0), new Vector2(4, 0), new Vector2(0, 64));
            recenter.onClick.AddListener(Recenter);
        }

        /// <summary>
        /// A phone or tablet: the dock on the screen and no card, so the avatar is in view; the notice and Settings are
        /// full-screen cards of their own while they are open.
        /// </summary>
        private void BuildPhoneScreen(DeviceTraits traits)
        {
            _main = WorldPanel.CreateOnScreen(DeviceCatalog.ProductName(CompanionProduct.Avatar), traits.Display, Viewer, PanelStyle.Screen);
            _main.transform.SetParent(transform, false);
            _main.SetCardVisible(false);
            _dock = AvatarPhoneDock.Create(_main);
            _status = _dock.Status;
            _transcript = _dock.Transcript;
            _typed = _dock.Typed;
            _typed.onEndEdit.AddListener(OnTyped);
            AddHold(_dock.Talk.gameObject);
            _dock.Settings.onClick.AddListener(ToggleSettings);
            _dock.Recenter.onClick.AddListener(Recenter);
            // A finger moves a little while it taps. About 8 dp (Android's touch slop) before a press counts as a drag, so
            // a tap in Settings' scrolling list still presses its button.
            EventSystem events = EventSystem.current;
            if (events != null) events.pixelDragThreshold = Mathf.Max(events.pixelDragThreshold, Mathf.CeilToInt(8f * _main.ScreenArea.PixelsPerDp));
        }

        private void Recenter()
        {
            if (_main != null) _main.PlaceInFront();
            PlaceAvatar();
        }

        private void ShowNotice()
        {
            var traits = Traits;
            if (UsesScreenLayout(traits))
            {
                ShowPhoneNotice(traits);
                return;
            }
            bool aura = traits.Display == DisplayKind.OpticalSeeThrough;
            var size = aura ? new Vector2(560f, 360f) : new Vector2(760f, 360f);
            _notice = WorldPanel.Create("About the answers", size, traits.Display, Viewer);
            _notice.transform.SetParent(transform, false);
            _notice.distance = aura ? 1.3f : traits.IsHeadset ? 1.0f : 0.7f;
            if (aura) _notice.drop = 0.1f;
            _notice.Body.text = AiDisclosure.Line;
            WorldUi.Stretch(_notice.Body.rectTransform, Vector2.zero, Vector2.one, new Vector2(0, 76), Vector2.zero);
            var ok = WorldUi.AddButton(_notice.Content, "Understood", "Understood", _notice.Theme, 30);
            WorldUi.Stretch((RectTransform)ok.transform, new Vector2(0.6f, 0), new Vector2(1, 0), Vector2.zero, new Vector2(0, 64));
            ok.onClick.AddListener(AcknowledgeNotice);
            if (_main != null) _main.gameObject.SetActive(false);
        }

        /// <summary>The first-run notice over the whole screen, with Understood along its lower edge.</summary>
        private void ShowPhoneNotice(DeviceTraits traits)
        {
            _notice = WorldPanel.CreateOnScreen("About the answers", traits.Display, Viewer, PanelStyle.Screen);
            _notice.transform.SetParent(transform, false);
            _notice.Canvas.sortingOrder = WorldUi.ScreenSortingOrder + 2; // above the dock and Settings
            _notice.Body.text = AiDisclosure.Line;
            WorldUi.Stretch(_notice.Body.rectTransform, Vector2.zero, Vector2.one, new Vector2(0, 56), Vector2.zero);
            var ok = WorldUi.AddButton(_notice.Content, "Understood", "Understood", _notice.Theme, 16, UiIcon.Check, ButtonTone.Primary, 20f, 12f);
            WorldUi.Stretch((RectTransform)ok.transform, Vector2.zero, new Vector2(1, 0), Vector2.zero, new Vector2(0, 48));
            ok.onClick.AddListener(AcknowledgeNotice);
            if (_main != null) _main.gameObject.SetActive(false);
        }

        /// <summary>Closes the first-run notice and records it, then carries on with the start-up.</summary>
        public void AcknowledgeNotice()
        {
            AiDisclosure.Acknowledge();
            if (_notice != null) Destroy(_notice.gameObject);
            _notice = null;
            if (_main != null) _main.gameObject.SetActive(true);
            OpenSettingsIfNeeded();
        }

        public bool IsNoticeOpen => _notice != null;

        private void OpenSettingsIfNeeded()
        {
            if (config == null || settings == null) return;
            var configuration = config.Configuration;
            if (configuration.OpenSettingsWhenUnconfigured && configuration.NeedsSetup(CleartextPolicy.IsDevelopmentBuild, CleartextPolicy.DevAllowlist))
                settings.Open();
        }

        private void ToggleSettings()
        {
            if (settings == null || IsNoticeOpen) return;
            if (settings.IsOpen) settings.Close();
            else settings.Open();
        }

        private void OnMenu(InputAction.CallbackContext _) => ToggleSettings();

        /// <summary>
        /// Android's Back closes what lies in front, one step for each press: in Settings its page, then the address being
        /// typed, then Settings. On the main screen, and on the first-run notice, which only Understood closes, it leaves.
        /// </summary>
        private void GoBack()
        {
            if (IsNoticeOpen || settings == null || !settings.GoBack()) PhoneBack.LeaveApp();
        }

        private void Update()
        {
            if (_back.TakePress()) GoBack();
            if (!_placed && Viewer != null && Time.frameCount > 2) PlaceAvatar();
            FollowTheFallback();

            // Push to talk with a controller grip or Space; not while a panel takes the input. A page opened while the
            // button is still held (a second finger) ends the recording too: its release may never come.
            bool pageOpen = IsPageOpen;
            if (_dock != null) _dock.SetVisible(!pageOpen);
            bool blocked = pageOpen || (_typed != null && _typed.isFocused);
            bool held = _talk.IsPressed() && !blocked;
            if (held && !_talking) BeginTalking();
            else if (_talking && (pageOpen || (!held && !_holdingButton))) EndTalking();

            if (_toast != null && Time.unscaledTime > _toastUntil)
            {
                _toast = null;
                RefreshStatus();
            }

            // Putting the controllers down for hands (or back) changes how to talk.
            CompanionRig rig = CompanionRig.Instance;
            if (rig != null && rig.Traits.IsHeadset && (rig.Holds(true) != _heldLeft || rig.Holds(false) != _heldRight)) RefreshStatus();
        }

        private bool _holdingButton;

        /// <summary>The notice or Settings is open, and takes the input.</summary>
        private bool IsPageOpen => IsNoticeOpen || (settings != null && settings.IsOpen);

        private void BeginTalking(bool fromButton = false)
        {
            if (conversation == null || _talking || IsPageOpen) return;
            _talking = true;
            _holdingButton |= fromButton;
            // Said here in a person's words: the speech code's own name the keys and assets a developer would set.
            string missing = MissingServer(true);
            if (missing != null) OnNotice(missing);
            else conversation.BeginTalking();
            RefreshStatus();
        }

        internal const string NoSpeechServer = "No speech server is set. Add its address in Settings.";
        internal const string NoLlmServer = "No LLM server is set. Add its address in Settings.";

        /// <summary>What to do when a server the question needs has no address yet; null when each has one.</summary>
        private string MissingServer(bool spoken)
        {
            SpeechSettings speech = config != null ? config.Configuration.Speech : null;
            if (spoken && speech != null && speech.ResolveSttEndpoint().Status == EndpointStatus.NotConfigured) return NoSpeechServer;
            LlmSettings llm = conversation.LanguageModel != null ? conversation.LanguageModel.Settings : null;
            return llm != null && llm.ResolveEndpoint().Status == EndpointStatus.NotConfigured ? NoLlmServer : null;
        }

        private void EndTalking()
        {
            if (!_talking) return;
            _talking = false;
            _holdingButton = false;
            conversation.EndTalking();
            RefreshStatus();
        }

        private void OnTyped(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || conversation == null) return;
            string missing = MissingServer(false);
            if (missing != null) OnNotice(missing); // the question stays in its field
            else if (conversation.Ask(text)) _typed.text = string.Empty;
            else OnNotice("The companion is still answering; ask again in a moment.");
        }

        private void OnReply(AiReply reply)
        {
            _noAnswer = null;
            RefreshStatus();
        }

        private const string CouldNotAnswer = "The companion could not answer: ";

        /// <summary>
        /// A notice from the conversation or the microphone. The one about a question without an answer also goes into the
        /// transcript, in short: the notice itself is gone after a few seconds.
        /// </summary>
        private void OnPosted(string message)
        {
            if (message != null && message.StartsWith(CouldNotAnswer, System.StringComparison.Ordinal))
                _noAnswer = ShortReason(message.Substring(CouldNotAnswer.Length));
            OnNotice(message);
        }

        /// <summary>The reply was withheld; the conversation's own change, which follows, shows this.</summary>
        private void OnChecked()
        {
            ReplyCheckResult check = ReplySafety.Last;
            if (check == null || check.Verdict == ReplyVerdict.Safe) return;
            _noAnswer = check.Verdict == ReplyVerdict.Blocked ? "the safety check held the reply back." : "the reply could not be checked.";
        }

        /// <summary>A reason without its technical part in brackets and what follows that.</summary>
        internal static string ShortReason(string reason)
        {
            int bracket = reason.IndexOf(" (", System.StringComparison.Ordinal);
            return bracket > 0 ? reason.Substring(0, bracket) + "." : reason;
        }

        private void OnWarmUp(string problem) => RefreshStatus();

        private void OnNotice(string message)
        {
            _toast = message;
            _toastUntil = Time.unscaledTime + 6f;
            RefreshStatus();
        }

        private void RefreshStatus()
        {
            if (_status == null) return;
            CompanionRig rig = CompanionRig.Instance;
            _heldLeft = rig != null ? rig.Holds(true) : CompanionRig.HeldInput.None;
            _heldRight = rig != null ? rig.Holds(false) : CompanionRig.HeldInput.None;
            string status = _toast ?? StatusLine();
            bool waiting = conversation != null && conversation.State != ConversationState.Idle;
            if (waiting) _noAnswer = null;
            // While a question waits there is no reply to it yet, even if the same one was answered before.
            string transcript = TranscriptText(conversation != null ? conversation.LastQuestion : string.Empty,
                waiting ? null : AiReplies.Last, _noAnswer);
            if (_dock != null)
            {
                _dock.SetStatus(status);
                _dock.SetTranscript(transcript);
                return;
            }
            _status.text = status;
            if (_transcript != null) _transcript.text = transcript;
        }

        /// <summary>
        /// The transcript: the latest question and, once it has come, the reply to it. The conversation records each reply
        /// with the question it answers, so a reply shows only beside that question. Before 2026-12-01 a new question was
        /// shown with the reply to the one before while the companion thought. A question that got no reply says why, in
        /// <paramref name="noAnswer"/>.
        /// </summary>
        internal static string TranscriptText(string question, AiReply reply, string noAnswer = null)
        {
            var sb = new StringBuilder();
            bool asked = !string.IsNullOrEmpty(question);
            if (asked) sb.Append("You: ").Append(question).Append('\n');
            if (asked && noAnswer != null) sb.Append("No answer: ").Append(noAnswer);
            else if (reply != null && (!asked || reply.Question == question)) sb.Append("Companion: ").Append(reply.Hidden ? "(hidden)" : reply.Reply);
            return sb.ToString();
        }

        /// <summary>
        /// How to talk on a headset, by what its hands hold now: a controller's grip, or, for tracked hands, which have no
        /// grip button, the Hold to talk button with a touch or a pinch. Until something is tracked, either; but the hands'
        /// on glasses that come without controllers (<paramref name="hasControllers"/> false).
        /// </summary>
        internal static string HeadsetTalkHint(CompanionRig.HeldInput left, CompanionRig.HeldInput right, bool hasControllers = true)
        {
            bool controller = left == CompanionRig.HeldInput.Controller || right == CompanionRig.HeldInput.Controller;
            bool hand = left == CompanionRig.HeldInput.Hand || right == CompanionRig.HeldInput.Hand;
            if (controller && !hand) return "Hold a grip button and talk.";
            if (!controller && (hand || !hasControllers)) return "Touch Hold to talk, or point at it and pinch, and keep holding while you talk.";
            return "Hold a grip button, or Hold to talk, and talk.";
        }

        private string StatusLine()
        {
            if (conversation == null) return "No conversation is set up.";
            if (conversation.IsListening) return "Listening... release to send.";
            if (conversation.IsTranscribing) return "Hearing what you said...";
            switch (conversation.State)
            {
                case ConversationState.Thinking: return "Thinking...";
                case ConversationState.Checking: return "Checking the reply...";
            }
            if (conversation.IsSpeaking) return "Speaking.";
            var llm = conversation.LanguageModel;
            string missing = MissingServer(false);
            if (missing != null) return missing;
            if (llm != null && llm.IsWarmingUp) return "Loading the language model...";
            if (llm != null && llm.WarmUpProblem != null && llm.WarmUpProblem != WarmUpRetry.NotYet) return "The language model is not ready: " + llm.WarmUpProblem;
            return Traits.IsHeadset ? HeadsetTalkHint(_heldLeft, _heldRight, Traits.Display != DisplayKind.OpticalSeeThrough) : UsesScreenLayout(Traits) || Application.isMobilePlatform
                ? "Hold the button and talk, or type a question."
                : "Hold Space or the button and talk, or type a question.";
        }

        /// <summary>Talks while the button is held: pointer down starts, pointer up sends.</summary>
        private void AddHold(GameObject target)
        {
            var trigger = target.AddComponent<EventTrigger>();
            var press = new EventTrigger.Entry { eventID = EventTriggerType.PointerDown };
            press.callback.AddListener(_ => BeginTalking(true));
            var release = new EventTrigger.Entry { eventID = EventTriggerType.PointerUp };
            release.callback.AddListener(_ => EndTalking());
            trigger.triggers.Add(press);
            trigger.triggers.Add(release);
        }

        /// <summary>A uGUI input field on a panel: a phone opens its keyboard on focus; a desktop types into it.</summary>
        internal static InputField AddInputField(Transform parent, string name, string placeholder, UiTheme theme, int fontSize = 26)
        {
            var background = WorldUi.AddImage(parent, name, theme.Button);
            var field = background.gameObject.AddComponent<InputField>();
            var text = WorldUi.AddText(background.transform, "Text", string.Empty, fontSize, theme.ButtonText, TextAnchor.MiddleLeft, FontStyle.Normal);
            WorldUi.Stretch(text.rectTransform, Vector2.zero, Vector2.one, new Vector2(14, 4), new Vector2(-14, -4));
            text.supportRichText = false;
            var hint = WorldUi.AddText(background.transform, "Placeholder", placeholder, fontSize, new Color(theme.ButtonText.r, theme.ButtonText.g, theme.ButtonText.b, 0.55f), TextAnchor.MiddleLeft, FontStyle.Italic);
            WorldUi.Stretch(hint.rectTransform, Vector2.zero, Vector2.one, new Vector2(14, 4), new Vector2(-14, -4));
            field.textComponent = text;
            field.placeholder = hint;
            field.lineType = InputField.LineType.SingleLine;
            field.characterLimit = 512;
            return field;
        }
    }
}
