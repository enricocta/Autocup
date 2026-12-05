using System.Runtime.InteropServices;
using Autocup.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Autocup.App.Views;

public sealed partial class SettingsPage : Page
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetActiveWindow();

    public SettingsViewModel ViewModel { get; }

    public SettingsPage()
    {
        ViewModel = ((App)Application.Current).Host.Services.GetRequiredService<SettingsViewModel>();
        DataContext = ViewModel;
        InitializeComponent();
    }

    private async void OnBrowseFolderClick(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.SuggestedStartLocation = PickerLocationId.ComputerFolder;
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, GetActiveWindow());

        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
        {
            ViewModel.DefaultDestinationRoot = folder.Path;
        }
    }
}
