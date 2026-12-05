using System.Diagnostics;
using System.Runtime.InteropServices;
using Autocup.App.Services;
using Autocup.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Autocup.App.Views;

public sealed partial class DashboardPage : Page
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetActiveWindow();

    public DashboardViewModel ViewModel { get; }

    public DashboardPage()
    {
        ViewModel = ((App)Application.Current).Host.Services.GetRequiredService<DashboardViewModel>();
        DataContext = ViewModel;
        InitializeComponent();
        RefreshDestinationLabel();
    }

    private void RefreshDestinationLabel()
    {
        var settings = ((App)Application.Current).Host.Services.GetRequiredService<SettingsService>();
        DestinationText.Text = settings.CurrentRules.DefaultDestinationRoot;
    }

    private async void OnChangeFolderClick(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.SuggestedStartLocation = PickerLocationId.ComputerFolder;
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, GetActiveWindow());

        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
        {
            var settingsVm = ((App)Application.Current).Host.Services.GetRequiredService<SettingsViewModel>();
            settingsVm.DefaultDestinationRoot = folder.Path;
            settingsVm.SaveSettingsCommand.Execute(null);
            RefreshDestinationLabel();
        }
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        var path = DestinationText.Text;
        if (!string.IsNullOrWhiteSpace(path))
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
    }
}
