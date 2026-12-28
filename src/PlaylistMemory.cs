using System.Net;
using System.Text.Json;

namespace Kintune;

/// <summary>Quali brani già noti Custom Shuffle non deve proporre.</summary>
internal sealed record Exclusions(bool Liked, bool Playlists, bool Played);

/// <summary>
/// I brani presenti nelle playlist dell'account, come URI e come chiavi <see cref="Names.Track"/>.
/// Li ricorda sul PC, cifrati: si rileggono solo le playlist cambiate.
/// </summary>
internal sealed class PlaylistMemory(SpotifyClient spotify)
{
    private sealed record Entry(string Snapshot, string[] Songs);

    // Spotify non apre alle app le playlist di altri: per questa sessione non si richiedono più.
    private readonly HashSet<string> closed = new(StringComparer.Ordinal);

    public async Task<HashSet<string>> ReadAsync(Func<Task<SpotifySession>> session, Action<int, int> progress, CancellationToken cancellation)
    {
        var playlists = (await spotify.ReadPlaylistsAsync(await session(), cancellation)).DistinctBy(playlist => playlist.Id).ToArray();
        var remembered = Load();
        var current = new Dictionary<string, Entry>(StringComparer.Ordinal);
        var songs = new HashSet<string>(StringComparer.Ordinal);
        var changed = new List<PlaylistSummary>();
        foreach (var playlist in playlists)
        {
            if (closed.Contains(playlist.Id!)) continue;
            if (playlist.Snapshot.Length > 0 && remembered.TryGetValue(playlist.Id!, out var entry) && entry.Snapshot == playlist.Snapshot)
            {
                current[playlist.Id!] = entry;
                songs.UnionWith(entry.Songs);
            }
            else changed.Add(playlist);
        }

        try
        {
            for (int index = 0; index < changed.Count; index++)
            {
                progress(index + 1, changed.Count);
                var playlist = changed[index];
                var own = new HashSet<string>(StringComparer.Ordinal);
                try
                {
                    for (int offset = 0; ; offset += SpotifyClient.TrackPage)
                    {
                        var (found, more) = await spotify.ReadSongKeysAsync(await session(), playlist.Id!, offset, cancellation);
                        own.UnionWith(found);
                        if (!more) break;
                    }
                }
                catch (SpotifyException error) when (error.Status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                {
                    closed.Add(playlist.Id!);
                    continue;
                }
                songs.UnionWith(own);
                if (playlist.Snapshot.Length > 0) current[playlist.Id!] = new Entry(playlist.Snapshot, own.ToArray());
            }
        }
        finally
        {
            // Anche se ci si ferma a metà, le playlist già lette non vanno rilette.
            if (changed.Count > 0 || current.Count != remembered.Count) Store(JsonSerializer.Serialize(current));
        }
        return songs;
    }

    public void Forget()
    {
        closed.Clear();
        Store("");
    }

    private static Dictionary<string, Entry> Load()
    {
        try
        {
            return LocalStore.Read(LocalStore.Playlists) is { Length: > 0 } text &&
                JsonSerializer.Deserialize<Dictionary<string, Entry?>>(text) is { } entries
                ? entries.Where(entry => entry.Value is { Snapshot: not null, Songs: not null }).ToDictionary(entry => entry.Key, entry => entry.Value!, StringComparer.Ordinal)
                : [];
        }
        catch (JsonException) { return []; }
    }

    // Se il disco non collabora si rilegge tutto la prossima volta: la generazione può continuare.
    private static void Store(string value) => LocalStore.TryWrite(LocalStore.Playlists, value);
}
