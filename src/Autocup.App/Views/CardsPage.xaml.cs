using Autocup.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Autocup.App.Views;

public sealed partial class CardsPage : Page
{
    public CardsViewModel ViewModel { get; }

    public CardsPage()
    {
        InitializeComponent();
        ViewModel = ((App)Application.Current).Host.Services.GetRequiredService<CardsViewModel>();
        Loaded += async (_, _) => await ViewModel.LoadProfilesAsync();
    }
}
