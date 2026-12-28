using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Kintune.Lang;

namespace Kintune;

internal sealed record SavedTrack(string Uri, string Title, string Artist);
internal enum PlaylistMode { LikedOnly, Mixed }
internal sealed record RankedTrack(string Uri, string Title, string Artist, Say Reason, double Score, bool IsSaved = true);
internal sealed record DiscoveryInput(IReadOnlyList<string> Artists, IReadOnlySet<string> KnownTracks);
internal sealed record PlaylistResult(IReadOnlyList<RankedTrack> Tracks, int Saved, int Ignored, int Plays,
    PlaylistMode Mode = PlaylistMode.LikedOnly, DiscoveryInput? Discovery = null);
internal sealed record Play(string Uri, DateTimeOffset Time, int Duration, string Artist, string Title, bool Skipped);

internal static partial class PlaylistEngine
{
    [GeneratedRegex(@"\Aspotify:track:[a-zA-Z0-9]{22}\z")]
    internal static partial Regex TrackUri();

    [GeneratedRegex(@"\A(?:Streaming_History_(?:Audio|Video).*|endsong_\d+)\.json\z", RegexOptions.IgnoreCase)]
    private static partial Regex HistoryName();

    private const int MinimumDuration = 10_000;

    public static PlaylistResult Generate(IReadOnlyList<string> historyFiles, string libraryFile, string? genresFile,
        int period, int max, CancellationToken cancellation, PlaylistMode mode = PlaylistMode.LikedOnly)
    {
        var (library, ignored) = ReadLibrary(libraryFile, mode == PlaylistMode.Mixed);
        var genres = ReadGenres(genresFile);
        var history = new Dictionary<(string Uri, DateTimeOffset Time, int Duration), Play>();
        var latest = DateTimeOffset.MinValue;
        var known = mode == PlaylistMode.Mixed ? library.Keys.ToHashSet(StringComparer.Ordinal) : null;
        ReadHistory(historyFiles, cancellation, (uri, time, duration, row) =>
        {
            known?.Add(uri);
            if (time > latest) latest = time;
            if (duration < MinimumDuration) return;
            string artist = Text(row, "master_metadata_album_artist_name");
            string title = Text(row, "master_metadata_track_name");
            bool skipped = row.TryGetProperty("skipped", out var skip) && skip.ValueKind == JsonValueKind.True;
            var signature = (uri, time, duration);
            if (!history.TryGetValue(signature, out var previous) || (previous.Artist.Length == 0 && artist.Length > 0))
                history[signature] = new Play(uri, time, duration, artist, title, skipped);
        });
        if (history.Count == 0)
            throw Fault(T("La cronologia non contiene ascolti musicali validi di almeno 10 secondi.", "The history has no valid music plays of at least 10 seconds."));

        DateTimeOffset start = period == 0 || latest.UtcTicks < TimeSpan.FromDays(period).Ticks
            ? DateTimeOffset.MinValue : latest.ToUniversalTime().AddDays(-period);
        var trackWeights = new Dictionary<string, double>();
        var artistWeights = new Dictionary<string, double>();
        var genreWeights = new Dictionary<string, double>();
        var metadata = new Dictionary<string, Play>();
        var artistNames = new Dictionary<string, string>();
        int plays = 0;
        foreach (Play play in history.Values)
        {
            cancellation.ThrowIfCancellationRequested();
            if (mode == PlaylistMode.Mixed || play.Time >= start)
            {
                if (!metadata.TryGetValue(play.Uri, out var previous) || previous.Artist.Length == 0)
                    metadata[play.Uri] = play;
            }
            if (play.Time < start) continue;
            plays++;
            string artistName = play.Artist.Length > 0 ? play.Artist : library.GetValueOrDefault(play.Uri)?.Artist ?? "";
            string artist = Key(artistName);
            double weight = Math.Min(play.Duration / 180_000d, 1.5) * (play.Skipped ? .5 : 1);
            Add(trackWeights, play.Uri, weight);
            if (artist.Length > 0)
            {
                Add(artistWeights, artist, weight);
                artistNames.TryAdd(artist, artistName);
            }
            if (genres.TryGetValue(artist, out var tags))
                foreach (string genre in tags)
                    Add(genreWeights, genre, weight / tags.Count);
        }

        double trackMax = MaxLog(trackWeights);
        double artistMax = MaxLog(artistWeights);
        double genreMax = MaxLog(genreWeights);
        var liked = new List<RankedTrack>();
        var similar = new List<RankedTrack>();
        IEnumerable<SavedTrack> candidates = library.Values;
        if (mode == PlaylistMode.Mixed)
        {
            candidates = candidates.Concat(metadata.Values.Where(play => !library.ContainsKey(play.Uri))
                .Select(play => new SavedTrack(play.Uri, play.Title, play.Artist)));
        }
        foreach (SavedTrack track in candidates)
        {
            cancellation.ThrowIfCancellationRequested();
            var fallback = metadata.GetValueOrDefault(track.Uri);
            string title = track.Title.Length > 0 ? track.Title : fallback?.Title ?? "";
            string artist = track.Artist.Length > 0 ? track.Artist : fallback?.Artist ?? "";
            string artistKey = Key(artist);
            double direct = Score(trackWeights, track.Uri, trackMax);
            double related = Score(artistWeights, artistKey, artistMax);
            var tags = genres.GetValueOrDefault(artistKey)?
                .Where(tag => genreWeights.ContainsKey(tag)).ToArray() ?? [];
            double genre = tags.Select(tag => Score(genreWeights, tag, genreMax)).DefaultIfEmpty().Max();
            double score = .55 * direct + .30 * related + .15 * genre;
            if (score <= 0) continue;
            Say reason = direct > 0 ? T("Ascoltato nel periodo", "Played in this period") : related > 0 ? T("Artista ascoltato", "Artist you play") : T("Genere affine", "Related genre");
            if (tags.Length > 0) reason += " · " + string.Join(", ", tags);
            bool saved = library.ContainsKey(track.Uri);
            (saved ? liked : similar).Add(new RankedTrack(track.Uri, title.Length > 0 ? title : T("Brano senza titolo", "Untitled track"),
                artist, reason, score, saved));
        }
        var likedRanked = Sort(liked).Take(max).ToArray();
        if (mode == PlaylistMode.LikedOnly)
            return new PlaylistResult(likedRanked, library.Count, ignored, plays);

        var similarRanked = Sort(similar).Take(max).ToArray();
        var seeds = artistWeights.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => artistNames[pair.Key]).Take(6).ToArray();
        return new PlaylistResult(Mix(likedRanked, similarRanked, max), library.Count, ignored, plays, mode,
            new DiscoveryInput(seeds, known!));
    }

    public static PlaylistResult WithCatalog(PlaylistResult preview, IEnumerable<RankedTrack> catalog, int max)
    {
        if (preview.Mode != PlaylistMode.Mixed) return preview;
        var liked = preview.Tracks.Where(track => track.IsSaved).ToArray();
        var extras = catalog.Where(track => !track.IsSaved && preview.Discovery?.KnownTracks.Contains(track.Uri) != true)
            .Concat(preview.Tracks.Where(track => !track.IsSaved))
            .DistinctBy(track => track.Uri).Take(max).ToArray();
        return preview with { Tracks = Mix(liked, extras, max) };
    }

    private static IOrderedEnumerable<RankedTrack> Sort(IEnumerable<RankedTrack> ranked) =>
        ranked.OrderByDescending(row => row.Score)
            .ThenBy(row => row.Title, StringComparer.Create(CultureInfo.GetCultureInfo("it-IT"), false))
            .ThenBy(row => row.Uri, StringComparer.Ordinal);

    private static IReadOnlyList<RankedTrack> Mix(IReadOnlyList<RankedTrack> liked,
        IReadOnlyList<RankedTrack> similar, int max)
    {
        int similarTarget = max > 1 ? Math.Max(1, max / 3) : liked.Count > 0 ? 0 : 1;
        int likedCount = Math.Min(liked.Count, max - Math.Min(similarTarget, similar.Count));
        int similarCount = Math.Min(similar.Count, max - likedCount);
        var selected = new List<RankedTrack>(likedCount + similarCount);
        int nextLiked = 0;
        int nextSimilar = 0;
        while (nextLiked < likedCount || nextSimilar < similarCount)
        {
            for (int i = 0; i < 2 && nextLiked < likedCount; i++) selected.Add(liked[nextLiked++]);
            if (nextSimilar < similarCount) selected.Add(similar[nextSimilar++]);
        }
        return selected;
    }

    private static (Dictionary<string, SavedTrack>, int) ReadLibrary(string path, bool allowEmpty)
    {
        var tracks = new Dictionary<string, SavedTrack>();
        int ignored = 0;
        bool found = false;
        ReadDocuments(path, name => name.Equals("YourLibrary.json", StringComparison.OrdinalIgnoreCase),
            Say.Same("YourLibrary.json"), (root, _) =>
            {
                if (found) throw Fault(T("Lo ZIP contiene più copie della libreria. Scegli un solo YourLibrary.json.", "The ZIP has more than one copy of the library. Choose a single YourLibrary.json."));
                found = true;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("tracks", out var rows) ||
                    rows.ValueKind != JsonValueKind.Array)
                    throw Fault(T("Scegli YourLibrary.json con l’elenco dei brani salvati.", "Choose the YourLibrary.json that lists your saved tracks."));
                foreach (var row in rows.EnumerateArray())
                {
                    string uri = Text(row, "uri");
                    if (!TrackUri().IsMatch(uri)) { ignored++; continue; }
                    tracks[uri] = new SavedTrack(uri, Text(row, "track"), Text(row, "artist"));
                }
            });
        if (tracks.Count == 0 && !allowEmpty)
            throw Fault(T("La libreria non contiene brani salvati con un link Spotify valido.", "The library has no saved tracks with a valid Spotify link."));
        return (tracks, ignored);
    }

    /// <summary>I brani ascoltati per almeno 10 secondi, come URI e come chiavi <see cref="Names.Track"/>.</summary>
    public static HashSet<string> ReadPlayed(IReadOnlyList<string> historyFiles, CancellationToken cancellation)
    {
        var played = new HashSet<string>(StringComparer.Ordinal);
        ReadHistory(historyFiles, cancellation, (uri, _, duration, row) =>
        {
            if (duration < MinimumDuration || !played.Add(uri)) return;
            string artist = Text(row, "master_metadata_album_artist_name");
            string title = Text(row, "master_metadata_track_name");
            if (artist.Length > 0 && title.Length > 0) played.Add(Names.Track(title, artist));
        });
        return played;
    }

    private static void ReadHistory(IReadOnlyList<string> historyFiles, CancellationToken cancellation,
        Action<string, DateTimeOffset, int, JsonElement> read)
    {
        foreach (var file in historyFiles)
        {
            ReadDocuments(file, name => HistoryName().IsMatch(name), T("della cronologia estesa", "extended history"), (root, name) =>
            {
                if (root.ValueKind != JsonValueKind.Array)
                    throw Fault(T($"Il file {name} non è una cronologia estesa.", $"The file {name} is not an extended history."));

                bool recognized = root.GetArrayLength() == 0;
                foreach (var row in root.EnumerateArray())
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (row.ValueKind != JsonValueKind.Object) continue;
                    recognized |= row.TryGetProperty("ms_played", out _) || row.TryGetProperty("spotify_track_uri", out _);
                    string uri = Text(row, "spotify_track_uri");
                    if (!TrackUri().IsMatch(uri) ||
                        !DateTimeOffset.TryParse(Text(row, "ts"), CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal, out var time) ||
                        !row.TryGetProperty("ms_played", out var ms) ||
                        ms.ValueKind != JsonValueKind.Number || !ms.TryGetInt32(out int duration) || duration < 0)
                        continue;
                    read(uri, time, duration, row);
                }
                if (!recognized) throw Fault(T($"Il file {name} non è una cronologia estesa.", $"The file {name} is not an extended history."));
            });
        }
    }

    private static Dictionary<string, HashSet<string>> ReadGenres(string? path)
    {
        var tags = new Dictionary<string, HashSet<string>>();
        if (path is null) return tags;
        ReadDocuments(path, _ => false, T("dei generi", "genres"), (root, _) =>
        {
            Say error = T("Nel JSON dei generi, associa ogni artista a un elenco di nomi di genere.", "In the genres JSON, map each artist to a list of genre names.");
            if (root.ValueKind != JsonValueKind.Object) throw Fault(error);
            foreach (var artist in root.EnumerateObject())
            {
                string name = Key(artist.Name);
                if (name.Length == 0 || artist.Value.ValueKind != JsonValueKind.Array)
                    throw Fault(error);
                var genres = new HashSet<string>();
                foreach (var genre in artist.Value.EnumerateArray())
                {
                    string tag = genre.ValueKind == JsonValueKind.String ? Key(genre.GetString() ?? "") : "";
                    if (tag.Length == 0) throw Fault(error);
                    genres.Add(tag);
                }
                tags[name] = genres;
            }
        });
        return tags;
    }

    private static void ReadDocuments(string path, Func<string, bool> matches, Say category,
        Action<JsonElement, string> read)
    {
        if (!Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var file = File.OpenRead(path);
            ReadJson(file, Path.GetFileName(path), read);
            return;
        }

        using var archive = ZipFile.OpenRead(path);
        var entries = archive.Entries.Where(entry => matches(entry.Name)).ToArray();
        if (entries.Length == 0)
            throw Fault(T($"Nessun file {category.It} in {Path.GetFileName(path)}.", $"No {category.En} file in {Path.GetFileName(path)}."));
        foreach (var entry in entries)
        {
            using var input = entry.Open();
            ReadJson(input, entry.Name, read);
        }
    }

    private static void ReadJson(Stream stream, string name, Action<JsonElement, string> read)
    {
        try
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            using var document = JsonDocument.Parse(reader.ReadToEnd());
            read(document.RootElement, name);
        }
        catch (JsonException error)
        {
            throw Fault(T($"JSON non valido in {name}.", $"Invalid JSON in {name}."), error);
        }
    }

    internal static string TrackUrl(string uri) => "https://open.spotify.com/track/" + uri["spotify:track:".Length..];

    private static string Text(JsonElement row, string property) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";

    private static string Key(string value) => string.Join(" ", value.Normalize(NormalizationForm.FormKC)
        .ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static void Add(Dictionary<string, double> weights, string key, double weight) =>
        weights[key] = weights.GetValueOrDefault(key) + weight;

    private static double MaxLog(Dictionary<string, double> weights) =>
        Math.Log(1 + weights.Values.DefaultIfEmpty().Max());

    private static double Score(Dictionary<string, double> weights, string key, double max) =>
        max == 0 ? 0 : Math.Log(1 + weights.GetValueOrDefault(key)) / max;
}



