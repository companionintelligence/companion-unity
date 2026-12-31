using System;
using System.Collections.Generic;
using Companion.AI.Net;
using Companion.Core.Auth;
using Companion.Core.Net;
using Companion.Core.Settings;

namespace Companion.AI
{
    /// <summary>The settings the in-app panel can show or change.</summary>
    public enum SettingId
    {
        ReportReply,
        LlmEndpoint,
        LlmModel,
        ReplyCheck,
        SpeechServer,
        SpeechProvider,
        CloudOptIn,
        DevCleartextHosts,
        AiNotice,
        ResetAll
    }

    /// <summary>How a setting is changed: typed endpoint, cycled choice, confirmed toggle, one-shot action, or read-only.</summary>
    public enum SettingKind
    {
        Endpoint,
        Choice,
        Toggle,
        Action,
        Info
    }

    /// <summary>How the panel opens the text editor for a row: the text it starts from, and the keyboard's layout.</summary>
    public sealed class TextEntry
    {
        public TextEntry(string initialText, bool url, string placeholder)
        {
            InitialText = initialText ?? string.Empty;
            Url = url;
            Placeholder = placeholder ?? string.Empty;
        }

        /// <summary>The text the editor starts from: the current address for an endpoint.</summary>
        public string InitialText { get; }

        /// <summary>True for an address: the system keyboard opens with its URL layout.</summary>
        public bool Url { get; }

        public string Placeholder { get; }
    }

    /// <summary>One display row of the settings panel.</summary>
    public sealed class SettingRow
    {
        public SettingRow(SettingId id, SettingKind kind, string label, string value, string detail, bool isWarning)
        {
            Id = id;
            Kind = kind;
            Label = label;
            Value = value ?? string.Empty;
            Detail = detail ?? string.Empty;
            IsWarning = isWarning;
        }

        public SettingId Id { get; }
        public SettingKind Kind { get; }
        public string Label { get; }
        public string Value { get; }
        public string Detail { get; }
        public bool IsWarning { get; }
    }

    /// <summary>
    /// The logic behind the in-app settings panel, free of UI so it is unit-testable. Every change is a PlayerPrefs
    /// override (<see cref="SettingsResolver"/>) on top of the config; <see cref="ResetAll"/> removes them again. Endpoints
    /// are validated against the same transport policy the clients enforce, so the panel cannot store an http:// endpoint
    /// a release build would refuse anyway, and the cloud speech opt-in needs an explicit confirmation. The model row
    /// offers the models the LLM server lists (<see cref="SetServerModels"/>) once they are known.
    /// <para>Ported from companion-agent-unity's <c>CompanionSettingsModel</c> (f49ab18) and the avatar-setup session's
    /// server model list (2026-11-25). The vision server rows are not here: detection is the perception package's.</para>
    /// </summary>
    public sealed class AiSettingsModel
    {
        public const string NotSet = "not set";

        private readonly AiConfiguration _config;
        private readonly bool _isDevelopmentBuild;
        private readonly IReadOnlyList<string> _devAllowlist;

        private AiReply _reportedReply;
        private int _reasonIndex;
        private List<string> _serverModels;
        private string _serverModelsProblem;

        public AiSettingsModel(AiConfiguration config, bool isDevelopmentBuild, IReadOnlyList<string> devAllowlist)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _isDevelopmentBuild = isDevelopmentBuild;
            _devAllowlist = devAllowlist ?? Array.Empty<string>();
        }

        public bool IsDevelopmentBuild => _isDevelopmentBuild;

        /// <summary>True after the first activation of the cloud opt-in, until it is confirmed or cancelled.</summary>
        public bool CloudOptInPending { get; private set; }

        /// <summary>
        /// Sends a report the user confirmed (opens the email app, or posts it) and returns what to tell the user. The panel
        /// sets it; without it reports cannot be sent.
        /// </summary>
        public Func<ReplyReport, string> SendReport { get; set; }

        /// <summary>The app version a report names.</summary>
        public string AppVersion { get; set; } = AppInfo.Version;

        /// <summary>True after the first Report press hid the reply, until the report is sent or cancelled.</summary>
        public bool ReportPending => _reportedReply != null;

        /// <summary>The reason the pending report gives (left / right changes it).</summary>
        public string ReportReason => ReplyReporting.Reasons[_reasonIndex];

        /// <summary>The chat models the LLM server listed, or null while none is known.</summary>
        public IReadOnlyList<string> ServerModels => _serverModels;

