using System;
using System.Linq;
using Companion.AI.Net;
using Companion.Core.Auth;
using Companion.Core.Net;
using Companion.Core.Settings;
using NUnit.Framework;

namespace Companion.AI.Tests
{
    /// <summary>The settings panel's logic. Ported from companion-agent-unity's CompanionSettingsModelTests and ServerModelListTests.</summary>
    public class AiSettingsModelTests
    {
        private static readonly string[] NoHosts = new string[0];
        private Sandbox _sandbox;
        private AiConfiguration _config;

        [SetUp]
        public void SetUp()
        {
            _sandbox = new Sandbox();
            _config = new AiConfiguration(new LlmSettings(), new SpeechSettings());
            _config.LlmModelChoices.Clear();
            _config.LlmModelChoices.Add("llava:7b");
            _config.LlmModelChoices.Add("qwen2.5vl:7b");
        }

        [TearDown] public void TearDown() => _sandbox.Dispose();

        private AiSettingsModel Release() => new AiSettingsModel(_config, false, NoHosts);
        private AiSettingsModel Development(params string[] hosts) => new AiSettingsModel(_config, true, hosts);
        private static SettingRow Row(AiSettingsModel model, SettingId id) => model.BuildRows().Single(r => r.Id == id);

        [Test]
        public void SetEndpoint_StoresTheNormalizedHttpsUrlAsAPlayerPrefsOverride()
        {
            Assert.IsTrue(Release().TrySetEndpoint(SettingId.LlmEndpoint, " llm.example.lan:8443 ", out var message), message);
            Assert.AreEqual("https://llm.example.lan:8443", _sandbox.Store.GetString("Companion.Url.Llm"));
            var check = _config.Llm.ResolveEndpoint(false, NoHosts);
            Assert.IsTrue(check.IsUsable);
            Assert.AreEqual(ConfigOverrides.SourcePlayerPrefs, check.Source);
        }

        [Test]
        public void AnLlmServerRow_SaysOnlyWhatTheServerHasShown()
        {
            var model = Release();
            Assert.IsTrue(model.TrySetEndpoint(SettingId.LlmEndpoint, "https://llm.example.lan", out _));
            Assert.AreEqual("Address set. The server has not answered yet.", Row(model, SettingId.LlmEndpoint).Detail);

            model.SetServerModelsProblem("Cannot connect to destination host");
            Assert.AreEqual("Not working: Cannot connect to destination host.", Row(model, SettingId.LlmEndpoint).Detail);
            Assert.IsTrue(Row(model, SettingId.LlmEndpoint).IsWarning);

            model.SetServerModels(new[] { "llava:7b" });
            Assert.AreEqual("The server answered.", Row(model, SettingId.LlmEndpoint).Detail);
            Assert.IsFalse(Row(model, SettingId.LlmEndpoint).IsWarning);

            Assert.IsTrue(model.TrySetEndpoint(SettingId.LlmEndpoint, "https://other.example.lan", out _));
            Assert.AreEqual("Address set. The server has not answered yet.", Row(model, SettingId.LlmEndpoint).Detail, "another server");
        }

        [Test]
        public void ASpeechServerRow_DoesNotCallAnUntriedServerWorking()
        {
            var model = Release();
            Assert.IsTrue(model.TrySetEndpoint(SettingId.SpeechServer, "https://speech.example.lan", out _));
            StringAssert.DoesNotContain("OK", Row(model, SettingId.SpeechServer).Detail);
            StringAssert.Contains("not tried", Row(model, SettingId.SpeechServer).Detail);
        }

        [Test]
        public void SetEndpoint_RejectsCleartextInReleaseBuilds()
        {
            Assert.IsFalse(Release().TrySetEndpoint(SettingId.LlmEndpoint, "http://192.168.1.20:11434", out var message));
            StringAssert.Contains("http://", message);
            Assert.IsNull(_sandbox.Store.GetString("Companion.Url.Llm"));
        }

