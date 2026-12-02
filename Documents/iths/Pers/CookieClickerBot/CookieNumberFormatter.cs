using System.Globalization;

namespace CookieClickerBot;

internal static class CookieNumberFormatter
{
    private static readonly string[] Suffixes =
    {
        "thousand",
        "million",
        "billion",
        "trillion",
        "quadrillion",
        "quintillion",
        "sextillion",
        "septillion",
        "octillion",
        "nonillion",
        "decillion",
        "undecillion",
        "duodecillion",
        "tredecillion",
        "quattuordecillion",
        "quindecillion",
        "sexdecillion",
        "septendecillion",
        "octodecillion",
        "novemdecillion",
        "vigintillion"
    };

    public static string Format(double value, int decimalPlaces = 0)
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        if (!double.IsFinite(value))
        {
            return value.ToString("G3", culture);
        }

        double magnitude = Math.Abs(value);
        if (magnitude < 1_000)
        {
            string format = decimalPlaces > 0 ? $"N{decimalPlaces}" : "N0";
            return value.ToString(format, culture);
        }

        int group = (int)Math.Floor(Math.Log10(magnitude) / 3);
        if (group > Suffixes.Length)
        {
            return value.ToString("0.##E+0", culture);
        }

        double scaled = value / Math.Pow(1_000, group);
        if (Math.Abs(scaled) >= 999.995 && group < Suffixes.Length)
        {
            group++;
            scaled /= 1_000;
        }

        if (group > Suffixes.Length)
        {
            return value.ToString("0.##E+0", culture);
        }

        return $"{scaled.ToString("0.##", culture)} {Suffixes[group - 1]}";
    }
}
