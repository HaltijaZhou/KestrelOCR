using System.Windows;
using Kestrel.App.ViewModels;
using Microsoft.Win32;

namespace Kestrel.App.Views;

public partial class ModelSetupWindow : Window
{
    public ModelSetupViewModel ViewModel { get; }

    public ModelSetupWindow(ModelSetupViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
        DataContext = viewModel;
    }

    private async void DownloadAndStart_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsReady)
        {
            DialogResult = true;
            Close();
            return;
        }

        await ViewModel.DownloadAsync();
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
