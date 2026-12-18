# DayAhead — Agent Guide

DayAhead is a local-first Windows desktop application for analyzing electricity usage exports (`.xlsx`), visualizing consumption and Nord Pool spot price distributions, calculating itemized electricity bills, and comparing alternative electricity products over time. Built with **C# / .NET 10 + Avalonia UI 12**, following the same stack and visual conventions as `D:\Code\tally`.

---

## Automated QA & Git Hygiene (CRITICAL)

- **Build & Test Gate:** After completing any set of code changes, you MUST run `dotnet build` and `dotnet test` in the terminal (use `-c Release` if a Debug instance of `DayAhead.exe` is currently running). Fix all compiler warnings, nullable warnings, Avalonia XAML/compiled-binding warnings, and test failures immediately and re-run to verify.
- **Privacy & Git Safety:** `/data/` contains real personal Elektrum `.xlsx` exports for local testing and is ignored by `.gitignore`. **NEVER commit `/data/`, EIC codes, meter numbers, personal invoice PDFs/screenshots, or copy personal usage/billing data into source files, docs, or tests.** (`docs/screenshot.png` intentionally shows anonymized summary charts for the README with no EIC/meter/local path exposed.) Integration tests that optionally read `data/` must skip gracefully when absent.
- **No Visual Studio / No C++ Build Tools:** Keep the project buildable purely from PowerShell/CLI (`dotnet build`, `dotnet test`, `dotnet run`, `.\publish.ps1`) using the `.NET 10 SDK`. Do **not** enable `PublishAot`.

---

## Solution Structure & Tech Stack

- **Projects (`DayAhead.sln`):**
  - `src/DayAhead.Core` (`net10.0`) — Pure .NET class library (models, provider abstractions `IElectricityProvider` / `IUsageFileParser` / `ProviderRegistry`, built-in `Providers/Elektrum/` OpenXML parser and bill calculator, `UsageFileLoader`, usage analytics, spot price service, JSON settings & cache stores). Zero Avalonia dependency.
  - `src/DayAhead.App` (`net10.0`, `WinExe`, `AssemblyName=DayAhead`) — Avalonia 12 desktop executable with DI, views, ViewModels, custom `CartesianChartCard`, dark theme styles, drag-and-drop file/folder import, and original DayAhead icon assets (`Assets/icon.ico`, `Assets/icon.png`).
  - `tests/DayAhead.Tests` (`net10.0`, xUnit) — Unit tests using synthetic OpenXML workbooks plus an optional local-fixture integration test for `data/`.
  - `publish.ps1` — Cleans old release outputs and publishes a compressed self-contained single-file `publish\DayAhead.exe`.
- **Runtime & UI:**
  - **.NET 10** (`net10.0`), strict C# (`<Nullable>enable</Nullable>`, `<ImplicitUsings>enable</ImplicitUsings>`).
  - **Avalonia UI 12.2** (`Avalonia.Desktop`, `Avalonia.Themes.Fluent`, `Avalonia.Fonts.Inter`, `Avalonia.Controls.DataGrid`). Note: in Avalonia 12, use `PlaceholderText` (not obsolete `Watermark`) on `TextBox`, and `e.DataTransfer` (`DataFormat.File` / `TryGetFiles()`) on `DragEventArgs`.
  - **MVVM:** `CommunityToolkit.Mvvm` (`[ObservableObject]`, `[ObservableProperty]`, `[RelayCommand]`). Keep code-behind minimal (file/folder pickers and drag-and-drop handlers in `MainWindow.axaml.cs`).
  - **Compiled Bindings:** `<AvaloniaUseCompiledBindingsByDefault>true</AvaloniaUseCompiledBindingsByDefault>` is enabled; declare `x:DataType` on every View and `DataTemplate`.
  - **Charts:** `LiveChartsCore.SkiaSharpView.Avalonia` (LiveCharts2) wrapped in `CartesianChartCard`, supporting both discrete index hover (`TooltipProvider`, `BarHighlight` / `LineCrosshair`) and continuous numeric X-axis snapping (`ContinuousTooltipProvider` + `SnapX`).
  - **Theme:** Dark mode forced (`RequestedThemeVariant="Dark"`), matching Tally's palette (`#141517` canvas, `#1A1B1E` surface, `#25262B` elevated, `#373A40` border, `#1791E8` brand, `#12B886` teal, `#7950F2` violet, `#DFA638` amber). `TextBox` and `ComboBox` both use `MinHeight="34"` and `Padding="10,6"` for uniform alignment.

---

## Provider Architecture & Parsing Invariants

