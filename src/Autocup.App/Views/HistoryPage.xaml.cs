using System.Collections;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Reflection;
using Autocup.App.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Autocup.App.Views;

public sealed class HistoryFileDisplayItem
{
    public required string FileName { get; init; }
    public required string StatusLabel { get; init; }
}

public sealed class HistorySessionDisplayItem
{
    public required string CardName { get; init; }
    public required string StatusLabel { get; init; }
    public required DateTime CompletedAtSortKey { get; init; }
    public required string CompletedDateText { get; init; }
    public required string CardFolderPath { get; init; }
    public required List<HistoryFileDisplayItem> Files { get; init; }
}

public sealed partial class HistoryPage : Page
{
    private readonly List<HistorySessionDisplayItem> _allSessions = [];
    private readonly ObservableCollection<HistorySessionDisplayItem> _filteredSessions = [];
    private MultiBackupManager? _backupManager;

    public HistoryPage()
    {
        InitializeComponent();
        SessionsListView.ItemsSource = _filteredSessions;

        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
    }

    private async void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        var services = ((App)Application.Current).Host.Services;
        _backupManager = services.GetService<MultiBackupManager>();
        if (_backupManager is not null)
        {
            _backupManager.HistoryUpdated -= OnBackupHistoryUpdated;
            _backupManager.HistoryUpdated += OnBackupHistoryUpdated;
        }

