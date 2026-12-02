using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Navigation;
using Kestrel.App.Helpers;

namespace Kestrel.App.Views;

public partial class AboutWindow : Window
{
    private const string RepositoryUrl = "https://github.com/HaltijaZhou/KestrelOCR";

    public AboutWindow()
    {
        InitializeComponent();
        WindowChromeHelper.ApplyLightIndustrialTitleBar(this);

        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = version is null
            ? "0.1.0"
            : $"{version.Major}.{version.Minor}.{version.Build}";
    }

    private void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        OpenExternal(e.Uri.AbsoluteUri);
        e.Handled = true;
    }

    private void OpenThirdPartyNotices_Click(object sender, RoutedEventArgs e)
    {
        var localPath = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.md");
        OpenExternal(File.Exists(localPath)
            ? localPath
            : $"{RepositoryUrl}/blob/main/THIRD-PARTY-NOTICES.md");
    }

    private static void OpenExternal(string target)
    {
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
