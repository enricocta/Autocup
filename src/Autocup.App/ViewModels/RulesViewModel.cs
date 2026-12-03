using Autocup.App.Services;
using Autocup.Core.Models;
using Autocup.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Autocup.App.ViewModels;

public sealed partial class RulesViewModel : ObservableObject
{
    private readonly PathTemplateEngine _pathEngine;
    private readonly SettingsService _settingsService;

    public IReadOnlyList<string> DateFormatPresets { get; } =
        ["mm-dd-yy", "yy-mm-dd", "dd-mm-yy", "yyyy-MM-dd", "dd.MM.yyyy"];

    public IReadOnlyList<BackupMode> BackupModes { get; } = Enum.GetValues<BackupMode>();
    public IReadOnlyList<DuplicatePolicy> DuplicatePolicies { get; } = Enum.GetValues<DuplicatePolicy>();

    [ObservableProperty] private string _destinationRoot = @"D:\Backups";
    [ObservableProperty] private bool _promptBeforeBackup = true;
    [ObservableProperty] private bool _autoCreateFolders = true;
    [ObservableProperty] private bool _autoFormatCard = false;
    [ObservableProperty] private bool _autoEjectCard = true;
    [ObservableProperty] private bool _verifyChecksum = true;

    [ObservableProperty] private BackupMode _selectedBackupMode = BackupMode.PhotosAndVideos;
    [ObservableProperty] private bool _includeSidecars = true;

    [ObservableProperty] private string _selectedDateFormat = "mm-dd-yy";
    [ObservableProperty] private string _folderTemplate = @"{date}\{camera}\{card_name}\{media_type}";

    [ObservableProperty] private DuplicatePolicy _selectedDuplicatePolicy = DuplicatePolicy.Skip;
    [ObservableProperty] private string _duplicateRenamePattern = "{name}_dup{n}{ext}";

    [ObservableProperty] private string _livePhotoPreviewPath = string.Empty;
    [ObservableProperty] private string _liveVideoPreviewPath = string.Empty;
    [ObservableProperty] private string _liveDuplicatePreviewName = string.Empty;
    [ObservableProperty] private string _saveFeedback = string.Empty;

    public RulesViewModel(PathTemplateEngine pathEngine, SettingsService settingsService)
    {
        _pathEngine = pathEngine;
        _settingsService = settingsService;
        LoadFromRules(_settingsService.CurrentRules);
        RecalculateLivePreview();
    }

    partial void OnDestinationRootChanged(string value) => RecalculateLivePreview();
    partial void OnSelectedDateFormatChanged(string value) => RecalculateLivePreview();
    partial void OnFolderTemplateChanged(string value) => RecalculateLivePreview();
    partial void OnDuplicateRenamePatternChanged(string value) => RecalculateLivePreview();

    private void RecalculateLivePreview()
    {
        var sampleTime = DateTimeOffset.Now;
        var photoDir = _pathEngine.ResolveTargetDirectory(
            DestinationRoot, FolderTemplate, SelectedDateFormat, sampleTime,
            "Card1", "9F4A2C1B", MediaCategory.Photo, ".ARW", 1, cameraType: "Sony ILCE-7M4");

        var videoDir = _pathEngine.ResolveTargetDirectory(
            DestinationRoot, FolderTemplate, SelectedDateFormat, sampleTime,
            "Card1", "9F4A2C1B", MediaCategory.Video, ".MP4", 1, cameraType: "Sony ILCE-7M4");

        LivePhotoPreviewPath = Path.Combine(photoDir, "DSC00123.ARW");
        LiveVideoPreviewPath = Path.Combine(videoDir, "C0045.MP4");

        var pattern = string.IsNullOrWhiteSpace(DuplicateRenamePattern) ? "{name}_dup{n}{ext}" : DuplicateRenamePattern;
        LiveDuplicatePreviewName = pattern
            .Replace("{name}", "DSC00123", StringComparison.OrdinalIgnoreCase)
            .Replace("{n}", "1", StringComparison.OrdinalIgnoreCase)
            .Replace("{ext}", ".ARW", StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    private async Task SaveRulesAsync()
    {
        var rules = _settingsService.CurrentRules;
        rules.DefaultDestinationRoot = DestinationRoot;
        rules.PromptBeforeBackup = PromptBeforeBackup;
        rules.AutoCreateFolders = AutoCreateFolders;
        rules.AutoFormatCard = AutoFormatCard;
        rules.AutoEjectCard = AutoEjectCard;
        rules.VerifyChecksum = VerifyChecksum;
        rules.Mode = SelectedBackupMode;
        rules.IncludeSidecars = IncludeSidecars;
        rules.DateFormat = SelectedDateFormat;
        rules.FolderTemplate = FolderTemplate;
        rules.DuplicateAction = SelectedDuplicatePolicy;
        rules.DuplicateRenamePattern = DuplicateRenamePattern;

        await _settingsService.SaveAsync();
        SaveFeedback = $"Saved at {DateTime.Now:HH:mm:ss}";
    }

    private void LoadFromRules(IngestionRuleSet r)
    {
        DestinationRoot = r.DefaultDestinationRoot;
        PromptBeforeBackup = r.PromptBeforeBackup;
        AutoCreateFolders = r.AutoCreateFolders;
        AutoFormatCard = r.AutoFormatCard;
        AutoEjectCard = r.AutoEjectCard;
        VerifyChecksum = r.VerifyChecksum;
        SelectedBackupMode = r.Mode;
        IncludeSidecars = r.IncludeSidecars;
        SelectedDateFormat = r.DateFormat;
        FolderTemplate = r.FolderTemplate;
        SelectedDuplicatePolicy = r.DuplicateAction;
        DuplicateRenamePattern = r.DuplicateRenamePattern;
    }
}