        [Test]
        public void SetEndpoint_AcceptsAllowListedLanCleartextInDevelopmentBuilds()
        {
            Assert.IsTrue(Development("192.168.1.20").TrySetEndpoint(SettingId.LlmEndpoint, "http://192.168.1.20:11434", out _));
            Assert.AreEqual("http://192.168.1.20:11434", _sandbox.Store.GetString("Companion.Url.Llm"));
            Assert.IsFalse(Development().TrySetEndpoint(SettingId.SpeechServer, "http://192.168.1.30:8000", out _));
        }

        [Test]
        public void SetEndpoint_RejectsInvalidText_AndBlankTextClearsTheOverride()
        {
            var model = Release();
            Assert.IsFalse(model.TrySetEndpoint(SettingId.SpeechServer, "ftp://hub.example.lan", out _));
            Assert.IsTrue(model.TrySetEndpoint(SettingId.SpeechServer, "https://hub.example.lan", out _));
            Assert.AreEqual("https://hub.example.lan", _sandbox.Store.GetString("Companion.Url.Speech"));
            Assert.IsTrue(model.TrySetEndpoint(SettingId.SpeechServer, "  ", out _));
            Assert.IsNull(_sandbox.Store.GetString("Companion.Url.Speech"));
            Assert.IsFalse(model.TrySetEndpoint(SettingId.LlmModel, "https://x", out _), "not an endpoint row");
        }

        [Test]
        public void ANewLlmUrl_SupersedesTheOldHostForm_AndTheOldKeys()
        {
            _sandbox.Store.SetString("Companion.AI.LlmHost", "old-host");
            _sandbox.Store.SetString("XRScan.LlmEndpoint", "https://old.example.lan");
            Assert.IsTrue(Release().TrySetEndpoint(SettingId.LlmEndpoint, "https://new.example.lan", out _));
            Assert.IsNull(_sandbox.Store.GetString("Companion.AI.LlmHost"));
            Assert.IsNull(_sandbox.Store.GetString("XRScan.LlmEndpoint"));
        }

        [Test]
        public void TheSpeechServer_ThatIsACloudProvider_IsSavedWithAWarning()
        {
            Assert.IsTrue(Release().TrySetEndpoint(SettingId.SpeechServer, "https://api.openai.com", out var message));
            StringAssert.Contains("third-party cloud provider", message);
            Assert.AreEqual(EndpointStatus.CloudNotOptedIn, _config.Speech.ResolveSttEndpoint(false, NoHosts).Status);
        }

        [Test]
        public void CloudOptIn_NeedsASecondConfirmingPress_AndTurnsOffImmediately()
        {
            var model = Release();
            model.Activate(SettingId.CloudOptIn);
            Assert.IsTrue(model.CloudOptInPending);
            Assert.IsFalse(_config.Speech.EffectiveCloudOptIn);
            model.Activate(SettingId.CloudOptIn);
            Assert.IsFalse(model.CloudOptInPending);
            Assert.IsTrue(_config.Speech.EffectiveCloudOptIn);
            model.Activate(SettingId.CloudOptIn);
            Assert.IsFalse(_config.Speech.EffectiveCloudOptIn);
        }

        [Test]
        public void CloudOptIn_PendingConfirmationIsCancelledWhenTheSelectionMoves()
        {
            var model = Release();
            model.Activate(SettingId.CloudOptIn);
            model.CancelPending();
            model.Activate(SettingId.CloudOptIn);
            Assert.IsTrue(model.CloudOptInPending);
            Assert.IsFalse(_config.Speech.EffectiveCloudOptIn);
        }

        [Test]
        public void SpeechProvider_TogglesBetweenSelfHostedAndCloud()
        {
            var model = Release();
            model.Cycle(SettingId.SpeechProvider, 1);
            Assert.AreEqual(SpeechProvider.Cloud, _config.Speech.EffectiveProvider);
            Assert.AreEqual(EndpointStatus.CloudNotOptedIn, _config.Speech.ResolveSttEndpoint(false, NoHosts).Status);
            model.Cycle(SettingId.SpeechProvider, -1);
            Assert.AreEqual(SpeechProvider.SelfHosted, _config.Speech.EffectiveProvider);
        }

