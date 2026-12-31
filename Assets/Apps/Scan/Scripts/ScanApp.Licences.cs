using Companion.Core.UI;

namespace Companion.Apps.Scan
{
    /// The licence notices of the code and content by others in the app: core's page, as in the other apps. It opens from
    /// Help on a phone and the desktop, from Settings' Info page on Quest and the Aura, and from Settings on the other
    /// headsets. Back returns to the page it was opened from.
    public sealed partial class ScanApp
    {
        private LicencesPage _licencesPage;
        private Mode _licencesFrom = Mode.Help;

        internal LicencesPage LicencesForTests => _licencesPage;

        private void AddLicencesEntry(Mode mode, int row, int column, UiTheme theme)
        {
            Add(mode, LicencesPage.Title, LicencesPage.Title, UiIcon.Book, ButtonTone.Normal, theme, row, column, 3, () =>
            {
                _licencesFrom = mode;
                Show(Mode.Licences);
                _licencesPage.Open();
            });
            if (_licencesPage != null) return;
            _licencesPage = LicencesPage.Create(_panel.Content, theme,
                AccountPage.Metrics.For(_panel.Style, _layout.Button, _layout.Gap, _layout.Font, _layout.Icon, _layout.Corner));
            _licencesPage.Closed += () => Show(_licencesFrom);
            Register(Mode.Licences, _licencesPage.BackButton);
        }
    }
}
