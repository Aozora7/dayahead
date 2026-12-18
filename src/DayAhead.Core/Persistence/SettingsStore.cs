using System.Text.Json;
using System.Text.Json.Serialization;
using DayAhead.Core.Models;

namespace DayAhead.Core.Persistence;

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private readonly string _settingsFilePath;
    private readonly string? _legacySettingsFilePath;

    public SettingsStore(string? settingsFilePath = null)
    {
        if (!string.IsNullOrWhiteSpace(settingsFilePath))
        {
            _settingsFilePath = settingsFilePath;
        }
        else
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            _settingsFilePath = Path.Combine(localAppData, "DayAhead", "settings.json");
            _legacySettingsFilePath = Path.Combine(localAppData, "Elektrum", "settings.json");
        }
    }

    public AppSettings Load()
    {
        try
        {
            var pathToRead = File.Exists(_settingsFilePath)
                ? _settingsFilePath
                : (!string.IsNullOrWhiteSpace(_legacySettingsFilePath) && File.Exists(_legacySettingsFilePath)
                    ? _legacySettingsFilePath
                    : null);

            if (pathToRead is null)
                return new AppSettings { Billing = BillingSettings.CreateDefault() };

            var json = File.ReadAllText(pathToRead);
            var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            if (loaded.Billing is null || loaded.Billing.Products.Count == 0)
            {
                loaded = loaded with { Billing = BillingSettings.CreateDefault() };
            }
            return loaded;
        }
        catch
        {
            return new AppSettings { Billing = BillingSettings.CreateDefault() };
        }
    }

    public void Save(AppSettings settings)
    {
        var dir = Path.GetDirectoryName(_settingsFilePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(_settingsFilePath, json);
    }
}
