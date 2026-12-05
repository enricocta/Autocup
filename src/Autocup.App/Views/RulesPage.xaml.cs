using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using Autocup.App.Services;
using Autocup.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace Autocup.App.Views;

public sealed class FolderSegmentCard : INotifyPropertyChanged
{
    private string _sampleValue = string.Empty;

    public required string Token { get; init; }
    public required string Title { get; init; }
    public required string Glyph { get; init; }

    public string SampleValue
    {
        get => _sampleValue;
        set { _sampleValue = value; OnPropertyChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed partial class RulesPage : Page
{
    private readonly ObservableCollection<FolderSegmentCard> _folderCards = [];
    private bool _isInitializing = true;
    private bool _suppressCheckboxEvents;
    private string _activeDateFormat = "yyyy-MM-dd";

    public RulesPage()
    {
        InitializeComponent();
        FolderCardsListView.ItemsSource = _folderCards;
        _folderCards.CollectionChanged += OnFolderCardsCollectionChanged;

        LoadFromSettings();
        _isInitializing = false;

        Loaded += (_, _) =>
        {
            _isInitializing = true;
            LoadFromSettings();
            _isInitializing = false;
        };
    }

    private void LoadFromSettings()
    {
        var settings = ((App)Application.Current).Host.Services.GetRequiredService<SettingsService>();
        var rules = settings.CurrentRules;

        var mode = ReadRule(rules, default(BackupMode), "BackupMode", "Mode", "SelectedBackupMode");
        string modeName = mode.ToString();

        bool fullCard = ReadRule(rules, modeName == "FullContent", "FullCardContent");
        bool copyPhotos = ReadRule(rules, modeName is not ("VideosOnly" or "SidecarsOnly"), "CopyPhotos");
        bool copyVideos = ReadRule(rules, modeName is not ("PhotosOnly" or "SidecarsOnly"), "CopyVideos");
        bool includeSidecars = ReadRule(rules, modeName is not ("PhotosOnly" or "VideosOnly"), "IncludeSidecars");

        _suppressCheckboxEvents = true;
        if (fullCard)
        {
            FullCardCheckBox.IsChecked = true;
            PhotoCheckBox.IsChecked = false;
            VideoCheckBox.IsChecked = false;
            SidecarCheckBox.IsChecked = false;
            PhotoCheckBox.IsEnabled = false;
            VideoCheckBox.IsEnabled = false;
            SidecarCheckBox.IsEnabled = false;
        }
        else
        {
            FullCardCheckBox.IsChecked = false;
            PhotoCheckBox.IsEnabled = true;
            VideoCheckBox.IsEnabled = true;
            SidecarCheckBox.IsEnabled = true;
            PhotoCheckBox.IsChecked = copyPhotos;
            VideoCheckBox.IsChecked = copyVideos;
            SidecarCheckBox.IsChecked = includeSidecars;
        }
        _suppressCheckboxEvents = false;

        string rawDateFmt = ReadRule(rules, "yyyy-MM-dd", "DateFormat", "SelectedDateFormat");
        _activeDateFormat = MultiBackupManager.NormalizeDateFormat(rawDateFmt);

        BuildInitialFolderCards(rules.FolderTemplate);
        UpdateSinglePreview(animateFlash: false);
    }

    private void BuildInitialFolderCards(string? template)
    {
        string sampleDate = DateTime.Now.ToString(_activeDateFormat);
        var catalog = new Dictionary<string, FolderSegmentCard>(StringComparer.OrdinalIgnoreCase)
        {
            ["{date}"] = new() { Token = "{date}", Title = "Date", Glyph = "\uE787", SampleValue = sampleDate },
            ["{camera}"] = new() { Token = "{camera}", Title = "Camera", Glyph = "\uE722", SampleValue = "Sony ILCE-7M3" },
            ["{card_name}"] = new() { Token = "{card_name}", Title = "Card Name", Glyph = "\uE8B7", SampleValue = "SAND2 64" },
            ["{media_type}"] = new() { Token = "{media_type}", Title = "Media Type", Glyph = "\uEB9F", SampleValue = "Photos / Videos" }
        };

        string[] defaultOrder = ["{date}", "{camera}", "{card_name}", "{media_type}"];
        var parsedTokens = (template ?? string.Empty)
            .Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim())
            .Where(catalog.ContainsKey)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var tok in defaultOrder)
        {
            if (!parsedTokens.Contains(tok, StringComparer.OrdinalIgnoreCase))
                parsedTokens.Add(tok);
        }

        _folderCards.Clear();
        foreach (var tok in parsedTokens)
        {
            _folderCards.Add(catalog[tok]);
        }
    }

    private void OnFolderCardsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_isInitializing || _folderCards.Count < 4)
            return;

