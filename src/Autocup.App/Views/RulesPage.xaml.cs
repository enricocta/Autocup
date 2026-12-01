using Autocup.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Autocup.App.Views;

public sealed partial class RulesPage : Page
{
    public RulesViewModel ViewModel { get; }

    public RulesPage()
    {
        InitializeComponent();
        ViewModel = ((App)Application.Current).Host.Services.GetRequiredService<RulesViewModel>();
    }
}
