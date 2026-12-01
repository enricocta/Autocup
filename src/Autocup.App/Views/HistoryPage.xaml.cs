using Autocup.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Autocup.App.Views;

public sealed partial class HistoryPage : Page
{
    public HistoryViewModel ViewModel { get; }

    public HistoryPage()
    {
        InitializeComponent();
        ViewModel = ((App)Application.Current).Host.Services.GetRequiredService<HistoryViewModel>();
        Loaded += async (_, _) => await ViewModel.SearchAsync();
    }
}
