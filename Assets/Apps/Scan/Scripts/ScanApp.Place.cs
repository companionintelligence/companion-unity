using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Companion.Capture;
using Companion.Core.UI;
using Companion.Perception;
using UnityEngine.UI;

namespace Companion.Apps.Scan
{
    /// The Place page (G20 and G30 of the Unity Scan review). Which of the Scan server's Places (`GET /projects`, the list
    /// the web scanner's Place picker shows) the next scans go to, remembered for each server (ScanPlaceMemory): a scan
    /// takes it at Start and sends its `projectId` in its sidecar (DetectionPinner.ProjectId), the Scan contract's field,
    /// and the server files the scan in that Place's world. And where the last scan uploaded from here is on Earth
    /// (`GET /worlds/:slug/scans/:scanId/geo-pose`, the map editor's route), its heading from true north as the route gives
    /// it, with the address of the map editor. On headsets it opens from Settings, on a phone from the Status page. A
    /// headset that sends no scans (the PICO 4 Pro) shows the page with no Place to pick, and says why.
    public sealed partial class ScanApp
    {
        /// The Places shown at once, a row each above Back, No Place and More.
        internal const int PlacesPerPage = 2;

        /// Tests only: the Place page asks the Scan server nothing (ScanTestScene.Load sets it); PlacesForTests and
        /// GeoPoseForTests answer for it.
        internal static bool PlaceRequestsOffForTests;

        private Mode _placeFrom = Mode.Settings;
        private int _placePage;
        private readonly List<Button> _placeChips = new List<Button>();
        private Button _noPlace;
        private Button _morePlaces;
        // The Scan server's Places, read each time the page opens: the server they are of, the list or why there is none.
        private string _placesOf;
        private List<ScanPlace> _places;
        private string _placesProblem;
        private bool _placesLoading;
        // The Scan server and the Place of the scan started last (TakePlaceForScan): its upload is the last scan's.
        private string _scanServer;
        private ScanPlace _scanPlace;
        // Where the last scan is on Earth: the server and file it was read for, the pose or why there is none.
        private string _geoOf;
        private ScanGeoPose _geo;
        private string _geoProblem;

        /// The Scan server the Places are of: the address the app's client reaches, or null with none usable.
        private string PlaceServer => _clientServer.IsUsable ? _clientServer.Url.ToString() : null;

        /// <paramref name="mode"/>'s entry to the Place page, in its grid at <paramref name="row"/> and
        /// <paramref name="column"/> of three: Settings' top row on a headset, the Status page's bottom row on a phone.
        private void AddPlaceEntry(Mode mode, int row, int column)
        {
            Add(mode, "Place", "Place", UiIcon.Room, ButtonTone.Normal, _panel.Theme, row, column, 3, () => OpenPlace(mode));
        }

        /// The Place page's buttons: Back, No Place and More (the next Places) at the bottom, and above them a row for each
        /// Place shown, the first at the top.
        private void AddPlacePage(UiTheme theme)
        {
            Add(Mode.Place, "Back", "Back", UiIcon.Back, ButtonTone.Normal, theme, 0, 0, 3, () => Show(_placeFrom));
            _noPlace = Add(Mode.Place, "NoPlace", "No Place", UiIcon.Close, ButtonTone.Normal, theme, 0, 1, 3, () => ChoosePlace(null));
            _morePlaces = Add(Mode.Place, "MorePlaces", "More", UiIcon.Swap, ButtonTone.Normal, theme, 0, 2, 3, () =>
            {
                _placePage++;
                Refresh();
            });
            for (int i = 0; i < PlacesPerPage; i++)
            {
                int slot = i;
                _placeChips.Add(Add(Mode.Place, "Place " + (slot + 1), "Place", UiIcon.Room, ButtonTone.Normal, theme, PlacesPerPage - slot, 0, 1,
                                    () => OnPlaceChip(slot)));
            }
        }

        /// Opens the Place page from <paramref name="from"/>, which Back returns to. The server's Places and the last scan's
        /// pose are read anew: either may have changed on the server since.
        private void OpenPlace(Mode from)
        {
            _placeFrom = from;
            _placePage = 0;
            _placesOf = null;
            _geoOf = null;
            _notice = "";
            Show(Mode.Place);
        }

        private void OnPlaceChip(int slot)
        {
            int index = _placePage * PlacesPerPage + slot;
            if (_places == null || index < 0 || index >= _places.Count) return;
            ChoosePlace(_places[index]);
        }

        /// Keeps <paramref name="place"/> (null: none) as this Scan server's Place, for the scans started from now on: a scan
        /// under way keeps the Place it started with, which its sidecar names. No notice: the page's first line names the
        /// Place now chosen, its tick moves to it, and the next line names the scan's own while they differ (the hand
        /// panel's text has no line to spare for a third saying the same).
        private void ChoosePlace(ScanPlace place)
        {
            string server = PlaceServer;
            // No Place and the Places are only shown with a server: nothing to keep a choice for without one, nor on a
            // headset that sends no scans (RefreshPlaceWithoutScans).
            if (server == null || PosesOnly) return;
            ScanPlaceMemory.Set(server, place);
            _notice = "";
            Refresh();
        }

