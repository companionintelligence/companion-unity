using System;
using System.Collections.Generic;
using Companion.Core.Auth;
using Companion.Core.Devices;
using Companion.Core.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// Compass's panel: core's <see cref="WorldPanel"/> with a status text, a row of actions and a list. Each screen of the
    /// app (home, aiming, picking a place, setting the position) is a title, a body and a set of buttons, so the panel is
    /// rebuilt from a <see cref="Screen"/> rather than kept as separate panels. A ray, a tap and a click all press the
    /// buttons (core's world UI).
    /// </summary>
    public sealed class CompassUi
    {
        /// <summary>One screen of the panel.</summary>
        public sealed class Screen
        {
            public string Title;
            public string Body;
            public readonly List<(string label, Action action)> List = new List<(string, Action)>();
            public readonly List<(string label, Action action)> Actions = new List<(string, Action)>();
        }

        /// <summary>The panel's size with nothing that needs more room; a long list or body makes it taller, never narrower.</summary>
        public static readonly Vector2 PanelMm = new Vector2(560, 420);

        // The parts of a screen, in canvas units (mm, read from 1.1 m), stacked from the bottom: the actions, the list's
        // rows, the status, and the body above them.
        private const float ActionsHeight = 46f;
        private const float StatusHeight = 62f;
        private const float RowHeight = 38f;
        private const float RowGap = 6f;
        private const float ColumnGap = 8f;
        private const float PartGap = 8f;
        private const float MinBodyHeight = 96f;
        private const float MaxBodyHeight = 240f;

        /// <summary>
        /// The sign-in page's measurements on this panel (canvas units, mm, read from 1.1 m): 40 mm buttons 8 mm apart, 16 mm
        /// body text (about 0.8 degrees there), and the code in 40 mm letters, so the QR code gets about 120 mm of the 288 mm
        /// content and the text beside it still fits.
        /// </summary>
        public static readonly AccountPage.Metrics AccountMetrics = new AccountPage.Metrics(40f, 8f, 20, 26f, 10f, 16, 24, 40);

        private readonly WorldPanel _panel;
        private readonly RectTransform _list;
        private readonly RectTransform _actions;
        private readonly Text _status;
        private readonly GameObject _reticle;
        private AccountPage _account;
        private int _rows;

        public WorldPanel Panel => _panel;

        /// <summary>The sign-in page, once Settings opened it (null before).</summary>
        public AccountPage AccountPage => _account;

        /// <summary>The list's buttons and the action row's, in order (tests press them and check where they are).</summary>
        public RectTransform List => _list;
        public RectTransform Actions => _actions;

        private CompassUi(WorldPanel panel, RectTransform list, RectTransform actions, Text status, GameObject reticle)
        {
            _panel = panel;
            _list = list;
            _actions = actions;
            _status = status;
            _reticle = reticle;
        }

        public static CompassUi Create(DisplayKind display, Camera viewer)
        {
            WorldPanel panel = WorldPanel.Create("Companion Compass", PanelMm, display, viewer);
            panel.distance = 1.1f;
            panel.drop = 0.25f;
            // A long title ("Sign in to Companion", "Aim at" a long name) gets smaller instead of losing its end.
            AccountPage.FitTitle(panel);
            // The body text holds the screen's message; the status line sits under it. LayOut places both.
            panel.Body.fontSize = 24;

            Text status = WorldUi.AddText(panel.Content, "Status", string.Empty, 17, panel.Theme.Body);

            var list = new GameObject("List", typeof(RectTransform), typeof(GridLayoutGroup)).GetComponent<RectTransform>();
            list.SetParent(panel.Content, false);
            var grid = list.GetComponent<GridLayoutGroup>();
            // Two columns that fill the content's width exactly (two 246 mm cells and their gap were 8 mm too wide).
            grid.cellSize = new Vector2((panel.Content.rect.width - ColumnGap) / 2f, RowHeight);
            grid.spacing = new Vector2(ColumnGap, RowGap);
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = 2;

            var actions = new GameObject("Actions", typeof(RectTransform), typeof(HorizontalLayoutGroup)).GetComponent<RectTransform>();
            actions.SetParent(panel.Content, false);
            var row = actions.GetComponent<HorizontalLayoutGroup>();
            row.spacing = 8;
            row.childForceExpandWidth = true;
            row.childForceExpandHeight = true;
            row.childControlWidth = true;
            row.childControlHeight = true;

            var ui = new CompassUi(panel, list, actions, status, CreateReticle(viewer, panel.Theme));
            ui.LayOut();
            return ui;
        }

        /// <summary>Shows a screen: its title, body, list and actions.</summary>
        public void Show(Screen screen)
        {
            if (_account != null) _account.SetVisible(false);
            ShowScreenParts(true);
            _panel.SetTitleIcon(UiIcon.None);
            _panel.Title.text = screen.Title;
            _panel.Body.text = screen.Body ?? string.Empty;
            Fill(_list, screen.List, 18);
            Fill(_actions, screen.Actions, 22);
            _rows = (screen.List.Count + 1) / 2;
            LayOut();
        }

        /// <summary>
        /// Stacks the screen's parts from the bottom (the actions, the list's rows, the status, then the body above them)
        /// and makes the panel tall enough for all of them, never shorter than <see cref="PanelMm"/>. Every row of the list
        /// gets its own room, so no place or move is ever drawn under the action row, where pressing it pressed the action
        /// on top (simulator test, 2026-12-01).
        /// </summary>
        private void LayOut()
        {
            float listHeight = _rows > 0 ? _rows * RowHeight + (_rows - 1) * RowGap : 0f;
            float body = Mathf.Clamp(_panel.Body.preferredHeight, MinBodyHeight, MaxBodyHeight);
            float content = ActionsHeight + PartGap + (listHeight > 0f ? listHeight + PartGap : 0f) + StatusHeight + PartGap + body;
            PanelStyle style = _panel.Style;
            float chrome = 2f * style.Frame + style.TitleBand + style.ContentBottom;
            SetHeight(Mathf.Max(PanelMm.y, Mathf.Ceil(content + chrome)));

            float y = 0f;
            Place(_actions, y, ActionsHeight);
            y += ActionsHeight + PartGap;
            Place(_list, y, listHeight);
            if (listHeight > 0f) y += listHeight + PartGap;
            Place(_status.rectTransform, y, StatusHeight);
            y += StatusHeight + PartGap;
            WorldUi.Stretch(_panel.Body.rectTransform, Vector2.zero, Vector2.one, new Vector2(0f, y), Vector2.zero);
        }

        private void SetHeight(float height)
        {
            var card = (RectTransform)_panel.Canvas.transform;
            if (Mathf.Abs(card.sizeDelta.y - height) > 0.5f) card.sizeDelta = new Vector2(PanelMm.x, height);
        }

        /// <summary>A band across the content, <paramref name="height"/> tall, its bottom <paramref name="bottom"/> above the content's.</summary>
        private static void Place(RectTransform rect, float bottom, float height) =>
            WorldUi.Stretch(rect, Vector2.zero, new Vector2(1f, 0f), new Vector2(0f, bottom), new Vector2(0f, bottom + height));

        /// <summary>
        /// Shows core's sign-in page in place of the screen (made the first time) and starts the sign-in.
        /// <paramref name="closed"/> runs when its Cancel or Back is pressed.
        /// </summary>
        public AccountPage ShowAccount(CompanionAccount account, Action closed)
        {
            if (_account == null)
            {
                _account = AccountPage.Create(_panel.Content, _panel.Theme, AccountMetrics, account);
                _account.Closed += () => _accountClosed?.Invoke();
                // "Companion Account" once signed in, "Sign in to Companion" until then, as the page changes.
                _account.TitleTarget = _panel.Title;
            }
            _accountClosed = closed;
            ShowScreenParts(false);
            // The page is measured for the panel's own size (its 288 mm content), whatever the last screen needed.
            SetHeight(PanelMm.y);
            _panel.Title.text = _account.PageTitle;
            _panel.SetTitleIcon(UiIcon.Account);
            _account.Open();
            return _account;
        }

        private Action _accountClosed;

        /// <summary>The screen's own body, status, list and actions: hidden while the sign-in page shows.</summary>
        private void ShowScreenParts(bool visible)
        {
            _panel.Body.gameObject.SetActive(visible);
            _status.gameObject.SetActive(visible);
            _list.gameObject.SetActive(visible);
            _actions.gameObject.SetActive(visible);
        }

        public void SetStatus(string text) => _status.text = text;

        /// <summary>Changes the body text alone, leaving the buttons as they are (the panel grows if the text needs it).</summary>
        public void SetBody(string text)
        {
            string value = text ?? string.Empty;
            if (_panel.Body.text == value) return;
            _panel.Body.text = value;
            LayOut();
        }

        /// <summary>The ring in the middle of the view that the user lines a target up in.</summary>
        public bool ReticleVisible
        {
            set => _reticle.SetActive(value);
        }

        /// <summary>The ring's canvas (tests check that it shows and that it is drawn over the panel).</summary>
        public Canvas Reticle => _reticle.GetComponent<Canvas>();

        /// <summary>
        /// The ring's order among the world canvases: after the panel and the place labels, so neither hides it. On a
        /// phone the card covers the middle of the view, where the ring is, and it hid the ring (phone emulator, 2026-12-01).
        /// UI writes no depth, so the later canvas shows on top although the ring is farther away.
        /// </summary>
        public const int ReticleSortingOrder = 50;

        private void Fill(RectTransform parent, List<(string label, Action action)> buttons, int fontSize)
        {
            for (int i = parent.childCount - 1; i >= 0; i--) UnityEngine.Object.Destroy(parent.GetChild(i).gameObject);
            foreach (var (label, action) in buttons)
            {
                Button button = WorldUi.AddButton(parent, label, label, _panel.Theme, fontSize);
                Action captured = action;
                button.onClick.AddListener(() => captured?.Invoke());
            }
        }

        private static GameObject CreateReticle(Camera viewer, UiTheme theme)
        {
            Canvas canvas = WorldUi.CreateCanvas("Aiming ring", new Vector2(70, 70), viewer, viewer != null ? viewer.transform : null);
            canvas.sortingOrder = ReticleSortingOrder;
            canvas.transform.localPosition = new Vector3(0, 0, 2f);
            canvas.transform.localRotation = Quaternion.identity;
            // 70 mm at 2 m: about 2 degrees across, the size of an aim worth taking.
            canvas.transform.localScale = Vector3.one * WorldUi.MetresPerUnit;
            foreach (var (min, max) in new[]
                     {
                         (new Vector2(0.47f, 0.0f), new Vector2(0.53f, 0.3f)), (new Vector2(0.47f, 0.7f), new Vector2(0.53f, 1.0f)),
                         (new Vector2(0.0f, 0.47f), new Vector2(0.3f, 0.53f)), (new Vector2(0.7f, 0.47f), new Vector2(1.0f, 0.53f)),
                     })
            {
                Image bar = WorldUi.AddImage(canvas.transform, "Bar", theme.Accent);
                WorldUi.Stretch(bar.rectTransform, min, max, Vector2.zero, Vector2.zero);
                bar.raycastTarget = false;
            }
            canvas.gameObject.SetActive(false);
            return canvas.gameObject;
        }
    }
}
