using System;
using System.Collections.Generic;
using Companion.Core.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Scan
{
    public sealed partial class ScanApp
    {
        private ScanStepView _steps;
        private Button _modelNext, _modelApply, _modelBack, _questionNext, _askNow, _chooseModel, _askBack, _quickAsk;
        private Button _typeQuestion, _quickModel, _askStop, _inspectAnswer;
        private readonly Button[] _modelRows = new Button[3];
        private Mode _askReturn = Mode.Settings;
        private Mode _modelReturn = Mode.Ask;
        private bool _askOnTop;
        private string _modelError, _questionDraft, _questionError, _askFailure;
        private float _askingSince;
        private bool _asking, _loadingModels, _typingQuestion;
        private int _modelIndex, _modelOffset, _questionIndex, _responsePage, _requestGeneration;
        private Sprite _agentOrb;
        private readonly List<string> _response = new List<string>();
        private int _tagQuestionIndex;
        private static readonly string[] TagQuestions =
        {
            "Which one did I select?",
            "How can I tell if this tag is a duplicate?",
            "What detail should I capture for this item?"
        };
        private string ActiveQuestion => _questionDraft ??
            (_askFocus == null ? WalkQuestions[_questionIndex] : TagQuestions[_tagQuestionIndex]);
        private static readonly string[] WalkQuestions =
        {
            "Suggest a creative use for this space.",
            "What objects have I tagged?",
            "What should I scan next?",
            "Which objects need another look?",
            "Help me plan a room inventory."
        };

        // One small, unlit Companion mark for all agent controls. Reuse the button's
        // existing Image so the glow cannot add hit targets or intercept a pinch.
        private void SetOrb(Image image)
        {
            if (_agentOrb == null)
            {
                const int n = 64;
                var texture = new Texture2D(n, n, TextureFormat.RGBA32, false) { name = "Scan Companion", wrapMode = TextureWrapMode.Clamp };
                var pixels = new Color32[n * n];
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        float u = (x + .5f) / n - .5f, v = (y + .5f) / n - .5f;
                        float r = Mathf.Sqrt(u * u + v * v);
                        float gleam = Mathf.Clamp01(1 - 120 * ((u + .10f) * (u + .10f) + (v - .11f) * (v - .11f)));
                        var c = Color.Lerp(UiTheme.Hex(0xb8ffdf), UiTheme.Hex(0x18d59f), r * 3.5f);
                        c = Color.Lerp(c, Color.white, gleam);
                        c.a = Mathf.Clamp01((.34f - r) * n) + .28f * Mathf.Clamp01((.5f - r) * 6);
                        pixels[y * n + x] = c;
                    }
                texture.SetPixels32(pixels);
                texture.Apply(false, true);
                _agentOrb = Sprite.Create(texture, new Rect(0, 0, n, n), new Vector2(.5f, .5f), 100f, 0, SpriteMeshType.FullRect);
            }
            image.sprite = _agentOrb;
        }

        private void BuildCompanion(UiTheme theme)
        {
            if (_anchor == null && _portalPair == null) return;
            _steps = new ScanStepView(_panel, theme, _layout.Font);
            if (_anchor == null || PosesOnly) return;
            PlaceInGrid((RectTransform)_accountEntry.transform, Mode.Settings, 2, 0, 3, 1);
            SetLabel(_accountEntry, "Account");
            void OpenAsk(Mode from)
            {
                _askReturn = from;
                Show(Mode.Ask);
            }
            Button Key(Mode mode, string name, string label, UiIcon icon, ButtonTone tone, int row, int col, Action action)
            {
                Button key = Add(mode, name, label, icon, tone, theme, row, col, 3, () =>
                {
                    if (_mode != mode) return;
                    if (Debug.isDebugBuild) Debug.Log("[scan] agent action " + name);
                    action();
                });
                if (_wrist != null) key.gameObject.AddComponent<AuraTouchAction>();
                return key;
            }
            var settings = Key(Mode.Settings, "AskCompanion", "Ask AI", UiIcon.Tagging, ButtonTone.Normal, 2, 1, () => OpenAsk(Mode.Settings));
            SetOrb(settings.GetComponent<IconButton>().Icon);
            if (_wrist != null || HasQuestToolsRow)
            {
                _quickAsk = Key(Mode.Main, "AskQuick", "Ask", UiIcon.Tagging, ButtonTone.Normal, HasQuestToolsRow ? 2 : 1, HasQuestToolsRow ? 0 : 2, () => OpenAsk(Mode.Main));
                SetOrb(_quickAsk.GetComponent<IconButton>().Icon);
                _quickModel = Key(Mode.Main, "QuickModel", "AI model", UiIcon.Server, ButtonTone.Normal, HasQuestToolsRow ? 2 : 0, 1, () =>
                {
                    _askReturn = Mode.Main;
                    OpenModels();
                });
                if (_wrist != null)
                {
                    var slot = (RectTransform)_addTag.transform;
                    WorldUi.Stretch((RectTransform)_quickModel.transform, slot.anchorMin, slot.anchorMax, slot.offsetMin, slot.offsetMax);
                    _quickModel.GetComponent<IconButton>().Layout();
                }
            }

            _askBack = Key(Mode.Ask, "Back", "Back", UiIcon.Back, ButtonTone.Normal, 0, 0, () => Show(_askReturn));
            _chooseModel = Key(Mode.Ask, "Models", "AI model", UiIcon.Swap, ButtonTone.Normal, 0, 1, OpenModels);
            _askNow = Key(Mode.Ask, "Ask", "Ask Hub", UiIcon.Tagging, ButtonTone.Primary, 0, 2, () =>
            {
                if (_offeringLogin)
                {
                    if (CanOfferAskLogin) OpenAccount();
                    return;
                }
                AskOrClear();
            });
            _inspectAnswer = Key(Mode.Ask, "InspectTag", "Inspect", UiIcon.Tag, ButtonTone.Normal, 1, 1, InspectAnswer);
            _typeQuestion = Key(Mode.Ask, "TypeQuestion", "Type", UiIcon.Keyboard, ButtonTone.Normal, 1, 1, ComposeQuestion);
            _askStop = Add(Mode.Ask, "AskStop", "Stop & save", UiIcon.Stop, ButtonTone.Danger, theme, 1, 2, 3, () =>
            {
                if (!Recording || _mode != Mode.Ask) return;
                Show(Mode.Main);
                OnStop();
            });
            _questionNext = Key(Mode.Ask, "NextPrompt", "Next question", UiIcon.Swap, ButtonTone.Normal, 1, 0, () =>
            {
                if (_response.Count > 0) _responsePage = (_responsePage + 1) % _response.Count;
                else
                {
                    if (_questionDraft == null)
                    {
                        if (_askFocus == null) _questionIndex = (_questionIndex + 1) % WalkQuestions.Length;
                        else _tagQuestionIndex = (_tagQuestionIndex + 1) % TagQuestions.Length;
                    }
                    _questionDraft = _questionError = _askFailure = null;
                }
                Refresh();
            });

            _modelBack = Key(Mode.Models, "Back", "Back", UiIcon.Back, ButtonTone.Normal, 0, 0, () => Show(_modelReturn));
            _modelNext = Key(Mode.Models, "NextModel", "More", UiIcon.Swap, ButtonTone.Normal, 0, 1, () =>
            {
                if (AskModels.Count <= _modelRows.Length) return;
                _modelOffset += _modelRows.Length;
                if (_modelOffset >= AskModels.Count) _modelOffset = 0;
                _modelIndex = -1;
                Refresh();
            });
            for (int i = 0; i < _modelRows.Length; i++)
            {
                int row = i;
                var option = Key(Mode.Models, "ModelOption" + i, "Model " + (i + 1), UiIcon.Server, ButtonTone.Normal, 3 - i, 0, () =>
                {
                    int index = _modelOffset + row;
                    if (_loadingModels || index >= AskModels.Count) return;
                    _modelIndex = index;
                    Refresh();
                });
                PlaceInGrid((RectTransform)option.transform, Mode.Models, 3 - i, 0, 1, 1);
                _modelRows[i] = option;
            }
            _modelApply = Key(Mode.Models, "SelectModel", "Use model", UiIcon.Check, ButtonTone.Primary, 0, 2, () =>
            {
                if (_modelError != null || _modelIndex < 0 || _modelIndex >= AskModels.Count) { OpenModels(); return; }
                if (!SelectAskModel(AskModels[_modelIndex])) { OpenModels(); return; }
                if (Debug.isDebugBuild) Debug.Log("[scan] agent model selected, slot " + (_modelIndex + 1));
                Show(_modelReturn);
            });
        }

        // Keep Ask on the same side when recording starts. The model shortcut
        // uses the otherwise disabled Add tag slot before and after the walk.
        private void LayoutQuickAsk(bool recording)
        {
            if (_quickAsk == null) return;
            bool signedIn = AskServer != null;
            if (HasQuestToolsRow)
            {
                _quickAsk.gameObject.SetActive(signedIn);
                _quickModel.gameObject.SetActive(signedIn);
                _addTag.gameObject.SetActive(!CanReadPortalQr);
                return;
            }
            bool shortcut = signedIn && !recording && Phase == Companion.Capture.ScanCapture.Phase.Idle;
            _quickAsk.gameObject.SetActive(signedIn);
            _quickModel.gameObject.SetActive(shortcut);
            _addTag.gameObject.SetActive(!shortcut && !CanReadPortalQr);
            if (signedIn == _askOnTop) return;
            _wrist.SetQuickAsk(_quickAsk, signedIn);
            _askOnTop = signedIn;
        }

        private void Tone(Button button, ButtonTone tone)
        {
            var theme = _panel.Theme;
            button.colors = WorldUi.Colors(theme.FillFor(tone));
            var visual = button.GetComponent<IconButton>();
            visual.Icon.color = visual.Label.color = theme.InkFor(tone);
        }

        private void CloseCompanion(bool keepDraft = false, bool keepFocus = false)
        {
            ++_requestGeneration;
            if (!keepDraft) _questionDraft = null;
            if (!keepFocus) _askFocus = null;
            if (_typingQuestion && _keyboardDone != null)
            {
                _keyboardDone = null;
                KeyboardPromptForTests = null;
                if (_keyboard != null) _keyboard.active = false;
                _keyboard = null;
            }
            _typingQuestion = false;
            InvalidateAskRequests();
            _response.Clear();
            _responsePage = 0;
            _asking = _loadingModels = false;
            _modelError = _questionError = _askFailure = null;
        }

        private void OpenModels()
        {
            if (_mode != Mode.Models) _modelReturn = _mode == Mode.Settings ? Mode.Settings : Mode.Ask;
            _modelError = null;
            Show(Mode.Models);
            _loadingModels = true;
            int current = ++_requestGeneration;
            StartCoroutine(LoadAskModels(error =>
            {
                if (_mode != Mode.Models || current != _requestGeneration) return;
                _loadingModels = false;
                _modelError = error;
                _modelIndex = 0;
                for (int i = 1; i < AskModels.Count; i++)
                    if (AskModels[i] == AskSelectedModel) _modelIndex = i;
                _modelOffset = _modelIndex / _modelRows.Length * _modelRows.Length;
                Refresh();
            }));
            Refresh();
        }

        private void ComposeQuestion()
        {
            if (_asking || !MayAskAboutWalk(AskServer) || _keyboardDone != null) return;
            _questionError = _askFailure = null;
            int current = ++_requestGeneration;
            OpenKeyboard(_questionDraft, TouchScreenKeyboardType.Default, "Ask about this room", value =>
            {
                _typingQuestion = false;
                if (_mode != Mode.Ask || current != _requestGeneration || !MayAskAboutWalk(AskServer)) return;
                value = string.Join(" ", value.Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
                _questionError = value.Length > 85 ? "Use up to 85 characters so you can review the question." : null;
                if (_questionError == null) _questionDraft = value;
                Refresh();
            });
            _typingQuestion = _keyboardDone != null;
            if (!_typingQuestion) _questionError = KeyboardFallback;
            Refresh();
        }

        private void AskOrClear()
        {
            if (_askFailure == ScanAsk.FocusUnsupported)
            {
                // Returning to the room is a separate choice and sends nothing.
                CloseCompanion();
                _askReturn = Mode.Main;
                Refresh();
                return;
            }
            if (_response.Count > 0 || _asking)
            {
                CloseCompanion(keepDraft: _asking, keepFocus: true);
                Refresh();
                return;
            }
            if (_keyboardDone != null || !MayAskAboutWalk(AskServer)) { Refresh(); return; }
            _asking = true;
            _askingSince = Time.unscaledTime;
            _questionError = _askFailure = null;
            int current = ++_requestGeneration;
            StartCoroutine(AskCurrentScan(ActiveQuestion, answer =>
            {
                if (_mode != Mode.Ask || current != _requestGeneration || !MayAskAboutWalk(AskServer)) return;
                _asking = false;
                if (Debug.isDebugBuild) Debug.Log("[scan] agent result " + (AskSource ?? "error"));
                if (AskSource == null || string.IsNullOrWhiteSpace(answer))
                {
                    _askFailure = string.IsNullOrWhiteSpace(answer) ? "No reply received. Check your connection." : answer;
                    Refresh();
                    return;
                }
                while (answer.Length > 110)
                {
                    int take = answer.LastIndexOf(' ', 110);
                    if (take < 55) take = char.IsHighSurrogate(answer[109]) ? 109 : 110;
                    _response.Add(answer.Substring(0, take));
                    answer = answer.Substring(take).TrimStart();
                }
                if (answer.Length > 0) _response.Add(answer);
                Refresh();
            }));
            Refresh();
        }

        private void RefreshModels()
        {
            _panel.Title.text = "AI model";
            _steps.Hide();
            _panel.Body.gameObject.SetActive(true);
            if (_loadingModels && (AskServer == null || _askPending == null)) CloseCompanion();
            string problem = AskServer == null ? "Sign in to a Scan server first." : _modelError;
            var models = AskModels;
            var selectedModel = AskSelectedModel;
            bool ready = !_loadingModels && problem == null && models.Count > 0;
            bool more = ready && models.Count > _modelRows.Length;
            _modelNext.gameObject.SetActive(more);
            PlaceInGrid((RectTransform)_modelBack.transform, Mode.Models, 0, 0, more ? 3 : 2, 1);
            PlaceInGrid((RectTransform)_modelApply.transform, Mode.Models, 0, more ? 2 : 1, more ? 3 : 2, 1);
            _modelApply.interactable = !_loadingModels && AskServer != null && (!ready || _modelIndex >= 0);
            SetLabel(_modelApply, ready || _loadingModels ? "Use model" : "Retry");
            for (int i = 0; i < _modelRows.Length; i++)
            {
                var button = _modelRows[i];
                int index = _modelOffset + i;
                bool visible = ready && index < models.Count;
                button.gameObject.SetActive(visible);
                if (!visible) continue;
                bool selected = index == _modelIndex;
                bool current = index == 0 ? selectedModel == null : models[index] == selectedModel;
                var visual = button.GetComponent<IconButton>();
                visual.SetIcon(selected ? UiIcon.Check : UiIcon.Server);
                string name = models[index];
                if (name.Length > 38) name = name.Substring(0, 20) + "…" + name.Substring(name.Length - 13);
                SetLabel(button, name + (current ? "   ·   Current" : ""));
                Tone(button, selected ? ButtonTone.Primary : ButtonTone.Normal);
            }
            WorldUi.Stretch(_panel.Body.rectTransform, Vector2.zero, Vector2.one,
                new Vector2(0, ButtonsTop(ready ? Mode.Models : Mode.Account)), new Vector2(0, -13));
            _panel.Body.text = ready ? "Pick a model, then tap Use model." : _loadingModels ? "Loading Hub models…" :
                problem ?? "No models returned. Try again.";
        }

        private bool _offeringLogin;
        private bool CanOfferAskLogin => AskServer == null && !SignedInToPortal && !Recording && _account != null;

        private void RefreshCompanion()
        {
            if (_steps == null) return;
            if (_mode == Mode.Models) { RefreshModels(); return; }
            _panel.Title.text = "Ask Companion";
            var server = AskServer;
            bool available = MayAskAboutWalk(server);
            if (!available && (_asking || _response.Count > 0)) CloseCompanion();
            if (!available) _questionDraft = null;
            bool answer = _response.Count > 0;
            bool typing = _keyboardDone != null;
            if (!typing) _typingQuestion = false;
            bool canType = available && !answer && !_asking;
            bool next = available && !_asking && (!answer || _response.Count > 1);
            bool login = _offeringLogin = CanOfferAskLogin;
            _askStop.gameObject.SetActive(Recording);
            bool inspect = answer && available && InspectionTarget(_askFocus) != null;
            _inspectAnswer.gameObject.SetActive(inspect);
            if (inspect) PlaceInGrid((RectTransform)_inspectAnswer.transform, Mode.Ask, 1, next ? 1 : 0, 3, next ? 1 : 2);
            _typeQuestion.gameObject.SetActive(canType);
            _typeQuestion.interactable = !typing;
            _questionNext.interactable = !typing;
            _questionNext.gameObject.SetActive(next);
            _askNow.gameObject.SetActive(available || login);
            _panel.Body.gameObject.SetActive(false);
            PlaceInGrid((RectTransform)_askBack.transform, Mode.Ask, 0, 0, available || login ? 3 : 2, 1);
            PlaceInGrid((RectTransform)_chooseModel.transform, Mode.Ask, 0, 1, available || login ? 3 : 2, 1);
            PlaceInGrid((RectTransform)_questionNext.transform, Mode.Ask, 1, 0, canType ? (Recording ? 3 : 2) : (Recording ? 3 : 1), canType || inspect || !Recording ? 1 : 2);
            if (canType) PlaceInGrid((RectTransform)_typeQuestion.transform, Mode.Ask, 1, 1, Recording ? 3 : 2, 1);
            Tone(_chooseModel, available || login ? ButtonTone.Normal : ButtonTone.Primary);
            _chooseModel.interactable = server != null && !_asking && !typing;
            _askNow.interactable = login || (available && !typing && (_questionError == null || _questionError == KeyboardFallback));
            _askNow.GetComponent<IconButton>().SetIcon(login ? UiIcon.Account : _asking ? UiIcon.Close : answer ? UiIcon.Check : UiIcon.Tagging);
            SetLabel(_askNow, login ? "Sign in" : _asking ? "Cancel" : answer ? "Done" :
                _askFailure == ScanAsk.FocusUnsupported ? "Ask room" : _askFailure != null ? "Retry" : "Ask Hub");
            SetLabel(_questionNext, answer ? (inspect ? "Next " : "Next page   ") + $"{_responsePage + 1} / {_response.Count}" : "Next question");
            float bottom = ButtonsTop(Recording || next ? Mode.Ask : Mode.Account);
            if (answer)
            {
                _steps.Hide();
                _panel.Title.text = _askFocus == null ? AskSource ?? "Try again" : _askFocus.Label + " · " + AskSource;
                _panel.Body.gameObject.SetActive(true);
                _panel.Body.text = _response[_responsePage];
                _panel.Body.resizeTextForBestFit = true;
                _panel.Body.fontSize = _panel.Body.resizeTextMaxSize = _layout.Font + 3;
                WorldUi.Stretch(_panel.Body.rectTransform, Vector2.zero, Vector2.one,
                    new Vector2(0, bottom), new Vector2(0, -10));
                return;
            }
            string model = AskSelectedModel ?? (AskModels.Count > 0 ? AskModels[0] : "Server default");
            if (model.Length > 42) model = model.Substring(0, 20) + "…" + model.Substring(model.Length - 16);
            bool saving = Phase == Companion.Capture.ScanCapture.Phase.Finalizing || _capture.IsResaving;
            bool failed = _capture.LastFinalizeFailed || _capture.ResaveAwaitsSignIn;
            string blocked = server == null ? "Connect to Scan" : saving ? "Saving your scan…" :
                failed ? "Scan didn't finish saving" : Recording ? "Room context unavailable" : "Current model";
            string help = server == null ? (login ? "Sign in to choose a model and ask about your scan." : "Check your Scan server in Settings.") :
                saving ? "Keep Scan open. Ask will check the saved room." :
                failed ? "Check the upload in Details before asking about this room." :
                Recording ? "Check your account and server in Settings." : "Start a walk to ask about your space.";
            int waiting = Mathf.Max(0, Mathf.FloorToInt(Time.unscaledTime - _askingSince));
            string caption = _asking ? "ASKING HUB   ·   " + waiting + " s" : !available ? "COMPANION HUB" :
                _askFailure != null ? "NO REPLY" : _askFocus != null ? "SELECTED  ·  " + _askFocus.Label : Recording ? "CURRENT SCAN" : "LAST SAVED SCAN";
            string detail = _asking ? (waiting >= 12 ? "Still waiting. Cancel to try a different model." : "Cancel to stop waiting and keep your question.") :
                !available ? help : _askFailure ?? _questionError ?? (_askFocus != null
                    ? "Shares the selected tag number, question, tracking and counts. No photos."
                    : "Shares your question, tracking status and counts with the Hub. No photos.");
            _steps.Present(bottom, 0, UiIcon.Tagging, caption, available ? ActiveQuestion : blocked, model, detail);
        }
        private const string KeyboardFallback = "Keyboard unavailable. You can still ask a preset question.";
    }
}