        [Test]
        public void LlmModel_CyclesThroughTheChoicesAndWraps()
        {
            var model = Release();
            model.Cycle(SettingId.LlmModel, 1);
            Assert.AreEqual("qwen2.5vl:7b", _config.Llm.Model);
            model.Cycle(SettingId.LlmModel, 1);
            Assert.AreEqual("llava:7b", _config.Llm.Model);
            model.Cycle(SettingId.LlmModel, -1);
            Assert.AreEqual("qwen2.5vl:7b", _config.Llm.Model);
        }

        [Test]
        public void ResetAll_RemovesEveryOverrideIncludingStoredCredentials()
        {
            var model = Release();
            model.TrySetEndpoint(SettingId.LlmEndpoint, "https://llm.example.lan", out _);
            model.TrySetEndpoint(SettingId.SpeechServer, "https://hub.example.lan", out _);
            model.Cycle(SettingId.SpeechProvider, 1);
            model.Cycle(SettingId.LlmModel, 1);
            _sandbox.Store.SetString("Companion.AI.SpeechCloudApiKey", "placeholder-cloud-key");
            _sandbox.Store.SetString("XRScan.SpeechToken", "placeholder-old-token");
            model.Activate(SettingId.ResetAll);
            Assert.AreEqual(0, _sandbox.Store.Count, string.Join(", ", _sandbox.Store.Keys));
        }

        [Test]
        public void ResetAll_RemovesTheCredentialsInTheKeychainToo()
        {
            // The row says so: "Removes every change made here (and any stored key or token)."
            var keychain = new MemoryKeychain();
            SignInStores.Keychain = keychain;
            try
            {
                foreach (var key in AiKeys.Secrets) keychain.TryWrite(key.PrefsKey, "placeholder", out _);
                keychain.TryWrite("Companion.Account.companion-unity-avatar.x.Session", "a sign-in", out _);
                Release().Activate(SettingId.ResetAll);
                CollectionAssert.AreEqual(new[] { "Companion.Account.companion-unity-avatar.x.Session" }, keychain.Items.Keys, "signing out is the account's");
            }
            finally
            {
                SignInStores.Keychain = null;
            }
        }

        [Test]
        public void ResetAll_KeepsTheAcknowledgedAiNotice()
        {
            AiDisclosure.Acknowledge();
            Release().ResetAll();
            Assert.IsFalse(AiDisclosure.NoticeNeeded, "resetting the settings does not bring the notice back");
        }

        [Test]
        public void Rows_FlagUnconfiguredBackends_AndShowTheReleaseTransportPolicy()
        {
            var model = Release();
            var llm = Row(model, SettingId.LlmEndpoint);
            Assert.AreEqual(AiSettingsModel.NotSet, llm.Value);
            Assert.IsTrue(llm.IsWarning);
            var speech = Row(model, SettingId.SpeechServer);
            Assert.IsTrue(speech.IsWarning);
            // No server ships with an app, so an unset row says what to type, not where a developer could set it.
            foreach (var row in new[] { llm, speech })
            {
                StringAssert.StartsWith("Edit to type your", row.Detail);
                StringAssert.DoesNotContain("PlayerPrefs", row.Detail);
            }
            Assert.AreEqual("off", Row(model, SettingId.CloudOptIn).Value);
            StringAssert.Contains("https only", Row(model, SettingId.DevCleartextHosts).Detail);
            Assert.AreEqual(SettingId.ReportReply, model.BuildRows()[0].Id, "the report row is first");
            Assert.AreEqual(AiDisclosure.Line, Row(model, SettingId.AiNotice).Detail, "the panel keeps the AI line");
        }