        await LoadHistorySessionsAsync();
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        if (_backupManager is not null)
        {
            _backupManager.HistoryUpdated -= OnBackupHistoryUpdated;
        }
    }

    private async void OnBackupHistoryUpdated()
    {
        await LoadHistorySessionsAsync();
    }

    private async Task LoadHistorySessionsAsync()
    {
        _allSessions.Clear();

        var services = ((App)Application.Current).Host.Services;
        var settings = services.GetRequiredService<SettingsService>();
        string defaultRoot = string.IsNullOrWhiteSpace(settings.CurrentRules.DefaultDestinationRoot)
            ? @"D:\Backups"
            : settings.CurrentRules.DefaultDestinationRoot;

        // 1. Load directly persisted JSON backup sessions
        var persisted = await MultiBackupManager.LoadPersistedHistoryAsync();
        foreach (var rec in persisted)
        {
            string cardName = string.IsNullOrWhiteSpace(rec.CardName)
                ? ExtractCardNameFromPath(rec.DestinationFolder)
                : rec.CardName;
            string cardFolder = ResolveCardDeviceFolder(rec.DestinationFolder, cardName, defaultRoot);

            _allSessions.Add(new HistorySessionDisplayItem
            {
                CardName = cardName,
                StatusLabel = FormatSessionStatus(rec.Status),
                CompletedAtSortKey = rec.CompletedAt,
                CompletedDateText = rec.CompletedAt.Year >= 2000
                    ? rec.CompletedAt.ToString("MMM d, yyyy • h:mm tt")
                    : "Date unavailable",
                CardFolderPath = cardFolder,
                Files = rec.Files.Select(f => new HistoryFileDisplayItem
                {
                    FileName = string.IsNullOrWhiteSpace(f.FileName) ? "Unknown file" : Path.GetFileName(f.FileName),
                    StatusLabel = FormatFileStatus(f.Status)
                }).ToList()
            });
        }

        // 2. Merge any legacy sessions from HistoryService without duplicating persisted entries
        try
        {
            var historyServiceType = AppDomain.CurrentDomain.GetAssemblies()
                .SelectMany(a => { try { return a.GetTypes(); } catch { return []; } })
                .FirstOrDefault(t => t.Name == "HistoryService");

            if (historyServiceType is not null)
            {
                var historyService = services.GetService(historyServiceType);
                if (historyService is not null)
                {
                    var loadMethod = historyServiceType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                        .FirstOrDefault(m =>
                            (m.Name.Contains("Get", StringComparison.OrdinalIgnoreCase) ||
                             m.Name.Contains("Load", StringComparison.OrdinalIgnoreCase) ||
                             m.Name.Contains("Search", StringComparison.OrdinalIgnoreCase)) &&
                            (m.GetParameters().Length == 0 ||
                             (m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(string))));

                    if (loadMethod is not null)
                    {
                        object?[] args = loadMethod.GetParameters().Length == 1 ? [string.Empty] : [];
                        object? rawResult = loadMethod.Invoke(historyService, args);
                        if (rawResult is Task task)
                        {
                            await task;
                            rawResult = task.GetType().GetProperty("Result")?.GetValue(task);
                        }

                        if (rawResult is IEnumerable sessionsEnum)
                        {
                            foreach (var session in sessionsEnum)
                            {
                                if (session is null) continue;
                                var mapped = MapSession(session, defaultRoot);
                                bool alreadyPresent = _allSessions.Any(s =>
                                    string.Equals(s.CardName, mapped.CardName, StringComparison.OrdinalIgnoreCase) &&
                                    Math.Abs((s.CompletedAtSortKey - mapped.CompletedAtSortKey).TotalSeconds) <= 5.0);

                                if (!alreadyPresent)
                                {
                                    _allSessions.Add(mapped);
                                }
                            }
                        }
                    }
                }
            }
        }
        catch { }

        _allSessions.Sort((a, b) => b.CompletedAtSortKey.CompareTo(a.CompletedAtSortKey));
        ApplyCardFilter();
    }

    private static HistorySessionDisplayItem MapSession(object session, string defaultRoot)
    {
        string rawPath = ReadString(session, "DestinationPath", "DestinationFolder", "FolderPath", "OutputPath", "TargetPath");
        string cardName = ReadString(session, "CardName", "DeviceName", "VolumeLabel", "Title");
        if (string.IsNullOrWhiteSpace(cardName))
        {
            cardName = ExtractCardNameFromPath(rawPath);
        }

        string cardFolder = ResolveCardDeviceFolder(rawPath, cardName, defaultRoot);

        DateTime? completedDt = ReadDateTime(session, "CompletedAt", "EndTime", "FinishedAt", "Timestamp", "CreatedAt", "StartedAt");
        if (completedDt is null && Directory.Exists(cardFolder))
        {
            try { completedDt = Directory.GetLastWriteTime(cardFolder); } catch { }
        }

        DateTime sortKey = completedDt ?? DateTime.MinValue;
        string completedText = completedDt.HasValue && completedDt.Value.Year >= 2000
            ? completedDt.Value.ToString("MMM d, yyyy • h:mm tt")
            : "Date unavailable";

        string rawStatus = ReadAnyAsString(session, "Status");
        string cleanStatus = FormatSessionStatus(rawStatus);

        var fileItems = new List<HistoryFileDisplayItem>();
        var filesObj = session.GetType().GetProperty("Files")?.GetValue(session)
                    ?? session.GetType().GetProperty("Items")?.GetValue(session)
                    ?? session.GetType().GetProperty("Entries")?.GetValue(session);

        if (filesObj is IEnumerable filesEnum)
        {
            foreach (var f in filesEnum)
            {
                if (f is null) continue;
                string fName = ReadString(f, "FileName", "Name", "RelativePath", "SourcePath");
                if (!string.IsNullOrWhiteSpace(fName))
                    fName = Path.GetFileName(fName);

                string fStatusRaw = ReadAnyAsString(f, "Status", "Outcome", "Result");
                fileItems.Add(new HistoryFileDisplayItem
                {
                    FileName = string.IsNullOrWhiteSpace(fName) ? "Unknown file" : fName,
                    StatusLabel = FormatFileStatus(fStatusRaw)
                });
            }
        }

        return new HistorySessionDisplayItem
        {
            CardName = cardName,
            StatusLabel = cleanStatus,
            CompletedAtSortKey = sortKey,
            CompletedDateText = completedText,
            CardFolderPath = cardFolder,
            Files = fileItems
        };
    }

    private static string ExtractCardNameFromPath(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return "Memory Card";

        var parts = rawPath.TrimEnd('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        for (int i = parts.Length - 1; i >= 0; i--)
        {
            if (parts[i] is not ("Photos" or "Videos" or "Sidecar" or "Sidecars" or "Media"))
                return parts[i];
        }
        return "Memory Card";
    }

    private static string ResolveCardDeviceFolder(string? rawPath, string cardName, string defaultRoot)
    {
        string candidate = string.IsNullOrWhiteSpace(rawPath) ? defaultRoot : rawPath.Trim();

        try
        {
            if (File.Exists(candidate) || (!Directory.Exists(candidate) && Path.HasExtension(candidate)))
            {
                candidate = Path.GetDirectoryName(candidate) ?? defaultRoot;
            }
        }
        catch { }

        string[] parts = candidate.TrimEnd('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 0 && !string.IsNullOrWhiteSpace(cardName))
        {
            var rebuild = new List<string>();
            foreach (var part in parts)
            {
                rebuild.Add(part);
                if (string.Equals(part, cardName.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    string matched = string.Join('\\', rebuild);
                    if (matched.EndsWith(':')) matched += "\\";
                    return matched;
                }
            }
        }

        string leaf = Path.GetFileName(candidate.TrimEnd('\\'));
        if (leaf is "Photos" or "Videos" or "Sidecar" or "Sidecars" or "Media")
        {
            string? parent = Path.GetDirectoryName(candidate.TrimEnd('\\'));
            if (!string.IsNullOrWhiteSpace(parent))
                return parent;
        }

        return candidate;
    }

    private static string FormatSessionStatus(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "Completed";

        return raw.Trim() switch
        {
            "Completed" or "CompletedWithWarnings" or "Success" => "Completed",
            "Cancelled" or "Canceled" => "Cancelled",
            "Failed" or "Error" => "Failed",
            _ => raw
        };
    }

    private static string FormatFileStatus(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "Copied";

        return raw.Trim() switch
        {
            "SkippedDuplicate" or "Skipped" or "Duplicate" => "Already backed up",
            "Copied" or "Success" or "Verified" or "Completed" => "Copied",
            "Renamed" => "Copied (renamed)",
            "Overwritten" => "Copied (overwritten)",
            "Failed" or "Error" => "Failed",
            _ => raw
        };
    }

    private void OnCardFilterTextChanged(object sender, TextChangedEventArgs e) =>
        ApplyCardFilter();

    private void ApplyCardFilter()
    {
        string query = (CardFilterBox.Text ?? string.Empty).Trim();
        var previouslySelected = SessionsListView.SelectedItem as HistorySessionDisplayItem;

        _filteredSessions.Clear();
        foreach (var item in _allSessions)
        {
            if (string.IsNullOrEmpty(query) ||
                item.CardName.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                _filteredSessions.Add(item);
            }
        }

        EmptyHistoryText.Visibility = _filteredSessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (previouslySelected is not null && _filteredSessions.Contains(previouslySelected))
        {
            SessionsListView.SelectedItem = previouslySelected;
        }
        else if (_filteredSessions.Count > 0)
        {
            SessionsListView.SelectedIndex = 0;
        }
        else
        {
            OpenFolderButton.IsEnabled = false;
            DetailHeaderPanel.Visibility = Visibility.Collapsed;
            FilesScrollViewer.Visibility = Visibility.Collapsed;
            NoSessionSelectedText.Visibility = Visibility.Visible;
        }
    }

    private void OnSessionSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SessionsListView.SelectedItem is not HistorySessionDisplayItem selected)
        {
            OpenFolderButton.IsEnabled = false;
            DetailHeaderPanel.Visibility = Visibility.Collapsed;
            FilesScrollViewer.Visibility = Visibility.Collapsed;
            NoSessionSelectedText.Visibility = Visibility.Visible;
            return;
        }

        OpenFolderButton.IsEnabled = true;
        DetailCardTitleText.Text = selected.CardName;
        DetailCompletedDateText.Text = $"Backed up on {selected.CompletedDateText}  •  {selected.CardFolderPath}";
        DetailFileSummaryText.Text = $"{selected.Files.Count} file(s)";

        FilesItemsControl.ItemsSource = selected.Files;
        FilesScrollViewer.ChangeView(null, 0, null, disableAnimation: true);

        NoSessionSelectedText.Visibility = Visibility.Collapsed;
        DetailHeaderPanel.Visibility = Visibility.Visible;
        FilesScrollViewer.Visibility = Visibility.Visible;
    }

    private async void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        if (SessionsListView.SelectedItem is not HistorySessionDisplayItem selected)
            return;

        string targetFolder = selected.CardFolderPath;

        if (!string.IsNullOrWhiteSpace(targetFolder) && Directory.Exists(targetFolder))
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{targetFolder}\"")
                {
                    UseShellExecute = true
                });
                return;
            }
            catch { }
        }

        var dialog = new ContentDialog
        {
            Title = "Folder Not Found",
            Content = $"The backup folder for \"{selected.CardName}\" could not be found at:\n{targetFolder}\n\nPerhaps you moved, renamed, or deleted it.",
            CloseButtonText = "OK",
            XamlRoot = XamlRoot
        };
        await dialog.ShowAsync();
    }

    private static string ReadString(object obj, params string[] names)
    {
        var type = obj.GetType();
        foreach (var name in names)
        {
            if (type.GetProperty(name)?.GetValue(obj) is string s && !string.IsNullOrWhiteSpace(s))
                return s;
        }
        return string.Empty;
    }

    private static string ReadAnyAsString(object obj, params string[] names)
    {
        var type = obj.GetType();
        foreach (var name in names)
        {
            var val = type.GetProperty(name)?.GetValue(obj);
            if (val is not null)
                return val.ToString() ?? string.Empty;
        }
        return string.Empty;
    }

    private static DateTime? ReadDateTime(object obj, params string[] names)
    {
        var type = obj.GetType();
        foreach (var name in names)
        {
            var val = type.GetProperty(name)?.GetValue(obj);
            if (val is DateTime dt)
                return dt;
            if (val is DateTimeOffset dto)
                return dto.LocalDateTime;
        }
        return null;
    }
}