        /// <summary>
        /// Records the models the LLM server has (its <c>/api/tags</c> list). From then on the model row offers these
        /// instead of the configured choices, less the reply check's model and embedding models.
        /// </summary>
        public void SetServerModels(IEnumerable<string> models)
        {
            _serverModels = OllamaModelList.ChatModels(models, _config.Llm != null ? _config.Llm.SafetyModel : null);
            _serverModelsProblem = null;
        }

        /// <summary>The server's model list could not be read; the row says why and offers the configured list.</summary>
        public void SetServerModelsProblem(string reason)
        {
            _serverModels = null;
            _serverModelsProblem = string.IsNullOrWhiteSpace(reason) ? "no answer" : reason.Trim();
        }

        /// <summary>Drops the server's list, for instance when the LLM server changes, until it is read again.</summary>
        public void ForgetServerModels()
        {
            _serverModels = null;
            _serverModelsProblem = null;
        }

        public List<SettingRow> BuildRows()
        {
            var rows = new List<SettingRow> { ReportRow() };

            var llm = _config.Llm;
            if (llm != null)
            {
                rows.Add(LlmServerRow(llm.ResolveEndpoint(_isDevelopmentBuild, _devAllowlist)));
                rows.Add(ModelRow(llm));
                rows.Add(ReplyCheckRow(llm));
            }

            var speech = _config.Speech;
            if (speech != null)
            {
                bool cloud = speech.EffectiveProvider == SpeechProvider.Cloud;
                var stt = speech.ResolveSttEndpoint(_isDevelopmentBuild, _devAllowlist);
                string baseUrl = speech.ResolveSelfHostedBaseUrl(out _);

                string speechDetail = cloud
                    ? "Not used while the cloud provider is selected."
                    : stt.IsUsable ? "Not tried until you talk or a reply is spoken: " + stt.Url
                    : stt.Status == EndpointStatus.NotConfigured ? TypeAddress("speech server") : stt.Message;
                rows.Add(new SettingRow(SettingId.SpeechServer, SettingKind.Endpoint, "Speech server",
                    string.IsNullOrEmpty(baseUrl) ? NotSet : baseUrl, speechDetail, !cloud && !stt.IsUsable));

                rows.Add(new SettingRow(SettingId.SpeechProvider, SettingKind.Choice, "Speech provider",
                    cloud ? "Cloud (third party)" : "Self-hosted",
                    cloud ? "Audio and text leave your network." : "Audio and text stay on your own server.", cloud));

                rows.Add(CloudOptInRow(speech, cloud));
            }

            rows.Add(new SettingRow(SettingId.DevCleartextHosts, SettingKind.Info, "Plain-HTTP hosts",
                _isDevelopmentBuild ? (_devAllowlist.Count == 0 ? "none" : string.Join(", ", _devAllowlist)) : "none",
                _isDevelopmentBuild
                    ? "Development build: http:// only for these LAN hosts."
                    : "Release build: https only.",
                false));

            rows.Add(new SettingRow(SettingId.AiNotice, SettingKind.Info, "About the answers", string.Empty, AiDisclosure.Line, false));

            rows.Add(new SettingRow(SettingId.ResetAll, SettingKind.Action, "Reset to defaults", string.Empty,
                "Removes every change made here (and any stored key or token).", false));
            return rows;
        }

        /// <summary>Text to pre-fill the editor with for an endpoint row (the effective value, possibly blocked).</summary>
        public string GetEditableText(SettingId id)
        {
            switch (id)
            {
                case SettingId.LlmEndpoint:
                    return _config.Llm != null ? UrlOf(_config.Llm.ResolveEndpoint(_isDevelopmentBuild, _devAllowlist)) : string.Empty;
                case SettingId.SpeechServer:
                    return _config.Speech != null ? _config.Speech.ResolveSelfHostedBaseUrl(out _) : string.Empty;
                default:
                    return string.Empty;
            }
        }

        /// <summary>How the panel opens the editor for <paramref name="id"/>: the URL layout, pre-filled with the current address.</summary>
        public TextEntry BeginTextEntry(SettingId id) => new TextEntry(GetEditableText(id), true, "https://host:port");

