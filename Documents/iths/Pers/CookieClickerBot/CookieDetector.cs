using System.Text.Json;

namespace CookieClickerBot;

internal sealed record BrowserCookie(int Id, string Type);
internal sealed record BrowserWrinkler(int Id, double Payout);
internal sealed record BrowserDetectionResult(
    int ClicksPerformed,
    IReadOnlyList<BrowserCookie> Cookies,
    double CookieBank,
    double WrinklerPayout,
    IReadOnlyList<BrowserWrinkler> Wrinklers
);

internal sealed class CookieDetector : IDisposable
{
    private readonly CookieImageProcessor _imageProcessor;

    public CookieDetector(BotSettings settings)
    {
        _imageProcessor = new CookieImageProcessor(
            settings.ImageTemplatePath,
            settings.ImageMatchThreshold
        );
    }

    public IReadOnlyList<ImageMatch> Detect(byte[] screenshot) =>
        _imageProcessor.FindMatches(screenshot);

    public static BrowserDetectionResult ParseBrowserState(JsonElement state)
    {
        int clicks = GetRequiredProperty(state, "clicks", "bot result").GetInt32();
        double cookieBank = GetRequiredProperty(state, "cookieBank", "bot result").GetDouble();
        double wrinklerPayout = GetRequiredProperty(
            state,
            "wrinklerPayout",
            "bot result"
        ).GetDouble();

        List<BrowserCookie> cookies = new();
        foreach (JsonElement cookie in GetRequiredProperty(
            state,
            "cookies",
            "bot result"
        ).EnumerateArray())
        {
            cookies.Add(new BrowserCookie(
                GetRequiredProperty(cookie, "id", "golden-cookie result").GetInt32(),
                GetRequiredProperty(cookie, "type", "golden-cookie result").GetString()
                    ?? throw new InvalidOperationException(
                        "Cookie Clicker returned a golden cookie without a type."
                    )
            ));
        }

        List<BrowserWrinkler> wrinklers = new();
        foreach (JsonElement wrinkler in GetRequiredProperty(
            state,
            "wrinklers",
            "bot result"
        ).EnumerateArray())
        {
            wrinklers.Add(new BrowserWrinkler(
                GetRequiredProperty(wrinkler, "id", "wrinkler result").GetInt32(),
                GetRequiredProperty(wrinkler, "payout", "wrinkler result").GetDouble()
            ));
        }

        return new BrowserDetectionResult(
            clicks,
            cookies,
            cookieBank,
            wrinklerPayout,
            wrinklers
        );
    }

    private static JsonElement GetRequiredProperty(
        JsonElement element,
        string propertyName,
        string context)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement value))
        {
            throw new InvalidOperationException(
                $"Opera response is missing '{propertyName}' in {context}."
            );
        }

        return value;
    }

    public void Dispose() => _imageProcessor.Dispose();
}