        /// At Start: the scan goes to the Place chosen for its Scan server, whatever is chosen while it records; its sidecar
        /// names it (DetectionPinner.ProjectId: null for no Place, the contract's null). A headset that sends nothing
        /// (PosesOnly) sends its scan to no server, so it takes no Place.
        private void TakePlaceForScan()
        {
            _scanServer = PosesOnly ? null : PlaceServer;
            _scanPlace = ScanPlaceMemory.For(_scanServer);
            _pinner.ProjectId = _scanPlace != null ? _scanPlace.ProjectId : null;
            _geoOf = null;
        }

        /// The file the last scan was uploaded as, while it went to <paramref name="server"/>; null otherwise (none uploaded
        /// since the last Start, or it went to another server).
        private string LastScanOn(string server)
        {
            if (server == null || _scanServer != server) return null;
            if (_pinner.Export != DetectionPinner.ExportStep.Uploaded || string.IsNullOrEmpty(_pinner.UploadedFile)) return null;
            return _pinner.UploadedFile;
        }

        private void RefreshPlace()
        {
            _panel.Title.text = "Place";
            if (PosesOnly)
            {
                RefreshPlaceWithoutScans();
                return;
            }
            string server = PlaceServer;
            LoadPlaces(server);
            LoadGeoPose(server);
            ScanPlace chosen = ScanPlaceMemory.For(server);
            List<ScanPlace> shown = ShownPlaces(server, out int pages);
            for (int i = 0; i < _placeChips.Count; i++)
            {
                Button chip = _placeChips[i];
                chip.gameObject.SetActive(i < shown.Count);
                if (i >= shown.Count) continue;
                SetLabel(chip, shown[i].Name);
                // The chosen Place is ticked.
                chip.GetComponent<IconButton>().SetIcon(chosen != null && chosen.ProjectId == shown[i].ProjectId ? UiIcon.Check : UiIcon.Room);
            }
            _morePlaces.interactable = pages > 1;
            _noPlace.interactable = server != null;

            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(_notice)) sb.AppendLine(_notice);
            if (server == null)
            {
                sb.AppendLine("No Scan server is set: type its address in Settings, or sign in to your Companion Account.");
                _panel.Body.text = sb.ToString().TrimEnd();
                return;
            }
            sb.AppendLine(chosen != null ? "Your scans go to " + chosen.Name + "." : "Your scans go to no Place.");
            if (Phase != ScanCapture.Phase.Idle && _scanServer == server && !SamePlace(_scanPlace, chosen))
                sb.AppendLine("The scan under way keeps " + (_scanPlace != null ? _scanPlace.Name : "no Place") + ".");
            string list = PlacesLine(shown.Count, pages);
            if (list != null) sb.AppendLine(list);
            sb.AppendLine(GeoText(server));
            string world = LastScanOn(server) != null ? ScanServer.WorldSlug(_scanPlace != null ? _scanPlace.ProjectId : null)
                                                      : ScanServer.WorldSlug(chosen != null ? chosen.ProjectId : null);
            sb.AppendLine("Map editor: " + _clientServer.Url.Combine(ScanServer.EditorPath(world)));
            _panel.Body.text = sb.ToString().TrimEnd();
        }