        /// <summary>
        /// Validates and stores an endpoint override. Blank text removes the override (the config or environment value
        /// applies again). Returns false, with the reason in <paramref name="message"/>, for text that is not an http(s) URL
        /// or that the transport policy would block (plain http:// outside the development allowlist).
        /// </summary>
        public bool TrySetEndpoint(SettingId id, string text, out string message)
        {
            var key = KeyFor(id);
            if (key == null)
            {
                message = "Not an endpoint setting.";
                return false;
            }

            string value = text == null ? string.Empty : text.Trim();
            if (value.Length == 0)
            {
                ConfigOverrides.SetOverride(key, null);
                if (id == SettingId.LlmEndpoint)
                {
                    ConfigOverrides.SetOverride(AiKeys.LlmHost, null);
                    ForgetServerModels();
                }
                message = "Override removed; the configured default applies.";
                return true;
            }

            var check = CleartextPolicy.Evaluate(value, _isDevelopmentBuild, _devAllowlist, ConfigOverrides.SourcePlayerPrefs);
            if (check.Status == EndpointStatus.Invalid || check.Status == EndpointStatus.CleartextBlocked)
            {
                message = check.Message;
                return false;
            }

            ConfigOverrides.SetOverride(key, check.Url.ToString());
            if (id == SettingId.LlmEndpoint)
            {
                ConfigOverrides.SetOverride(AiKeys.LlmHost, null); // the URL supersedes the legacy host
                ForgetServerModels(); // the list described the previous server
            }

            message = "Saved " + check.Url + ".";
            if (id == SettingId.SpeechServer && CloudProviderHosts.IsKnownCloudHost(check.Url.Host))
                message += " That is a third-party cloud provider: speech stays off unless you enable the cloud opt-in.";
            return true;
        }

        /// <summary>Left / right on a row. Returns a user-facing notice, or null when nothing changed.</summary>
        public string Cycle(SettingId id, int direction)
        {
            switch (id)
            {
                case SettingId.LlmModel: return CycleModel(direction);
                case SettingId.SpeechProvider: return ToggleProvider();
                case SettingId.ReportReply: return CycleReason(direction);
                default: return null;
            }
        }

        /// <summary>Primary button on a non-endpoint row. Returns a user-facing notice, or null when nothing changed.</summary>
        public string Activate(SettingId id)
        {
            switch (id)
            {
                case SettingId.LlmModel: return CycleModel(1);
                case SettingId.SpeechProvider: return ToggleProvider();
                case SettingId.CloudOptIn: return ActivateCloudOptIn();
                case SettingId.ReportReply: return ActivateReport();
                case SettingId.ResetAll:
                    ResetAll();
                    return "All changes made here were removed.";
                default: return null;
            }
        }

        /// <summary>
        /// Cancels a pending (unconfirmed) cloud opt-in or report, e.g. when the selection moves away. A reply hidden for a
        /// report stays hidden.
        /// </summary>
        public void CancelPending()
        {
            CloudOptInPending = false;
            _reportedReply = null;
        }

        /// <summary>Removes every override the panel wrote.</summary>
        public void ResetAll()
        {
            ConfigOverrides.ClearOverrides(AiKeys.PanelKeys);
            SecretSettings.Clear(AiKeys.Secrets);
            CancelPending();
            ForgetServerModels(); // the LLM server may have changed back to the configured one
        }

        /// <summary>The model names offered: the server's chat models once a list with any is known, else the configured choices.</summary>
        public List<string> ModelChoices()
        {
            if (_serverModels != null && _serverModels.Count > 0) return new List<string>(_serverModels);

            var choices = new List<string>();
            var llm = _config.Llm;
            if (_config.LlmModelChoices != null)
            {
                foreach (var choice in _config.LlmModelChoices) AddDistinct(choices, choice);
            }
            if (llm != null)
            {
                AddDistinct(choices, llm.defaultModel);
                AddDistinct(choices, llm.Model);
            }
            return choices;
        }

        private static SettingKey KeyFor(SettingId id)
        {
            switch (id)
            {
                case SettingId.LlmEndpoint: return AiKeys.LlmEndpoint;
                case SettingId.SpeechServer: return AiKeys.SpeechUrl;
                default: return null;
            }
        }

        /// <summary>
        /// The Report control. The first press hides the latest AI reply at once (it stops being spoken) and shows what a
        /// report sends and where; left / right picks the reason; Send (a second press) sends it through <see cref="SendReport"/>.
        /// </summary>
        private SettingRow ReportRow()
        {
            const string label = "Report last reply";
            if (_reportedReply != null)
            {
                var report = BuildReport(_reportedReply);
                string detail = report.Channel == ReplyReportChannel.Unavailable
                    ? "It cannot be sent: " + report.Error
                    : "Sends " + ReplyReporting.Contents + " (model " + _reportedReply.Model + ", version " + AppVersion +
                      ") to " + report.Recipient + ". < >: reason. Send: send it. Close: cancel.";
                return new SettingRow(SettingId.ReportReply, SettingKind.Choice, label, "reason: " + ReportReason, detail, true);
            }

            var reply = AiReplies.Last;
            if (reply == null)
            {
                return new SettingRow(SettingId.ReportReply, SettingKind.Action, label, "no reply yet",
                    "After the companion answers, report an offensive, harmful or wrong answer here.", false);
            }

            return new SettingRow(SettingId.ReportReply, SettingKind.Action, label,
                reply.Hidden ? "hidden" : Excerpt(reply.Reply),
                "Report: hide this reply, then report it to Companion Intelligence.", false);
        }

