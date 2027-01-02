using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Companion.Capture;
using Companion.Core.Settings;
using Companion.Core.UI;
using Companion.Core.XR;
using Companion.Perception;
using Companion.Perception.Facts;
using Companion.Perception.Tagging;
using Companion.Perception.Vocabulary;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace Companion.Apps.Scan
{
    /// The tag sheet: a tag's fields as rows a person taps, made for a hand panel and a phone held up to the room.
    /// <list type="bullet">
    /// <item>Tag: the sheet. Type, Name, Colour and Size always show; Memory's other fields and a person's own fields show
    /// once they have a value; "+ Add field" adds one. A value the vision model or a measurement gave says so beside its
    /// name ("Colour · AI"), until a person sets it. A yes/no field flips with a tap; a field that can go has a × beside
    /// it (tap twice). Done, Confirm and Delete along the bottom, and More when the rows need more than one page.</item>
    /// <item>TagType: what the object is. It opens on the types of the tag's own group, its type lit: the group follows
    /// from the type (a chair's is Furniture, TagVocabulary.GroupOf) and is only where the page finds a type, never a
    /// field of the tag. Back shows all the groups (Architecture, Furniture, Decor, Devices, Appliances, Stuff), with the
    /// tag's own type and the vision model's to keep with one tap; a type in no group opens there. Other names any
    /// type.</item>
    /// <item>TagField: one field's editor, by its kind: chips for words and choices, − and + for numbers and days, the
    /// keyboard only for names and new text. Choosing a chip sets it at once; steps are set with Done.</item>
    /// <item>TagAdd: the fields to add: the person's own (remembered on this device, the ones used on this type first),
    /// then Memory's, then "Own field", which names a new one; TagNewType asks what a new one holds.</item>
    /// </list>
    /// The Type is the tag's label (the tag book's Rename); the Name is Memory's name fact, a field of its own. On a phone
    /// the pages are a sheet along the screen's lower edge, so the camera view above still shows the object.
    public sealed partial class ScanApp
    {
        /// Where the device keeps what a person put on tags (TagFieldMemory), in the settings store (PlayerPrefs on a device).
        internal const string FieldMemoryKey = "Companion.Scan.TagFields";

        /// The phone's tag pages, in dp: a sheet at most this high along the screen's lower edge. A screen too short for it gets
        /// the whole page. Six of the sheet's rows fit above the buttons: a chair's own five and a field a person adds (500 dp
        /// until the rows went from 44 to 48 dp, which left room for five).
        internal const float PhoneSheetHeight = 524f;

        /// The most words a colour or material list keeps, the main one first (as the vision model gives them).
        private const int MaxWords = 4;

        private static readonly string[] ColourWords =
        {
            "black", "white", "grey", "brown", "beige", "red", "orange", "yellow", "green", "blue", "purple", "pink",
        };

        private static readonly Color[] ColourSwatches =
        {
            new Color(0.08f, 0.08f, 0.08f), new Color(0.97f, 0.97f, 0.97f), new Color(0.55f, 0.55f, 0.57f), new Color(0.45f, 0.29f, 0.16f),
            new Color(0.87f, 0.79f, 0.64f), new Color(0.84f, 0.16f, 0.16f), new Color(0.95f, 0.55f, 0.12f), new Color(0.96f, 0.84f, 0.18f),
            new Color(0.22f, 0.63f, 0.28f), new Color(0.17f, 0.42f, 0.85f), new Color(0.55f, 0.27f, 0.70f), new Color(0.95f, 0.56f, 0.70f),
        };

        private static readonly string[] MaterialWords =
        {
            "wood", "metal", "plastic", "glass", "fabric", "leather", "stone", "ceramic", "paper", "rubber", "wool", "cotton",
        };

        private static readonly string[] CurrencyCodes = { "USD", "EUR", "GBP", "JPY", "CAD", "AUD", "CHF", "CNY", "INR" };

        private enum EditorKind { Text, Number, Integer, Date, Choice, Words, Size, Toggle }

        /// One field the sheet shows and edits: one of Memory's (a fact, the size, the description) or a person's own.
        private sealed class FieldInfo
        {
            public FieldInfo(string key, string label, EditorKind kind, string unit = null, double scale = 1, double small = 1, double big = 10,
                             IReadOnlyList<string> options = null)
            {
                Key = key;
                Label = label;
                Kind = kind;
                Unit = unit;
                Scale = scale;
                Small = small;
                Big = big;
                Options = options;
            }

            /// A fact's name, "size", "description", or a person's own field's name.
            public readonly string Key;
            public readonly string Label;
            public readonly EditorKind Kind;
            /// Shown after a number; null for none (money shows the currency).
            public readonly string Unit;
            /// The fact's units in one shown unit: 1000 g in a kilogram, 10 mm in a centimetre.
            public readonly double Scale;
            /// The steps of − and +, in shown units.
            public readonly double Small;
            public readonly double Big;
            public readonly IReadOnlyList<string> Options;
        }

        /// Memory's fields, in the sheet's order. Name, Colour and Size always show; the rest once they have a value.
        private static readonly FieldInfo[] MemoryFields =
        {
            new FieldInfo("name", "Name", EditorKind.Text),
            new FieldInfo("colors", "Colour", EditorKind.Words, options: ColourWords),
            new FieldInfo("size", "Size", EditorKind.Size),
            new FieldInfo("brand", "Brand", EditorKind.Text),
            new FieldInfo("model", "Model", EditorKind.Text),
            new FieldInfo("materials", "Material", EditorKind.Words, options: MaterialWords),
            new FieldInfo("condition", "Condition", EditorKind.Choice, options: ObjectFacts.Conditions),
            new FieldInfo("massG", "Weight", EditorKind.Number, "kg", 1000, 0.1, 1),
            new FieldInfo("volumeMl", "Capacity", EditorKind.Number, "L", 1000, 0.1, 1),
            new FieldInfo("estimatedValue", "Value", EditorKind.Number, null, 1, 10, 100),
            new FieldInfo("purchasePrice", "Price paid", EditorKind.Number, null, 1, 10, 100),
            new FieldInfo("currency", "Currency", EditorKind.Choice, options: CurrencyCodes),
            new FieldInfo("quantity", "Quantity", EditorKind.Integer, null, 1, 1, 10),
            new FieldInfo("acquiredAt", "Acquired", EditorKind.Date),
            new FieldInfo("acquisitionMethod", "How acquired", EditorKind.Choice, options: ObjectFacts.AcquisitionMethods),
            new FieldInfo("acquiredFrom", "Acquired from", EditorKind.Text),
            new FieldInfo("manufacturedAt", "Made", EditorKind.Date),
            new FieldInfo("expiresAt", "Expires", EditorKind.Date),
            new FieldInfo("category", "Category", EditorKind.Text),
            new FieldInfo("subcategory", "Subcategory", EditorKind.Text),
            new FieldInfo("description", "Notes", EditorKind.Text),
        };

        /// The fields the sheet always shows, set or not.
        private static readonly string[] CoreFields = { "name", "colors", "size" };

        /// The fields the add page offers first (the rest follow in MemoryFields' order).
        private static readonly string[] AddFirst = { "description", "category" };

        /// The size's three sides, in centimetres.
        private static readonly FieldInfo[] SizeParts =
        {
            new FieldInfo("lengthMm", "Length", EditorKind.Number, "cm", 10, 1, 10),
            new FieldInfo("widthMm", "Width", EditorKind.Number, "cm", 10, 1, 10),
            new FieldInfo("heightMm", "Height", EditorKind.Number, "cm", 10, 1, 10),
        };

        /// What a field's editor holds until it is set.
        private sealed class FieldEdit
        {
            public FieldInfo Info;
            /// A person's own field's name; null for Memory's.
            public string Own;
            public FieldType OwnType;
            /// An own field the tag does not have yet.
            public bool Fresh;
            /// The steps' value, in shown units.
            public double Value;
            public bool HasValue;
            /// The date page's day, yyyy-MM-dd, and whether the field had one.
            public string Day;
            public bool HadDay;
            /// The word page's choice, the main one first.
            public List<string> Words;
            /// One side of the size, opened from the size page: Back and Done go back there.
            public bool FromSize;
        }

        /// One row of the sheet: what it says, what a tap does, and (for a field that can go) what its × does.
        private sealed class SheetRow
        {
            public string Name;
            public string Key;
            public string Value;
            public bool Empty;
            public Action Tap;
            public Action Remove;
            public Button Button;
            public Text KeyText;
            public Text ValueText;
            public Button RemoveButton;
        }

        private FieldEdit _edit;
        private string _confirmRemove;
        private string _newFieldName;
        private int _sheetPage;
        private int _chipPage;
        /// The group the type page shows the types of; null for the groups.
        private TagGroup? _typeGroup;
        /// Set as the type page opens on the tag's own group: its build turns to the page that holds the tag's type.
        private bool _findOwnType;
        private int _rowsThatFit = 3;
        private string _sheetSignature;
        private TagFieldMemory _fieldMemory;
        private readonly Dictionary<Mode, int> _pageRows = new Dictionary<Mode, int>();
        private readonly Dictionary<Mode, List<Button>> _built = new Dictionary<Mode, List<Button>>();
        private readonly HashSet<Button> _deadEnds = new HashSet<Button>();
        private readonly List<SheetRow> _sheetRows = new List<SheetRow>();

        private static bool IsTagPage(Mode mode) =>
            mode == Mode.Tag || mode == Mode.TagType || mode == Mode.TagField || mode == Mode.TagAdd || mode == Mode.TagNewType;

        /// What this device remembers of a person's fields (TagFieldMemory), read from the settings store once.
        internal TagFieldMemory FieldMemory => _fieldMemory ?? (_fieldMemory = TagFieldMemory.Parse(ConfigOverrides.Store.GetString(FieldMemoryKey)));

        private void SaveFieldMemory()
        {
            ConfigOverrides.Store.SetString(FieldMemoryKey, FieldMemory.ToText());
            ConfigOverrides.Store.Save();
        }

        private TaggedObject TagItem => _pinner != null && _pinner.Book.TryGet(_tagKey ?? "", out TaggedObject item) ? item : null;

        private static string TagTitle(TaggedObject item) =>
            string.IsNullOrEmpty(item.Facts.Facts.Name) ? item.Label : item.Facts.Facts.Name;

        /// A new tag, or the same one anew: the sheet's first page, no editor, nothing half-removed.
        private void ResetTagPages()
        {
            _sheetPage = 0;
            _chipPage = 0;
            _typeGroup = null;
            _findOwnType = false;
            _edit = null;
            _confirmRemove = null;
            _confirmDelete = false;
            _sheetSignature = null;
        }

        // ── Building the pages ───────────────────────────────────────────────────────────────────────────────────────

        /// The sheet's bottom row, Done, Confirm and Delete, built once and always in the same places; on a headset Move is
        /// beside Done, with the Moving page it opens (G21). The sheet's rows and the other tag pages are built when they open
        /// (BuildTagPage).
        private void AddTagPage(UiTheme theme)
        {
            int columns = RayMoves ? 4 : 3, column = 0;
            Add(Mode.Tag, "Done", "Done", UiIcon.Back, ButtonTone.Normal, theme, 0, column++, columns, OnTagDone);
            if (RayMoves) Add(Mode.Tag, "Move", "Move", UiIcon.Detect, ButtonTone.Normal, theme, 0, column++, columns, OnTagMove);
            Add(Mode.Tag, "Confirm", "Confirm", UiIcon.Confirm, ButtonTone.Normal, theme, 0, column++, columns, OnTagConfirm);
            _deleteTag = Add(Mode.Tag, "Delete", "Delete", UiIcon.Delete, ButtonTone.Caution, theme, 0, column, columns, OnDeleteTag);
            if (RayMoves) Add(Mode.Moving, "Back", "Back", UiIcon.Back, ButtonTone.Normal, theme, 0, 0, 3, OnMovingBack);
            foreach (Mode page in new[] { Mode.TagType, Mode.TagField, Mode.TagAdd, Mode.TagNewType })
            {
                if (!_buttons.ContainsKey(page)) _buttons[page] = new List<Button>();
            }
        }

        /// The rows of fields or choices that fit above a tag page's bottom row: measured at the sheet's full height as the
        /// page is built (BuildTagPage), before the sheet is fitted to what it shows, so a refresh pages the rows the same way.
        private int RowsThatFit() => _rowsThatFit;

        /// Reserve room for feedback and attribution before adding fields. On the taller wrist panels
        /// wrapped edit and movement instructions also need space at the full body size.
        private int MeasureRowsThatFit()
        {
            float content = _panel.Content.rect.height;
            float text = _panel.Style.BodySize * (_tallWrist ? 7.2f : 3.6f);
            float room = content - _layout.Primary - _layout.Gap - text;
            return Mathf.Clamp(Mathf.FloorToInt((room + 0.5f) / (_layout.Small + _layout.Gap)), 2, 7);
        }

        /// The rows a tag page's grid has above its bottom row now (RowHeights).
        private int PageRows(Mode mode) => _pageRows.TryGetValue(mode, out int rows) ? rows : 3;

        /// Builds a tag page for what it shows now: called as it opens, before its buttons are shown.
        private void BuildTagPage(Mode mode)
        {
            if (_panel.OnScreen) _panel.SetCardHeight(PhoneSheetHeight);
            _rowsThatFit = MeasureRowsThatFit();
            switch (mode)
            {
                case Mode.Tag:
                    BuildSheet();
                    break;
                case Mode.TagType:
                    BuildTypePage();
                    break;
                case Mode.TagAdd:
                    BuildAddPage();
                    break;
                case Mode.TagNewType:
                    BuildNewTypePage();
                    break;
                case Mode.TagField:
                    BuildFieldPage();
                    break;
            }
            FitSheet(mode);
        }

        /// On a screen: the sheet only as high as its page needs (its rows, the bottom row and a few lines of text), at most
        /// PhoneSheetHeight, so a page with one row of buttons leaves more of the camera view above it. A number's or a
        /// day's page and the sheet itself keep a line more, for the large value and the tag's origin.
        private void FitSheet(Mode mode)
        {
            if (!_panel.OnScreen) return;
            float chrome = _panel.Card.rect.height - _panel.Content.rect.height;
            float lines = mode == Mode.Tag || mode == Mode.TagField ? 4.6f : 3.6f;
            float needed = chrome + ButtonsTop(mode) + _panel.Style.BodySize * lines;
            _panel.SetCardHeight(Mathf.Min(PhoneSheetHeight, Mathf.Ceil(needed)));
        }

        private List<Button> BuiltFor(Mode mode)
        {
            if (!_built.TryGetValue(mode, out List<Button> list)) _built[mode] = list = new List<Button>();
            return list;
        }

        /// Takes away the buttons a tag page was built with (they go at the end of the frame; hidden now).
        private void ClearBuilt(Mode mode)
        {
            List<Button> list = BuiltFor(mode);
            if (_buttons.TryGetValue(mode, out List<Button> registered)) registered.RemoveAll(list.Contains);
            foreach (Button button in list)
            {
                if (button == null) continue;
                _deadEnds.Remove(button);
                button.gameObject.SetActive(false);
                if (Application.isPlaying) Destroy(button.gameObject);
                else DestroyImmediate(button.gameObject);
            }
            list.Clear();
        }

        /// A button of a tag page's grid, built for what the page shows now.
        private Button Chip(Mode mode, string name, string text, UiIcon icon, ButtonTone tone, int row, int column, int columns,
                            UnityEngine.Events.UnityAction onClick, int span = 1)
        {
            Button button = Add(mode, name, text, icon, tone, _panel.Theme, row, column, columns, onClick, span);
            BuiltFor(mode).Add(button);
            return button;
        }

        /// Page buttons (‹ and ›) that cannot go further stay greyed out, whatever else the refresh enables.
        private void DeadEnd(Button button, bool dead)
        {
            button.interactable = !dead;
            if (dead) _deadEnds.Add(button);
            else _deadEnds.Remove(button);
        }

        private void StretchBody(Mode mode)
        {
            WorldUi.Stretch(_panel.Body.rectTransform, Vector2.zero, Vector2.one, new Vector2(0, ButtonsTop(mode)), Vector2.zero);
        }

        // ── The sheet ────────────────────────────────────────────────────────────────────────────────────────────────

        private List<SheetRow> SheetRowsFor(TaggedObject item)
        {
            var rows = new List<SheetRow>
            {
                new SheetRow
                {
                    Name = "Row type",
                    Key = "Type" + TypeNote(item),
                    Value = item.Label,
                    Tap = () => OpenTagPage(Mode.TagType),
                },
            };
            if (_askNow != null && Recording && MayAskAboutWalk(AskServer) && ScanAsk.CanFocus(item))
                rows.Insert(0, new SheetRow
                {
                    Name = "AskTag", Key = "Ask AI", Value = "About this tag ›",
                    Tap = () => AskAboutTag(item),
                });
            foreach (FieldInfo field in MemoryFields)
            {
                bool core = Array.IndexOf(CoreFields, field.Key) >= 0;
                string value = ShowValue(item, field);
                if (!core && value.Length == 0) continue;
                FieldInfo f = field;
                rows.Add(new SheetRow
                {
                    Name = "Row " + field.Key,
                    Key = field.Label + (value.Length > 0 ? SourceNote(item, field) : ""),
                    Value = value.Length > 0 ? value : "Add",
                    Empty = value.Length == 0,
                    Tap = () => OpenField(f),
                    Remove = core ? null : (Action)(() => ClearField(f)),
                });
            }
            foreach (TagField own in item.Fields)
            {
                TagField field = own;
                rows.Add(new SheetRow
                {
                    Name = "Field " + field.Key,
                    Key = field.Key,
                    Value = TagFields.Show(field.Type, field.Value),
                    Tap = field.Type == FieldType.Boolean ? (Action)(() => FlipField(field)) : () => OpenOwnField(field.Key, field.Type),
                    Remove = () => RemoveOwnField(field.Key),
                });
            }
            rows.Add(new SheetRow { Name = "Add field", Key = "+ Add field", Value = string.Empty, Tap = () => OpenTagPage(Mode.TagAdd) });
            return rows;
        }

        /// The rows on the sheet's page now, how many grid rows the page has, and how many pages there are. Rows that need
        /// more than one page end each page with "More fields", in the lowest row (the same place on every page), which
        /// turns to the next; every page keeps the first one's grid, so the rows stay where they were.
        private List<SheetRow> SheetPage(List<SheetRow> rows, out int gridRows, out int pages)
        {
            int fit = Mathf.Max(2, RowsThatFit());
            if (rows.Count <= fit)
            {
                pages = 1;
                _sheetPage = 0;
                gridRows = rows.Count;
                return rows;
            }
            int perPage = fit - 1;
            pages = (rows.Count + perPage - 1) / perPage;
            _sheetPage = Mathf.Clamp(_sheetPage, 0, pages - 1);
            gridRows = fit;
            List<SheetRow> shown = rows.Skip(_sheetPage * perPage).Take(perPage).ToList();
            shown.Add(new SheetRow { Name = "More", Key = "More fields", Value = (_sheetPage + 1) + " of " + pages + " ›", Tap = OnSheetMore });
            return shown;
        }

        private static string SheetSignature(List<SheetRow> shown, int gridRows, int pages, int page)
        {
            return string.Join("\n", shown.Select(r => r.Name + (r.Remove != null ? "×" : ""))) + "|" + gridRows + "|" + pages + "|" + page;
        }

        private void BuildSheet()
        {
            TaggedObject item = TagItem;
            List<SheetRow> rows = item != null ? SheetRowsFor(item) : new List<SheetRow>();
            List<SheetRow> shown = SheetPage(rows, out int gridRows, out int pages);
            ClearBuilt(Mode.Tag);
            _sheetRows.Clear();
            _pageRows[Mode.Tag] = gridRows;
            for (int i = 0; i < shown.Count; i++) AddSheetRow(shown[i], shown[i].Name == "More" ? 1 : gridRows - i);
            _sheetSignature = SheetSignature(shown, gridRows, pages, _sheetPage);
        }

        /// The sheet as the tag is now: its rows' words in place, or the rows built again when they changed.
        private void UpdateSheet(TaggedObject item)
        {
            List<SheetRow> shown = SheetPage(SheetRowsFor(item), out int gridRows, out int pages);
            if (SheetSignature(shown, gridRows, pages, _sheetPage) != _sheetSignature || shown.Count != _sheetRows.Count)
            {
                BuildSheet();
                FitSheet(Mode.Tag);
                StretchBody(Mode.Tag);
                return;
            }
            for (int i = 0; i < shown.Count; i++)
            {
                SheetRow row = _sheetRows[i];
                row.Key = shown[i].Key;
                row.Value = shown[i].Value;
                row.Empty = shown[i].Empty;
                row.Tap = shown[i].Tap;
                row.Remove = shown[i].Remove;
                PaintRow(row);
            }
        }

        /// One row: the field's name on the left, its value on the right, the whole row one target; a field that can go
        /// has a square × at the row's end, outside it.
        private void AddSheetRow(SheetRow row, int gridRow)
        {
            UiTheme theme = _panel.Theme;
            float[] heights = RowHeights(Mode.Tag);
            float height = heights[Mathf.Clamp(gridRow, 0, heights.Length - 1)];
            float bottom = RowBottom(heights, gridRow);
            float side = 0f;
            if (row.Remove != null)
            {
                Button remove = Chip(Mode.Tag, "Remove " + row.Name, string.Empty, UiIcon.Close, ButtonTone.Normal, gridRow, 0, 1, () => OnSheetRemove(row));
                WorldUi.Stretch((RectTransform)remove.transform, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-height, bottom), new Vector2(0f, bottom + height));
                remove.GetComponent<IconButton>().Layout();
                row.RemoveButton = remove;
                side = height + _layout.Gap;
            }
            Button button = Chip(Mode.Tag, row.Name, string.Empty, UiIcon.None, ButtonTone.Normal, gridRow, 0, 1, () => OnSheetRow(row));
            WorldUi.Stretch((RectTransform)button.transform, Vector2.zero, new Vector2(1f, 0f), new Vector2(0f, bottom), new Vector2(-side, bottom + height));
            button.GetComponent<IconButton>().Layout();
            float pad = Mathf.Max(2f, _layout.Font * 0.8f);
            Color ink = theme.InkFor(ButtonTone.Normal);
            row.KeyText = WorldUi.AddText(button.transform, "Key", row.Key, _layout.Font, ink, TextAnchor.MiddleLeft);
            WorldUi.Stretch(row.KeyText.rectTransform, Vector2.zero, new Vector2(0.42f, 1f), new Vector2(pad, 0f), Vector2.zero);
            row.ValueText = WorldUi.AddText(button.transform, "Value", row.Value, _layout.Font, ink, TextAnchor.MiddleRight, FontStyle.Bold);
            WorldUi.Stretch(row.ValueText.rectTransform, new Vector2(0.42f, 0f), Vector2.one, new Vector2(pad * 0.5f, 0f), new Vector2(-pad, 0f));
            row.Button = button;
            PaintRow(row);
            _sheetRows.Add(row);
        }

        private void PaintRow(SheetRow row)
        {
            Color ink = _panel.Theme.InkFor(ButtonTone.Normal);
            // "+ Add field" and "More fields" are actions, not fields: their words are bold and full strength.
            bool action = row.Name == "Add field" || row.Name == "More";
            if (row.KeyText != null)
            {
                row.KeyText.text = row.Key;
                row.KeyText.color = new Color(ink.r, ink.g, ink.b, action ? 1f : 0.72f);
                row.KeyText.fontStyle = action ? FontStyle.Bold : FontStyle.Normal;
            }
            if (row.ValueText != null)
            {
                row.ValueText.text = row.Value;
                row.ValueText.color = new Color(ink.r, ink.g, ink.b, row.Empty ? 0.5f : 1f);
                row.ValueText.fontStyle = row.Empty ? FontStyle.Italic : FontStyle.Bold;
            }
            if (row.RemoveButton != null)
            {
                row.RemoveButton.GetComponent<IconButton>().SetIcon(_confirmRemove == row.Name ? UiIcon.Delete : UiIcon.Close);
            }
        }

        private void OnSheetRow(SheetRow row)
        {
            _confirmRemove = null;
            _confirmDelete = false;
            // What the sheet last said (a removal asked about, a tag placed) does not follow onto the page the row opens.
            _notice = "";
            row.Tap?.Invoke();
        }

        /// The × beside a field: the first tap asks (it turns into a bin), the second takes the field away.
        private void OnSheetRemove(SheetRow row)
        {
            _confirmDelete = false;
            if (_confirmRemove != row.Name)
            {
                _confirmRemove = row.Name;
                _notice = "tap the bin again to remove " + row.Key.Split('·')[0].Trim();
                foreach (SheetRow other in _sheetRows) PaintRow(other);
                Refresh();
                return;
            }
            _confirmRemove = null;
            row.Remove?.Invoke();
            Refresh();
        }

        /// "More fields": the sheet's next page, and after the last the first again.
        private void OnSheetMore()
        {
            int pages = 1;
            TaggedObject item = TagItem;
            if (item != null) SheetPage(SheetRowsFor(item), out _, out pages);
            _sheetPage = (_sheetPage + 1) % Mathf.Max(1, pages);
            Show(Mode.Tag);
        }

        private void OnTagConfirm()
        {
            _notice = _pinner.Confirm(_tagKey) ? "confirmed: later detections keep this label" : NotChanged(_tagKey);
            Show(Mode.Main);
            SendTagChanges();
        }

        private void OpenTagPage(Mode mode)
        {
            _chipPage = 0;
            // The type page opens on the tag's own group, found from its type alone (a chair's is Furniture); a type in
            // no group opens on the groups.
            _typeGroup = mode == Mode.TagType ? OwnGroup(TagItem) : null;
            _findOwnType = _typeGroup.HasValue;
            _confirmRemove = null;
            Show(mode);
        }

        // ── What a row says ──────────────────────────────────────────────────────────────────────────────────────────

        /// "· AI" while the vision model's label stands, "· Space Setup" for the scene model's; nothing once a person chose it.
        private static string TypeNote(TaggedObject item)
        {
            switch (item.LabelSource)
            {
                case LabelSource.Vision:
                    return " · AI";
                case LabelSource.Scene:
                    return " · Space Setup";
                default:
                    return "";
            }
        }

        /// Whose value a field shows: "· AI" for the vision model's, "· measured" for a measurement's, nothing for a person's.
        private static string SourceNote(TaggedObject item, FieldInfo field)
        {
            if (field.Key == "description") return item.DescriptionByUser ? "" : " · AI";
            string key = field.Key == "size" ? FirstSide(item) : field.Key;
            if (key == null) return "";
            switch (item.Facts.SourceOf(key))
            {
                case FactSource.Vision:
                    return " · AI";
                case FactSource.Measured:
                    return " · measured";
                default:
                    return "";
            }
        }

        private static string FirstSide(TaggedObject item)
        {
            foreach (FieldInfo side in SizeParts)
            {
                if (item.Facts.Facts.Has(side.Key)) return side.Key;
            }
            return null;
        }

        /// A field's value as the sheet shows it; empty when it has none.
        private static string ShowValue(TaggedObject item, FieldInfo field)
        {
            ObjectFacts facts = item.Facts.Facts;
            switch (field.Key)
            {
                case "size":
                    return FactsText.Dimensions(facts);
                case "description":
                    return item.Description ?? "";
                case "massG":
                    return facts.MassG.HasValue ? FactsText.Mass(facts.MassG.Value) : "";
            }
            switch (field.Kind)
            {
                case EditorKind.Words:
                    IReadOnlyList<string> words = facts.WordsOf(field.Key);
                    return words != null ? string.Join(", ", words) : "";
                case EditorKind.Number:
                case EditorKind.Integer:
                    double? number = facts.NumberOf(field.Key);
                    return number.HasValue ? ShowNumber(field, number.Value / field.Scale, facts.Currency) : "";
                case EditorKind.Date:
                    return TagFields.ShowDate(facts.TextOf(field.Key));
                case EditorKind.Choice:
                    return ChoiceText(facts.TextOf(field.Key));
                default:
                    return facts.TextOf(field.Key) ?? "";
            }
        }

        /// A number in shown units with its unit: "45 cm", "1.5 L", "120 EUR", "3".
        private static string ShowNumber(FieldInfo field, double shown, string currency)
        {
            string text = shown.ToString(field.Kind == EditorKind.Integer ? "0" : "0.##", CultureInfo.InvariantCulture);
            bool money = field.Key == "estimatedValue" || field.Key == "purchasePrice";
            string unit = field.Unit ?? (money ? currency : null);
            return string.IsNullOrEmpty(unit) ? text : text + " " + unit;
        }

        /// Memory's choice words as a person reads them: "like_new" is "like new".
        private static string ChoiceText(string value) => value == null ? "" : value.Replace('_', ' ');

        // ── Opening a field ──────────────────────────────────────────────────────────────────────────────────────────

        private bool CanEditTag(TaggedObject item)
        {
            if (item != null && _pinner.Book.CanEdit(item)) return true;
            _notice = NotChanged(_tagKey);
            Refresh();
            return false;
        }

        /// Opens one of Memory's fields: a name or a note goes straight to the keyboard, as does a text never given
        /// before; the rest open their editor.
        private void OpenField(FieldInfo field, bool fromSize = false)
        {
            TaggedObject item = TagItem;
            if (!CanEditTag(item)) return;
            if (field.Kind == EditorKind.Text)
            {
                bool direct = field.Key == "name" || field.Key == "description" ||
                              (FieldMemory.TextsFor(field.Key, 1).Count == 0 && string.IsNullOrEmpty(item.Facts.Facts.TextOf(field.Key)));
                if (direct)
                {
                    TypeText(field, null);
                    return;
                }
            }
            _edit = NewEdit(item, field, null, FieldType.Text, fromSize);
            _chipPage = 0;
            Show(Mode.TagField);
        }

        /// Opens a person's own field (a new one by the name and type given): a yes/no one is set to yes on the sheet, a
        /// text never given goes to the keyboard, the rest open their editor.
        private void OpenOwnField(string name, FieldType type)
        {
            TaggedObject item = TagItem;
            if (!CanEditTag(item)) return;
            int index = TagFields.IndexOf(item.Fields, name);
            if (index >= 0) type = item.Fields[index].Type;
            if (type == FieldType.Boolean)
            {
                if (index >= 0) FlipField(item.Fields[index]);
                else SetOwn(name, FieldType.Boolean, true);
                Show(Mode.Tag);
                return;
            }
            FieldInfo info = OwnInfo(name, type);
            if (type == FieldType.Text && index < 0 && FieldMemory.TextsFor(name, 1).Count == 0)
            {
                TypeText(info, name);
                return;
            }
            _edit = NewEdit(item, info, name, type, false);
            _chipPage = 0;
            Show(Mode.TagField);
        }

        private static FieldInfo OwnInfo(string name, FieldType type)
        {
            switch (type)
            {
                case FieldType.Number:
                    return new FieldInfo(name, name, EditorKind.Number, null, 1, 1, 10);
                case FieldType.Integer:
                    return new FieldInfo(name, name, EditorKind.Integer, null, 1, 1, 10);
                case FieldType.Date:
                    return new FieldInfo(name, name, EditorKind.Date);
                case FieldType.Boolean:
                    return new FieldInfo(name, name, EditorKind.Toggle);
                default:
                    return new FieldInfo(name, name, EditorKind.Text);
            }
        }

        /// An editor's start: the field's value now, or (a date with none) today.
        private FieldEdit NewEdit(TaggedObject item, FieldInfo field, string own, FieldType ownType, bool fromSize)
        {
            var edit = new FieldEdit { Info = field, Own = own, OwnType = ownType, FromSize = fromSize, Words = new List<string>() };
            if (own != null)
            {
                int index = TagFields.IndexOf(item.Fields, own);
                object value = index >= 0 ? item.Fields[index].Value : null;
                edit.Fresh = index < 0;
                if (value is double d)
                {
                    edit.Value = d;
                    edit.HasValue = true;
                }
                else if (value is long l)
                {
                    edit.Value = l;
                    edit.HasValue = true;
                }
                else if (value is string s && ownType == FieldType.Date)
                {
                    edit.Day = s;
                }
            }
            else
            {
                ObjectFacts facts = item.Facts.Facts;
                double? number = facts.NumberOf(field.Key);
                if (number.HasValue)
                {
                    edit.Value = number.Value / field.Scale;
                    edit.HasValue = true;
                }
                if (field.Kind == EditorKind.Date) edit.Day = facts.TextOf(field.Key);
                if (field.Kind == EditorKind.Words) edit.Words.AddRange(facts.WordsOf(field.Key) ?? new string[0]);
            }
            edit.HadDay = ObjectFacts.IsDateText(edit.Day);
            if (field.Kind == EditorKind.Date && !edit.HadDay) edit.Day = ObjectFacts.DateText(DateTime.Today);
            return edit;
        }

        /// Back from an editor: to the size page for one of its sides, else to the sheet.
        private void LeaveEdit()
        {
            bool toSize = _edit != null && _edit.FromSize;
            _edit = null;
            if (toSize)
            {
                TaggedObject item = TagItem;
                if (item != null)
                {
                    _edit = NewEdit(item, MemoryFields.First(f => f.Key == "size"), null, FieldType.Text, false);
                    Show(Mode.TagField);
                    return;
                }
            }
            Show(Mode.Tag);
        }

        // ── Setting a value ──────────────────────────────────────────────────────────────────────────────────────────

        /// "Brand: IKEA", "Brand cleared", and after Stop the hint that Done sends it.
        private string Said(string label, string value) =>
            (string.IsNullOrEmpty(value) ? label + " cleared" : label + ": " + value) + SendHint();

        /// Why nothing changed: the tag cannot be changed now, or it already says that.
        private string NoChange() => TagItem != null && _pinner.Book.CanEdit(TagItem) ? "no change" : NotChanged(_tagKey);

        private bool SetFact(FieldInfo field, ObjectFacts values, params string[] keys)
        {
            bool done = _pinner.SetFacts(_tagKey, values, keys);
            TaggedObject item = TagItem;
            _notice = done && item != null ? Said(field.Label, ShowValue(item, field)) : NoChange();
            return done;
        }

        private void SetText(FieldInfo field, string text)
        {
            string value = text?.Trim() ?? "";
            if (field.Key == "description")
            {
                _notice = _pinner.SetDescription(_tagKey, value) ? Said(field.Label, value) : NoChange();
                return;
            }
            var values = new ObjectFacts();
            values.SetTextOf(field.Key, field.Key == "currency" ? value.ToUpperInvariant() : value);
            if (SetFact(field, values, field.Key) && value.Length > 0 && field.Key != "name")
            {
                FieldMemory.UseText(field.Key, value);
                SaveFieldMemory();
            }
        }

        private bool SetOwn(string name, FieldType type, object value)
        {
            bool done = _pinner.SetField(_tagKey, name, type, value);
            if (done)
            {
                FieldMemory.UseField(TagItem?.Label, name, type);
                if (type == FieldType.Text && value is string text) FieldMemory.UseText(name, text);
                SaveFieldMemory();
            }
            _notice = done ? Said(name, TagFields.Show(type, TagFields.Normalize(type, value))) : NoChange();
            return done;
        }

        private void FlipField(TagField field)
        {
            SetOwn(field.Key, FieldType.Boolean, !(field.Value is bool on && on));
            Refresh();
        }

        private void RemoveOwnField(string name)
        {
            _notice = _pinner.RemoveField(_tagKey, name) ? "removed " + name + SendHint() : NoChange();
        }

        /// The × of one of Memory's fields: it is cleared, and stays empty when the vision model sees the object again.
        private void ClearField(FieldInfo field)
        {
            if (field.Key == "description")
            {
                _notice = _pinner.SetDescription(_tagKey, "") ? Said(field.Label, "") : NoChange();
                return;
            }
            string[] keys = field.Key == "size" ? SizeParts.Select(s => s.Key).ToArray() : new[] { field.Key };
            _notice = _pinner.SetFacts(_tagKey, null, keys) ? Said(field.Label, "") : NoChange();
        }

        /// The keyboard for a text: an emptied name or note clears it; an own field's text is set as typed.
        private void TypeText(FieldInfo field, string own)
        {
            TaggedObject item = TagItem;
            if (item == null) return;
            string current;
            if (own != null)
            {
                int index = TagFields.IndexOf(item.Fields, own);
                current = index >= 0 ? item.Fields[index].Value as string : null;
            }
            else
            {
                current = field.Key == "description" ? item.Description : item.Facts.Facts.TextOf(field.Key);
            }
            bool clears = own == null && (field.Key == "name" || field.Key == "description");
            string prompt = field.Key == "name" ? "A name, such as Grandma's chair" : field.Label;
            OpenKeyboard(current ?? "", TouchScreenKeyboardType.Default, prompt, text =>
            {
                if (own != null) SetOwn(own, FieldType.Text, text);
                else SetText(field, text);
                _edit = null;
                Show(Mode.Tag);
            }, clears);
        }

        // ── The type ─────────────────────────────────────────────────────────────────────────────────────────────────

        /// The groups the type page opens on, in order (TagGroups.All): Other is not among them, it is the Other button,
        /// which names any type.
        private static readonly TagGroup[] TypeGroups = TagGroups.All.Where(g => g != TagGroup.Other).ToArray();

        /// The group the type page opens on: the one the tag's type is in (Furniture for a chair, TagVocabulary.GroupOf),
        /// or null for a type in no group ("other", a name a person made up). The tag never keeps it and never sends it:
        /// its type alone says it, so a chair the vision model found is in Furniture as one a person tagged is.
        private static TagGroup? OwnGroup(TaggedObject item)
        {
            if (item == null) return null;
            TagGroup group = TagVocabulary.Default.GroupOf(item.Label);
            return group == TagGroup.Other ? (TagGroup?)null : group;
        }

        /// The groups page's quick picks: the tag's own type and the vision model's, when they name something.
        private static List<string> QuickTypes(TaggedObject item)
        {
            var list = new List<string>();
            if (item == null) return list;
            foreach (string label in new[] { item.Label, item.AiLabel })
            {
                if (string.IsNullOrEmpty(label) || TagVocabulary.Default.Normalize(label) == "other" || list.Contains(label)) continue;
                list.Add(label);
            }
            return list;
        }

        private static UiIcon GroupIcon(TagGroup group)
        {
            switch (group)
            {
                case TagGroup.Architecture: return UiIcon.Door;
                case TagGroup.Furniture: return UiIcon.Sofa;
                case TagGroup.Decor: return UiIcon.Lamp;
                case TagGroup.Devices: return UiIcon.Tv;
                case TagGroup.Appliances: return UiIcon.Fridge;
                case TagGroup.Stuff: return UiIcon.Box;
                default: return UiIcon.Tag;
            }
        }

        /// The type page: a group's types (the tag's own group as it opens, OpenTagPage), or the groups (with the tag's own
        /// type and the vision model's to keep with one tap). Back goes from a group to the groups, and from the groups to
        /// the sheet; Other names any type.
        private void BuildTypePage()
        {
            ClearBuilt(Mode.TagType);
            TaggedObject item = TagItem;
            if (_typeGroup.HasValue) BuildGroupTypes(item, _typeGroup.Value);
            else BuildTypeGroups(item);
            Chip(Mode.TagType, "Other", "Other", UiIcon.Keyboard, ButtonTone.Normal, 0, 3, 4, OnOtherType);
        }

        private void BuildTypeGroups(TaggedObject item)
        {
            const int columns = 3;
            int groupRows = (TypeGroups.Length + columns - 1) / columns;
            List<string> quick = QuickTypes(item);
            // A short sheet keeps the groups; the tag's type is in the page's text anyway.
            bool withQuick = quick.Count > 0 && Mathf.Clamp(RowsThatFit(), 2, 5) > groupRows;
            int rows = groupRows + (withQuick ? 1 : 0);
            _pageRows[Mode.TagType] = rows;
            if (withQuick)
            {
                for (int i = 0; i < quick.Count && i < columns; i++)
                {
                    string label = quick[i];
                    bool current = item != null && label == item.Label;
                    Chip(Mode.TagType, "Label " + label, label, TagIcons.For(label), current ? ButtonTone.Primary : ButtonTone.Normal,
                         rows, i, columns, () => OnTypeChosen(label));
                }
            }
            for (int i = 0; i < TypeGroups.Length; i++)
            {
                TagGroup group = TypeGroups[i];
                Chip(Mode.TagType, "Group " + TagGroups.Name(group), TagGroups.Name(group), GroupIcon(group), ButtonTone.Normal,
                     groupRows - i / columns, i % columns, columns, () => OpenTypeGroup(group));
            }
            Chip(Mode.TagType, "Back", "Back", UiIcon.Back, ButtonTone.Normal, 0, 0, 4, () => Show(Mode.Tag));
        }

        /// A group's types: four across where no word of them would be broken in two there (a tablet, a phone on its side,
        /// most groups on a headset's panel), else three, as on the other tag pages ("nightstand" on a phone held upright).
        /// A type of two words may take two lines. ‹ and › only for a group with more types than its page shows.
        private void BuildGroupTypes(TaggedObject item, TagGroup group)
        {
            IReadOnlyList<string> choices = TagGroups.Choices(group);
            // Back is a quarter of the bottom row, as wide as a type four across, and its icon is no smaller than a type's:
            // a word it keeps on one line stays on one line.
            IconButton back = Chip(Mode.TagType, "Back", "Back", UiIcon.Back, ButtonTone.Normal, 0, 0, 4, () => OpenTypeGroup(null))
                .GetComponent<IconButton>();
            int columns = choices.SelectMany(type => type.Split(' ')).All(back.FitsOnOneLine) ? 4 : 3;
            int rows = Mathf.Clamp(Mathf.Min(RowsThatFit(), (choices.Count + columns - 1) / columns), 1, 5);
            int perPage = rows * columns;
            int pages = Mathf.Max(1, (choices.Count + perPage - 1) / perPage);
            if (_findOwnType)
            {
                // Opened on the tag's own group: the page with its type, in a group with more types than one page shows.
                _findOwnType = false;
                int own = item == null ? -1 : choices.ToList().IndexOf(item.Label);
                if (own >= 0) _chipPage = own / perPage;
            }
            _chipPage = Mathf.Clamp(_chipPage, 0, pages - 1);
            _pageRows[Mode.TagType] = rows;
            List<string> shown = choices.Skip(_chipPage * perPage).Take(perPage).ToList();
            for (int i = 0; i < shown.Count; i++)
            {
                string label = shown[i];
                bool current = item != null && label == item.Label;
                Chip(Mode.TagType, "Label " + label, label, TagIcons.For(label), current ? ButtonTone.Primary : ButtonTone.Normal,
                     rows - i / columns, i % columns, columns, () => OnTypeChosen(label));
            }
            if (pages > 1) AddPager(Mode.TagType, pages, 1, 4);
        }

        /// Opens a group's types on the type page, or the groups again (null).
        private void OpenTypeGroup(TagGroup? group)
        {
            _typeGroup = group;
            _chipPage = 0;
            Show(Mode.TagType);
        }

        /// ‹ and › in columns <paramref name="column"/> and the next, greyed out at the ends; › says which page this is.
        private void AddPager(Mode mode, int pages, int column, int columns)
        {
            Button previous = Chip(mode, "Previous", "‹", UiIcon.None, ButtonTone.Normal, 0, column, columns, () =>
            {
                _chipPage--;
                Show(mode);
            });
            Button next = Chip(mode, "Next", (_chipPage + 1) + "/" + pages + " ›", UiIcon.None, ButtonTone.Normal, 0, column + 1, columns, () =>
            {
                _chipPage++;
                Show(mode);
            });
            DeadEnd(previous, _chipPage <= 0);
            DeadEnd(next, _chipPage >= pages - 1);
        }

        /// A chip: the tag is that type now, the person's. Its own type again only makes it theirs (no change is logged
        /// when it already is).
        private void OnTypeChosen(string label)
        {
            TaggedObject item = TagItem;
            if (item != null && item.Label == label && item.LabelSource == LabelSource.User) _notice = "type: " + label;
            else _notice = _pinner.Rename(_tagKey, label) ? "type: " + label + SendHint() : NotChanged(_tagKey);
            Show(Mode.Tag);
        }

        /// Other: the type is "other" now, and the keyboard names it if the person wants (Cancel leaves "other").
        private void OnOtherType()
        {
            TaggedObject item = TagItem;
            if (!CanEditTag(item)) return;
            if (item.Label != "other" && !_pinner.Rename(_tagKey, "other"))
            {
                _notice = NotChanged(_tagKey);
                Show(Mode.Tag);
                return;
            }
            _notice = "type: other. Name it, or cancel the keyboard to leave it \"other\"" + SendHint();
            Show(Mode.Tag);
            OpenKeyboard("", TouchScreenKeyboardType.Default, "What is it? (optional)", text =>
            {
                _notice = _pinner.Rename(_tagKey, text) ? "type: " + text.Trim() + SendHint() : NotChanged(_tagKey);
                Show(Mode.Tag);
            });
        }

        // ── Adding a field ───────────────────────────────────────────────────────────────────────────────────────────

        private void BuildAddPage()
        {
            ClearBuilt(Mode.TagAdd);
            TaggedObject item = TagItem;
            var choices = new List<KeyValuePair<string, UnityEngine.Events.UnityAction>>();
            var names = new List<string>();
            if (item != null)
            {
                foreach (KeyValuePair<string, FieldType> remembered in FieldMemory.FieldsFor(item.Label, 12))
                {
                    if (TagFields.IndexOf(item.Fields, remembered.Key) >= 0) continue;
                    KeyValuePair<string, FieldType> own = remembered;
                    names.Add("Own " + own.Key);
                    choices.Add(new KeyValuePair<string, UnityEngine.Events.UnityAction>(own.Key, () => OpenOwnField(own.Key, own.Value)));
                }
                // Notes and Category first, the fields most things can have; then Memory's order (the dates last).
                foreach (FieldInfo field in MemoryFields.OrderBy(f => Array.IndexOf(AddFirst, f.Key) >= 0 ? 0 : 1))
                {
                    if (Array.IndexOf(CoreFields, field.Key) >= 0 || ShowValue(item, field).Length > 0) continue;
                    FieldInfo f = field;
                    names.Add("Add " + f.Key);
                    choices.Add(new KeyValuePair<string, UnityEngine.Events.UnityAction>(f.Label, () => OpenField(f)));
                }
            }
            const int columns = 3;
            // As many rows as the choices need, up to what fits: a short list is a lower sheet.
            int rows = Mathf.Clamp((choices.Count + columns - 1) / columns, 1, Mathf.Clamp(RowsThatFit(), 2, 5));
            int perPage = rows * columns;
            int pages = Mathf.Max(1, (choices.Count + perPage - 1) / perPage);
            _chipPage = Mathf.Clamp(_chipPage, 0, pages - 1);
            _pageRows[Mode.TagAdd] = rows;
            int first = _chipPage * perPage;
            for (int i = 0; i < perPage && first + i < choices.Count; i++)
            {
                Chip(Mode.TagAdd, names[first + i], choices[first + i].Key, UiIcon.None, ButtonTone.Normal, rows - i / columns, i % columns, columns,
                     choices[first + i].Value);
            }
            if (pages > 1)
            {
                Chip(Mode.TagAdd, "Back", "Back", UiIcon.Back, ButtonTone.Normal, 0, 0, 4, () => Show(Mode.Tag));
                AddPager(Mode.TagAdd, pages, 1, 4);
                Chip(Mode.TagAdd, "OwnField", "Own field", UiIcon.Keyboard, ButtonTone.Normal, 0, 3, 4, OnOwnField);
            }
            else
            {
                Chip(Mode.TagAdd, "Back", "Back", UiIcon.Back, ButtonTone.Normal, 0, 0, 2, () => Show(Mode.Tag));
                Chip(Mode.TagAdd, "OwnField", "Own field", UiIcon.Keyboard, ButtonTone.Normal, 0, 1, 2, OnOwnField);
            }
        }

        /// Own field: the keyboard names it. One of Memory's names opens that field; a name the tag or the device knows
        /// keeps its type; a new one asks for its type (TagNewType).
        private void OnOwnField()
        {
            OpenKeyboard("", TouchScreenKeyboardType.Default, "The field's name, such as Serial number", text => AddOwnField(text));
        }

        private void AddOwnField(string text)
        {
            string name = TagFields.CleanKey(text);
            TaggedObject item = TagItem;
            if (name.Length == 0 || item == null) return;
            string lower = name.ToLowerInvariant();
            if (lower == "type" || lower == "label" || lower == "kind")
            {
                OpenTagPage(Mode.TagType);
                return;
            }
            FieldInfo memory = MemoryFieldNamed(lower);
            if (memory != null)
            {
                _notice = memory.Label + " is one of Memory's fields";
                OpenField(memory);
                return;
            }
            if (TagFields.IsMemoryKey(name))
            {
                // One of Memory's names the sheet does not edit (the model's confidence, say): an own field cannot have it.
                _notice = "\"" + name + "\" is kept for Memory: give your field another name";
                Refresh();
                return;
            }
            int index = TagFields.IndexOf(item.Fields, name);
            if (index >= 0)
            {
                OpenOwnField(item.Fields[index].Key, item.Fields[index].Type);
                return;
            }
            FieldType? remembered = FieldMemory.TypeOf(name);
            if (remembered.HasValue)
            {
                OpenOwnField(name, remembered.Value);
                return;
            }
            _newFieldName = name;
            Show(Mode.TagNewType);
        }

        /// One of Memory's fields by its name or label, or a common other word for it.
        private static FieldInfo MemoryFieldNamed(string lower)
        {
            switch (lower)
            {
                case "color":
                case "colors":
                case "colours":
                    lower = "colors";
                    break;
                case "dimensions":
                case "size":
                    lower = "size";
                    break;
                case "price":
                case "cost":
                    lower = "purchaseprice";
                    break;
                case "mass":
                case "weight":
                    lower = "massg";
                    break;
                case "notes":
                case "note":
                    lower = "description";
                    break;
                case "materials":
                    lower = "materials";
                    break;
            }
            foreach (FieldInfo field in MemoryFields)
            {
                if (field.Key.ToLowerInvariant() == lower || field.Label.ToLowerInvariant() == lower) return field;
            }
            return null;
        }

        private void BuildNewTypePage()
        {
            ClearBuilt(Mode.TagNewType);
            if (string.IsNullOrEmpty(_newFieldName)) _newFieldName = "New field";
            _pageRows[Mode.TagNewType] = 2;
            var types = new[]
            {
                new KeyValuePair<string, FieldType>("Text", FieldType.Text), new KeyValuePair<string, FieldType>("Number", FieldType.Number),
                new KeyValuePair<string, FieldType>("Whole number", FieldType.Integer), new KeyValuePair<string, FieldType>("Date", FieldType.Date),
                new KeyValuePair<string, FieldType>("Yes / no", FieldType.Boolean),
            };
            for (int i = 0; i < types.Length; i++)
            {
                FieldType type = types[i].Value;
                Chip(Mode.TagNewType, "Type " + TagFields.TypeName(type), types[i].Key, UiIcon.None, ButtonTone.Normal, 2 - i / 3, i % 3, 3,
                     () => OpenOwnField(_newFieldName, type));
            }
            Chip(Mode.TagNewType, "Back", "Back", UiIcon.Back, ButtonTone.Normal, 0, 0, 3, () => Show(Mode.TagAdd));
        }

        // ── A field's editor ─────────────────────────────────────────────────────────────────────────────────────────

        private void BuildFieldPage()
        {
            ClearBuilt(Mode.TagField);
            TaggedObject item = TagItem;
            if (_edit == null && item != null) _edit = NewEdit(item, MemoryFields.First(f => f.Key == "massG"), null, FieldType.Text, false);
            if (_edit == null)
            {
                _pageRows[Mode.TagField] = 1;
                Chip(Mode.TagField, "Back", "Back", UiIcon.Back, ButtonTone.Normal, 0, 0, 1, () => Show(Mode.Tag));
                return;
            }
            FieldInfo field = _edit.Info;
            switch (field.Kind)
            {
                case EditorKind.Number:
                case EditorKind.Integer:
                    BuildStepper(field);
                    break;
                case EditorKind.Date:
                    BuildDatePage();
                    break;
                case EditorKind.Words:
                    BuildWordsPage(field);
                    break;
                case EditorKind.Choice:
                    BuildChoicePage(field);
                    break;
                case EditorKind.Size:
                    BuildSizePage(item);
                    break;
                default:
                    BuildTextPage(field);
                    break;
            }
        }

        private string RemoveLabel => _edit != null && _edit.Own != null ? "Remove" : "Clear";

        /// − and + in two sizes, and Back, Clear (Remove for an own field), Type and Done.
        private void BuildStepper(FieldInfo field)
        {
            _pageRows[Mode.TagField] = 1;
            string unit = field.Unit != null ? " " + field.Unit : "";
            Chip(Mode.TagField, "StepDownBig", "−" + Step(field.Big) + unit, UiIcon.None, ButtonTone.Normal, 1, 0, 4, () => StepBy(-field.Big));
            Chip(Mode.TagField, "StepDown", "−" + Step(field.Small) + unit, UiIcon.None, ButtonTone.Normal, 1, 1, 4, () => StepBy(-field.Small));
            Chip(Mode.TagField, "StepUp", "+" + Step(field.Small) + unit, UiIcon.None, ButtonTone.Normal, 1, 2, 4, () => StepBy(field.Small));
            Chip(Mode.TagField, "StepUpBig", "+" + Step(field.Big) + unit, UiIcon.None, ButtonTone.Normal, 1, 3, 4, () => StepBy(field.Big));
            Chip(Mode.TagField, "Back", "Back", UiIcon.Back, ButtonTone.Normal, 0, 0, 4, LeaveEdit);
            Chip(Mode.TagField, "Clear", RemoveLabel, UiIcon.Delete, ButtonTone.Caution, 0, 1, 4, ClearEdit);
            Chip(Mode.TagField, "Type", "Type", UiIcon.Keyboard, ButtonTone.Normal, 0, 2, 4, TypeNumber);
            Chip(Mode.TagField, "Done", "Done", UiIcon.Check, ButtonTone.Primary, 0, 3, 4, SaveNumber);
        }

        private static string Step(double step) => step.ToString("0.##", CultureInfo.InvariantCulture);

        private void StepBy(double by)
        {
            if (_edit == null) return;
            bool whole = _edit.Info.Kind == EditorKind.Integer;
            double value = (_edit.HasValue ? _edit.Value : 0) + by;
            value = whole ? Math.Round(value) : Math.Round(value, 2);
            // Memory's numbers are sizes, weights, money and counts: none below zero. A person's own may be.
            if (_edit.Own == null && value < 0) value = 0;
            _edit.Value = value;
            _edit.HasValue = true;
            Refresh();
        }

        private void TypeNumber()
        {
            if (_edit == null) return;
            FieldEdit edit = _edit;
            string current = edit.HasValue ? edit.Value.ToString("0.##", CultureInfo.InvariantCulture) : "";
            string prompt = edit.Info.Label + (edit.Info.Unit != null ? " in " + edit.Info.Unit : "");
            TouchScreenKeyboardType pad = edit.Own != null ? TouchScreenKeyboardType.NumbersAndPunctuation : TouchScreenKeyboardType.DecimalPad;
            OpenKeyboard(current, pad, prompt, text =>
            {
                if (_edit != edit) return;
                string typed = (text ?? "").Trim().Replace(',', '.');
                if (!double.TryParse(typed, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || double.IsNaN(value) || double.IsInfinity(value))
                {
                    _notice = "not a number: " + text;
                    Refresh();
                    return;
                }
                if (edit.Info.Kind == EditorKind.Integer) value = Math.Round(value);
                if (edit.Own == null && value < 0) value = 0;
                edit.Value = value;
                edit.HasValue = true;
                SaveNumber();
            });
        }

        private void SaveNumber()
        {
            if (_edit == null) return;
            FieldEdit edit = _edit;
            if (!edit.HasValue)
            {
                LeaveEdit();
                return;
            }
            if (edit.Own != null)
            {
                SetOwn(edit.Own, edit.OwnType, edit.OwnType == FieldType.Integer ? (object)(long)Math.Round(edit.Value) : edit.Value);
            }
            else
            {
                var values = new ObjectFacts();
                // Rounded to a thousandth of the fact's unit, so 0.3 kg is 300 g and not 300.00000000000006.
                values.SetNumberOf(edit.Info.Key, Math.Round(edit.Value * edit.Info.Scale, 3));
                FieldInfo shown = edit.FromSize ? MemoryFields.First(f => f.Key == "size") : edit.Info;
                SetFact(shown, values, edit.Info.Key);
            }
            LeaveEdit();
        }

        /// Clear (Memory's field: empty, and it stays empty) or Remove (a person's own field: gone).
        private void ClearEdit()
        {
            if (_edit == null) return;
            if (_edit.Own != null)
            {
                if (!_edit.Fresh) RemoveOwnField(_edit.Own);
            }
            else if (_edit.Info.Kind == EditorKind.Size)
            {
                ClearField(_edit.Info);
            }
            else
            {
                FieldInfo shown = _edit.FromSize ? MemoryFields.First(f => f.Key == "size") : _edit.Info;
                ClearField(_edit.Info);
                if (_edit.FromSize) _notice = Said(shown.Label, TagItem != null ? ShowValue(TagItem, shown) : "");
            }
            LeaveEdit();
        }

        private void BuildDatePage()
        {
            _pageRows[Mode.TagField] = 2;
            Chip(Mode.TagField, "YearDown", "−1 year", UiIcon.None, ButtonTone.Normal, 2, 0, 4, () => ShiftDay(0, 0, -1));
            Chip(Mode.TagField, "MonthDown", "−1 month", UiIcon.None, ButtonTone.Normal, 2, 1, 4, () => ShiftDay(0, -1, 0));
            Chip(Mode.TagField, "MonthUp", "+1 month", UiIcon.None, ButtonTone.Normal, 2, 2, 4, () => ShiftDay(0, 1, 0));
            Chip(Mode.TagField, "YearUp", "+1 year", UiIcon.None, ButtonTone.Normal, 2, 3, 4, () => ShiftDay(0, 0, 1));
            Chip(Mode.TagField, "DayDown", "−1 day", UiIcon.None, ButtonTone.Normal, 1, 0, 4, () => ShiftDay(-1, 0, 0));
            Chip(Mode.TagField, "DayUp", "+1 day", UiIcon.None, ButtonTone.Normal, 1, 1, 4, () => ShiftDay(1, 0, 0));
            Chip(Mode.TagField, "Yesterday", "Yesterday", UiIcon.None, ButtonTone.Normal, 1, 2, 4, () => SaveDay(DateTime.Today.AddDays(-1)));
            Chip(Mode.TagField, "Today", "Today", UiIcon.None, ButtonTone.Normal, 1, 3, 4, () => SaveDay(DateTime.Today));
            Chip(Mode.TagField, "Back", "Back", UiIcon.Back, ButtonTone.Normal, 0, 0, 3, LeaveEdit);
            Chip(Mode.TagField, "Clear", RemoveLabel, UiIcon.Delete, ButtonTone.Caution, 0, 1, 3, ClearEdit);
            Chip(Mode.TagField, "Done", "Done", UiIcon.Check, ButtonTone.Primary, 0, 2, 3, () => SaveDay(EditDay()));
        }

        private DateTime EditDay() =>
            DateTime.ParseExact(_edit.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture);

        private void ShiftDay(int days, int months, int years)
        {
            if (_edit == null) return;
            DateTime day = EditDay().AddDays(days).AddMonths(months).AddYears(years);
            _edit.Day = ObjectFacts.DateText(day);
            _edit.HadDay = true;
            Refresh();
        }

        private void SaveDay(DateTime day)
        {
            if (_edit == null) return;
            string text = ObjectFacts.DateText(day);
            if (_edit.Own != null)
            {
                SetOwn(_edit.Own, FieldType.Date, text);
            }
            else
            {
                var values = new ObjectFacts();
                values.SetTextOf(_edit.Info.Key, text);
                SetFact(_edit.Info, values, _edit.Info.Key);
            }
            LeaveEdit();
        }

        /// Colours or materials: a chip each (the chosen ones lit, colours with a swatch), and Back, Clear, Type and Done.
        private void BuildWordsPage(FieldInfo field)
        {
            var options = new List<string>(_edit.Words.Where(w => !field.Options.Contains(w)));
            options.AddRange(field.Options);
            int rows = Mathf.Clamp((options.Count + 3) / 4, 1, Mathf.Max(1, RowsThatFit()));
            if (options.Count > rows * 4) options.RemoveRange(rows * 4, options.Count - rows * 4);
            _pageRows[Mode.TagField] = rows;
            for (int i = 0; i < options.Count; i++)
            {
                string word = options[i];
                bool chosen = _edit.Words.Contains(word);
                int swatch = field.Key == "colors" ? Array.IndexOf(ColourWords, word) : -1;
                // A colour's chip shows its swatch where the icon goes (built with the tick's slot, then painted).
                Button chip = Chip(Mode.TagField, "Word " + word, word, chosen || swatch >= 0 ? UiIcon.Check : UiIcon.None,
                                   chosen ? ButtonTone.Primary : ButtonTone.Normal, rows - i / 4, i % 4, 4, () => ToggleWord(word));
                if (swatch >= 0) ShowSwatch(chip, ColourSwatches[swatch], chosen);
            }
            Chip(Mode.TagField, "Back", "Back", UiIcon.Back, ButtonTone.Normal, 0, 0, 4, LeaveEdit);
            Chip(Mode.TagField, "Clear", "Clear", UiIcon.Delete, ButtonTone.Caution, 0, 1, 4, ClearEdit);
            Chip(Mode.TagField, "Type", "Type", UiIcon.Keyboard, ButtonTone.Normal, 0, 2, 4, TypeWord);
            Chip(Mode.TagField, "Done", "Done", UiIcon.Check, ButtonTone.Primary, 0, 3, 4, SaveWords);
        }

        /// A colour's swatch in its chip's icon slot, beside the word, so a colour reads at a glance: edged in the chip's ink
        /// (black on a dark chip and white on a light one still show), with a tick on it once the colour is chosen.
        private static void ShowSwatch(Button chip, Color colour, bool chosen)
        {
            IconButton button = chip.GetComponent<IconButton>();
            if (button == null || button.Icon == null) return;
            Image swatch = button.Icon;
            Color ink = swatch.color;
            float side = swatch.rectTransform.sizeDelta.x;
            swatch.sprite = UiIcons.RoundedRect;
            swatch.type = Image.Type.Simple;
            swatch.color = colour;
            var edge = swatch.gameObject.AddComponent<Outline>();
            edge.effectColor = new Color(ink.r, ink.g, ink.b, 0.6f);
            edge.effectDistance = new Vector2(side * 0.05f, -side * 0.05f);
            if (chosen)
            {
                float light = 0.2126f * colour.r + 0.7152f * colour.g + 0.0722f * colour.b;
                Image tick = WorldUi.AddIcon(swatch.transform, "Tick", UiIcon.Check, light > 0.5f ? Color.black : Color.white, side);
                WorldUi.Stretch(tick.rectTransform, new Vector2(0.15f, 0.15f), new Vector2(0.85f, 0.85f), Vector2.zero, Vector2.zero);
            }
            button.Layout();
        }

        private void ToggleWord(string word)
        {
            if (_edit == null) return;
            if (_edit.Words.Contains(word)) _edit.Words.Remove(word);
            else if (_edit.Words.Count < MaxWords) _edit.Words.Add(word);
            else _notice = "up to " + MaxWords + ": take one off first";
            Show(Mode.TagField);
        }

        private void TypeWord()
        {
            FieldEdit edit = _edit;
            if (edit == null) return;
            OpenKeyboard("", TouchScreenKeyboardType.Default, "Another " + edit.Info.Label.ToLowerInvariant(), text =>
            {
                if (_edit != edit) return;
                string word = TagFields.CleanKey(text).ToLowerInvariant();
                if (word.Length == 0) return;
                if (!edit.Words.Contains(word))
                {
                    if (edit.Words.Count >= MaxWords) edit.Words.RemoveAt(edit.Words.Count - 1);
                    edit.Words.Add(word);
                }
                Show(Mode.TagField);
            });
        }

        private void SaveWords()
        {
            if (_edit == null) return;
            var values = new ObjectFacts();
            values.SetWordsOf(_edit.Info.Key, _edit.Words);
            SetFact(_edit.Info, values, _edit.Info.Key);
            LeaveEdit();
        }

        /// One of a few (condition, how it was acquired, the currency): a chip each, set with a tap.
        private void BuildChoicePage(FieldInfo field)
        {
            TaggedObject item = TagItem;
            string current = item?.Facts.Facts.TextOf(field.Key);
            const int columns = 3;
            int rows = Mathf.Clamp((field.Options.Count + columns - 1) / columns, 1, Mathf.Max(1, RowsThatFit()));
            _pageRows[Mode.TagField] = rows;
            for (int i = 0; i < field.Options.Count && i < rows * columns; i++)
            {
                string option = field.Options[i];
                bool chosen = option == current;
                Chip(Mode.TagField, "Choice " + option, ChoiceText(option), chosen ? UiIcon.Check : UiIcon.None, chosen ? ButtonTone.Primary : ButtonTone.Normal,
                     rows - i / columns, i % columns, columns, () =>
                     {
                         SetText(field, option);
                         LeaveEdit();
                     });
            }
            bool typed = field.Key == "currency";
            int bottom = typed ? 3 : 2;
            Chip(Mode.TagField, "Back", "Back", UiIcon.Back, ButtonTone.Normal, 0, 0, bottom, LeaveEdit);
            Chip(Mode.TagField, "Clear", "Clear", UiIcon.Delete, ButtonTone.Caution, 0, 1, bottom, ClearEdit);
            if (typed) Chip(Mode.TagField, "Type", "Type", UiIcon.Keyboard, ButtonTone.Normal, 0, 2, bottom, () => TypeText(field, null));
        }

        /// A text: what was given before (on this device) as chips, and Back, Clear and Type.
        private void BuildTextPage(FieldInfo field)
        {
            string key = _edit.Own ?? field.Key;
            const int columns = 3;
            int rows = Mathf.Clamp(RowsThatFit(), 1, 3);
            IReadOnlyList<string> recent = FieldMemory.TextsFor(key, rows * columns);
            rows = Mathf.Max(1, Mathf.Min(rows, (recent.Count + columns - 1) / columns));
            _pageRows[Mode.TagField] = rows;
            for (int i = 0; i < recent.Count; i++)
            {
                string text = recent[i];
                Chip(Mode.TagField, "Recent " + i, text, UiIcon.None, ButtonTone.Normal, rows - i / columns, i % columns, columns, () =>
                {
                    if (_edit != null && _edit.Own != null) SetOwn(_edit.Own, FieldType.Text, text);
                    else SetText(field, text);
                    LeaveEdit();
                });
            }
            string own = _edit.Own;
            Chip(Mode.TagField, "Back", "Back", UiIcon.Back, ButtonTone.Normal, 0, 0, 3, LeaveEdit);
            Chip(Mode.TagField, "Clear", RemoveLabel, UiIcon.Delete, ButtonTone.Caution, 0, 1, 3, ClearEdit);
            Chip(Mode.TagField, "Type", "Type", UiIcon.Keyboard, ButtonTone.Normal, 0, 2, 3, () => TypeText(field, own));
        }

        /// The size: its three sides as rows (each opens its − and +), and Back and Clear.
        private void BuildSizePage(TaggedObject item)
        {
            _pageRows[Mode.TagField] = SizeParts.Length;
            Color ink = _panel.Theme.InkFor(ButtonTone.Normal);
            for (int i = 0; i < SizeParts.Length; i++)
            {
                FieldInfo side = SizeParts[i];
                double? mm = item?.Facts.Facts.NumberOf(side.Key);
                int gridRow = SizeParts.Length - i;
                Button button = Chip(Mode.TagField, "Side " + side.Key, string.Empty, UiIcon.None, ButtonTone.Normal, gridRow, 0, 1, () => OpenField(side, true));
                float pad = Mathf.Max(2f, _layout.Font * 0.8f);
                Text key = WorldUi.AddText(button.transform, "Key", side.Label, _layout.Font, new Color(ink.r, ink.g, ink.b, 0.72f), TextAnchor.MiddleLeft);
                WorldUi.Stretch(key.rectTransform, Vector2.zero, new Vector2(0.42f, 1f), new Vector2(pad, 0f), Vector2.zero);
                string shown = mm.HasValue ? ShowNumber(side, mm.Value / side.Scale, null) : "Add";
                Text value = WorldUi.AddText(button.transform, "Value", shown, _layout.Font, new Color(ink.r, ink.g, ink.b, mm.HasValue ? 1f : 0.5f),
                                             TextAnchor.MiddleRight, mm.HasValue ? FontStyle.Bold : FontStyle.Italic);
                WorldUi.Stretch(value.rectTransform, new Vector2(0.42f, 0f), Vector2.one, new Vector2(pad * 0.5f, 0f), new Vector2(-pad, 0f));
            }
            Chip(Mode.TagField, "Back", "Back", UiIcon.Back, ButtonTone.Normal, 0, 0, 2, () =>
            {
                _edit = null;
                Show(Mode.Tag);
            });
            Chip(Mode.TagField, "Clear", "Clear size", UiIcon.Delete, ButtonTone.Caution, 0, 1, 2, ClearEdit);
        }

        // ── Moving a tag with the ray (G21) ──────────────────────────────────────────────────────────────────────────

        /// A headset's rays cannot hold a pin to move it, as a finger does on a phone (PinDrag): the tag's sheet has Move,
        /// which arms the ray instead.
        private bool RayMoves => _pinner != null && !_pinner.holdToMove;

        /// Move, on a headset: the tag's pin follows the ray until the trigger (or a pinch) drops it where the ray meets the
        /// room, the hit's point and normal going to the tag book as a finger's drop does (DetectionPinner.BeginRayMove). The
        /// Moving page says how; its Back, or a grip, leaves the tag where it was.
        private void OnTagMove()
        {
            TaggedObject item = TagItem;
            if (item == null)
            {
                Show(Mode.Main);
                return;
            }
            if (_pinner.BeginRayMove(_tagKey))
            {
                Show(Mode.Moving);
                return;
            }
            // After Stop, or for a Space Setup object, the pinner said why (OnPinMoveEnded), and the sheet shows it. Otherwise
            // the tag's pin is not drawn yet: the pinner draws it on its next frame.
            if (_pinner.Book.CanMove(item))
            {
                _notice = "not moved: " + item.Label + " has no pin to move yet";
                Refresh();
            }
        }

        /// Back on the Moving page: the tag stays where it was. OnPinMoveEnded says so, and the refresh it makes opens the
        /// sheet again (RefreshMoving).
        private void OnMovingBack()
        {
            if (!_pinner.CancelMove()) Show(Mode.Tag);
        }

        /// The Moving page: how to drop the tag, and what just happened. Once the move has ended (a drop, Back, a grip) the
        /// tag's sheet is back; a scan that stops meanwhile ends it where it was, as Stop ends a finger's.
        private void RefreshMoving()
        {
            TaggedObject item = TagItem;
            if (_pinner.MovingKey == null)
            {
                Show(item != null && item.IsListed ? Mode.Tag : Mode.Main);
                return;
            }
            if (item == null || !item.IsListed || !Recording)
            {
                // OnPinMoveEnded says so, and its refresh comes back here with no move: the sheet, or the main page.
                _pinner.CancelMove();
                return;
            }
            _panel.Title.text = "Move " + TagTitle(item);
            _panel.SetTitleIcon(TagIcons.For(item.Label));
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(_notice)) sb.AppendLine(_notice);
            sb.AppendLine("Point a ray where " + TagTitle(item) + " goes: its pin follows the ray.");
            sb.AppendLine("Pull the trigger (or pinch) to put it there. Back, or a grip, leaves it where it was.");
            _panel.Body.text = sb.ToString().TrimEnd();
        }

        /// While a ray moves a tag: the pin follows the ray of the hand that does not hold the panel, and the first trigger
        /// press (or pinch) of a ray that is not on the panel drops it there. A ray on the panel presses its buttons (Back)
        /// and moves nothing. The pins' cards do not stop the ray: a drop on a card is a drop on the room behind it. That
        /// press is the UI's press too (core's RigInput binds the trigger and the pinch to both), so a card under the ray
        /// takes it, and its click would come when the trigger is let go, by when the sheet is back (RefreshMoving):
        /// OnPinSelected takes no card while a tag moves, nor until the dropping ray's trigger is let go (DropPressHeld).
        private void UpdateMoving()
        {
            bool panelOnRight = _anchor != null && _anchor.Hand == PanelHand.Right;
            XRRayInteractor aim = null;
            bool aimFound = false;
            foreach (XRRayInteractor ray in panelOnRight ? new[] { _rig.LeftRay, _rig.RightRay } : new[] { _rig.RightRay, _rig.LeftRay })
            {
                if (ray == null || !ray.isActiveAndEnabled) continue;
                bool onPanel = ray.TryGetCurrentUIRaycastResult(out RaycastResult ui) && ui.gameObject != null &&
                               ui.gameObject.transform.IsChildOf(_panel.transform);
                // The pointing hand's ray aims, unless it is on the panel: then the pin waits where it is.
                if (!aimFound)
                {
                    aimFound = true;
                    if (!onPanel) aim = ray;
                }
                if (onPanel || !ray.selectInput.ReadWasPerformedThisFrame()) continue;
                _dropPress = ray;
                _dropReleasedFrame = -1;
                _pinner.DropMove(RayOf(ray));
                return;
            }
            if (aim != null) _pinner.AimMove(RayOf(aim));
        }

        // The ray whose trigger (or pinch) dropped a moved tag, until it is let go, and the frame it was let go in
        // (UpdateDropPress): the pins' cards take no selection meanwhile (DropPressHeld).
        private XRRayInteractor _dropPress;
        private int _dropReleasedFrame = -1;

        /// <summary>
        /// True while the trigger (or pinch) that dropped a moved tag is held, and in the frame it is let go and the next:
        /// a card's click then is that press's, not a selection (UpdateMoving). The frame it is let go in covers either
        /// order of XRI's UI input module (its own Update, at execution order -200, clicks on release) and this app's
        /// Update, which notes the release; the next is a margin, as a new press and release take longer than that.
        /// </summary>
        private bool DropPressHeld =>
            _dropPress != null || (_dropReleasedFrame >= 0 && Time.frameCount - _dropReleasedFrame <= 1);

        /// Each frame (Update): once the dropping ray's trigger, or pinch, is let go (both its select and its UI press), or
        /// the ray is gone or off, the release is noted and the cards take selections again from the frame after next.
        private void UpdateDropPress()
        {
            if (_dropPress == null) return;
            if (_dropPress.isActiveAndEnabled && (_dropPress.selectInput.ReadIsPerformed() || _dropPress.uiPressInput.ReadIsPerformed())) return;
            _dropPress = null;
            _dropReleasedFrame = Time.frameCount;
        }

        /// The ray an interactor casts, in Unity's world, as UpdatePlacing reads it.
        private static Ray RayOf(XRRayInteractor ray)
        {
            Transform origin = ray.rayOriginTransform != null ? ray.rayOriginTransform : ray.transform;
            return new Ray(origin.position, origin.forward);
        }

        // ── The pages' words ─────────────────────────────────────────────────────────────────────────────────────────

        /// The sheet's text: what just happened, whether the tag can be changed now, where it came from, and how to move it.
        private void RefreshTag()
        {
            TaggedObject item = TagItem;
            if (item == null || !item.IsListed)
            {
                Show(Mode.Main);
                return;
            }
            UpdateSheet(item);
            SetLabel(_deleteTag, _confirmDelete ? "Tap again" : "Delete");
            // Shown either way; changed only when the tag book takes the change now (TagBook.CanEdit).
            bool editable = _pinner.Book.CanEdit(item);
            foreach (Button button in _buttons[Mode.Tag]) button.interactable = editable || button.name == "Done" || button.name == "More";
            _panel.Title.text = TagTitle(item);
            _panel.SetTitleIcon(TagIcons.For(item.Label));
            var sb = new StringBuilder();
            if (_inspectingFocus != null) sb.AppendLine(_inspectingFocus.InspectionCue(_pinner.Book));
            if (!string.IsNullOrEmpty(_notice)) sb.AppendLine(_notice);
            if (!editable)
            {
                // A start Withdraw cancelled leaves the scan before it as it was, so its tags are not said to be withdrawn.
                sb.AppendLine(Phase == ScanCapture.Phase.Finalizing
                    ? "The scan is being saved: you can change its tags when it has finished."
                    : _capture.CancelledStartEnding && !_capture.IsLocal
                        ? "The cancelled start is still ending: you can change this scan's tags in a moment."
                        : "This scan's tags are fixed (it was withdrawn, or is kept only on this device): start a scan to tag again.");
            }
            // A move marks the object as a person's (the export's reviewedByUser), but says nothing about its label.
            bool movedByYou = item.Moved && item.Origin != ObjectOrigin.User;
            bool checkedByYou = item.LabelSource == LabelSource.User || item.Facts.AnyFromUser || item.DescriptionByUser || item.Fields.Count > 0 ||
                                (item.Reviewed && !movedByYou);
            sb.AppendLine(Origin(item) + (movedByYou ? "; moved by you" : "") + (checkedByYou ? "; checked by you" : ""));
            if (editable)
            {
                if (!Recording)
                {
                    sb.AppendLine(_pinner.Book.Resavable
                        ? "This scan has stopped: a change you make is sent to the scan when you tap Done."
                        : "A Space Setup object: a change now goes into your next scan.");
                }
                sb.AppendLine("Tap a field to change it. \"AI\" marks the vision model's guesses; Confirm keeps the type.");
                if (_pinner.holdToMove && _pinner.Book.CanMove(item)) sb.AppendLine("To move it: tap Done, then hold the tag for a second and drag it.");
            }
            _panel.Body.text = sb.ToString().TrimEnd();
        }

        /// The other tag pages' text: what the page asks, the field's value now, and what just happened.
        private void RefreshTagSubPage()
        {
            TaggedObject item = TagItem;
            if (item == null || !item.IsListed)
            {
                Show(Mode.Main);
                return;
            }
            bool editable = _pinner.Book.CanEdit(item);
            foreach (Button button in _buttons[_mode])
            {
                button.interactable = !_deadEnds.Contains(button) && (editable || button.name == "Back" || button.name == "Previous" || button.name == "Next");
            }
            _panel.SetTitleIcon(TagIcons.For(item.Label));
            var sb = new StringBuilder();
            bool rich = false;
            switch (_mode)
            {
                case Mode.TagType:
                    if (_typeGroup.HasValue)
                    {
                        _panel.Title.text = TagGroups.Name(_typeGroup.Value);
                        sb.AppendLine("Now: " + item.Label + TypeNote(item) + ". Pick its type, Back for the other groups, or Other to name one.");
                        break;
                    }
                    _panel.Title.text = "What is it?";
                    if (!string.IsNullOrEmpty(item.AiLabel) && item.AiLabel != item.Label) sb.AppendLine("The vision model said: " + item.AiLabel);
                    sb.AppendLine("Now: " + item.Label + TypeNote(item) + ". Pick its group, or Other to name one.");
                    break;
                case Mode.TagAdd:
                    _panel.Title.text = "Add a field";
                    sb.AppendLine("Add to " + TagTitle(item) + ": one of Memory's fields, or Own field to name one. Your own fields are remembered on this device.");
                    break;
                case Mode.TagNewType:
                    _panel.Title.text = _newFieldName ?? "New field";
                    sb.AppendLine("What does " + (_newFieldName ?? "it") + " hold?");
                    break;
                case Mode.TagField:
                    rich = FieldText(item, sb);
                    break;
            }
            if (!editable) sb.AppendLine(NotChanged(_tagKey));
            else if (!string.IsNullOrEmpty(_notice)) sb.AppendLine(rich ? RichSafe(_notice) : _notice);
            _panel.Body.supportRichText = rich;
            _panel.Body.text = sb.ToString().TrimEnd();
        }

        /// The field page's title and text; true when the text is rich (a number or a day, drawn large).
        private bool FieldText(TaggedObject item, StringBuilder sb)
        {
            if (_edit == null) return false;
            FieldInfo field = _edit.Info;
            _panel.Title.text = field.Label;
            int large = Mathf.RoundToInt(_panel.Body.fontSize * 2f);
            switch (field.Kind)
            {
                case EditorKind.Number:
                case EditorKind.Integer:
                {
                    string value = _edit.HasValue ? ShowNumber(field, _edit.Value, item.Facts.Facts.Currency) : "not set";
                    sb.AppendLine("<size=" + large + "><b>" + RichSafe(value) + "</b></size>");
                    sb.AppendLine(_edit.Own != null ? "Step it with − and +, or Type it." : "Step it with − and +, or Type it; Done sets it.");
                    return true;
                }
                case EditorKind.Date:
                    sb.AppendLine("<size=" + large + "><b>" + RichSafe(TagFields.ShowDate(_edit.Day)) + "</b></size>");
                    sb.AppendLine(_edit.HadDay ? "Step the day, month or year; Done sets it." : "Not set yet: today is shown. Step it, then Done.");
                    return true;
                case EditorKind.Words:
                    sb.AppendLine(_edit.Words.Count > 0 ? "Chosen: " + string.Join(", ", _edit.Words) : "None chosen.");
                    sb.AppendLine("Tap up to " + MaxWords + ", the main one first; Done sets them.");
                    return false;
                case EditorKind.Choice:
                    string current = ChoiceText(item.Facts.Facts.TextOf(field.Key));
                    sb.AppendLine(current.Length > 0 ? "Now: " + current : "Not set yet.");
                    return false;
                case EditorKind.Size:
                    string size = FactsText.Dimensions(item.Facts.Facts);
                    sb.AppendLine(size.Length > 0 ? size + SourceNote(item, field) : "No size yet.");
                    sb.AppendLine("Length is the longer side across, width the shorter one, height up and down.");
                    return false;
                default:
                    string text;
                    if (_edit.Own != null)
                    {
                        int index = TagFields.IndexOf(item.Fields, _edit.Own);
                        text = index >= 0 ? item.Fields[index].Value as string : null;
                    }
                    else
                    {
                        text = field.Key == "description" ? item.Description : item.Facts.Facts.TextOf(field.Key);
                    }
                    sb.AppendLine(string.IsNullOrEmpty(text) ? "Not set yet." : "Now: " + text);
                    sb.AppendLine("Pick one you gave before, or Type a new one.");
                    return false;
            }
        }

        /// Text that goes into rich text as written: a "<" cannot open a tag.
        private static string RichSafe(string text) => (text ?? "").Replace("<", "<​");

        // ── Tests ────────────────────────────────────────────────────────────────────────────────────────────────────

        /// Tests only: opens one of a tag's pages: "Tag", "TagType" (its groups, or the types of the group named
        /// <paramref name="field"/>), "TagAdd", "TagNewType" (for a new field named <paramref name="field"/>), or "TagField"
        /// for <paramref name="field"/>: one of Memory's (a fact's name, "size", "description") or, with
        /// <paramref name="ownType"/>, a person's own.
        internal void ShowTagPageForTests(string key, string page, string field = null, FieldType? ownType = null)
        {
            _tagKey = key;
            ResetTagPages();
            Mode mode = (Mode)Enum.Parse(typeof(Mode), page);
            TaggedObject item = TagItem;
            if (mode == Mode.TagNewType) _newFieldName = field;
            if (mode == Mode.TagType && field != null) _typeGroup = (TagGroup)Enum.Parse(typeof(TagGroup), field);
            if (mode == Mode.TagField && item != null && field != null)
            {
                FieldInfo info = ownType.HasValue ? OwnInfo(field, ownType.Value)
                                                  : MemoryFields.Concat(SizeParts).First(f => f.Key == field);
                _edit = NewEdit(item, info, ownType.HasValue ? field : null, ownType ?? FieldType.Text, SizeParts.Contains(info));
            }
            Show(mode);
        }

        /// Tests only: the sheet's rows on its page now, top first, as "name: key = value".
        internal IReadOnlyList<string> SheetRowsForTests() =>
            _sheetRows.Select(r => r.Name + ": " + r.Key + " = " + r.Value).ToList();
    }
}