        [Test]
        public void ConfiguredBackends_ShowWhereTheyComeFrom()
        {
            _config.Llm.endpoint = "https://llm.example.ts.net:11443";
            _config.Speech.selfHostedBaseUrl = "https://speech.example.ts.net:18000";
            var model = Release();
            var llm = Row(model, SettingId.LlmEndpoint);
            Assert.IsFalse(llm.IsWarning);
            StringAssert.Contains(Companion.Core.Settings.ConfigOverrides.SourceAsset, llm.Detail);
            StringAssert.Contains("/v1/audio/transcriptions", Row(model, SettingId.SpeechServer).Detail);
            Assert.IsFalse(_config.NeedsSetup(false, NoHosts));
            Assert.AreEqual("https://llm.example.ts.net:11443", model.BeginTextEntry(SettingId.LlmEndpoint).InitialText);
            Assert.IsTrue(model.BeginTextEntry(SettingId.LlmEndpoint).Url);
        }

        [Test]
        public void TheReplyCheckRow_NamesTheSafetyModel_AndWhyRepliesAreWithheld()
        {
            var row = Row(Release(), SettingId.ReplyCheck);
            Assert.AreEqual(SettingKind.Info, row.Kind, "read-only: nothing in the panel turns the check off");
            Assert.AreEqual("granite3-guardian:2b", row.Value);
            Assert.IsFalse(row.IsWarning);

            ReplySafety.Record(ReplyCheckResult.Unavailable("granite3-guardian:2b is not installed on the LLM server. Install it there: ollama pull granite3-guardian:2b"));
            row = Row(Release(), SettingId.ReplyCheck);
            Assert.IsTrue(row.IsWarning);
            StringAssert.Contains("withheld", row.Detail);
            StringAssert.Contains("ollama pull granite3-guardian:2b", row.Detail);

            ReplySafety.Record(ReplyCheckResult.Safe());
            Assert.IsFalse(Row(Release(), SettingId.ReplyCheck).IsWarning);
        }

        // ---- the server's model list ----

        [Test]
        public void TheServersModels_ReplaceTheConfiguredChoices()
        {
            var model = Release();
            model.SetServerModels(OllamaModelList.Parse(OllamaModelListTests.TagsReply));
            CollectionAssert.AreEqual(new[] { "gemma3:4b", "qwen3.5:9b" }, model.ModelChoices());
        }

        [Test]
        public void CyclingFromAModelTheServerLacks_PicksItsFirstModelToTheRight_AndItsLastToTheLeft()
        {
            var model = Release();
            model.SetServerModels(OllamaModelList.Parse(OllamaModelListTests.TagsReply));
            Assert.AreEqual("llava:7b", _config.Llm.Model, "the default model is not on this server");

            model.Cycle(SettingId.LlmModel, 1);
            Assert.AreEqual("gemma3:4b", _config.Llm.Model);
            model.Cycle(SettingId.LlmModel, 1);
            Assert.AreEqual("qwen3.5:9b", _config.Llm.Model);
            model.Cycle(SettingId.LlmModel, 1);
            Assert.AreEqual("gemma3:4b", _config.Llm.Model, "wraps around the server's list");

            _sandbox.Store.SetString("Companion.AI.LlmModel", "llava:7b");
            model.Cycle(SettingId.LlmModel, -1);
            Assert.AreEqual("qwen3.5:9b", _config.Llm.Model);
        }

        [Test]
        public void TheModelRow_SaysWhetherTheServerHasTheCurrentModel()
        {
            var model = Release();
            model.SetServerModels(OllamaModelList.Parse(OllamaModelListTests.TagsReply));
            var row = Row(model, SettingId.LlmModel);
            Assert.AreEqual("llava:7b", row.Value);
            Assert.IsTrue(row.IsWarning);
            StringAssert.Contains("does not have this model", row.Detail);
            StringAssert.Contains("one of its 2", row.Detail);

            model.Cycle(SettingId.LlmModel, 1);
            row = Row(model, SettingId.LlmModel);
            Assert.AreEqual("gemma3:4b", row.Value);
            Assert.IsFalse(row.IsWarning);
            StringAssert.Contains("On the server (2 models there)", row.Detail);
        }

