using System.Runtime.InteropServices;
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

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(nint hWnd, string text, string caption, uint type);

    public App()
    {
        UnhandledException += (_, e) =>
        {
            e.Handled = true;
            ReportFatalStartupError(e.Exception);
        };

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
        try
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
            try { watcher.Start(); } catch { }

            await dashboardVm.InitializeAsync();

            MainWindowInstance = new MainWindow();
            MainWindowInstance.Activate();
        }
        catch (Exception ex)
        {
            ReportFatalStartupError(ex);
        }
    }

    private static void ReportFatalStartupError(Exception ex)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Autocup");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "crash.log"), ex.ToString());
        }
        catch { }

        MessageBoxW(nint.Zero, ex.ToString(), "Autocup Startup Error", 0x00000010);
    }
}
