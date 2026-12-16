using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Elektrum.App.ViewModels;
using Elektrum.App.Views;
using Elektrum.Core.Domain;
using Elektrum.Core.Market;
using Elektrum.Core.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Elektrum.App;

public partial class App : Application
{
    public IServiceProvider? Services { get; private set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var services = new ServiceCollection();
        services.AddSingleton(_ => new SettingsStore());
        services.AddSingleton(_ => new SpotPriceCacheStore());
        services.AddSingleton<ISpotPriceClient>(_ => new EleringSpotPriceClient());
        services.AddSingleton<ISpotPriceService, SpotPriceService>();
        services.AddSingleton<IBillCalculator, BillCalculator>();
        services.AddSingleton<SpotPricesViewModel>();
        services.AddSingleton<MainWindowViewModel>();
        Services = services.BuildServiceProvider();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow
            {
                DataContext = Services.GetRequiredService<MainWindowViewModel>()
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
