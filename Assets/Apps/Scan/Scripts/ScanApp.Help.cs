using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Companion.Capture;
using Companion.Core.Devices;
using Companion.Core.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Scan
{
    /// The Help page (W4 gap G2): how to sign in, what Start, Stop, Add tag, Detect and Withdraw do, and how to press the
    /// panel's buttons, move the panel and move a tag, in this device's own terms: a phone is told about taps, a Quest about
    /// its grips and its hands. It says only what the app does (the main page's guidance line, HandPanelAnchor's gestures, the
    /// consent, tag and withdraw rules here). Three topics, one at a time: Next goes through them in turn, Back returns to
    /// the page Help was opened from. On headsets the main page and Settings open it from a Help button in the title band,
    /// left of the badge; on a phone Settings does, and the Status page the dock's chip opens.
    public sealed partial class ScanApp
    {
        internal const string HelpLabel = "Help";

        /// The topics, in the order Next goes through them.
        internal static readonly string[] HelpTopics = { "Signing in", "Scanning", "Gestures" };

        private Mode _helpFrom = Mode.Main;
        private int _helpTopic;
        private Button _helpNext;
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
            _helpWidth = Mathf.Max(height, Mathf.Ceil(3.6f * _layout.Font + 1.35f * _layout.Icon));
            Button button = WorldUi.AddButton(_panel.Content, "Help", HelpLabel, theme, _layout.Font, UiIcon.Book, ButtonTone.Normal, _layout.Icon, _layout.Corner);
            var rect = (RectTransform)button.transform;
            // The content's right edge is the badge's (both a padding in from the panel's), and its top edge the band's lower one.
            rect.anchorMin = rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(1f, 0.5f);
            rect.sizeDelta = new Vector2(_helpWidth, height);
            rect.anchoredPosition = new Vector2(-(_status.BadgeWidth + _layout.Gap), style.TitleBand * 0.5f);
            button.GetComponent<IconButton>().Layout();
            DisarmsWithdraw(button);
            button.onClick.AddListener(() => OpenHelp(mode));
            Register(mode, button);
            _helpInTitle.Add(mode);
        }

        /// The Help page's buttons: Back, to the page Help was opened from, and Next, which names the next topic.
        private void AddHelpPage(UiTheme theme)
        {
            Add(Mode.Help, "Back", "Back", UiIcon.Back, ButtonTone.Normal, theme, 0, 0, 3, () => Show(_helpFrom));
            _helpNext = Add(Mode.Help, "NextTopic", "Next", UiIcon.Book, ButtonTone.Normal, theme, 0, 1, 3, () =>
            {
                _helpTopic = (_helpTopic + 1) % HelpTopics.Length;
                Show(Mode.Help);
            }, 2);
        }

        /// Opens Help at its first topic; Back returns to <paramref name="from"/>.
        private void OpenHelp(Mode from)
        {
            _helpFrom = from;
            _helpTopic = 0;
            Show(Mode.Help);
        }

        private void RefreshHelp()
        {
            _panel.Title.text = "Help: " + HelpTopics[_helpTopic] + " (" + (_helpTopic + 1).ToString(CultureInfo.InvariantCulture) + " of " +
                                HelpTopics.Length.ToString(CultureInfo.InvariantCulture) + ")";
            _panel.Body.text = HelpText(_helpTopic);
            SetLabel(_helpNext, "Next: " + HelpTopics[(_helpTopic + 1) % HelpTopics.Length]);
        }

        /// <summary>
        /// A topic's text for this device: a phone's taps, a headset's rays, touches, grips and hands. A headset that gives
        /// apps no camera frames (PosesOnly: the PICO 4 Pro) sends nothing, so its topics say what it does instead: a scan
        /// records where the headset goes and keeps that, with the scan's tags, on the headset (ScanConsent's words for it);
        /// it has no Detect (RefreshMain hides it), and Withdraw deletes that recording (ScanCapture.WithdrawConsent).
        /// </summary>
        private string HelpText(int topic)
        {
            if (topic == 0 && CanReadPortalQr)
                return "Choose Scan Portal QR. On a computer, open hub.ci.computer/device?app=scan. Look at the QR or enter the letters, then choose your server and approve.\n" +
                       "Check Settings before scanning. If the server is offline, Scan may use the typed or built-in address.\n" +
                       "For manual sign-in or sign-out, open Settings, then Companion Account.";
            if (_wrist != null) return AuraHelpText(topic);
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
                    sb.AppendLine("Withdraw deletes this scan's recording on this headset: " + confirmWithdraw);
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
                    if (_anchor == null)
                    {
                        sb.AppendLine(rays ? "Point a ray at a button and pull the trigger, or pinch." : "Click a button.");
                        if (rays) sb.AppendLine(RayMoveHelp);
                        break;
                    }
                    sb.AppendLine("Press a button by touching it, or point a ray at it and pull the trigger, or pinch.");
                    // A ray cannot hold a pin to move it, as a finger does: the tag's sheet has Move (G21).
                    sb.AppendLine(RayMoveHelp);
                    sb.AppendLine("Controllers: squeeze a grip to show this panel above that hand, and again to hide it; the other grip moves it over. " +
                                  "The left menu button does what the left grip does.");
                    if (_traits.Device == CompanionDevice.Quest3)
                        sb.AppendLine("Hands: turn your palm up, then pinch, on the hand that does not open Meta's menu (the left one unless you changed it), to show or hide this panel.");
                    sb.AppendLine("While a ray is on the panel, or your other hand reaches for it, the panel holds still.");
                    break;
            }
            return sb.ToString().TrimEnd();
        }

        private static string AuraHelpText(int topic)
        {
            switch (topic)
            {
                case 0:
                    return "Open Settings, then Companion Account. On your phone or computer, open the address shown, enter the code and choose your Scan server.\n" +
                           "Check the server in Settings before you start. If your account server is unreachable, Scan may use the typed or built-in address.\n" +
                           "To sign out, open Companion Account again.";
                case 1:
                    return "Start scan sends photos and room data to your Scan server after permission. Detect turns automatic tags on or off.\n" +
                           "Choose Stop & save. Check Details for uploads. Keep Scan open while photos are queued.\n" +
                           "To delete this scan from the server, open Details, press Withdraw, then " + ConfirmWithdrawLabel + " within " +
                           WithdrawConfirmSeconds.ToString(CultureInfo.InvariantCulture) + " seconds.";
                default:
                    return "Raise your left hand to see the panel. Point at a button with your right hand, then pinch and release.\n" +
                           "While scanning, choose Add tag. Point at the object, pinch and choose its type.\n" +
                           "To move a tag during a scan, select its pin, choose Move, then point at its new spot and pinch.";
            }
        }

        /// How a headset's ray moves a tag (ScanApp.TagSheet.cs, OnTagMove); the Moving page says how to cancel.
        internal const string RayMoveHelp = "To move a tag while a scan records: choose Move on its page, then point where it goes and pull the trigger, or pinch.";

        /// Tests only: the topic Help shows, from 0.
        internal int HelpTopicForTests => _helpTopic;

        /// Tests only: a topic's text on this device.
        internal string HelpTextForTests(int topic) => HelpText(topic);
    }
}