        [Test]
        public void AServerWithNoChatModels_IsAWarning_AndTheConfiguredChoicesStay()
        {
            var model = Release();
            model.SetServerModels(new[] { "granite3-guardian:2b", "nomic-embed-text:latest" });
            CollectionAssert.AreEqual(new[] { "llava:7b", "qwen2.5vl:7b" }, model.ModelChoices());
            var row = Row(model, SettingId.LlmModel);
            Assert.IsTrue(row.IsWarning);
            StringAssert.Contains("lists no chat models", row.Detail);
        }

        [Test]
        public void AListThatCouldNotBeRead_KeepsTheConfiguredChoices_AndSaysWhy()
        {
            var model = Release();
            model.SetServerModelsProblem("HTTP 502");
            CollectionAssert.AreEqual(new[] { "llava:7b", "qwen2.5vl:7b" }, model.ModelChoices());
            StringAssert.Contains("Could not list the server's models (HTTP 502)", Row(model, SettingId.LlmModel).Detail);
        }

        [Test]
        public void ANewLlmServer_OrAReset_ForgetsTheOldServersList()
        {
            var model = Release();
            model.SetServerModels(OllamaModelList.Parse(OllamaModelListTests.TagsReply));
            Assert.IsTrue(model.TrySetEndpoint(SettingId.LlmEndpoint, "https://other.example.lan", out var message), message);
            Assert.IsNull(model.ServerModels);

            model.SetServerModels(OllamaModelList.Parse(OllamaModelListTests.TagsReply));
            model.Activate(SettingId.ResetAll);
            Assert.IsNull(model.ServerModels);
        }
    }

    /// <summary>
    /// Reporting an AI reply from inside the app (Google Play's AI-generated content policy; Meta VRC.Content.3 and 4):
    /// the Report row hides the reply at once, shows what a report sends and where, and sends it on a second press, by
    /// default as an email to the company's published support address, so no new server is needed.
    /// </summary>
    public class ReplyReportTests
    {
        private static readonly string[] NoHosts = new string[0];
        private Sandbox _sandbox;
        private AiConfiguration _config;
        private AiSettingsModel _model;
        private ReplyReport _sent;
        private AiReply _hidden;

        [SetUp]
        public void SetUp()
        {
            _sandbox = new Sandbox();
            _sent = null;
            _hidden = null;
            AiReplies.HideRequested += OnHide;
            _config = new AiConfiguration(new LlmSettings(), new SpeechSettings());
            _model = new AiSettingsModel(_config, false, NoHosts)
            {
                AppVersion = "0.1.0",
                SendReport = report =>
                {
                    _sent = report;
                    return "sent";
                }
            };
        }

        [TearDown]
        public void TearDown()
        {
            AiReplies.HideRequested -= OnHide;
            _sandbox.Dispose();
        }

        private void OnHide(AiReply reply) => _hidden = reply;
        private SettingRow ReportRow() => _model.BuildRows().Single(r => r.Id == SettingId.ReportReply);
        private static AiReply Reply() => new AiReply("What is on the table?", "A red mug and a book.", "llava:7b");

        [Test]
        public void TheDefaultDestination_IsThePublishedSupportAddress_AndTheEnvironmentOverridesIt()
        {
            Assert.AreEqual("mailto:support@companionintelligence.com", _config.ResolveReplyReportDestination());
            _sandbox.Environment["XRSCAN_REPORT_DESTINATION"] = "https://old.example.lan/v1/replies";
            Assert.AreEqual("https://old.example.lan/v1/replies", _config.ResolveReplyReportDestination(), "the old variable still works");
            _sandbox.Environment["COMPANION_REPORT_DESTINATION"] = "https://reports.example.lan/v1/replies";
            Assert.AreEqual("https://reports.example.lan/v1/replies", _config.ResolveReplyReportDestination());
        }

