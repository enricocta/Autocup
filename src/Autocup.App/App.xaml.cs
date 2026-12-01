using Autocup.App.Services;
using Autocup.App.ViewModels;
using Autocup.Core.Abstractions;
using Autocup.Core.Services;
using Autocup.Infrastructure.Hardware;
using Autocup.Infrastructure.Persistence;
using Autocup.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.UI.Xaml;

namespace Autocup.App;

public partial class App : Application
{
    public IHost Host { get; }
    public static MainWindow? MainWindowInstance { get; private set; }

    public App()
    {
        InitializeComponent();

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appDir = Path.Combine(localAppData, "Autocup");
        Directory.CreateDirectory(appDir);
        var dbPath = Path.Combine(appDir, "autocup.db");

        Host = Microsoft.Extensions.Hosting.Host.CreateDefaultBuilder()
            .ConfigureServices((_, services) =>
            {
                services.AddDbContextFactory<AutocupDbContext>(options =>
                    options.UseSqlite($"Data Source={dbPath}"));

                services.AddSingleton<PathTemplateEngine>();
                services.AddSingleton<IHistoryRepository, SqliteHistoryRepository>();
                services.AddSingleton<ISafeVolumeService, SafeVolumeService>();
                services.AddSingleton<IngestionOrchestrator>();
                services.AddSingleton<WindowsDriveWatcher>();
                services.AddSingleton<SettingsService>();
                services.AddSingleton<CardPromptNotificationService>();

                services.AddSingleton<DashboardViewModel>();
                services.AddSingleton<RulesViewModel>();
                services.AddSingleton<CardsViewModel>();
                services.AddSingleton<HistoryViewModel>();
                services.AddSingleton<SettingsViewModel>();
            })
            .Build();
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var settingsService = Host.Services.GetRequiredService<SettingsService>();
        await settingsService.LoadAsync();

        var dbFactory = Host.Services.GetRequiredService<IDbContextFactory<AutocupDbContext>>();
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            await db.Database.EnsureCreatedAsync();
        }

        var toastService = Host.Services.GetRequiredService<CardPromptNotificationService>();
        toastService.Register();

        var watcher = Host.Services.GetRequiredService<WindowsDriveWatcher>();
        var dashboardVm = Host.Services.GetRequiredService<DashboardViewModel>();
        watcher.CardInserted += dashboardVm.OnCardInserted;
        watcher.CardRemoved += dashboardVm.OnCardRemoved;
        watcher.Start();

        await dashboardVm.InitializeAsync();

        MainWindowInstance = new MainWindow();
        MainWindowInstance.Activate();
    }
}
