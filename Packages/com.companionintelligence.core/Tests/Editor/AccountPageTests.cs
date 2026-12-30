using System.Collections.Generic;
using System.Linq;
using Companion.Core.Auth;
using Companion.Core.Devices;
using Companion.Core.Net;
using Companion.Core.Qr;
using Companion.Core.Tests.PlayMode;
using Companion.Core.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Core.Tests
{
    /// <summary>
    /// The sign-in page (AccountPage) on a hand panel and on a phone's screen card, and the QR code's texture. The sign-in
    /// runs against an in-memory server (<see cref="FakeSignInServer"/>) with in-memory settings: nothing is sent, and the
    /// Editor's PlayerPrefs are not touched.
    /// </summary>
    public class AccountPageTests
    {
        private const string Server = "https://scan.example.org:5173";

        private GameObject _root;
        private FakeSignInServer _server;
        private OverrideSandbox _sandbox;

        [SetUp]
        public void SetUp()
        {
            _sandbox = new OverrideSandbox();
            _server = new FakeSignInServer();
            CompanionAccount.TransportForTests = _server;
            _root = new GameObject("Account page under test");
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_root);
            CompanionAccount.TransportForTests = null;
            _sandbox.Dispose();
        }

        private CompanionAccount Account(string server = Server)
        {
            CompanionAccount account = CompanionAccount.Attach(_root, DeviceClientIds.Compass, "Signing in here only links this device to your account.");
            EndpointUrl.TryParse(server, out EndpointUrl url, out _);
            account.SetServer(url.IsValid ? EndpointCheck.Ok(url, "test") : EndpointCheck.Fail(EndpointStatus.NotConfigured, "test", "No endpoint configured."));
            return account;
        }

        /// The page in Scan's hand panel: 300 by 260 mm, read at 55 cm, 30 mm buttons 12 mm apart.
        private AccountPage HandPanelPage(CompanionAccount account, out WorldPanel panel)
        {
            panel = WorldPanel.Create(AccountPage.Title, new Vector2(300f, 260f), DisplayKind.VideoPassthrough, null, PanelStyle.Handheld);
            panel.transform.SetParent(_root.transform, false);
            return AccountPage.Create(panel.Content, panel.Theme, AccountPage.Metrics.For(PanelStyle.Handheld, 30f, 12f, 9, 13f, 6f), account);
        }

        private static Rect RectIn(RectTransform rect, RectTransform space)
        {
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            Vector2 min = space.InverseTransformPoint(corners[0]), max = space.InverseTransformPoint(corners[2]);
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }

        [Test]
        public void HeadsetReaderShowsOnlyMatchingLettersAndKeepsManualEntry()
        {
            var page = HandPanelPage(Account(), out WorldPanel panel);
            page.HideQr = true;
            page.Open();
            Assert.IsNull(page.QrPayload);
            Assert.IsNull(page.QrTexture2D);
            Assert.IsFalse(page.QrImage.gameObject.activeSelf);
            Assert.IsFalse(page.CodeBesideText.gameObject.activeSelf);
            Assert.AreEqual("WDJB-MJHT", page.CodeText.text);
            Assert.AreEqual(Server + "/authenticate/device", page.UriText.text);
            StringAssert.DoesNotContain("scan the QR", page.AddressText.text);
            var texts = new[] {page.CodeText, page.AddressText, page.UriText, page.CountdownText, page.StatusText};
            for (int i = 1; i < texts.Length; ++i)
                Assert.LessOrEqual(RectIn(texts[i].rectTransform, panel.Content).yMax,
                    RectIn(texts[i-1].rectTransform, panel.Content).yMin + 0.01f);
            page.HideQr = false;
            Assert.NotNull(page.QrTexture2D);
            page.HideQr = true;
            Assert.IsNull(page.QrTexture2D);
        }

        [Test]
        public void ScanOnlyLinksCanonicalTicketToCurrentPortalGrant()
        {
            const string ticket = "2b372590-17b4-41ff-a713-6f53fec8828b";
            string expected = "{\"client_id\":\"companion-unity-scan\",\"ticket\":\"" + ticket + "\",\"user_code\":\"WDJBMJHT\"}";
            Assert.AreEqual(expected, BrowserPair.LinkBody(ticket, "WDJB-MJHT"));
            Assert.AreEqual(expected, BrowserPair.LinkBody(ticket, "WDJBMJHT"));
            foreach (var value in new[] {ticket + " ", "scan-pair:" + ticket, ticket.ToUpperInvariant(), null, "https://example.org/" + ticket})
                Assert.IsNull(BrowserPair.LinkBody(value, "WDJBMJHT"));
            foreach (var code in new[] {"WDJB--MJHT", "WDJB-MJH0", "-WDJBMJHT", null, "WDJBMJHT?"})
                Assert.IsNull(BrowserPair.LinkBody(ticket, code));
            Assert.IsTrue(BrowserPair.IsPortal("https://hub.ci.computer"));
            Assert.IsFalse(BrowserPair.IsPortal("https://hub.ci.computer.example.org"));
            Assert.IsFalse(BrowserPair.IsPortal("http://hub.ci.computer"));
            var reader = new BrowserPair();
            reader.Begin("??");
            Assert.IsFalse(reader.Active);
            Assert.IsFalse(reader.Linked);
            reader.Reset();
            Assert.IsNull(reader.Message);
        }

        [Test]
        public void TheCode_IsGroupedAndLarge_WithTheQrCodeAndTheCodeBesideIt_InAHandPanel()
        {
            CompanionAccount account = Account();
            AccountPage page = HandPanelPage(account, out WorldPanel panel);
            Assert.IsFalse(page.Visible, "hidden until opened");
            page.Open();

            Assert.AreEqual(DeviceSignInState.ShowingCode, account.SignIn.State, account.SignIn.Message);
            Assert.AreEqual("WDJB-MJHT", page.CodeText.text);
            Assert.AreEqual("WDJB-MJHT", page.CodeBesideText.text);
            Assert.AreEqual(24, page.CodeText.fontSize, "large letters: twice the title");
            Assert.AreEqual(Server + "/authenticate/device?user_code=WDJBMJHT", page.QrPayload);
            Assert.AreEqual(Server + "/authenticate/device", page.UriText.text, "the short address, on its own line");
            StringAssert.Contains("open this address and enter the code", page.AddressText.text);
            StringAssert.Contains("Approve this code on your phone.", page.StatusText.text);
            StringAssert.Contains("only links this device", page.StatusText.text, "what signing in does in this app");
            Assert.AreEqual(UiIcon.Close, page.CancelButton.GetComponent<IconButton>().IconId);
            Assert.AreEqual("Cancel", page.CancelButton.GetComponent<IconButton>().Label.text);
            Assert.IsTrue(page.NewCodeButton.gameObject.activeSelf);
            Assert.IsFalse(page.SignOutButton.gameObject.activeSelf, "nothing to sign out of yet");
            Assert.IsFalse(page.OpenInBrowserButton.gameObject.activeSelf, "no open button unless the host names one");

            // Everything on the page lies inside the panel's content, the QR code is square and the text clears the buttons.
            RectTransform content = panel.Content;
            Rect inside = content.rect;
            AssertInsideAndAboveTheButtons(page, content, 30f + 12f);
            Rect qr = RectIn(page.QrImage.rectTransform, content);
            Assert.AreEqual(qr.width, qr.height, 0.01f, "the QR code is square");
            Assert.Greater(qr.width, 80f, "and large enough to scan from a phone: " + qr.width + " mm");
            Rect code = RectIn(page.CodeText.rectTransform, content);
            Rect beside = RectIn(page.CodeBesideText.rectTransform, content);
            Assert.GreaterOrEqual(beside.xMin, qr.xMax, "the code again, beside the QR code");
            Assert.GreaterOrEqual(code.yMin, qr.yMax - 0.01f, "the large code above it");
            AssertNoOverlap(page, content);

            // Meta's sizes for hands: 22 mm targets, 12 mm apart.
            Rect[] buttons = page.Buttons.Select(b => RectIn((RectTransform)b.transform, content)).ToArray();
            foreach (Rect b in buttons) Assert.GreaterOrEqual(Mathf.Min(b.width, b.height), 22f);
            for (int i = 0; i + 1 < buttons.Length; i++) Assert.GreaterOrEqual(buttons[i + 1].xMin - buttons[i].xMax, 12f - 0.01f);
        }

        /// Every text and the QR code inside the content, clear of the buttons along its bottom.
        private static void AssertInsideAndAboveTheButtons(AccountPage page, RectTransform content, float buttons)
        {
            Rect inside = content.rect;
            foreach (Graphic part in new Graphic[] { page.CodeText, page.CodeBesideText, page.AddressText, page.UriText, page.CountdownText, page.StatusText, page.QrImage })
            {
                Rect r = RectIn(part.rectTransform, content);
                Assert.IsTrue(r.xMin >= inside.xMin - 0.01f && r.xMax <= inside.xMax + 0.01f && r.yMin >= inside.yMin - 0.01f && r.yMax <= inside.yMax + 0.01f,
                              part.name + " " + r + " is outside the content " + inside);
                Assert.GreaterOrEqual(r.yMin - inside.yMin, buttons - 0.01f, part.name + " overlaps the buttons");
            }
        }

        /// No two of the code's parts lie on top of each other.
        private static void AssertNoOverlap(AccountPage page, RectTransform content)
        {
            Graphic[] parts = { page.CodeText, page.QrImage, page.CodeBesideText, page.AddressText, page.UriText, page.CountdownText, page.StatusText };
            for (int i = 0; i < parts.Length; i++)
            for (int j = i + 1; j < parts.Length; j++)
            {
                Rect a = RectIn(parts[i].rectTransform, content), b = RectIn(parts[j].rectTransform, content);
                float x = Mathf.Min(a.xMax, b.xMax) - Mathf.Max(a.xMin, b.xMin), y = Mathf.Min(a.yMax, b.yMax) - Mathf.Max(a.yMin, b.yMin);
                Assert.IsFalse(x > 0.01f && y > 0.01f, parts[i].name + " " + a + " overlaps " + parts[j].name + " " + b);
            }
        }

        [Test]
        public void OnAPhoneHeldUpright_TheQrCodeIsCentredAndLarger_WithTheTextUnderIt()
        {
            CompanionAccount account = Account();
            // A 411 by 914 dp phone's card: its safe area less 10 dp all round, in dp.
            var panel = WorldPanel.Create(AccountPage.Title, new Vector2(391f, 894f), DisplayKind.Screen, null, PanelStyle.Screen);
            panel.transform.SetParent(_root.transform, false);
            AccountPage page = AccountPage.Create(panel.Content, panel.Theme, AccountPage.Metrics.For(PanelStyle.Screen, 52f, 8f, 13, 18f, 12f), account);
            page.Open();

            RectTransform content = panel.Content;
            AssertInsideAndAboveTheButtons(page, content, 52f + 8f);
            AssertNoOverlap(page, content);
            Rect inside = content.rect;
            Rect qr = RectIn(page.QrImage.rectTransform, content);
            Assert.AreEqual(inside.center.x, qr.center.x, 0.5f, "centred");
            Assert.Greater(qr.width, inside.width * 0.6f, "and larger than beside the text: " + qr.width + " of " + inside.width + " dp");
            Rect beside = RectIn(page.CodeBesideText.rectTransform, content), uri = RectIn(page.UriText.rectTransform, content);
            Assert.LessOrEqual(beside.yMax, qr.yMin + 0.01f, "the code again under it");
            Assert.LessOrEqual(uri.yMax, beside.yMin + 0.01f, "then the address");
            Assert.AreEqual(TextAnchor.UpperCenter, page.UriText.alignment);
            Assert.AreEqual(inside.width, uri.width, 0.5f, "the address has the whole width");
        }

        /// U-06 of the 2026-12-02 iOS review: on a phone the code is approved on the phone itself, in its browser.
        [Test]
        public void OnAPhone_TheOpenButton_OpensTheAddressWithTheCode_InSignOutsPlace_AndThePollsGoOn()
        {
            long now = 0;
            CompanionAccount.ClockForTests = () => now;
            var opened = new List<string>();
            AccountPage.OpenUrlForTests = opened.Add;
            try
            {
                CompanionAccount account = Account();
                var panel = WorldPanel.Create(AccountPage.Title, new Vector2(391f, 894f), DisplayKind.Screen, null, PanelStyle.Screen);
                panel.transform.SetParent(_root.transform, false);
                AccountPage page = AccountPage.Create(panel.Content, panel.Theme, AccountPage.Metrics.For(PanelStyle.Screen, 52f, 8f, 13, 18f, 12f), account);
                page.OpenInBrowserLabel = "Open in Safari";
                page.Open();

                Assert.AreEqual(DeviceSignInState.ShowingCode, account.SignIn.State, account.SignIn.Message);
                Assert.IsTrue(page.OpenInBrowserButton.gameObject.activeSelf, "shown with the code");
                var open = page.OpenInBrowserButton.GetComponent<IconButton>();
                Assert.AreEqual("Open in Safari", open.Label.text);
                Assert.IsTrue(open.FitsOnOneLine(open.Label.text), "its label on one line, in a third of the phone's width");
                RectTransform content = panel.Content;
                Assert.AreEqual(RectIn((RectTransform)page.SignOutButton.transform, content), RectIn((RectTransform)page.OpenInBrowserButton.transform, content),
                                "in Sign out's place");
                CollectionAssert.DoesNotContain(page.Buttons, page.OpenInBrowserButton, "a host that names it lists it itself");
                StringAssert.StartsWith("Tap Open in Safari to approve on this device, then come back here.", page.AddressText.text);
                StringAssert.Contains("on another device", page.AddressText.text, "the code can still be approved elsewhere");
                StringAssert.DoesNotContain("on your phone", page.StatusText.text, "the line above says what to do");
                StringAssert.Contains("only links this device", page.StatusText.text);
                AssertInsideAndAboveTheButtons(page, content, 52f + 8f);
                AssertNoOverlap(page, content);

                page.OpenInBrowserButton.onClick.Invoke();
                CollectionAssert.AreEqual(new[] { Server + "/authenticate/device?user_code=WDJBMJHT" }, opened, "the address with the code in it");

                // While the browser has the screen the app may miss a poll; the next one, when the person is back, signs in.
                _server.Enqueue(DeviceSignIn.TokenPath, FakeSignInServer.NoAnswer());
                now += 5000;
                account.SignIn.Tick();
                Assert.AreEqual(DeviceSignInState.ShowingCode, account.SignIn.State, "a poll with no answer keeps the code");
                _server.Approve();
                now += 5000;
                account.SignIn.Tick();
                page.Refresh();
                Assert.AreEqual(DeviceSignInState.SignedIn, account.SignIn.State);
                Assert.IsFalse(page.OpenInBrowserButton.gameObject.activeSelf, "no code: nothing to open");
                Assert.IsTrue(page.SignOutButton.gameObject.activeSelf, "Sign out in its place again");
            }
            finally
            {
                CompanionAccount.ClockForTests = null;
                AccountPage.OpenUrlForTests = null;
            }
        }

        /// C-02 of the 2026-12-02 iOS review: no code, no QR code and nothing to open for a plain-http address.
        [Test]
        public void APlainHttpAddressFromAnHttpsServer_IsNotShown_AndThePageSaysWhy()
        {
            _server.VerificationUri = "http://localhost:8000/authenticate/device";
            CompanionAccount account = Account();
            AccountPage page = HandPanelPage(account, out _);
            page.OpenInBrowserLabel = "Open in Safari";
            page.Open();
            Assert.AreEqual(DeviceSignInProblem.InsecureAddress, account.SignIn.Problem);
            Assert.AreEqual("Couldn't sign in", page.HeadlineText.text);
            StringAssert.Contains("not https (http://localhost:8000/authenticate/device)", page.StatusText.text);
            Assert.IsFalse(page.CodeText.gameObject.activeSelf, "no code");
            Assert.IsFalse(page.QrImage.gameObject.activeSelf, "nor its QR code");
            Assert.IsFalse(page.OpenInBrowserButton.gameObject.activeSelf, "nor anything to open");
            Assert.IsTrue(page.NewCodeButton.gameObject.activeSelf, "New code asks again");
        }

        [Test]
        public void OnCompasssSmallerPanel_TheTextBesideTheQrCodeStillFits()
        {
            CompanionAccount account = Account();
            var panel = WorldPanel.Create(AccountPage.Title, new Vector2(560f, 420f), DisplayKind.VideoPassthrough, null, PanelStyle.Wide);
            panel.transform.SetParent(_root.transform, false);
            AccountPage page = AccountPage.Create(panel.Content, panel.Theme, new AccountPage.Metrics(40f, 8f, 20, 26f, 10f, 16, 24, 40), account);
            page.Open();
            AssertInsideAndAboveTheButtons(page, panel.Content, 40f + 8f);
            AssertNoOverlap(page, panel.Content);
            Assert.Greater(RectIn(page.QrImage.rectTransform, panel.Content).width, 100f, "the QR code keeps 100 mm and more");
        }

        [Test]
        public void SignedIn_ShowsTheAccount_AndSignOut_WhichDropsTheToken()
        {
            long now = 0;
            CompanionAccount.ClockForTests = () => now;
            try
            {
                CompanionAccount account = Account();
                AccountPage page = HandPanelPage(account, out _);
                page.Open();
                _server.Approve();
                // No frames in edit mode: the clock passes the interval and the poll goes by hand, as the account's Update would.
                now += 5000;
                account.SignIn.Tick();
                page.Refresh();

                Assert.AreEqual(DeviceSignInState.SignedIn, account.SignIn.State);
                Assert.AreEqual("Signed in", page.HeadlineText.text);
                StringAssert.Contains("Signed in as Someone Example (someone@example.org).", page.StatusText.text);
                StringAssert.Contains("Scan server: " + Server, page.StatusText.text);
                Assert.IsFalse(page.CodeText.gameObject.activeSelf, "no code once signed in");
                Assert.IsFalse(page.QrImage.gameObject.activeSelf);
                Assert.IsTrue(page.SignOutButton.gameObject.activeSelf, "the account and Sign out");
                Assert.IsFalse(page.NewCodeButton.gameObject.activeSelf);
                Assert.AreEqual("Back", page.CancelButton.GetComponent<IconButton>().Label.text);
                EndpointUrl.TryParse(Server, out EndpointUrl url, out _);
                Assert.AreEqual(_server.LastToken, SettingsSignInStore.TokenFor(_sandbox.Store, DeviceClientIds.Compass, url), "kept in the settings store");
                Assert.AreEqual(_server.LastToken, account.TokenFor(account.Server));

                page.SignOutButton.onClick.Invoke();
                page.Refresh();
                Assert.IsNull(SettingsSignInStore.TokenFor(_sandbox.Store, DeviceClientIds.Compass, url), "Sign out drops the token");
                Assert.IsNull(account.TokenFor(account.Server));
                Assert.AreEqual("Signed out", page.HeadlineText.text);
                Assert.IsFalse(page.SignOutButton.gameObject.activeSelf);
                Assert.IsTrue(page.NewCodeButton.gameObject.activeSelf, "New code signs in again");
            }
            finally
            {
                CompanionAccount.ClockForTests = null;
            }
        }

        [Test]
        public void NoScanServer_SaysSignInNeedsOne_AndOffersNoCode()
        {
            CompanionAccount account = Account("");
            AccountPage page = HandPanelPage(account, out _);
            page.Open();
            Assert.AreEqual(DeviceSignInProblem.NoServer, account.SignIn.Problem);
            Assert.AreEqual("No Scan server set", page.HeadlineText.text);
            StringAssert.Contains("Sign-in needs a Scan server address", page.StatusText.text);
            StringAssert.Contains(account.ServerHint, page.StatusText.text, "and how to set one");
            Assert.IsFalse(page.NewCodeButton.gameObject.activeSelf, "no code to ask for");
            Assert.IsFalse(page.CodeText.gameObject.activeSelf);
            Assert.AreEqual("Back", page.CancelButton.GetComponent<IconButton>().Label.text);
            Assert.AreEqual(0, _server.Requests.Count, "nothing is sent");
        }

        [Test]
        public void AServerThatNeedsNoSignIn_IsSaid_AndNoSignInIsOffered()
        {
            _server.SignInEnabled = false;
            CompanionAccount account = Account();
            AccountPage page = HandPanelPage(account, out _);
            page.Open();
            Assert.AreEqual("No sign-in needed", page.HeadlineText.text);
            StringAssert.Contains("needs no sign-in", page.StatusText.text);
            Assert.IsFalse(page.NewCodeButton.gameObject.activeSelf);
            Assert.IsFalse(page.SignOutButton.gameObject.activeSelf);
            Assert.AreEqual(0, _server.To(DeviceSignIn.CodePath).Count);
        }

        [Test]
        public void Cancel_StopsTheSignIn_AndAsksTheHostToClose()
        {
            CompanionAccount account = Account();
            AccountPage page = HandPanelPage(account, out _);
            int closed = 0;
            page.Closed += () => closed++;
            page.Open();
            page.CancelButton.onClick.Invoke();
            Assert.AreEqual(1, closed);
            Assert.AreEqual(DeviceSignInState.Idle, account.SignIn.State);
        }

        [Test]
        public void TheQrTexture_IsTheSymbolWithAFourModuleQuietZone_PointFiltered()
        {
            QrGolden.Vector golden = QrGolden.Named("hello-world-m");
            QrCode code = QrCode.EncodeBytes(System.Text.Encoding.UTF8.GetBytes(golden.Text), golden.Ecc, 1, 40, golden.Mask, golden.Boost);
            foreach (int scale in new[] { 1, 3 })
            {
                Texture2D texture = QrTexture.Render(code, scale);
                try
                {
                    int modules = golden.Size + 2 * QrTexture.QuietZone;
                    Assert.AreEqual(modules * scale, texture.width);
                    Assert.AreEqual(modules * scale, texture.height);
                    Assert.AreEqual(FilterMode.Point, texture.filterMode, "sharp modules at any size");
                    Assert.AreEqual(1, texture.mipmapCount, "no mipmaps to blur them");
                    Color32[] pixels = texture.GetPixels32();
                    int side = texture.width;
                    for (int my = -QrTexture.QuietZone; my < golden.Size + QrTexture.QuietZone; my++)
                    for (int mx = -QrTexture.QuietZone; mx < golden.Size + QrTexture.QuietZone; mx++)
                    {
                        bool dark = mx >= 0 && my >= 0 && mx < golden.Size && my < golden.Size && golden.Dark(mx, my);
                        // A module's pixels, the texture's rows running from the bottom.
                        for (int sy = 0; sy < scale; sy++)
                        for (int sx = 0; sx < scale; sx++)
                        {
                            int px = (mx + QrTexture.QuietZone) * scale + sx;
                            int py = side - 1 - ((my + QrTexture.QuietZone) * scale + sy);
                            Color32 c = pixels[py * side + px];
                            Assert.AreEqual(dark ? 0 : 255, c.r, "module (" + mx + ", " + my + ") at scale " + scale);
                        }
                    }
                }
                finally
                {
                    Object.DestroyImmediate(texture);
                }
            }
        }
    }
}
