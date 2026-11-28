using System.Windows;
using Kestrel.App.Helpers;
using Kestrel.App.ViewModels;
using Microsoft.Win32;

namespace Kestrel.App.Views;

public partial class ModelSetupWindow : Window
{
    private bool _autoStarted;

    public ModelSetupViewModel ViewModel { get; }

    public ModelSetupWindow(ModelSetupViewModel viewModel)
    {
        InitializeComponent();
        WindowChromeHelper.ApplyLightIndustrialTitleBar(this);
        ViewModel = viewModel;
        DataContext = viewModel;
        Loaded += OnWindowLoaded;
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (_autoStarted)
        {
            return;
        }

        _autoStarted = true;
        await ViewModel.AutoSelectAndDownloadAsync();
        if (ViewModel.IsReady)
        {
            DialogResult = true;
            Close();
        }
    }

    private async void DownloadAndStart_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsReady)
        {
            DialogResult = true;
            Close();
            return;
        }

        await ViewModel.AutoSelectAndDownloadAsync();
        if (ViewModel.IsReady)
        {
            DialogResult = true;
            Close();
        }
    }

    private void BrowseExistingFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择已包含 Kestrel OCR 模型文件的本地目录"
        };

        if (dialog.ShowDialog(this) == true && ViewModel.TryUseExistingFolder(dialog.FolderName))
        {
            DialogResult = true;
            Close();
        }
    }
}
