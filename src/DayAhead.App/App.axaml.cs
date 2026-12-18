using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DayAhead.App.ViewModels;
using DayAhead.App.Views;
using DayAhead.Core.Domain;
using DayAhead.Core.Market;
using DayAhead.Core.Parsing;
using DayAhead.Core.Persistence;
using DayAhead.Core.Providers;
using DayAhead.Core.Providers.Elektrum;
using Microsoft.Extensions.DependencyInjection;

namespace DayAhead.App;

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
        services.AddSingleton(_ => new ForecastCacheStore());
        services.AddSingleton<ISpotPriceClient>(_ => new EleringSpotPriceClient());
        services.AddSingleton<ISpotPriceService, SpotPriceService>();
        services.AddSingleton<IBalticForecastClient>(_ => new BalticForecastClient());
        services.AddSingleton<IPriceForecastService, PriceForecastService>();
        services.AddSingleton<IElectricityProvider, ElektrumProvider>();
        services.AddSingleton<ProviderRegistry>();
        services.AddSingleton<UsageFileLoader>();
        services.AddSingleton<IBillCalculator>(sp => sp.GetRequiredService<ProviderRegistry>().DefaultProvider.BillCalculator);
        services.AddSingleton<SpotPricesViewModel>();
        services.AddSingleton<PriceForecastViewModel>();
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
