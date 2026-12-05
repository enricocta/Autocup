using Autocup.App.ViewModels;
using Autocup.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Autocup.App.Views;

public sealed partial class RulesPage : Page
{
    public RulesViewModel ViewModel { get; }

    public RulesPage()
    {
        ViewModel = ((App)Application.Current).Host.Services.GetRequiredService<RulesViewModel>();
        DataContext = ViewModel;
        InitializeComponent();
        SyncSelectorsFromViewModel();
    }

    private void SyncSelectorsFromViewModel()
    {
        var matchedPreset = false;
        foreach (ComboBoxItem item in LayoutPresetBox.Items)
        {
            if (string.Equals(item.Tag as string, ViewModel.FolderTemplate, StringComparison.OrdinalIgnoreCase))
            {
                LayoutPresetBox.SelectedItem = item;
                matchedPreset = true;
                break;
            }
        }
        if (!matchedPreset)
        {
            LayoutPresetBox.SelectedIndex = LayoutPresetBox.Items.Count - 1;
            CustomTemplateBox.Visibility = Visibility.Visible;
        }

        foreach (ComboBoxItem item in MediaFilterBox.Items)
        {
            if (string.Equals(item.Tag as string, ViewModel.SelectedBackupMode.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                MediaFilterBox.SelectedItem = item;
                break;
            }
        }

        foreach (ComboBoxItem item in DuplicateBox.Items)
        {
            if (string.Equals(item.Tag as string, ViewModel.SelectedDuplicatePolicy.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                DuplicateBox.SelectedItem = item;
                break;
            }
        }
    }

    private void OnLayoutPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LayoutPresetBox.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            if (tag == "CUSTOM")
            {
                CustomTemplateBox.Visibility = Visibility.Visible;
            }
            else
            {
                CustomTemplateBox.Visibility = Visibility.Collapsed;
                ViewModel.FolderTemplate = tag;
            }
        }
    }

    private void OnMediaFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MediaFilterBox.SelectedItem is ComboBoxItem item &&
            item.Tag is string tag &&
            Enum.TryParse<BackupMode>(tag, out var mode))
        {
            ViewModel.SelectedBackupMode = mode;
        }
    }

    private void OnDuplicateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DuplicateBox.SelectedItem is ComboBoxItem item &&
            item.Tag is string tag &&
            Enum.TryParse<DuplicatePolicy>(tag, out var policy))
        {
            ViewModel.SelectedDuplicatePolicy = policy;
        }
    }
}