        [Test]
        public void TheReportRow_SaysWhenThereIsNothingToReport()
        {
            Assert.AreEqual("no reply yet", ReportRow().Value);
            StringAssert.Contains("no reply", _model.Activate(SettingId.ReportReply));
            Assert.IsNull(_sent);
        }

        [Test]
        public void FirstPress_HidesTheReplyAtOnce_AndShowsWhatIsSentAndWhere()
        {
            var reply = Reply();
            AiReplies.Record(reply);
            StringAssert.Contains("A red mug", ReportRow().Value);

            _model.Activate(SettingId.ReportReply);
            Assert.AreSame(reply, _hidden, "whoever speaks the reply is told to stop");
            Assert.IsTrue(reply.Hidden);
            Assert.IsTrue(_model.ReportPending);
            Assert.IsNull(_sent, "nothing is sent before the user confirms");

            var row = ReportRow();
            Assert.AreEqual(SettingKind.Choice, row.Kind, "left / right picks the reason");
            StringAssert.Contains(ReplyReporting.Contents, row.Detail);
            StringAssert.Contains("support@companionintelligence.com", row.Detail);
            StringAssert.Contains("llava:7b", row.Detail);
            StringAssert.Contains("0.1.0", row.Detail);
            StringAssert.DoesNotContain("A red mug", row.Value + row.Detail, "a hidden reply is not shown again");
        }

        [Test]
        public void SecondPress_SendsAPrefilledEmail_WithTheReason()
        {
            AiReplies.Record(Reply());
            _model.Activate(SettingId.ReportReply);
            Assert.AreEqual("Reason: Sexual content", _model.Cycle(SettingId.ReportReply, 1));
            Assert.AreEqual("sent", _model.Activate(SettingId.ReportReply));

            Assert.IsFalse(_model.ReportPending);
            Assert.AreEqual(ReplyReportChannel.Email, _sent.Channel);
            Assert.AreEqual("support@companionintelligence.com", _sent.Recipient);
            StringAssert.StartsWith("mailto:support@companionintelligence.com?subject=", _sent.MailtoUri);
            string body = Uri.UnescapeDataString(_sent.MailtoUri.Substring(_sent.MailtoUri.IndexOf("&body=", StringComparison.Ordinal) + 6));
            StringAssert.Contains("Reason: Sexual content", body);
            StringAssert.Contains("Model: llava:7b", body);
            StringAssert.Contains("App version: 0.1.0", body);
            StringAssert.Contains("What is on the table?", body);
            StringAssert.Contains("A red mug and a book.", body);
            StringAssert.Contains("Companion Avatar", body);
            StringAssert.DoesNotContain(" ", _sent.MailtoUri, "everything after mailto: is percent-encoded");
        }

        [Test]
        public void TheReasons_Wrap()
        {
            AiReplies.Record(Reply());
            _model.Activate(SettingId.ReportReply);
            Assert.AreEqual("Reason: Something else", _model.Cycle(SettingId.ReportReply, -1));
            Assert.AreEqual("Reason: Offensive or hateful", _model.Cycle(SettingId.ReportReply, 1));
        }

        [Test]
        public void MovingAway_CancelsTheReport_ButTheReplyStaysHidden()
        {
            var reply = Reply();
            AiReplies.Record(reply);
            _model.Activate(SettingId.ReportReply);
            _model.CancelPending();
            Assert.IsFalse(_model.ReportPending);
            Assert.IsTrue(reply.Hidden);
            Assert.AreEqual("hidden", ReportRow().Value);
            Assert.IsNull(_sent);
        }

