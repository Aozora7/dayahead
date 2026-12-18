# DayAhead

An independent, local-first Windows desktop application for analyzing electricity consumption exports, visualizing Nord Pool day-ahead spot prices, calculating itemized electricity bills, and comparing electricity plans over time.

![DayAhead Dashboard](docs/screenshot.png)

## Features

- **Usage & Charts**
  - Continuous consumption distribution across Nord Pool spot prices (€/kWh, excl. VAT)
  - Continuous distribution of clock hours across hourly average load (kW)
  - Time-of-day usage profile (`00:00 – 23:00`) with daily average and total kWh modes
  - Monthly and daily trends for consumption (kWh), spot cost (€), and weighted average price (€/kWh)
  - DST-aware 15-minute and 60-minute interval aggregation (supports negative spot prices and 23h/25h DST transitions)
- **Bills & Product Comparison**
  - Monthly and multi-month itemized invoice breakdown (electricity, distribution delivery & capacity, monthly fee, trading fee, VAT)
  - Side-by-side comparison of spot and fixed-rate electricity plans, including effective-dated rate changes and consumption tiers
- **Live Day-Ahead Spot Prices**
  - Fetches 15-minute Nord Pool day-ahead prices for Latvia (LV) from the public [Elering](https://dashboard.elering.ee/) API with local caching for today and tomorrow
  - Switch between **Raw**, **Incl. VAT**, and **Incl. VAT + Fees** pricing modes and locate the cheapest consecutive consumption windows
- **Baltic Price Forecast**
  - Fetches 7-day hourly spot price forecasts for **LV**, **EE**, and **LT** from [`nordpool-predict-baltics`](https://github.com/Aozora7/nordpool-predict-baltics) with per-zone local caching
  - Toggle between **48h / 7 Days / All** horizons and **Raw / Incl. VAT / Incl. VAT + Fees** modes, overlay actual spot prices where available, inspect cheapest 3-hour windows, and review daily summaries and spike-risk drivers
- **Flexible File Import**
  - **Open Folder…** to load an entire directory of exports
  - **Add Files…** to append individual export files
  - **Drag & Drop** files or folders anywhere onto the application window
  - **Clear** loaded files and reset the workspace at any time

## Supported Providers & Extensibility

DayAhead separates file parsing and provider-specific billing rules behind `IElectricityProvider`, `IUsageFileParser`, and `IBillCalculator` in [`DayAhead.Core`](src/DayAhead.Core):

- **Built-in:** `Elektrum (Latvia)` — parses `.xlsx` usage exports (pure OpenXML via `ZipArchive` + `XDocument`, zero external Excel dependencies) and includes Sadales tīkls (`Pamata-1`, `Speciālais-1`) distribution presets and editable plan defaults (*Elektrum Dinamiskais*, *Elektrum Izdevīgais*, *Elektrum Stabilais*).
- **Adding another provider:** Implement `IElectricityProvider` (pairing an `IUsageFileParser` for your export format with an `IBillCalculator` for invoice rules) in `src/DayAhead.Core/Providers/<ProviderName>/` and register it with `ProviderRegistry` in [`App.axaml.cs`](src/DayAhead.App/App.axaml.cs).

## Building & Running

Requires the **.NET 10 SDK** on Windows (no Visual Studio or C++ build tools needed).

```powershell
# Build and run unit tests
dotnet build
dotnet test

# Run the desktop application
dotnet run --project src/DayAhead.App
```

To publish a self-contained single-file executable (`publish\DayAhead.exe`):

```powershell
.\publish.ps1
```

Settings and spot price cache are stored locally under `%LocalApplicationData%\DayAhead\`.

## Tech Stack

- **.NET 10** (`C#`, nullable enabled)
- **Avalonia UI 12** (`Avalonia.Desktop`, `Avalonia.Controls.DataGrid`, compiled bindings)
- **CommunityToolkit.Mvvm**
- **LiveCharts2** (`LiveChartsCore.SkiaSharpView.Avalonia`)
- **xUnit**

## License

[MIT](LICENSE)
