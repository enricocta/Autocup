using System.Reflection;
using Autocup.App.Services;
using Autocup.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Autocup.App.Views;

public sealed partial class SettingsPage : Page
{
    private sealed record DuplicateOption(string Label, DuplicatePolicy Policy);
    private sealed record DateStyleOption(string Label, string Format);

    private static readonly List<DuplicateOption> DuplicateOptions = BuildDuplicateOptions();

    private static readonly List<DateStyleOption> DateOptions =
    [
        new("YYYY-MM-DD (2026-12-06)", "yyyy-MM-dd"),
        new("DD-MM-YYYY (06-12-2026)", "dd-MM-yyyy"),
        new("MM-DD-YYYY (12-06-2026)", "MM-dd-yyyy"),
        new("YYYY-MM (2026-12)", "yyyy-MM"),
        new("MM-DD-YY (12-06-26)", "MM-dd-yy"),
        new("DD-MM-YY (06-12-26)", "dd-MM-yy")
    ];

    private bool _isInitializing = true;
    private DuplicatePolicy _selectedPolicy = DuplicatePolicy.Skip;
    private string _selectedDateFormat = "yyyy-MM-dd";

    public SettingsPage()
    {
        InitializeComponent();
        LoadSettings();
        _isInitializing = false;
    }

    private static List<DuplicateOption> BuildDuplicateOptions()
    {
        var list = new List<DuplicateOption>();
        foreach (var value in Enum.GetValues<DuplicatePolicy>())
        {
            string label = value.ToString() switch
            {
                "Skip" => "Skip existing identical files",
                "Rename" or "RenameWithSuffix" or "AutoRename" => "Rename new file with suffix (_1, _2)",
                "Overwrite" or "Replace" => "Overwrite existing file",
                var other => other
            };
            list.Add(new DuplicateOption(label, value));
        }
        return list;
    }

    private void LoadSettings()
    {
        var settings = ((App)Application.Current).Host.Services.GetRequiredService<SettingsService>();
        var rules = settings.CurrentRules;

        DestinationBox.Text = string.IsNullOrWhiteSpace(rules.DefaultDestinationRoot)
            ? @"D:\Backups"
            : rules.DefaultDestinationRoot;

        PromptBeforeBackupCheck.IsChecked = ReadRule(rules, false, "PromptBeforeBackup");
        AutoCreateFoldersCheck.IsChecked = ReadRule(rules, true, "AutoCreateFolders");
        VerifyChecksumCheck.IsChecked = rules.VerifyChecksum;
        MinimizeToTrayCheck.IsChecked = ReadRule(rules, true, "MinimizeToTrayOnClose");
        LaunchOnStartupCheck.IsChecked = ReadRule(rules, false, "LaunchOnStartup");

        string rawDateFmt = ReadRule(rules, "yyyy-MM-dd", "DateFormat", "SelectedDateFormat");
        _selectedDateFormat = MultiBackupManager.NormalizeDateFormat(rawDateFmt);
        var matchedDate = DateOptions.FirstOrDefault(o => string.Equals(o.Format, _selectedDateFormat, StringComparison.Ordinal))
                          ?? DateOptions[0];
        _selectedDateFormat = matchedDate.Format;
        SelectedDateStyleText.Text = matchedDate.Label;

        _selectedPolicy = ReadRule(rules, DuplicatePolicy.Skip, "DuplicatePolicy", "SelectedDuplicatePolicy");
        var matchedPolicy = DuplicateOptions.FirstOrDefault(o => o.Policy.Equals(_selectedPolicy)) ?? DuplicateOptions.First();
        _selectedPolicy = matchedPolicy.Policy;
        SelectedDuplicatePolicyText.Text = matchedPolicy.Label;

        RebuildDateMenu();
        RebuildDuplicateMenu();
    }

    private void RebuildDateMenu()
    {
        DateStyleFlyout.Items.Clear();
        foreach (var opt in DateOptions)
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = opt.Label,
                IsChecked = string.Equals(opt.Format, _selectedDateFormat, StringComparison.Ordinal),
                Tag = opt
            };
            item.Click += (s, _) =>
            {
                if (s is ToggleMenuFlyoutItem { Tag: DateStyleOption chosen })
                {
                    _selectedDateFormat = chosen.Format;
                    SelectedDateStyleText.Text = chosen.Label;
                    RebuildDateMenu();
                    SaveAllSettings();
                }
            };
            DateStyleFlyout.Items.Add(item);
        }
    }

    private void RebuildDuplicateMenu()
    {
        DuplicatePolicyFlyout.Items.Clear();
        foreach (var opt in DuplicateOptions)
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = opt.Label,
                IsChecked = opt.Policy.Equals(_selectedPolicy),
                Tag = opt
            };
            item.Click += (s, _) =>
            {
                if (s is ToggleMenuFlyoutItem { Tag: DuplicateOption chosen })
                {
                    _selectedPolicy = chosen.Policy;
                    SelectedDuplicatePolicyText.Text = chosen.Label;
                    RebuildDuplicateMenu();
                    SaveAllSettings();
                }
            };
            DuplicatePolicyFlyout.Items.Add(item);
        }
    }

    private void OnDropDownOpening(object? sender, object e)
    {
        if (sender is not MenuFlyout flyout)
            return;

        double width = flyout == DateStyleFlyout
            ? DateStyleButton.ActualWidth
            : DuplicatePolicyButton.ActualWidth;

        if (width > 40)
        {
            var presenterStyle = new Style(typeof(MenuFlyoutPresenter));
            presenterStyle.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, width));
            presenterStyle.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, width));
            flyout.MenuFlyoutPresenterStyle = presenterStyle;
        }
    }

    private void OnSettingChanged(object sender, RoutedEventArgs e)
    {
        if (!_isInitializing)
        {
            SaveAllSettings();
        }
    }

    private async void OnBrowseDestinationClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            if (MainWindow.Current is not null)
            {
                var hwnd = WindowNative.GetWindowHandle(MainWindow.Current);
                InitializeWithWindow.Initialize(picker, hwnd);
            }

            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null)
            {
                DestinationBox.Text = folder.Path;
                SaveAllSettings();
            }
        }
        catch { }
    }

    private void SaveAllSettings()
    {
        try
        {
            var settings = ((App)Application.Current).Host.Services.GetRequiredService<SettingsService>();
            var rules = settings.CurrentRules;

            rules.DefaultDestinationRoot = string.IsNullOrWhiteSpace(DestinationBox.Text)
                ? @"D:\Backups"
                : DestinationBox.Text.Trim();

            SetRule(rules, PromptBeforeBackupCheck.IsChecked == true, "PromptBeforeBackup");
            SetRule(rules, AutoCreateFoldersCheck.IsChecked == true, "AutoCreateFolders");
            rules.VerifyChecksum = VerifyChecksumCheck.IsChecked == true;
            SetRule(rules, MinimizeToTrayCheck.IsChecked == true, "MinimizeToTrayOnClose");
            SetRule(rules, LaunchOnStartupCheck.IsChecked == true, "LaunchOnStartup");
            SetRule(rules, _selectedDateFormat, "DateFormat", "SelectedDateFormat");
            SetRule(rules, _selectedPolicy, "DuplicatePolicy", "SelectedDuplicatePolicy");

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