        // Flash Folder Output Preview ONLY when dragging/reordering Folder Structure cards
        UpdateSinglePreview(animateFlash: true);
        AutoSaveRules();
    }

    private void OnFullCardChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressCheckboxEvents)
            return;

        _suppressCheckboxEvents = true;
        bool isFull = FullCardCheckBox.IsChecked == true;
        if (isFull)
        {
            PhotoCheckBox.IsChecked = false;
            VideoCheckBox.IsChecked = false;
            SidecarCheckBox.IsChecked = false;
            PhotoCheckBox.IsEnabled = false;
            VideoCheckBox.IsEnabled = false;
            SidecarCheckBox.IsEnabled = false;
        }
        else
        {
            PhotoCheckBox.IsEnabled = true;
            VideoCheckBox.IsEnabled = true;
            SidecarCheckBox.IsEnabled = true;
            if (PhotoCheckBox.IsChecked != true && VideoCheckBox.IsChecked != true && SidecarCheckBox.IsChecked != true)
            {
                PhotoCheckBox.IsChecked = true;
                VideoCheckBox.IsChecked = true;
            }
        }
        _suppressCheckboxEvents = false;

        if (!_isInitializing)
        {
            UpdateSinglePreview(animateFlash: false);
            AutoSaveRules();
        }
    }

    private void OnMediaOptionChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressCheckboxEvents || _isInitializing)
            return;

        if (FullCardCheckBox.IsChecked != true &&
            PhotoCheckBox.IsChecked != true &&
            VideoCheckBox.IsChecked != true &&
            SidecarCheckBox.IsChecked != true &&
            sender is CheckBox cb)
        {
            _suppressCheckboxEvents = true;
            cb.IsChecked = true;
            _suppressCheckboxEvents = false;
            return;
        }

        UpdateSinglePreview(animateFlash: false);
        AutoSaveRules();
    }

    private void UpdateSinglePreview(bool animateFlash)
    {
        var settings = ((App)Application.Current).Host.Services.GetRequiredService<SettingsService>();
        string root = string.IsNullOrWhiteSpace(settings.CurrentRules.DefaultDestinationRoot)
            ? @"D:\Backups"
            : settings.CurrentRules.DefaultDestinationRoot.TrimEnd('\\');

        string rawDateFmt = ReadRule(settings.CurrentRules, _activeDateFormat, "DateFormat", "SelectedDateFormat");
        _activeDateFormat = MultiBackupManager.NormalizeDateFormat(rawDateFmt);

        string sampleDate = DateTime.Now.ToString(_activeDateFormat);
        var dateCard = _folderCards.FirstOrDefault(c => c.Token == "{date}");
        if (dateCard is not null)
        {
            dateCard.SampleValue = sampleDate;
        }

        string mediaFolder;
        string sampleFile;

        if (FullCardCheckBox.IsChecked == true || PhotoCheckBox.IsChecked == true)
        {
            mediaFolder = "Photos";
            sampleFile = "DSC00142.ARW";
        }
        else if (VideoCheckBox.IsChecked == true)
        {
            mediaFolder = "Videos";
            sampleFile = "C0018.MP4";
        }
        else
        {
            mediaFolder = "Photos";
            sampleFile = "DSC00142.XMP";
        }

        string template = _folderCards.Count > 0
            ? string.Join('\\', _folderCards.Select(c => c.Token))
            : @"{date}\{camera}\{card_name}\{media_type}";

        string rel = template
            .Replace("{date}", sampleDate, StringComparison.OrdinalIgnoreCase)
            .Replace("{camera}", "Sony ILCE-7M3", StringComparison.OrdinalIgnoreCase)
            .Replace("{card_name}", "SAND2 64", StringComparison.OrdinalIgnoreCase)
            .Replace("{media_type}", mediaFolder, StringComparison.OrdinalIgnoreCase);

        SinglePreviewText.Text = Path.Combine(root, rel, sampleFile);

        if (animateFlash)
        {
            TriggerPreviewFlash();
        }
    }

    private void TriggerPreviewFlash()
    {
        try
        {
            var glowAnim = new DoubleAnimation
            {
                From = 0.20,
                To = 0.0,
                Duration = new Duration(TimeSpan.FromMilliseconds(520)),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(glowAnim, PreviewGlowOverlay);
            Storyboard.SetTargetProperty(glowAnim, "Opacity");

            var borderAnim = new DoubleAnimation
            {
                From = 0.95,
                To = 0.0,
                Duration = new Duration(TimeSpan.FromMilliseconds(650)),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(borderAnim, PreviewBorderFlash);
            Storyboard.SetTargetProperty(borderAnim, "Opacity");

            var sb = new Storyboard();
            sb.Children.Add(glowAnim);
            sb.Children.Add(borderAnim);
            sb.Begin();
        }
        catch { }
    }

    private void AutoSaveRules()
    {
        try
        {
            var settings = ((App)Application.Current).Host.Services.GetRequiredService<SettingsService>();
            var rules = settings.CurrentRules;

            bool isFull = FullCardCheckBox.IsChecked == true;
            bool copyPhotos = !isFull && PhotoCheckBox.IsChecked == true;
            bool copyVideos = !isFull && VideoCheckBox.IsChecked == true;
            bool includeSidecars = isFull || SidecarCheckBox.IsChecked == true;

            SetRule(rules, isFull, "FullCardContent");
            SetRule(rules, copyPhotos, "CopyPhotos");
            SetRule(rules, copyVideos, "CopyVideos");
            SetRule(rules, includeSidecars, "IncludeSidecars");

            string modeName = isFull ? "FullContent"
                : copyPhotos && copyVideos ? "PhotosAndVideos"
                : copyPhotos ? "PhotosOnly"
                : copyVideos ? "VideosOnly"
                : "SidecarsOnly";

            if (Enum.TryParse<BackupMode>(modeName, true, out var parsedMode))
            {
                SetRule(rules, parsedMode, "BackupMode", "Mode", "SelectedBackupMode");
            }

            rules.FolderTemplate = _folderCards.Count > 0
                ? string.Join('\\', _folderCards.Select(c => c.Token))
                : @"{date}\{camera}\{card_name}\{media_type}";

            var method = settings.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name.StartsWith("Save", StringComparison.OrdinalIgnoreCase) && m.GetParameters().Length == 0);
            if (method is not null)
            {
                _ = method.Invoke(settings, null);
            }
        }
        catch { }
    }

    private static T ReadRule<T>(object rules, T fallback, params string[] names)
    {
        var type = rules.GetType();
        foreach (var name in names)
        {
            var prop = type.GetProperty(name);
            if (prop?.GetValue(rules) is T val)
                return val;
        }
        return fallback;
    }

    private static void SetRule(object rules, object value, params string[] names)
    {
        var type = rules.GetType();
        foreach (var name in names)
        {
            var prop = type.GetProperty(name);
            if (prop is not null && prop.CanWrite && prop.PropertyType.IsInstanceOfType(value))
            {
                prop.SetValue(rules, value);
                return;
            }
        }
    }
}

