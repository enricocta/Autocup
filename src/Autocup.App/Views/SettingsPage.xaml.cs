using Autocup.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Autocup.App.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsViewModel ViewModel { get; }

    public SettingsPage()
    {
        InitializeComponent();
        ViewModel = ((App)Application.Current).Host.Services.GetRequiredService<SettingsViewModel>();
        Loaded += async (_, _) => await ViewModel.InitializeAsync();
    }
}
