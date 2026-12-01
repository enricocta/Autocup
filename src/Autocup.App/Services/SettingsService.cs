using System.Text.Json;
using Autocup.Core.Models;
using Windows.ApplicationModel;

namespace Autocup.App.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _settingsPath;

    public IngestionRuleSet CurrentRules { get; private set; } = new();

    public SettingsService()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Autocup");
        Directory.CreateDirectory(dir);
        _settingsPath = Path.Combine(dir, "settings.json");
    }

    public async Task LoadAsync()
    {
        if (!File.Exists(_settingsPath)) return;
        try
        {
            var json = await File.ReadAllTextAsync(_settingsPath);
            CurrentRules = JsonSerializer.Deserialize<IngestionRuleSet>(json, JsonOptions) ?? new IngestionRuleSet();
        }
        catch
        {
            CurrentRules = new IngestionRuleSet();
        }
    }

    public async Task SaveAsync()
    {
        var json = JsonSerializer.Serialize(CurrentRules, JsonOptions);
        await File.WriteAllTextAsync(_settingsPath, json);
    }

    public async Task<bool> IsStartupEnabledAsync()
    {
        try
        {
            var task = await StartupTask.GetAsync("AutocupStartupTask");
            return task.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> SetStartupEnabledAsync(bool enable)
    {
        try
        {
            var task = await StartupTask.GetAsync("AutocupStartupTask");
            if (enable)
            {
                var state = await task.RequestEnableAsync();
                return state == StartupTaskState.Enabled;
            }
            task.Disable();
            return false;
        }
        catch
        {
            return false;
        }
    }
}