        private string ActivateReport()
        {
            if (_reportedReply == null)
            {
                var reply = AiReplies.Last;
                if (reply == null) return "There is no reply to report yet.";

                AiReplies.Hide(reply);
                _reportedReply = reply;
                _reasonIndex = 0;
                return "Reply hidden. Pick a reason with < and >, then Send.";
            }

            var report = BuildReport(_reportedReply);
            _reportedReply = null;
            if (report.Channel == ReplyReportChannel.Unavailable) return "The report could not be sent: " + report.Error;
            return SendReport != null ? SendReport(report) : "Reports cannot be sent from here.";
        }

        private string CycleReason(int direction)
        {
            if (_reportedReply == null) return null;
            int count = ReplyReporting.Reasons.Count;
            _reasonIndex = ((_reasonIndex + (direction >= 0 ? 1 : -1)) % count + count) % count;
            return "Reason: " + ReportReason;
        }

        private ReplyReport BuildReport(AiReply reply) =>
            ReplyReporting.Build(reply, ReportReason, AppVersion, _config.ResolveReplyReportDestination(), _isDevelopmentBuild, _devAllowlist);

        private static string Excerpt(string text)
        {
            string flat = (text ?? string.Empty).Replace('\n', ' ').Replace('\r', ' ').Trim();
            return "\"" + (flat.Length <= 40 ? flat : flat.Substring(0, 40).TrimEnd() + "...") + "\"";
        }

        private string CycleModel(int direction)
        {
            var llm = _config.Llm;
            if (llm == null) return null;
            var choices = ModelChoices();
            if (choices.Count == 0) return null;

            // From a model that is not in the list (the server lacks it), right picks the first and left the last.
            int index = choices.IndexOf(llm.Model);
            int next = index < 0
                ? (direction >= 0 ? 0 : choices.Count - 1)
                : ((index + (direction >= 0 ? 1 : -1)) % choices.Count + choices.Count) % choices.Count;
            ConfigOverrides.SetOverride(AiKeys.LlmModel, choices[next]);
            return "LLM model: " + choices[next];
        }

        /// <summary>The model row: the current model, and whether the server has it, when its list is known.</summary>
        private SettingRow ModelRow(LlmSettings llm)
        {
            const string label = "LLM model";
            string current = llm.Model;

            if (_serverModels != null)
            {
                int count = _serverModels.Count;
                if (count == 0)
                {
                    return new SettingRow(SettingId.LlmModel, SettingKind.Choice, label, current,
                        "The server lists no chat models. Pull one there, for example: ollama pull " + llm.defaultModel + ".", true);
                }
                if (!_serverModels.Contains(current))
                {
                    return new SettingRow(SettingId.LlmModel, SettingKind.Choice, label, current,
                        "The server does not have this model. Left / right picks one of its " + count + ".", true);
                }
                return new SettingRow(SettingId.LlmModel, SettingKind.Choice, label, current,
                    "On the server (" + count + (count == 1 ? " model" : " models") + " there); change it with left / right.", false);
            }

            if (_serverModelsProblem != null)
            {
                return new SettingRow(SettingId.LlmModel, SettingKind.Choice, label, current,
                    "Could not list the server's models (" + _serverModelsProblem + "); left / right offers the configured list.", false);
            }

            return new SettingRow(SettingId.LlmModel, SettingKind.Choice, label, current,
                "A model on your own server; change it with left / right.", false);
        }

        private string ToggleProvider()
        {
            var speech = _config.Speech;
            if (speech == null) return null;

            bool toCloud = speech.EffectiveProvider != SpeechProvider.Cloud;
            ConfigOverrides.SetOverride(AiKeys.SpeechProvider, toCloud ? "cloud" : "selfhosted");
            CloudOptInPending = false;
            if (!toCloud) return "Self-hosted speech selected.";
            return speech.EffectiveCloudOptIn
                ? "Cloud speech selected."
                : "Cloud speech selected, but it stays off until you enable the cloud opt-in.";
        }

