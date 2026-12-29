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
        private Button _modelNext, _modelApply, _questionNext, _askNow, _chooseModel, _askBack, _quickAsk;
        private Mode _askReturn = Mode.Settings;
        private bool? _askActive;
        private bool _askOnTop;
        private string _modelError;
        private bool _asking, _loadingModels;
        private int _modelIndex, _questionIndex, _responsePage, _requestGeneration;
        private readonly List<string> _response = new List<string>();
        private static readonly string[] WalkQuestions =
        {
            "What should I scan next?",
            "What objects have I tagged?",
            "Suggest a creative use for this space."
        };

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
            Add(Mode.Settings, "AskCompanion", "Ask AI", UiIcon.Tagging, ButtonTone.Normal, theme, 2, 1, 3, () => OpenAsk(Mode.Settings));
            if (_wrist != null)
            {
                _quickAsk = Add(Mode.Main, "AskQuick", "Ask", UiIcon.Tagging, ButtonTone.Normal, theme, 1, 0, 3, () => OpenAsk(Mode.Main));
                _quickAsk.GetComponent<IconButton>().Icon.color = theme.Accent;
            }

            _askBack = Add(Mode.Ask, "Back", "Back", UiIcon.Back, ButtonTone.Normal, theme, 0, 0, 3, () => Show(_askReturn));
            _chooseModel = Add(Mode.Ask, "Models", "AI model", UiIcon.Swap, ButtonTone.Normal, theme, 0, 1, 3, OpenModels);
            _askNow = Add(Mode.Ask, "Ask", "Ask Hub", UiIcon.Tagging, ButtonTone.Primary, theme, 0, 2, 3, AskOrClear);
            _questionNext = Add(Mode.Ask, "NextPrompt", "Next question", UiIcon.Swap, ButtonTone.Normal, theme, 1, 0, 1, () =>
            {
                if (_response.Count > 0) _responsePage = (_responsePage + 1) % _response.Count;
                else _questionIndex = (_questionIndex + 1) % WalkQuestions.Length;
                Refresh();
            });

            Add(Mode.Models, "Back", "Back", UiIcon.Back, ButtonTone.Normal, theme, 0, 0, 3, () => Show(Mode.Ask));
            _modelNext = Add(Mode.Models, "NextModel", "Next", UiIcon.Swap, ButtonTone.Normal, theme, 0, 1, 3, () =>
            {
                if (AskModels.Count == 0) return;
                _modelIndex = (_modelIndex + 1) % AskModels.Count;
                Refresh();
            });
            _modelApply = Add(Mode.Models, "SelectModel", "Use model", UiIcon.Check, ButtonTone.Primary, theme, 0, 2, 3, () =>
            {
                if (_modelError != null || _modelIndex >= AskModels.Count) { OpenModels(); return; }
                if (SelectAskModel(AskModels[_modelIndex])) Show(Mode.Ask);
                else OpenModels();
            });
        }

        private void LayoutQuickAsk(bool recording)
        {
            if (_quickAsk == null) return;
            var server = AskServer;
            bool active = recording && MayAskAboutWalk(server);
            bool shortcut = !recording && server != null && Phase == Companion.Capture.ScanCapture.Phase.Idle;
            _quickAsk.gameObject.SetActive(active || shortcut);
            _addTag.gameObject.SetActive(!shortcut && !CanReadPortalQr);
            if (active != _askOnTop)
            {
                _wrist.SetQuickAsk(_quickAsk, active);
                _askOnTop = active;
            }
            if (shortcut)
            {
                var slot = (RectTransform)_addTag.transform;
                WorldUi.Stretch((RectTransform)_quickAsk.transform, slot.anchorMin, slot.anchorMax, slot.offsetMin, slot.offsetMax);
            }
        }

        private void LayoutAsk(bool active)
        {
            _askNow.gameObject.SetActive(active);
            if (_askActive == active) return;
            _askActive = active;
            PlaceInGrid((RectTransform)_askBack.transform, Mode.Ask, 0, 0, active ? 3 : 2, 1);
            PlaceInGrid((RectTransform)_chooseModel.transform, Mode.Ask, 0, 1, active ? 3 : 2, 1);
            Tone(_chooseModel, active ? ButtonTone.Normal : ButtonTone.Primary);
        }

        private void Tone(Button button, ButtonTone tone)
        {
            var theme = _wrist != null ? AuraWrist.Palette : _panel.Theme;
            button.colors = WorldUi.Colors(theme.FillFor(tone));
            var visual = button.GetComponent<IconButton>();
            visual.Icon.color = visual.Label.color = theme.InkFor(tone);
        }

        private void CloseCompanion()
        {
            ++_requestGeneration;
            InvalidateAskRequests();
            _response.Clear();
            _responsePage = 0;
            _asking = _loadingModels = false;
            _modelError = null;
        }

        private void OpenModels()
        {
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
                Refresh();
            }));
            Refresh();
        }

        private void AskOrClear()
        {
            if (_response.Count > 0 || _asking)
            {
                CloseCompanion();
                Refresh();
                return;
            }
            if (!MayAskAboutWalk(AskServer)) return;
            _asking = true;
            int current = ++_requestGeneration;
            StartCoroutine(AskCurrentScan(WalkQuestions[_questionIndex], answer =>
            {
                if (_mode != Mode.Ask || current != _requestGeneration || !MayAskAboutWalk(AskServer)) return;
                _asking = false;
                // Keep responses on readable pages, even on the smallest hand panel.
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

        private void RefreshCompanion()
        {
            if (_steps == null) return;
            _panel.Body.gameObject.SetActive(false);
            if (_mode == Mode.Models)
            {
                _panel.Title.text = "AI model";
                if (_loadingModels && AskServer == null) CloseCompanion();
                string problem = AskServer == null ? "Sign in to a Scan server first." : _modelError;
                bool valid = !_loadingModels && problem == null && _modelIndex < AskModels.Count;
                _modelNext.interactable = valid && AskModels.Count > 1;
                _modelApply.interactable = !_loadingModels && AskServer != null;
                SetLabel(_modelApply, valid ? "Use model" : "Retry");
                bool selected = valid && (_modelIndex == 0 ? AskSelectedModel == null : AskModels[_modelIndex] == AskSelectedModel);
                _steps.Present(ButtonsTop(Mode.Models), 0, UiIcon.Server,
                    valid ? $"COMPANION HUB     {_modelIndex + 1} / {AskModels.Count}" : "COMPANION HUB",
                    valid ? AskModels[_modelIndex] : _loadingModels ? "Loading models…" : "Models unavailable",
                    valid ? (selected ? "Selected" : "Available") + (_modelIndex == 0 ? "  ·  Server default" : "") : "",
                    valid ? "Your choice applies to Ask until you sign out or close the app." : problem ?? "Checking your Scan server.");
                return;
            }

            _panel.Title.text = "Ask Companion";
            bool available = MayAskAboutWalk(AskServer);
            if (!available && (_asking || _response.Count > 0)) CloseCompanion();
            bool answer = _response.Count > 0;
            _questionNext.gameObject.SetActive(available && !_asking && (!answer || _response.Count > 1));
            LayoutAsk(available);
            _chooseModel.interactable = AskServer != null;
            _askNow.interactable = available;
            SetLabel(_askNow, _asking ? "Cancel" : answer ? "Done" : "Ask Hub");
            SetLabel(_questionNext, answer ? $"Next page   {_responsePage + 1} / {_response.Count}" : "Next question");
            if (answer)
            {
                _steps.Hide();
                _panel.Title.text = AskSource ?? "Try again";
                _panel.Body.gameObject.SetActive(true);
                _panel.Body.text = _response[_responsePage];
                _panel.Body.resizeTextForBestFit = true;
                _panel.Body.fontSize = _panel.Body.resizeTextMaxSize = _layout.Font + 3;
                WorldUi.Stretch(_panel.Body.rectTransform, Vector2.zero, Vector2.one,
                    new Vector2(0, ButtonsTop(Mode.Ask)), new Vector2(0, -14));
                return;
            }
            string model = AskSelectedModel ?? (AskModels.Count > 0 ? AskModels[0] : "Server default");
            _steps.Present(_questionNext.gameObject.activeSelf ? ButtonsTop(Mode.Ask) : ButtonsTop(Mode.Account),
                0, UiIcon.Tagging, available ? "CURRENT SCAN" : "COMPANION HUB",
                _asking ? "Asking Companion…" : available ? WalkQuestions[_questionIndex] :
                AskServer == null ? "Sign in to use Ask" : "Current model",
                model, available ? "Ask sends your question, tag counts and progress to the Hub. No photos." :
                AskServer == null ? "Go back and open Account to sign in." :
                "Start a scan to ask about your room.");
        }
    }
}
