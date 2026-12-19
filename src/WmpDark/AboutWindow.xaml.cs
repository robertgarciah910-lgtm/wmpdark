using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Navigation;

namespace WmpDark
{
    /// <summary>
    /// The About dialog: version, data folder and license, all read from the build
    /// (<see cref="AppIdentity"/>). It is also rendered without Show() by
    /// <c>--about --png</c>, so the dialog is on record in the identity gate.
    /// </summary>
    public partial class AboutWindow : Window
    {
        public AboutWindow()
        {
            InitializeComponent();

            ProductText.Text = AppIdentity.Product;
            VersionText.Text = "Version " + AppIdentity.Version;
            CopyrightText.Text = AppIdentity.Copyright;
            DataPathText.Text = AppIdentity.DataPath;
            LicenseText.Text = AppIdentity.License;
            FeedbackLink.NavigateUri = new System.Uri(AppIdentity.FeedbackUrl);
            FeedbackLinkText.Text = AppIdentity.FeedbackUrl;
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void Feedback_RequestNavigate(object sender, RequestNavigateEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch { }
            e.Handled = true;
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }
    }
}
