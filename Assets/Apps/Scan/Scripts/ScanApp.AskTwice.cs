using Companion.Capture;
using System.Globalization;
using Companion.Core.Settings;
using Companion.Core.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Apps.Scan
{
    /// The buttons of Settings that remove something for good ask first, as Withdraw does: the first press says what the
    /// second one does and turns the button's label into "Confirm" for a few seconds. Any other button, another page, the
    /// menu moved or hidden, or the time running out puts it back.
    public sealed partial class ScanApp
    {
        internal const string ConfirmLabel = "Confirm";

        private Button _askedButton;
        private string _askingLabel, _askingNotice, _askingAbout;
        private float _askingUntil = -1f;

        private static readonly string ConfirmWithin =
            " Press " + ConfirmLabel + " within " + WithdrawConfirmSeconds.ToString(CultureInfo.InvariantCulture) + " seconds to go on.";

        /// True on the second press of <paramref name="button"/> about the same thing. The first press, or one about
        /// something else than was asked, only asks: it shows <paramref name="what"/>.
        private bool AskTwice(Button button, string about, string what)
        {
            if (_askedButton == button && Time.unscaledTime < _askingUntil && _askingAbout == about)
            {
                StopAsking();
                return true;
            }
            StopAsking();
            Text label = button.GetComponent<IconButton>().Label;
            _askedButton = button;
            _askingLabel = label != null ? label.text : "";
            _askingAbout = about;
            _askingUntil = Time.unscaledTime + WithdrawConfirmSeconds;
            _notice = _askingNotice = what + ConfirmWithin;
            SetLabel(button, ConfirmLabel);
            Refresh();
            return false;
        }

        /// Puts a button that waits for its second press back. True when one did.
        private bool StopAsking()
        {
            if (_askedButton == null) return false;
            SetLabel(_askedButton, _askingLabel);
            _askedButton = null;
            _askingUntil = -1f;
            if (_notice == _askingNotice) _notice = "";
            return true;
        }

        /// The label a refresh gives <paramref name="button"/>, which keeps "Confirm" while it waits for its second press.
        private void SetLabelUnlessAsking(Button button, string label)
        {
            if (_askedButton != button) SetLabel(button, label);
            else _askingLabel = label;
        }

        /// "Use build's" (Reset on a hand panel) removes the address typed for the Scan server. The phone's Settings button is
        /// in the same place on the main view, so a second tap on it lands here.
        private void OnResetServer()
        {
            string typed = ConfigOverrides.GetOverride(ServiceEndpoints.PrefsKey(CompanionService.ScanServer));
            if (_capture.CanSetClient && !string.IsNullOrWhiteSpace(typed) &&
                !AskTwice(_resetServer, typed, "This removes the Scan server's address you typed: " + typed + ".")) return;
            SetServer(null);
        }

        /// Clear removes the address typed for the detection service.
        private void OnClearDetection()
        {
            string typed = ConfigOverrides.GetOverride(ServiceEndpoints.PrefsKey(CompanionService.Detection));
            if (Phase == ScanCapture.Phase.Idle && !string.IsNullOrWhiteSpace(typed) &&
                !AskTwice(_clearDetection, typed, "This removes the detection address you typed: " + typed + ".")) return;
            SetDetection(null);
        }
    }
}