        private string ActivateCloudOptIn()
        {
            var speech = _config.Speech;
            if (speech == null) return null;

            if (speech.EffectiveCloudOptIn)
            {
                ConfigOverrides.SetOverride(AiKeys.SpeechCloudOptIn, "false");
                CloudOptInPending = false;
                return "Cloud speech opt-in removed. Speech stays on your own server.";
            }

            if (!CloudOptInPending)
            {
                CloudOptInPending = true;
                return "Select again to confirm: audio and text will be sent to " + CloudHost(speech) + ".";
            }

            ConfigOverrides.SetOverride(AiKeys.SpeechCloudOptIn, "true");
            CloudOptInPending = false;
            return speech.EffectiveProvider == SpeechProvider.Cloud
                ? "Cloud speech opt-in enabled."
                : "Cloud speech opt-in enabled; select the cloud provider to use it.";
        }

        private SettingRow CloudOptInRow(SpeechSettings speech, bool cloudSelected)
        {
            if (CloudOptInPending)
            {
                return new SettingRow(SettingId.CloudOptIn, SettingKind.Toggle, "Cloud speech opt-in", "select again to confirm",
                    "Audio and text will be sent to " + CloudHost(speech) + ".", true);
            }

            if (speech.EffectiveCloudOptIn)
            {
                return new SettingRow(SettingId.CloudOptIn, SettingKind.Toggle, "Cloud speech opt-in", "on",
                    cloudSelected ? "Speech is sent to " + CloudHost(speech) + "." : "Allowed, but self-hosted speech is selected.",
                    cloudSelected);
            }

            return new SettingRow(SettingId.CloudOptIn, SettingKind.Toggle, "Cloud speech opt-in", "off",
                "Speech is never sent to a third-party cloud.", false);
        }

        /// <summary>
        /// The reply safety check (read-only): the safety model on the LLM server and how the latest check went. When the
        /// check could not run, replies are withheld and the companion says to look here, so the row names the model and
        /// the reason.
        /// </summary>
        private static SettingRow ReplyCheckRow(LlmSettings llm)
        {
            const string label = "Reply safety check";
            string model = llm.SafetyModel;
            var last = ReplySafety.Last;
            if (last != null && last.Verdict == ReplyVerdict.Unavailable)
            {
                return new SettingRow(SettingId.ReplyCheck, SettingKind.Info, label, model,
                    "Not working, so replies are withheld: " + last.Reason, true);
            }

            string detail = last == null
                ? "Checks every reply on the LLM server before it is spoken; without it, replies are withheld."
                : last.Verdict == ReplyVerdict.Blocked
                    ? "Working. The last reply was withheld."
                    : "Working. The last reply passed.";
            return new SettingRow(SettingId.ReplyCheck, SettingKind.Info, label, model, detail, false);
        }

        private static string AddressFrom(string source) =>
            source == ConfigOverrides.SourcePlayerPrefs ? "Its address was typed here." : "Its address comes from the " + source + ".";

        /// <summary>
        /// The LLM server's address, and whether a server answers there, as far as its model list has told: an address that
        /// can be used says nothing yet about the server.
        /// </summary>
        private SettingRow LlmServerRow(EndpointCheck check)
        {
            string value = check.Url.IsValid ? check.Url.ToString() : NotSet;
            string detail = check.Status == EndpointStatus.NotConfigured ? TypeAddress("Ollama server")
                : !check.IsUsable ? check.Message
                : _serverModelsProblem != null ? "Not working: " + _serverModelsProblem.TrimEnd('.') + "."
                : (_serverModels != null ? "The server answered. " : "The server has not answered yet. ") + AddressFrom(check.Source);
            return new SettingRow(SettingId.LlmEndpoint, SettingKind.Endpoint, "LLM server", value, detail,
                !check.IsUsable || _serverModelsProblem != null);
        }

        /// <summary>
        /// What an unset server row says: no server ships with the app, so on a first run this is the instruction. (The
        /// transport check's own words name PlayerPrefs keys and assets, which a user cannot reach.)
        /// </summary>
        private static string TypeAddress(string server) => "Edit to type your " + server + "'s address, such as https://host:port.";

        private static string UrlOf(EndpointCheck check) => check.Url.IsValid ? check.Url.ToString() : string.Empty;

        private static string CloudHost(SpeechSettings speech) =>
            EndpointUrl.TryParse(speech.cloudSttEndpoint, out var url, out _) ? url.Host : "the cloud provider";

        private static void AddDistinct(List<string> list, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            string v = value.Trim();
            if (!list.Contains(v)) list.Add(v);
        }
    }
}