        /// The page on a headset that gives apps no camera frames (PosesOnly: the PICO 4 Pro): it sends no scans, so there is no
        /// Place for them and no last scan on the map. It still opens from Settings, whose grid keeps its place, and says
        /// why; nothing is asked of the Scan server, and no choice can be made.
        private void RefreshPlaceWithoutScans()
        {
            foreach (Button chip in _placeChips) chip.gameObject.SetActive(false);
            _morePlaces.interactable = false;
            _noPlace.interactable = false;
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(_notice)) sb.AppendLine(_notice);
            sb.AppendLine(NoScansSentPlaceLine);
            _panel.Body.text = sb.ToString().TrimEnd();
        }

        /// What the Place page says on a headset that sends nothing.
        internal const string NoScansSentPlaceLine =
            "This headset sends no scans, so there is no Place to pick: a scan keeps where the headset went on the headset.";

        private static bool SamePlace(ScanPlace a, ScanPlace b) =>
            a == null ? b == null : b != null && string.Equals(a.ProjectId, b.ProjectId, StringComparison.Ordinal);

        /// The Places on the page shown now, and how many pages they make; More goes round to the first after the last.
        private List<ScanPlace> ShownPlaces(string server, out int pages)
        {
            var shown = new List<ScanPlace>();
            pages = 0;
            if (server == null || _placesOf != server || _places == null || _places.Count == 0) return shown;
            pages = (_places.Count + PlacesPerPage - 1) / PlacesPerPage;
            _placePage = ((_placePage % pages) + pages) % pages;
            for (int i = _placePage * PlacesPerPage; i < _places.Count && shown.Count < PlacesPerPage; i++) shown.Add(_places[i]);
            return shown;
        }

        /// What the page says of the server's list: being read, why there is none, or which of them are shown.
        private string PlacesLine(int shownCount, int pages)
        {
            if (_placesLoading) return "Reading this Scan server's Places…";
            if (_placesProblem != null) return _placesProblem;
            if (_places == null) return null;
            if (_places.Count == 0) return "This Scan server has no Places yet: make one in its web app, then open this page again.";
            if (pages <= 1) return "Pick a Place below, or No Place.";
            int first = _placePage * PlacesPerPage + 1;
            return "Pick a Place below, or More for the others (" + first.ToString(CultureInfo.InvariantCulture) +
                   (shownCount > 1 ? "–" + (first + shownCount - 1).ToString(CultureInfo.InvariantCulture) : "") +
                   " of " + _places.Count.ToString(CultureInfo.InvariantCulture) + ").";
        }

        /// Where the last scan is on Earth, or why that cannot be said.
        private string GeoText(string server)
        {
            if (LastScanOn(server) == null)
            {
                return _scanServer != null && _scanServer != server && !string.IsNullOrEmpty(_pinner.UploadedFile)
                    ? "Your last scan went to another Scan server."
                    : "Once a scan is uploaded, where it is on the map shows here.";
            }
            if (_geoProblem != null) return _geoProblem;
            return _geo != null ? ScanGeoText.Line(_geo) : "Finding your last scan on the map…";
        }

        // ── Reading the server ──────────────────────────────────────────────────────────────────────────────────────

        /// Reads <paramref name="server"/>'s Places, once for each time the page opens (and again if the server changes).
        private void LoadPlaces(string server)
        {
            if (server == null || _placesOf == server) return;
            _placesOf = server;
            _places = null;
            _placesProblem = null;
            _placesLoading = !PlaceRequestsOffForTests && _client != null;
            if (!_placesLoading) return;
            StartCoroutine(_client.ListPlaces(result =>
            {
                if (_placesOf != server) return;
                _placesLoading = false;
                TakePlaces(result.Ok, result.Status, result.Body, result.Describe());
                if (_mode == Mode.Place) Refresh();
            }));
        }

        private void TakePlaces(bool ok, long status, string body, string described)
        {
            if (ok && ScanServer.TryParsePlaces(body, out List<ScanPlace> places))
            {
                _places = places;
                _placesProblem = null;
                return;
            }
            _places = null;
            _placesProblem = status == 401 || status == 403
                ? "Sign in to your Companion Account to list this Scan server's Places."
                : status == 404
                    ? "This Scan server has no Places to list."
                    : "This Scan server's Places could not be read: " + (ok ? "its answer is not a list" : described) + ".";
        }

        /// Reads where the last scan is on Earth, once for each scan and each time the page opens.
        private void LoadGeoPose(string server)
        {
            string file = LastScanOn(server);
            string key = file != null ? server + "\n" + file : null;
            if (key == null || _geoOf == key) return;
            _geoOf = key;
            _geo = null;
            _geoProblem = null;
            if (PlaceRequestsOffForTests || _client == null) return;
            string world = ScanServer.WorldSlug(_scanPlace != null ? _scanPlace.ProjectId : null);
            StartCoroutine(_client.GetScanGeoPose(world, file, result =>
            {
                if (_geoOf != key) return;
                TakeGeoPose(result.Ok, result.Status, result.Body, result.Describe());
                if (_mode == Mode.Place) Refresh();
            }));
        }

        private void TakeGeoPose(bool ok, long status, string body, string described)
        {
            if (ok && ScanServer.TryParseScanGeoPose(body, out ScanGeoPose pose))
            {
                _geo = pose;
                _geoProblem = null;
                return;
            }
            _geo = null;
            _geoProblem = status == 401 || status == 403
                ? "Sign in to your Companion Account to see where your last scan is on the map."
                : status == 404
                    ? "This Scan server's map does not have your last scan."
                    : "Where your last scan is could not be read: " + (ok ? "the answer is not a pose" : described) + ".";
        }

        // ── Tests ────────────────────────────────────────────────────────────────────────────────────────────────────

        /// Tests only: the Scan server's answer to `GET /projects` for the Place page open now.
        internal void PlacesForTests(string json, long status = 200)
        {
            _placesOf = PlaceServer;
            _placesLoading = false;
            TakePlaces(status >= 200 && status < 300, status, json, "HTTP " + status.ToString(CultureInfo.InvariantCulture));
            Refresh();
        }

        /// Tests only: the Scan server's answer to `GET /worlds/:slug/scans/:scanId/geo-pose` for the last scan.
        internal void GeoPoseForTests(string json, long status = 200)
        {
            string server = PlaceServer;
            string file = LastScanOn(server);
            _geoOf = file != null ? server + "\n" + file : null;
            TakeGeoPose(status >= 200 && status < 300, status, json, "HTTP " + status.ToString(CultureInfo.InvariantCulture));
            Refresh();
        }

        /// Tests only: what a Start does for the scan's Place, without starting one (nothing is sent).
        internal void TakePlaceForScanForTests() => TakePlaceForScan();

        /// Tests only: the world the last scan's pose is asked of: its Place's, taken at Start.
        internal string LastScanWorldForTests => ScanServer.WorldSlug(_scanPlace != null ? _scanPlace.ProjectId : null);
    }
}
