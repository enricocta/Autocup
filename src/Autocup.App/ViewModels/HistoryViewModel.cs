using System.Collections.ObjectModel;
using System.Diagnostics;
using Autocup.Core.Abstractions;
using Autocup.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Autocup.App.ViewModels;

public sealed partial class HistoryViewModel : ObservableObject
{
    private readonly IHistoryRepository _repository;

    public ObservableCollection<BackupSessionRecord> Sessions { get; } = [];

    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private BackupSessionRecord? _selectedSession;

    public HistoryViewModel(IHistoryRepository repository)
    {
        _repository = repository;
    }

    [RelayCommand]
    public async Task SearchAsync()
    {
        var results = await _repository.SearchSessionsAsync(SearchQuery, null, CancellationToken.None);
        Sessions.Clear();
        foreach (var s in results)
            Sessions.Add(s);

        SelectedSession ??= Sessions.FirstOrDefault();
    }

    [RelayCommand]
    private void OpenDestinationFolder(string? folderPath)
    {
        if (!string.IsNullOrWhiteSpace(folderPath) && Directory.Exists(folderPath))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = folderPath,
                UseShellExecute = true
            });
        }
    }
}