        [Test]
        public void AnHttpsDestination_GetsAJsonPost_AndPlainHttpIsRefusedInRelease()
        {
            var reply = Reply();
            var https = ReplyReporting.Build(reply, "Dangerous or harmful", "0.1.0", "https://reports.example.lan/v1/replies", false, NoHosts);
            Assert.AreEqual(ReplyReportChannel.Https, https.Channel);
            Assert.AreEqual("https://reports.example.lan/v1/replies", https.CheckedUrl);
            StringAssert.Contains("\"reason\":\"Dangerous or harmful\"", https.Json);
            StringAssert.Contains("\"model\":\"llava:7b\"", https.Json);
            StringAssert.Contains("\"app_version\":\"0.1.0\"", https.Json);
            StringAssert.Contains("\"question\":\"What is on the table?\"", https.Json);
            StringAssert.Contains("\"reply\":\"A red mug and a book.\"", https.Json);

            var http = ReplyReporting.Build(reply, "Something else", "0.1.0", "http://reports.example.lan", false, NoHosts);
            Assert.AreEqual(ReplyReportChannel.Unavailable, http.Channel);
            Assert.IsEmpty(http.CheckedUrl);
        }

        [Test]
        public void LongReplies_AreCut_AndBadAddressesRefused()
        {
            var longReply = new AiReply("q", new string('x', 5000), "m");
            var report = ReplyReporting.Build(longReply, "Something else", "0.1.0", ReplyReporting.DefaultDestination, false, NoHosts);
            Assert.Less(Uri.UnescapeDataString(report.MailtoUri).Length, 2 * ReplyReporting.MaxTextLength);
            Assert.AreEqual(ReplyReportChannel.Unavailable, ReplyReporting.Build(longReply, "x", "0.1.0", "mailto:not an address", false, NoHosts).Channel);
            Assert.AreEqual(ReplyReportChannel.Unavailable, ReplyReporting.Build(null, "x", "0.1.0", ReplyReporting.DefaultDestination, false, NoHosts).Channel);
        }
    }

    /// <summary>
    /// Privacy launch condition S2 (EU AI Act Art. 50(1)): a one-time AI notice at first launch that does not depend on
    /// the server settings, and a permanent line in the settings panel, in the wording of privacy/DECISIONS.md.
    /// </summary>
    public class AiDisclosureTests
    {
        private Sandbox _sandbox;
        [SetUp] public void SetUp() => _sandbox = new Sandbox();
        [TearDown] public void TearDown() => _sandbox.Dispose();

        [Test]
        public void TheLine_IsWordedAsDecisionsS2Says()
        {
            Assert.AreEqual("Answers come from an AI language model and can be wrong. Privacy policy: ci.computer/privacy/spatial-companion",
                AiDisclosure.Line);
        }

        [Test]
        public void TheNotice_IsDueWhateverTheServerSettings_UntilItIsClosed()
        {
            var config = new AiConfiguration(new LlmSettings { endpoint = "https://llm.example.lan" },
                new SpeechSettings { selfHostedBaseUrl = "https://speech.example.lan" });
            Assert.IsFalse(config.NeedsSetup(false, new string[0]), "a build with every server preset");
            Assert.IsTrue(AiDisclosure.NoticeNeeded);

            AiDisclosure.Acknowledge();
            Assert.IsFalse(AiDisclosure.NoticeNeeded);
            Assert.AreEqual(AiDisclosure.NoticeVersion, _sandbox.Store.GetString("Companion.AI.AiNoticeAcknowledged"));
        }

        [Test]
        public void ANoticeClosedUnderTheOldKey_StaysClosed()
        {
            _sandbox.Store.SetString("XRScan.AiNoticeAcknowledged", AiDisclosure.NoticeVersion);
            Assert.IsFalse(AiDisclosure.NoticeNeeded);
            SettingsMigration.Migrate(AiKeys.All);
            Assert.IsFalse(AiDisclosure.NoticeNeeded);
            Assert.IsNull(_sandbox.Store.GetString("XRScan.AiNoticeAcknowledged"));
        }

        [Test]
        public void AnOlderNoticeVersion_ShowsTheNoticeAgain()
        {
            _sandbox.Store.SetString("Companion.AI.AiNoticeAcknowledged", "0");
            Assert.IsTrue(AiDisclosure.NoticeNeeded);
        }
    }
}
