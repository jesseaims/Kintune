using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Kintune;

/// <summary>Conserva piccoli valori su questo PC, cifrati per l'utente Windows corrente.</summary>
internal static class LocalStore
{
    public const string LastFmKey = "lastfm.key";
    public const string ClientId = "spotify-client.id";
    public const string Session = "spotify-session.key";

    public const string Choices = "choices.dat";
    public const string Playlists = "playlists.dat";

    internal static string Folder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kintune");

    /// <summary>Porta con sé quanto salvato quando l'app aveva un altro nome.</summary>
    public static void MoveFrom(string oldName)
    {
        string old = Path.Combine(Path.GetDirectoryName(Folder)!, oldName);
        if (!Directory.Exists(old) || Directory.Exists(Folder)) return;
        try { Directory.Move(old, Folder); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Folder = old; }
    }

    public static string? Read(string name)
    {
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(
                File.ReadAllBytes(Path.Combine(Folder, name)), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException) { return null; }
    }

    /// <summary>Un valore vuoto cancella quello salvato.</summary>
    public static void Write(string name, string value)
    {
        string path = Path.Combine(Folder, name);
        if (value.Length == 0)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(path, ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));
    }

    /// <summary>Come <see cref="Write"/>, ma restituisce false se il valore non si può salvare.</summary>
    public static bool TryWrite(string name, string value)
    {
        try
        {
            Write(name, value);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException) { return false; }
    }
}
