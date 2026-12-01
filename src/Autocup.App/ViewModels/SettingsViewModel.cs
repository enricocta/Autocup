using Autocup.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Autocup.App.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;

    [ObservableProperty] private string _defaultDestinationRoot = @"D:\Backups";
    [ObservableProperty] private bool _verifyChecksum = true;
    [ObservableProperty] private bool _minimizeToTrayOnClose = true;
    [ObservableProperty] private bool _launchOnStartup;

    public SettingsViewModel(SettingsService settingsService)
    {
        _settingsService = settingsService;
    }

    public async Task InitializeAsync()
    {
        DefaultDestinationRoot = _settingsService.CurrentRules.DefaultDestinationRoot;
        VerifyChecksum = _settingsService.CurrentRules.VerifyChecksum;
        MinimizeToTrayOnClose = _settingsService.CurrentRules.MinimizeToTrayOnClose;
        LaunchOnStartup = await _settingsService.IsStartupEnabledAsync();
    }

    [RelayCommand]
    private async Task SaveSettingsAsync()
    {
        _settingsService.CurrentRules.DefaultDestinationRoot = DefaultDestinationRoot;
        _settingsService.CurrentRules.VerifyChecksum = VerifyChecksum;
        _settingsService.CurrentRules.MinimizeToTrayOnClose = MinimizeToTrayOnClose;
        await _settingsService.SaveAsync();
        LaunchOnStartup = await _settingsService.SetStartupEnabledAsync(LaunchOnStartup);
    }
}
