using System;
using System.Windows.Forms;

namespace CookieClickerBot;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        try
        {
            Application.Run(new MainForm());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(
                $"Could not load Cookie Clicker Bot settings: {ex.Message}",
                "Startup error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error
            );
        }
    }
}
