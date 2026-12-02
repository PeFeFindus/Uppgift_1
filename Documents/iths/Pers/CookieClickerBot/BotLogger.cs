using System.Diagnostics;

namespace CookieClickerBot;

internal sealed class BotLogger
{
    private readonly object _sync = new();
    private readonly string _logPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CookieClickerBot",
        "logs",
        "bot.log"
    );

    public event Action<string>? EntryWritten;

    public void Info(string message) => Write("INFO", message, null);

    public void Warning(string message) => Write("WARN", message, null);

    public void Error(string message, Exception? exception = null) =>
        Write("ERROR", message, exception);

    private void Write(string level, string message, Exception? exception)
    {
        string entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {level}: {message}";
        if (exception is not null)
        {
            entry += $"{Environment.NewLine}{exception}";
        }

        Trace.WriteLine(entry);
        lock (_sync)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_logPath)!);
                File.AppendAllText(_logPath, entry + Environment.NewLine);
            }
            catch (IOException ex)
            {
                Trace.WriteLine($"Unable to write bot log file '{_logPath}': {ex}");
            }
            catch (UnauthorizedAccessException ex)
            {
                Trace.WriteLine($"Unable to write bot log file '{_logPath}': {ex}");
            }
        }

        EntryWritten?.Invoke(exception is null
            ? $"{level}: {message}"
            : $"{level}: {message} ({exception.GetType().Name}: {exception.Message})");
    }
}
