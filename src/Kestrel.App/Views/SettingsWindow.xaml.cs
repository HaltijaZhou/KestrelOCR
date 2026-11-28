using System.IO;
using System.Windows;
using Kestrel.App.Helpers;
using Kestrel.App.ViewModels;
using Microsoft.Win32;

namespace Kestrel.App.Views;

public partial class SettingsWindow : Window
{
    public SettingsViewModel ViewModel { get; }

    public SettingsWindow(SettingsViewModel viewModel)
    {
        InitializeComponent();
        WindowChromeHelper.ApplyLightIndustrialTitleBar(this);
        ViewModel = viewModel;
        DataContext = viewModel;
    }

    private void BrowseModelDir_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择模型存储文件夹",
            InitialDirectory = Directory.Exists(ViewModel.ModelDirectory) ? ViewModel.ModelDirectory : string.Empty
        };

        if (dialog.ShowDialog(this) == true)
        {
            ViewModel.ModelDirectory = dialog.FolderName;
            ViewModel.RefreshModelStatus();
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.Save();
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
