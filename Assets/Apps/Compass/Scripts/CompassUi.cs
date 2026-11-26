using System;
using System.Collections.Generic;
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

        private static readonly Vector2 PanelMm = new Vector2(560, 420);

        private readonly WorldPanel _panel;
        private readonly RectTransform _list;
        private readonly RectTransform _actions;
        private readonly Text _status;
        private readonly GameObject _reticle;

        public WorldPanel Panel => _panel;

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
            // The body text holds the screen's message; the status line sits under it.
            WorldUi.Stretch(panel.Body.rectTransform, new Vector2(0, 0.62f), new Vector2(1, 1), Vector2.zero, Vector2.zero);
            panel.Body.fontSize = 24;

            Text status = WorldUi.AddText(panel.Content, "Status", string.Empty, 17, panel.Theme.Body);
            WorldUi.Stretch(status.rectTransform, new Vector2(0, 0.44f), new Vector2(1, 0.62f), Vector2.zero, Vector2.zero);

            var list = new GameObject("List", typeof(RectTransform), typeof(GridLayoutGroup)).GetComponent<RectTransform>();
            list.SetParent(panel.Content, false);
            WorldUi.Stretch(list, new Vector2(0, 0.17f), new Vector2(1, 0.44f), Vector2.zero, new Vector2(0, -6));
            var grid = list.GetComponent<GridLayoutGroup>();
            grid.cellSize = new Vector2(246, 38);
            grid.spacing = new Vector2(8, 6);
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = 2;

            var actions = new GameObject("Actions", typeof(RectTransform), typeof(HorizontalLayoutGroup)).GetComponent<RectTransform>();
            actions.SetParent(panel.Content, false);
            WorldUi.Stretch(actions, new Vector2(0, 0), new Vector2(1, 0.16f), Vector2.zero, Vector2.zero);
            var row = actions.GetComponent<HorizontalLayoutGroup>();
            row.spacing = 8;
            row.childForceExpandWidth = true;
            row.childForceExpandHeight = true;
            row.childControlWidth = true;
            row.childControlHeight = true;

            return new CompassUi(panel, list, actions, status, CreateReticle(viewer, panel.Theme));
        }

        /// <summary>Shows a screen: its title, body, list and actions.</summary>
        public void Show(Screen screen)
        {
            _panel.Title.text = screen.Title;
            _panel.Body.text = screen.Body ?? string.Empty;
            Fill(_list, screen.List, 18);
            Fill(_actions, screen.Actions, 22);
        }

        public void SetStatus(string text) => _status.text = text;

        /// <summary>Changes the body text alone, leaving the buttons as they are.</summary>
        public void SetBody(string text) => _panel.Body.text = text ?? string.Empty;

        /// <summary>The ring in the middle of the view that the user lines a target up in.</summary>
        public bool ReticleVisible
        {
            set => _reticle.SetActive(value);
        }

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