- **Extensible Providers (`DayAhead.Core.Providers`):** Each electricity provider implements `IElectricityProvider` (`IUsageFileParser` + `IBillCalculator` + default billing settings & distribution presets) and is registered in `ProviderRegistry` (`App.axaml.cs`). `UsageFileLoader` (`LoadDirectory`, `LoadFiles`, `LoadPaths`) routes candidate files across registered providers and sorts parsed months chronologically.
- **Pure OpenXML Reader (`ElektrumExcelParser`):** Uses `System.IO.Compression.ZipArchive` + `System.Xml.Linq.XDocument` with zero third-party Excel NuGet dependencies. Resolves the second worksheet via `xl/workbook.xml` + `xl/_rels/workbook.xml.rels` (never hardcodes internal XML paths without fallback).
- **Sheet 2 Layout (`Detalizēts cenas aprēķins`):**
  - Header row contains `Objekta EIC`, `Datums, laiks`, `Patēriņš, kWh`, `NPS biržas cena`, `Aprēķinātā maksa`. Files that do not match this schema (or lack a 2nd sheet) are skipped gracefully by `UsageFileLoader` (temporary `~$*.xlsx` lock files are ignored silently).
  - Summary rows (`Kopsumma`, `Cena bez tirdzniecības pakalpojuma`) are parsed separately as metadata and never treated as usage intervals.
- **Period-Ending Timestamps:** Timestamps (`dd.MM.yyyy HH:mm`) represent the **end** of each metering interval. Always compute `PeriodStart = PeriodEnd.AddMinutes(-intervalMinutes)` (auto-detected as 15 or 60 minutes). For example, `01.01.2026 00:00` has `PeriodStart = 31.12.2025 23:45` and belongs to `2025-12`, hour `23`.
- **Month Attribution:** Filenames typically reflect the billing month (e.g. `2026-01.xlsx` contains December 2025 consumption). Canonical `MonthKey` (`YYYY-MM`) is always derived from the majority `PeriodStart` month in the data.
- **Negative Spot Prices & DST:**
  - Nord Pool prices can be negative; never clamp prices to `>= 0`.
  - Daylight Saving Time produces 23-hour (92×15m) spring-forward days and 25-hour (100×15m) fall-back days. `UsageAnalytics.AggregateToClockHours` chunks repeated `(Date, Hour)` intervals by `60 / DurationMinutes` so the repeated DST hour is counted as two separate clock hours rather than double consumption.
- **Excel Prices Are Excl. VAT:** `NPS biržas cena` and `Aprēķinātā maksa` in Elektrum exports are always **excluding VAT** and **excluding trading/distribution fees**.

---

## Billing Rules & Invoice Structure (NON-NEGOTIABLE)

All rates stored in `BillingSettings` and `ProductRatePeriod` are **excluding VAT** (`EUR`), matching Elektrum invoices. VAT (`VatRatePercent`, default `21%`) is applied once to the monthly taxable subtotal.

### Exact Per-Month Calculation (`ElektrumBillCalculator` / `IBillCalculator`)
Each monthly invoice is composed of 5 line items, each rounded individually to 2 decimal places (`MidpointRounding.AwayFromZero`) before summing:

1. **Electricity (`Elektroenerģija`):**
   - `ProductPricingKind.Spot`: `Round2(month.TotalSpotCostEur)`
   - `ProductPricingKind.Fixed`: `Round2(month.TotalKwh * rate.FixedPriceEurPerKwh)`
2. **Distribution Delivery (`Maksa par elektroenerģijas piegādi`):**
   - `Round2(month.TotalKwh * settings.DistributionDeliveryEurPerKwh)`
3. **Distribution Capacity (`Maksa par jaudas uzturēšanu`):**
   - `Round2(Math.Max(16, settings.Amperage) * settings.CapacityRatePerAmpEur)`
   - Sadales tīkls bills a **minimum of 16 A** even if the physical fuse is smaller.
4. **Product Monthly Fee (`Mēneša maksa`):**
   - `Round2(rate.MonthlyFeeEur)`
5. **Product Trading Service Fee (`Maksa par tirdzniecības pakalpojumu`):**
   - `Round2(month.TotalKwh * rate.TradingFeeEurPerKwh)`

Then:
- `SubtotalExclVatEur = Round2(Electricity + Delivery + Capacity + MonthlyFee + TradingFee)`
- `VatAmountEur = Round2(SubtotalExclVatEur * (VatRatePercent / 100.0))`
- `TotalInclVatEur = Round2(SubtotalExclVatEur + VatAmountEur)`
- **Multi-Month Periods:** Always sum the individual rounded monthly bills so the combined total matches the exact sum of the monthly invoices.

