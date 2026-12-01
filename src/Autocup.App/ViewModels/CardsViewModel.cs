using System.Collections.ObjectModel;
using Autocup.Core.Abstractions;
using Autocup.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Autocup.App.ViewModels;

public sealed partial class CardsViewModel : ObservableObject
{
    private readonly IHistoryRepository _repository;

    public ObservableCollection<CardProfile> Profiles { get; } = [];

    [ObservableProperty] private CardProfile? _selectedProfile;
    [ObservableProperty] private string _statusMessage = string.Empty;

    public CardsViewModel(IHistoryRepository repository)
    {
        _repository = repository;
    }

    [RelayCommand]
    public async Task LoadProfilesAsync()
    {
        var list = await _repository.GetAllCardProfilesAsync(CancellationToken.None);
        Profiles.Clear();
        foreach (var item in list)
            Profiles.Add(item);

        SelectedProfile ??= Profiles.FirstOrDefault();
    }

    [RelayCommand]
    private async Task SaveSelectedProfileAsync()
    {
        if (SelectedProfile is null) return;
        await _repository.UpsertCardProfileAsync(SelectedProfile, CancellationToken.None);
        StatusMessage = $"Updated profile for {SelectedProfile.DisplayName}";
    }
}
