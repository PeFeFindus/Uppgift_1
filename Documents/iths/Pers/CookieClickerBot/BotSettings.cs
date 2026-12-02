using System.Text.Json;

namespace CookieClickerBot;

public enum WrinklerPopMode
{
    NextRecommendedPurchase,
    AfterMinutes,
    Never
}

public sealed record WrinklerPopSettings(WrinklerPopMode Mode, int Minutes)
{
    public static WrinklerPopSettings Default { get; } =
        new(WrinklerPopMode.NextRecommendedPurchase, 5);
}

public sealed class BotSettings
{
    public int ClicksPerBatch { get; set; } = 100;
    public WrinklerPopSettings WrinklerPop { get; set; } = WrinklerPopSettings.Default;
    public bool ImageDiagnosticsEnabled { get; set; }
    public string ImageTemplatePath { get; set; } = string.Empty;
    public double ImageMatchThreshold { get; set; } = 0.88;
    public int ImageCaptureIntervalSeconds { get; set; } = 2;
}

internal static class BotSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CookieClickerBot",
        "settings.json"
    );

    public static BotSettings Load()
    {
        if (!File.Exists(SettingsPath))
        {
            return new BotSettings();
        }

        try
        {
            BotSettings? settings = JsonSerializer.Deserialize<BotSettings>(
                File.ReadAllText(SettingsPath),
                JsonOptions
            );
            if (settings is null)
            {
                throw new InvalidDataException("The settings file is empty.");
            }

            Validate(settings);
            return settings;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(
                $"Could not read settings from '{SettingsPath}'.",
                ex
            );
        }
    }

    public static void Save(BotSettings settings)
    {
        Validate(settings);
        string directory = Path.GetDirectoryName(SettingsPath)!;
        Directory.CreateDirectory(directory);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings, JsonOptions));
    }

    private static void Validate(BotSettings settings)
    {
        if (settings.ClicksPerBatch is < 1 or > 1000)
        {
            throw new InvalidDataException("Clicks per batch must be between 1 and 1,000.");
        }

        if (settings.WrinklerPop is null ||
            !Enum.IsDefined(settings.WrinklerPop.Mode) ||
            settings.WrinklerPop.Minutes is not (1 or 5 or 10 or 15 or 30))
        {
            throw new InvalidDataException("Wrinkler pop settings are invalid.");
        }

        if (!double.IsFinite(settings.ImageMatchThreshold) ||
            settings.ImageMatchThreshold is < 0 or > 1)
        {
            throw new InvalidDataException("Image match threshold must be between 0 and 1.");
        }

        if (settings.ImageCaptureIntervalSeconds is < 1 or > 60)
        {
            throw new InvalidDataException("Image capture interval must be between 1 and 60 seconds.");
        }

        if (settings.ImageDiagnosticsEnabled &&
            string.IsNullOrWhiteSpace(settings.ImageTemplatePath))
        {
            throw new InvalidDataException(
                "Choose a golden-cookie template image to enable image diagnostics."
            );
        }
    }
}
