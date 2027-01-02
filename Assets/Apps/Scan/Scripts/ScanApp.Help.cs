using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Companion.Capture;
using Companion.Core.Devices;
using Companion.Core.UI;
using Companion.Core.XR;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Scan
{
    /// Help follows the controls available on the device. On a hand panel the first topic
    /// explains the anchor. Closing Help always returns to the page that opened it.
    public sealed partial class ScanApp
    {
        internal const string HelpLabel = "Help";

        /// The topics, in the order Next goes through them.
        internal static readonly string[] HelpTopics = { "Signing in", "Scanning", "Gestures" };

        internal static readonly string[] HandHelpTopics = { "Menu", "Sign in", "Scanning", "Tags & data", "Ask" };
        // A local-only headset has no Ask page. A signed-out headset still needs the sign-in instructions.
        internal int HandHelpCount => _chooseModel != null && !PosesOnly ? HandHelpTopics.Length : HandHelpTopics.Length - 1;

        private GameObject _handHelp;
        private readonly (Image icon, Text heading, Text detail)[] _helpRows = new (Image, Text, Text)[4];
        private Mode _helpFrom = Mode.Main;
        private int _helpTopic;
        private Button _helpNext, _retryDepth, _skipDepth;
        // The pages with a Help button in the title band, whose title stops short of it (Show), and the button's width.
        private readonly HashSet<Mode> _helpInTitle = new HashSet<Mode>();
        private float _helpWidth;

        /// <summary>
        /// <paramref name="mode"/>'s Help button, in the title band left of the badge: no row of the page's grid has a free
        /// place on every device. It is a quick label's height (on the hand panel 25 mm, over Meta's 22 mm and 2.5 degrees;
        /// on a phone 50 dp, over Android's 48), centred in the band, and as wide as its icon and label need; the
        /// page's title stops short of it.
        /// </summary>
        private void AddHelpButton(Mode mode, UiTheme theme)
        {
            PanelStyle style = _panel.Style;
            float height = Mathf.Min(_layout.Small + 2f, style.TitleBand - 1f);
            _helpWidth = _tallWrist ? 46f : Mathf.Max(height, Mathf.Ceil(3.6f * _layout.Font + 1.35f * _layout.Icon));
            Button button = WorldUi.AddButton(_panel.Content, "Help", HelpLabel, theme, _layout.Font, UiIcon.Book, ButtonTone.Normal, _tallWrist ? 10f : _layout.Icon, _layout.Corner);
            var rect = (RectTransform)button.transform;
            // Leave room for both the status badge and the hand panel's anchor.
            rect.anchorMin = rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(1f, 0.5f);
            rect.sizeDelta = new Vector2(_helpWidth, height);
            float right = _status.BadgeWidth + _layout.Gap + PanelAnchorInset;
            if (_switchHand != null) right += SwitchHandWidth + _layout.Gap;
            rect.anchoredPosition = new Vector2(-right, style.TitleBand * 0.5f);
            button.GetComponent<IconButton>().Layout();
            DisarmsWithdraw(button);
            button.onClick.AddListener(() => OpenHelp(mode));
            Register(mode, button);
            _helpInTitle.Add(mode);
        }

        private void AddHelpPage(UiTheme theme)
        {
            if (_anchor != null)
            {
                Add(Mode.Help, "Back", "Done", UiIcon.Check, ButtonTone.Normal, theme, 0, 0, 3, () => Show(_helpFrom));
                Add(Mode.Help, "PreviousTopic", "Previous", UiIcon.Back, ButtonTone.Normal, theme, 0, 1, 3, () => ChangeHandTopic(-1));
                var next = Add(Mode.Help, "NextTopic", "Next", UiIcon.Back, ButtonTone.Primary, theme, 0, 2, 3, () => ChangeHandTopic(1));
                // IconButton aligns the icon by its left edge. Mirror around its centre.
                var arrow = next.GetComponent<IconButton>().Icon.rectTransform;
                arrow.pivot = new Vector2(0.5f, 0.5f);
                arrow.anchoredPosition += Vector2.right * (arrow.rect.width * 0.5f);
                arrow.localRotation = Quaternion.Euler(0, 0, 180);
                BuildHandHelp(theme);
                return;
            }
            Add(Mode.Help, "Back", "Back", UiIcon.Back, ButtonTone.Normal, theme, 0, 0, 3, () => Show(_helpFrom));
            _helpNext = Add(Mode.Help, "NextTopic", "Next", UiIcon.Swap, ButtonTone.Normal, theme, 0, 2, 3, () =>
            {
                _helpTopic = (_helpTopic + 1) % HelpTopics.Length;
                Show(Mode.Help);
            });
            AddLicencesEntry(Mode.Help, 0, 1, theme);
        }

        /// Start with the task in progress. Changing scan state while reading never changes pages.
        private void OpenHelp(Mode from)
        {
            _helpFrom = from;
            _helpTopic = _handHelp == null ? 0 : from == Mode.Settings ? 1 : Recording ? 2 : 0;
            Show(Mode.Help);
        }

        private void RefreshHelp()
        {
            if (_handHelp != null)
            {
                _panel.Title.text = $"{_helpTopic + 1}/{HandHelpCount}   {HandHelpTopics[_helpTopic]}";
                RefreshHandHelp();
                return;
            }
            _panel.Title.text = "Help: " + HelpTopics[_helpTopic] + " (" + (_helpTopic + 1).ToString(CultureInfo.InvariantCulture) + " of " +
                                HelpTopics.Length.ToString(CultureInfo.InvariantCulture) + ")";
            _panel.Body.text = HelpText(_helpTopic);
            SetLabel(_helpNext, "Next: " + HelpTopics[(_helpTopic + 1) % HelpTopics.Length]);
        }

        private void ChangeHandTopic(int step)
        {
            _helpTopic = (_helpTopic + step + HandHelpCount) % HandHelpCount;
            RefreshHelp();
        }

        // Allocate the four icon rows once. The common refresh can change the instructions
        // while Help is open (pin/unpin, return to idle or sign in) without rebuilding the UI.
        private void BuildHandHelp(UiTheme theme)
        {
            _handHelp = new GameObject("Hand help", typeof(RectTransform));
            var root = (RectTransform)_handHelp.transform;
            root.SetParent(_panel.Content, false);
            WorldUi.Stretch(root, Vector2.zero, Vector2.one, new Vector2(0, ButtonsTop(Mode.Help)), new Vector2(0, -6));
            for (int i = 0; i < _helpRows.Length; i++)
            {
                var row = (RectTransform)new GameObject("Step " + (i + 1), typeof(RectTransform)).transform;
                row.SetParent(root, false);
                WorldUi.Stretch(row, new Vector2(0, 1f - (i + 1f) / _helpRows.Length),
                    new Vector2(1, 1f - (float)i / _helpRows.Length), Vector2.zero, Vector2.zero);
                var icon = WorldUi.AddIcon(row, "Symbol", UiIcon.Book, theme.Accent, 14f);
                WorldUi.Stretch(icon.rectTransform, Vector2.up, Vector2.up, new Vector2(0, -14), new Vector2(14, 0));
                var heading = WorldUi.AddText(row, "Heading", "", 11, theme.Accent, TextAnchor.MiddleLeft, FontStyle.Bold);
                WorldUi.Stretch(heading.rectTransform, Vector2.up, Vector2.one, new Vector2(21, -14), Vector2.zero);
                var detail = WorldUi.AddText(row, "Detail", "", 10, theme.Body);
                WorldUi.Stretch(detail.rectTransform, Vector2.zero, Vector2.one, new Vector2(21, 0), new Vector2(0, -15));
                detail.lineSpacing = 1.08f;
                _helpRows[i] = (icon, heading, detail);
            }
            if (_wrist != null || HasQuestToolsRow)
            {
                _retryDepth = Add(Mode.Help, "RetryDepth", "Retry ring", UiIcon.Reset, ButtonTone.Primary, theme,
                    1, 0, 2, () => ReviewRing(true));
                _skipDepth = Add(Mode.Help, "SkipDepth", "Skip ring", UiIcon.Close, ButtonTone.Normal, theme,
                    1, 1, 2, () => ReviewRing(false));
            }
            _handHelp.SetActive(false);
        }

        // Both actions leave the scan running. Only observations captured after
        // the tap can now steer the wearer, even if a previous upload was slow.
        private void ReviewRing(bool retry)
        {
            if (_mode != Mode.Help || _helpTopic != 2 || !Recording || !_depthGuide.Reviewing) return;
            _capture.RestartDepthReview();
            if (retry) _depthGuide.Retry(Time.unscaledTime);
            else _depthGuide.Skip(Time.unscaledTime);
            Show(Mode.Main);
        }

        private void ShowHandHelp(bool visible)
        {
            if (_handHelp == null) return;
            _handHelp.SetActive(visible);
            if (visible) _panel.Body.gameObject.SetActive(false);
        }

        private void HelpRow(int index, UiIcon symbol, string heading, string detail)
        {
            var row = _helpRows[index];
            row.icon.sprite = UiIcons.Get(symbol);
            row.heading.text = heading;
            row.detail.text = detail;
        }

        private void RefreshHandHelp()
        {
            bool aura = _wrist != null;
            bool local = PosesOnly;
            bool hands = _traits.Has(InputKinds.Hands);
            bool review = _retryDepth != null && _helpTopic == 2 && Recording && _depthGuide.Reviewing;
            if (_retryDepth != null)
            {
                _retryDepth.gameObject.SetActive(review);
                _skipDepth.gameObject.SetActive(review);
                _helpRows[3].heading.transform.parent.gameObject.SetActive(!review);
            }
            switch (_helpTopic)
            {
                case 0:
                    bool onRight = _anchor.Hand == PanelHand.Right;
                    HelpRow(0, UiIcon.Anchor, _anchor.Pinned ? "Locked in the room" : hands ? "Following your hand" : "Following the controller",
                        _anchor.Pinned ? "Select the top-right anchor again to return the menu to your " + (hands ? "hand." : "controller.")
                                       : "Select the top-right anchor to keep the menu here. Select it again to unlock.");
                    HelpRow(1, UiIcon.Check, "Select a button", aura
                        ? "Tap with " + (_anchor.Pinned ? "either" : onRight ? "your left" : "your right") +
                          " index finger, then lift it away. Or point, pinch and release."
                        : hands ? "Touch a button or aim and pull the trigger or pinch."
                                : "Aim at a button and pull the trigger.");
                    if (aura)
                    {
                        HelpRow(2, UiIcon.Swap, "Switch hands", "Raise your " + (onRight ? "right hand" : "left hand") +
                            ". Tap " + (onRight ? "Left hand" : "Right hand") + " to move the menu, even when locked.");
                        HelpRow(3, UiIcon.Menu, "Find the menu", "If the scan menu disappears, pinch with the other hand for a second, then release.");
                    }
                    else
                    {
                        HelpRow(2, UiIcon.Gamepad, "Use a controller",
                            "Squeeze either grip to recall the menu. Squeeze again to hide it.");
                        if (_traits.Device == CompanionDevice.Quest3)
                            HelpRow(3, UiIcon.Menu, "Use your hands",
                                "Turn your palm up, then pinch with the hand that doesn’t open Meta’s menu.");
                        else
                            HelpRow(3, UiIcon.Menu, "Switch controllers", "Use the other grip to move the menu over. The left menu button works like the left grip.");
                    }
                    break;
                case 1:
                    if (CanReadPortalQr)
                    {
                        HelpRow(0, UiIcon.Computer, "On your computer", "Sign in at " + PortalPage);
                        HelpRow(1, UiIcon.Keyframes, "Tap Sign in", "Look at the QR on your computer. You can lower your hand.");
                        HelpRow(2, UiIcon.Check, "Compare the letters", "Choose your Scan server on the computer. Approve only if the letters match.");
                        HelpRow(3, UiIcon.Keyboard, "Use a code instead", "Tap Use code. Enter the letters on your computer.");
                    }
                    else
                    {
                        HelpRow(0, UiIcon.Account, "Companion Account", _settingsRows != null
                            ? (SignedInToPortal ? "Open Settings, then Manage to check your account." : "Open Settings, then Sign in to connect your account.")
                            : _chooseModel != null
                            ? "Open Settings, then Account to check your sign-in."
                            : "Open Settings, then Companion Account to check your sign-in.");
                        if (SignedInToPortal)
                        {
                            HelpRow(1, UiIcon.Check, "Signed in", "Check Settings to see which server your account uses.");
                            HelpRow(2, UiIcon.Swap, "Switch accounts", "After uploads finish, sign out and pair again with the new account.");
                        }
                        else
                        {
                            HelpRow(1, UiIcon.Computer, "On your computer", "Open the address shown, sign in and enter the code from the headset.");
                            HelpRow(2, UiIcon.Check, "Match the letters", local
                                ? "Check the letters on both screens before you approve."
                                : "Pick your Scan server and approve only if both screens show the same letters.");
                        }
                        HelpRow(3, UiIcon.SignOut, "Sign out", local
                            ? "Open Companion Account to sign out. This headset sends no scans."
                            : "Wait for uploads to finish, then select Sign out on the account page.");
                    }
                    break;
                case 2:
                    if (review)
                    {
                        HelpRow(0, UiIcon.Room, "Check one spot", _depthGuide.Cue);
                        HelpRow(1, UiIcon.Keyframes, "Keep the ring in view",
                            "If clear, look from the side. Mint means depth matched at the ring only.");
                        HelpRow(2, UiIcon.Reset, "Keep scanning",
                            "Retry gives you 20 seconds at the same spot. Skip hides this ring for 20 seconds.");
                        break;
                    }
                    HelpRow(0, local ? UiIcon.Room : UiIcon.Server, local ? "On this headset only" : "Check Settings", local
                        ? "Scan keeps your path and tags here. No photos are taken. Nothing is sent."
                        : aura && _portalPair != null
                            ? "Check the server address before starting. Use Account to switch servers."
                            : "Check the Scan server. If it’s offline, Scan may use the typed or built-in address.");
                    HelpRow(1, UiIcon.Record, "Start scan", local
                        ? "Choose Allow to record your path or Not now to cancel."
                        : "Choose Allow to send photos and room data as you scan, or Not now to cancel.");
                    HelpRow(2, UiIcon.Room, local ? "Clear the space first" : "Cover the room", local
                        ? "Scan doesn’t show your room. Clear the floor, stay in your play area and walk slowly."
                        : aura ? "Scan floor, walls and ceiling. For repeat visits, use Sync on two floor marks at least 60 cm apart."
                               : "Look down at the floor, sweep along the walls, then look up at the ceiling.");
                    HelpRow(3, UiIcon.Stop, aura ? "Stop & save" : "Stop scan", local
                        ? "This saves your path and tags on the headset. Settings shows every scan kept here."
                        : aura ? "Check Details for uploads. Keep Scan open while photos are queued."
                               : "Keep Scan open until SAVING changes to SAVED.");
                    break;
                case 3:
                    HelpRow(0, UiIcon.TagAdd, "Add tag", local
                        ? "While scanning, aim at the floor" + (hands ? ", pull the trigger or pinch," : ", pull the trigger,") + " then choose a type."
                        : aura
                        ? "While scanning, tap Add tag, point at the object and pinch. Choose its type."
                        : hands ? "While scanning, aim, pull the trigger or pinch, then choose a type."
                                : "While scanning, aim at an object, pull the trigger and choose its type.");
                    HelpRow(1, UiIcon.Pin, "Move a tag", aura
                        ? "During a scan, select the pin, choose Move, point to its new spot and pinch."
                        : local ? "During a scan, select the pin, choose Move, then aim at the floor and pull the trigger" + (hands ? " or pinch." : ".")
                        : hands ? "During a scan, select the pin, choose Move, then point and pull the trigger or pinch."
                                : "During a scan, select the pin, choose Move, aim and pull the trigger.");
                    HelpRow(2, local ? UiIcon.Tag : UiIcon.Detect, local ? "Edit a tag" : "Check automatic tags", local
                        ? "Select its pin to edit, confirm or delete it before you stop."
                        : "Detect turns tagging on or off. Select a pin to edit, confirm or delete it.");
                    if (local)
                        HelpRow(3, UiIcon.Withdraw, "Delete this local scan", "Choose Withdraw, then " + ConfirmWithdrawLabel +
                            ". Settings deletes the scans before it, also after a restart.");
                    else HelpRow(3, UiIcon.Withdraw, "Delete this scan from the server",
                        (aura ? "In Details, choose " : "Choose ") + "Withdraw, then " + ConfirmWithdrawLabel + " within " +
                        WithdrawConfirmSeconds.ToString(CultureInfo.InvariantCulture) + " seconds.");
                    break;
                case 4:
                    HelpRow(0, UiIcon.Tagging, "Open Ask", aura
                        ? "Sign in to your Scan server. Tap Ask on the menu or Ask AI in Settings."
                        : "Sign in to your Scan server, then open Ask AI in Settings.");
                    HelpRow(1, UiIcon.Room, "Which room?", "Ask about the current room or your most recent saved room from this session.");
                    HelpRow(2, UiIcon.Swap, "Choose a model", "In Ask, open AI model, select a model name, then choose Use model.");
                    HelpRow(3, UiIcon.Keyboard, "Ask Hub", "Use Next question for ideas or Type to write your own. Select Ask Hub to send.");
                    break;
            }
        }

        /// The phone and desktop use the compact text layout.
        private string HelpText(int topic)
        {
            bool phone = _dock != null;
            bool posesOnly = PosesOnly;
            // Without a ray (a phone, the desktop) a tag goes where the camera looks (OnAddTag).
            bool rays = _rig != null && (_rig.LeftRay != null || _rig.RightRay != null);
            string addTag = rays
                ? "Add tag, while a scan records: point a ray at the object and pull the trigger, or pinch"
                : "Add tag, while a scan records, puts a tag where the camera looks";
            string confirmWithdraw = "press it, then " + ConfirmWithdrawLabel + " within " + WithdrawConfirmSeconds.ToString(CultureInfo.InvariantCulture) + " seconds.";
            var sb = new StringBuilder();
            switch (topic)
            {
                case 0:
                    sb.AppendLine(phone
                        ? "Settings, then Companion Account, shows a short code. " + OpenInBrowserLabel +
                          " opens the CI Portal in your browser: sign in, approve the code and pick your Scan server."
                        : "Settings, then Companion Account, shows a short code and an address. On your phone or computer, open the address, sign in to your Companion Account, enter the code and pick your Scan server.");
                    if (posesOnly)
                    {
                        sb.AppendLine("This headset sends no scans: signed in or not, a scan keeps where the headset went on the headset.");
                    }
                    else
                    {
                        sb.AppendLine("Signed in, your scans go to that Scan server with your sign-in, and Settings names it and your Memory.");
                        sb.AppendLine("Signed out, they go to the address typed in Settings (Type address), or the one built in.");
                    }
                    sb.AppendLine("To sign out, open Companion Account again.");
                    break;
                case 1 when posesOnly:
                    // The scan's tags are fixed at Stop: a recording kept on the device is not sent again (TagBook.Resavable).
                    sb.AppendLine("Start scan asks once before it records (" + ScanConsent.Allow + " or " + ScanConsent.Decline +
                                  "), then records where the headset goes: the badge reads REC and the time.");
                    sb.AppendLine("Stop scan ends it, and keeps where the headset went and the scan's tags on this headset. Nothing is sent: this headset gives apps no camera frames.");
                    sb.AppendLine(addTag + "; then choose what it is. Select a tag's pin to change, confirm or delete it while the scan records.");
                    sb.AppendLine("Withdraw deletes this scan's recording on this headset: " + confirmWithdraw + " Settings deletes the scans before it.");
                    if (XrPlatform.Extras != null) sb.AppendLine("Space Setup maps your room's layout. Stop the scan first.");
                    break;
                case 1:
                    sb.AppendLine("Start scan asks once per Scan server before it sends camera frames and the room (" + ScanConsent.Allow + " or " +
                                  ScanConsent.Decline + "; on /detect, at every Start), then records: the badge reads REC and the time.");
                    sb.AppendLine("Stop scan saves the scan: SAVING, then SAVED once the Scan server has it.");
                    sb.AppendLine(addTag + "; then choose what it is. Select a tag's pin to change, confirm or delete it, until the next scan starts.");
                    sb.AppendLine("Detect turns the tagging of keyframes on or off.");
                    sb.AppendLine("Withdraw deletes what this device sent for the scan from the Scan server: " + confirmWithdraw + (phone ? " It is in Settings." : ""));
                    if (XrPlatform.Extras != null) sb.AppendLine("Space Setup maps your room's layout. Stop the scan first.");
                    break;
                default:
                    if (phone)
                    {
                        sb.AppendLine("Tap a button. The chip at the top opens the scan's status; Back returns to the camera view.");
                        sb.AppendLine("Tap a tag's pin to open it. While a scan records, hold a pin for a second, then drag it to move it.");
                        break;
                    }
                    sb.AppendLine(rays ? "Point a ray at a button and pull the trigger, or pinch." : "Click a button.");
                    if (rays) sb.AppendLine(RayMoveHelp);
                    break;
            }
            return sb.ToString().TrimEnd();
        }

        /// How a headset's ray moves a tag (ScanApp.TagSheet.cs, OnTagMove); the Moving page says how to cancel.
        internal const string RayMoveHelp = "To move a tag while a scan records: choose Move on its page, then point where it goes and pull the trigger, or pinch.";

        /// Tests only: the topic Help shows, from 0.
        internal int HelpTopicForTests => _helpTopic;
        internal ScanDepthGuide DepthGuideForTests => _depthGuide;

        /// Tests only: a topic's text on this device.
        internal string HelpTextForTests(int topic) => HelpText(topic);
    }
}