### Effective-Dated & Consumption-Tiered Rate Resolution
Every `ElectricityProduct` owns a list of `ProductRatePeriod` entries with `EffectiveFrom` (`YYYY-MM`) and `MinKwh` (`double`):
1. Find the latest `EffectiveFrom <= monthKey` (falling back to the earliest date if all entries are later).
2. Among entries sharing that `EffectiveFrom`, pick the highest `MinKwh <= monthlyKwh`.

This single model handles both mid-year rate changes (e.g. *Izdevīgais* changing twice per year) and monthly consumption tiers (e.g. *Dinamiskais* tiered monthly & trading fees).

---

## Finding Products, Tariffs & Rate History

When updating default rates, adding new Latvian electricity products, or researching historical tariff changes:

1. **VAT Conversion Discipline (CRITICAL):**
   - Consumer-facing pages on `elektrum.lv` usually quote prices **including 21% VAT** (`ar PVN`).
   - Regulated tariff tables on `sadalestikls.lv` and line items on Elektrum invoices are quoted **excluding VAT** (`bez PVN`).
   - **Always convert incl.-VAT prices to excl.-VAT (`priceInclVat / 1.21`) before storing them as defaults in `BillingSettings.CreateDefault()`.** Note the incl.-VAT equivalent in `ProductRatePeriod.Notes` for clarity.

2. **Elektrum Products (`elektrum.lv`):**
   - **Elektrum Dinamiskais** (Nord Pool spot, open-ended household plan):
     - Pricing is tiered by monthly consumption (as of 2025–2026):
       - `0 – 49.99 kWh`: `€2.07/mo` excl. VAT (`€2.50` incl. VAT), `€0.00000/kWh` trading fee
       - `50 – 149.99 kWh`: `€1.65/mo` excl. VAT (`€2.00` incl. VAT), `€0.01238/kWh` excl. VAT (`€0.01498` incl. VAT)
       - `150 – 399.99 kWh`: `€1.24/mo` excl. VAT (`€1.50` incl. VAT), `€0.01238/kWh` excl. VAT (`€0.01498` incl. VAT)
       - `400+ kWh`: `€0.83/mo` excl. VAT (`€1.00` incl. VAT), `€0.01238/kWh` excl. VAT (`€0.01498` incl. VAT)
     - Search query tip: `site:elektrum.lv "Elektrum Dinamiskais" "mēneša maksa" "tirdzniecības pakalpojuma"`.
   - **Fixed / Semi-Fixed Products (*Elektrum Izdevīgais*, *Elektrum Stabilais*, *Elektrum Ekonomiskais*):**
     - `elektrum.lv` generally does not publish a single static historical table for fixed products—offers depend on consumption tier (e.g. *Izdevīgais 200*, *Izdevīgais 600*) and signing date, and *Izdevīgais* rates can be adjusted up to twice per calendar year with 30 days' notice.
     - Useful sources for current/recent list estimates: `elektrum.lv` product pages, press releases, `energija24.lv`, and Latvian consumer news portals (`lvportals.lv`, `delfi.lv`, `lsm.lv`).
     - Always mark researched fixed-product defaults as editable estimates in `Notes` so the user knows to substitute their exact contract offers or historical rate-change emails.

3. **AS "Sadales tīkls" Distribution Tariffs (`sadalestikls.lv`):**
   - Household connections use 0.4 kV low-voltage tariffs (`Pamata-1` for regular residences, `Speciālais-1` for low/seasonal consumption):
     - **Pamata-1** (effective 2024–2026, excl. VAT): delivery `€0.03962/kWh`; capacity `€0.34/A/mo` (1F) or `€0.82/A/mo` (3F).
     - **Speciālais-1** (effective 2024–2026, excl. VAT): delivery `€0.07925/kWh`; capacity `€0.16/A/mo` (1F) or `€0.37/A/mo` (3F).
   - Search query tip: `site:sadalestikls.lv "Pamata-1" OR "Speciālais-1" tarifs jaudas uzturēšanu`.
   - Note: Sadales tīkls periodically revises tariff structures (e.g. planned 2027 updates); if distribution tariffs change across the user's multi-year dataset, consider extending `BillingSettings` with effective-dated distribution periods using the same `EffectiveFrom` pattern as `ProductRatePeriod`.

4. **Settings Persistence & Backward Compatibility:**
   - Stored in `%LocalApplicationData%\DayAhead\settings.json` (`camelCase` JSON, string enum values), with one-time read fallback to legacy `%LocalApplicationData%\Elektrum\settings.json`.
   - Never break deserialization of existing `settings.json` files when adding fields—provide sensible defaults on new properties and keep **Reset Defaults** working cleanly in the **Rates & Products** tab.
