using System.Globalization;

namespace PictureMobver.App.Localization;

// Язык берётся из Windows. Чтобы задать вручную, запишите код (en, ru, de)
// в %AppData%\PictureMobver\language.txt и перезапустите программу.
internal static class LanguageSetup
{
    public static void Apply()
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.ApplicationData), "PictureMobver", "language.txt");
            if (!File.Exists(path)) return;
            var code = File.ReadAllText(path).Trim();
            if (code.Length == 0) return;
            var culture = CultureInfo.GetCultureInfo(code);
            CultureInfo.DefaultThreadCurrentUICulture = culture;
            CultureInfo.CurrentUICulture = culture;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CultureNotFoundException)
        {
            System.Diagnostics.Trace.TraceWarning($"Language setting ignored: {e.Message}");
        }
    }
}
