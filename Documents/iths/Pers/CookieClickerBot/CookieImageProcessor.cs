using OpenCvSharp;

namespace CookieClickerBot;

public sealed record ImageMatch(int X, int Y, int Width, int Height, double Confidence);

internal sealed class CookieImageProcessor : IDisposable
{
    private readonly Mat _template;
    private readonly double _threshold;

    public CookieImageProcessor(string templatePath, double threshold)
    {
        if (!File.Exists(templatePath))
        {
            throw new FileNotFoundException("Golden-cookie template image was not found.", templatePath);
        }

        _template = Cv2.ImRead(templatePath, ImreadModes.Color);
        if (_template.Empty())
        {
            _template.Dispose();
            throw new InvalidDataException($"Could not decode template image '{templatePath}'.");
        }

        _threshold = threshold;
    }

    public IReadOnlyList<ImageMatch> FindMatches(byte[] screenshot)
    {
        using Mat image = Cv2.ImDecode(screenshot, ImreadModes.Color);
        if (image.Empty())
        {
            throw new InvalidDataException("The browser returned an unreadable screenshot.");
        }

        if (_template.Width > image.Width || _template.Height > image.Height)
        {
            throw new InvalidDataException(
                "The golden-cookie template is larger than the captured browser image."
            );
        }

        using Mat scores = new();
        Cv2.MatchTemplate(image, _template, scores, TemplateMatchModes.CCoeffNormed);

        List<ImageMatch> matches = new();
        for (int i = 0; i < 10; i++)
        {
            Cv2.MinMaxLoc(scores, out _, out double confidence, out _, out OpenCvSharp.Point location);
            if (!double.IsFinite(confidence) || confidence < _threshold)
            {
                break;
            }

            matches.Add(new ImageMatch(
                location.X,
                location.Y,
                _template.Width,
                _template.Height,
                confidence
            ));

            Cv2.Rectangle(
                scores,
                new Rect(location.X, location.Y, _template.Width, _template.Height),
                Scalar.All(-1),
                -1
            );
        }

        return matches;
    }

    public void Dispose() => _template.Dispose();
}
