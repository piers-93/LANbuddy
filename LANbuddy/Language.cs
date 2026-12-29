global using static LANbuddy.Language;

namespace LANbuddy;

internal static class Language
{
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LANbuddy");
    private static readonly string Preference = Path.Combine(Folder, "language.txt");
    internal static bool English { get; private set; } = Load();
    internal static string T(string de, string en) => English ? en : de;

    private static bool Load()
    {
        try { return File.Exists(Preference) && File.ReadAllText(Preference).Trim() == "en"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static bool SetLanguage(bool english)
    {
        English = english;
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Preference, english ? "en" : "de");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
