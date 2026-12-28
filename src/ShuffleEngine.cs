using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Kintune.Lang;

namespace Kintune;

internal sealed record ShuffleTrack(string Uri, string Title, IReadOnlyList<string> Artists, Say? Reason = null)
{
    /// <summary>Artisti scelti da cui arriva il brano; vuoto se il brano è stato scelto direttamente.</summary>
    public IReadOnlyList<string> Sources { get; init; } = [];
    public double Strength { get; init; } = 1;
    /// <summary>Indirizzo della copertina su Spotify; vuoto se manca.</summary>
    public string Cover { get; init; } = "";
    public string Lead => Sources.Count > 0 ? Sources[0] : Artists[0];
    public string Second => Sources.Count > 1 ? Sources[1] : "";
    public string Artist => string.Join(", ", Artists);
}

/// <summary>Brano affine suggerito da Deezer o Last.fm, ancora da ritrovare su Spotify.</summary>
internal sealed record Suggestion(string Title, string Artist, double Score, Say Reason)
{
    public IReadOnlyList<string> Sources { get; init; } = [];
}

/// <summary>Chiede a Deezer (senza chiave) e, se c'è una chiave, a Last.fm quali brani sono affini.</summary>
internal sealed class AffinityClient(HttpClient http)
{
    // Deezer accetta 50 richieste ogni 5 secondi.
    private static readonly TimeSpan Pace = TimeSpan.FromMilliseconds(110);
    private DateTime nextRequest = DateTime.MinValue;

    public async Task<long?> FindArtistAsync(string title, string artist, CancellationToken cancellation)
    {
        string name = Names.Key(artist);
        string track = Names.Clean(title).Replace('"', ' ');
        string quoted = artist.Replace('"', ' ');
        foreach (var item in await DeezerAsync($"search/track?limit=10&q={Uri.EscapeDataString($"artist:\"{quoted}\" track:\"{track}\"")}", cancellation))
            if (item.TryGetProperty("artist", out var credit) && Names.Key(Text(credit, "name")) == name) return Id(credit);
        foreach (var item in await DeezerAsync($"search/artist?limit=10&q={Uri.EscapeDataString(artist)}", cancellation))
            if (Names.Key(Text(item, "name")) == name) return Id(item);
        return null;
    }

    public async Task<IReadOnlyList<(long Id, string Name)>> RelatedAsync(long artist, CancellationToken cancellation) =>
        (await DeezerAsync($"artist/{artist}/related?limit=20", cancellation))
            .Select(item => (Id(item), Text(item, "name"))).Where(item => item.Item1 > 0 && item.Item2.Length > 0).ToArray();

    public Task<IReadOnlyList<(string Title, string Artist)>> RadioAsync(long artist, CancellationToken cancellation) =>
        TracksAsync($"artist/{artist}/radio?limit=50", cancellation);

    public Task<IReadOnlyList<(string Title, string Artist)>> TopAsync(long artist, int limit, CancellationToken cancellation) =>
        TracksAsync($"artist/{artist}/top?limit={limit}", cancellation);

    public async Task<IReadOnlyList<(string Title, string Artist, double Match)>> LastFmSimilarAsync(string title, string artist,
        string key, CancellationToken cancellation)
    {
        string url = "https://ws.audioscrobbler.com/2.0/?method=track.getsimilar&autocorrect=1&limit=100&format=json" +
            $"&artist={Uri.EscapeDataString(artist)}&track={Uri.EscapeDataString(Names.Clean(title))}&api_key={Uri.EscapeDataString(key)}";
        using var response = await http.GetAsync(url, cancellation);
        var root = await response.Content.ReadFromJsonAsync<JsonElement>(cancellation);
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var error))
        {
            // 6 = brano sconosciuto a Last.fm: non è un guasto.
            if (error.ValueKind == JsonValueKind.Number && error.GetInt32() == 6) return [];
            throw Fault(T("Last.fm ha rifiutato la richiesta.", "Last.fm rejected the request."));
        }
        response.EnsureSuccessStatusCode();
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("similartracks", out var similar) ||
            similar.ValueKind != JsonValueKind.Object || !similar.TryGetProperty("track", out var rows) ||
            rows.ValueKind != JsonValueKind.Array) return [];
        return rows.EnumerateArray().Select(row =>
        {
            string name = row.TryGetProperty("artist", out var credit) ? Text(credit, "name") : "";
            double match = !row.TryGetProperty("match", out var value) ? 0 :
                value.ValueKind == JsonValueKind.Number ? value.GetDouble() :
                double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ? parsed : 0;
            return (Text(row, "name"), name, Math.Clamp(match, 0, 1));
        }).Where(row => row.Item1.Length > 0 && row.name.Length > 0).ToArray();
    }

    private async Task<IReadOnlyList<(string Title, string Artist)>> TracksAsync(string path, CancellationToken cancellation) =>
        (await DeezerAsync(path, cancellation))
            .Select(item => (Text(item, "title"), item.TryGetProperty("artist", out var credit) ? Text(credit, "name") : ""))
            .Where(item => item.Item1.Length > 0 && item.Item2.Length > 0).ToArray();

    private async Task<JsonElement[]> DeezerAsync(string path, CancellationToken cancellation)
    {
        for (int attempt = 0; ; attempt++)
        {
            var wait = nextRequest - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, cancellation);
            nextRequest = DateTime.UtcNow + Pace;
            using var response = await http.GetAsync("https://api.deezer.com/" + path, cancellation);
            response.EnsureSuccessStatusCode();
            var root = await response.Content.ReadFromJsonAsync<JsonElement>(cancellation);
            if (root.ValueKind != JsonValueKind.Object) return [];
            if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
            {
                // Deezer segnala il limite di richieste con codice 4 e stato HTTP 200.
                bool quota = error.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.Number && code.GetInt32() == 4;
                if (!quota) return [];
                if (attempt == 3) throw new HttpRequestException("Deezer ha limitato le richieste.");
                await Task.Delay(TimeSpan.FromSeconds(2 + attempt), cancellation);
                continue;
            }
            return root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array
                ? data.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object).ToArray() : [];
        }
    }

    private static long Id(JsonElement item) =>
        item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out long value) ? value : 0;

    private static string Text(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";
}

/// <summary>
/// Una generazione di Custom Shuffle. Resta viva dopo l'anteprima, così può fornire i rimpiazzi dei brani tolti.
/// </summary>
internal sealed class ShuffleRun
{
    internal const int MaxArtists = 40;
    private const int LastFmSeedsPerArtist = 10;

    private sealed class Group(string name, double weight)
    {
        public string Name { get; } = name;
        public double Weight { get; } = weight;
        public int Taken;
        public Queue<Suggestion> Ready = new();
        public List<Suggestion> Deferred { get; } = [];
    }

    private sealed record Pick(Group Group, Suggestion Suggestion, string Artist, bool Own);

    private readonly List<Group> groups = [];
    private readonly HashSet<string> used = new(StringComparer.Ordinal);
    private readonly HashSet<string> usedUris = new(StringComparer.Ordinal);
    private readonly HashSet<string> seedArtists = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> perArtist = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Pick> accepted = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Pick> removed = new(StringComparer.Ordinal);
    private readonly bool excludeLiked;
    private readonly IReadOnlySet<string> known;
    private readonly int artistCap;
    private readonly int ownCap;
    private int ownTaken;
    private bool relaxed;

    /// <summary>Artisti scelti per cui nessun servizio ha trovato affinità.</summary>
    public List<string> Unmatched { get; } = [];
    /// <summary>Artisti scelti le cui affinità sono tutte tra i brani da escludere.</summary>
    public List<string> AllKnown { get; } = [];
    public int SkippedArtists { get; private set; }
    public bool LastFmFailed { get; private set; }

    private ShuffleRun(int count, bool excludeLiked, IReadOnlySet<string> known)
    {
        this.excludeLiked = excludeLiked;
        this.known = known;
        artistCap = count <= 20 ? 2 : 3;
        ownCap = Math.Max(1, count / 5);
    }

    /// <param name="known">Brani da non proporre: URI e chiavi <see cref="Names.Track"/>.</param>
    public static async Task<ShuffleRun> CreateAsync(AffinityClient affinity, IReadOnlyList<ShuffleTrack> seeds, int count,
        bool excludeLiked, IReadOnlySet<string> known, string? lastFmKey, Random random, Action<int, int> progress, CancellationToken cancellation)
    {
        var run = new ShuffleRun(count, excludeLiked, known);
        foreach (var seed in seeds)
        {
            run.usedUris.Add(seed.Uri);
            foreach (string artist in seed.Artists)
            {
                run.used.Add(Names.Track(seed.Title, artist));
                run.seedArtists.Add(Names.Key(artist));
            }
        }

        var artists = seeds.Where(seed => seed.Artists.Count > 0).GroupBy(seed => Names.Key(seed.Artists[0]))
            .Select(group => group.ToArray()).OrderByDescending(group => group.Length).ThenBy(_ => random.Next()).ToArray();
        run.SkippedArtists = Math.Max(0, artists.Length - MaxArtists);
        artists = artists.Take(MaxArtists).ToArray();
        double total = artists.Sum(group => group.Length);

        var pools = new List<(Group Group, Dictionary<string, Suggestion> Pool)>();
        Exception? failure = null;
        for (int index = 0; index < artists.Length; index++)
        {
            progress(index + 1, artists.Length);
            var own = artists[index];
            var group = new Group(own[0].Artists[0], own.Length / total);
            var pool = new Dictionary<string, Suggestion>(StringComparer.Ordinal);
            bool heard = false;
            void Offer(string title, string artist, double score, Say reason)
            {
                string key = Names.Track(title, artist);
                if (run.used.Contains(key)) return;
                if (known.Contains(key))
                {
                    heard = true;
                    return;
                }
                if (!pool.TryGetValue(key, out var previous) || previous.Score < score)
                    pool[key] = new Suggestion(title, artist, score, reason);
            }

            try { await CollectDeezerAsync(affinity, own, group, (int)Math.Ceiling(count * group.Weight), known.Count > 0, Offer, cancellation); }
            catch (Exception error) when (IsNetwork(error, cancellation)) { failure = error; }

            if (lastFmKey is not null && !run.LastFmFailed)
            {
                try
                {
                    foreach (var seed in own.OrderBy(_ => random.Next()).Take(LastFmSeedsPerArtist))
                        foreach (var (title, artist, match) in await affinity.LastFmSimilarAsync(seed.Title, seed.Artists[0], lastFmKey, cancellation))
                            Offer(title, artist, .6 + .6 * match, T($"Affine a “{seed.Title}”", $"Related to “{seed.Title}”"));
                }
                catch (Exception error) when (IsNetwork(error, cancellation)) { run.LastFmFailed = true; }
            }

            if (pool.Count == 0) (heard ? run.AllKnown : run.Unmatched).Add(group.Name);
            else pools.Add((group, pool));
        }
        if (pools.Count == 0)
            throw Fault(failure is not null
                ? T("Deezer non è raggiungibile. Controlla la connessione e riprova.", "Can’t reach Deezer. Check your connection and try again.")
                : run.AllKnown.Count > 0
                ? T("I brani affini trovati sono tutti tra quelli esclusi. Aggiungi canzoni di altri artisti o spegni un’esclusione.", "All the related tracks found are among the excluded ones. Pick songs by other artists or turn off an exclusion.")
                : T("Non ho trovato affinità per i brani scelti. Prova ad aggiungerne altri.", "No related music found for your picks. Try adding more."));

        // Un brano affine a più artisti scelti passa davanti; un po' di caso rende diversa ogni generazione.
        var shared = pools.SelectMany(entry => entry.Pool.Keys.Select(key => (key, entry.Group)))
            .GroupBy(entry => entry.key).ToDictionary(entry => entry.Key, entry => entry.Select(item => item.Group).ToArray());
        foreach (var (group, pool) in pools)
        {
            group.Ready = new Queue<Suggestion>(pool.Select(entry =>
            {
                var fans = shared[entry.Key].OrderByDescending(fan => fan.Weight).Take(3).ToArray();
                double bonus = fans.Length > 1 ? .4 : 0;
                Say reason = fans.Length > 1
                    ? T("Affine a ", "Related to ") + string.Join(", ", fans.Select(fan => fan.Name))
                    : entry.Value.Reason;
                return entry.Value with { Score = entry.Value.Score + bonus + random.NextDouble() * .3, Reason = reason,
                    Sources = fans.Select(fan => fan.Name).ToArray() };
            }).OrderByDescending(suggestion => suggestion.Score));
            run.groups.Add(group);
        }
        return run;
    }

    private static async Task CollectDeezerAsync(AffinityClient affinity, ShuffleTrack[] seeds, Group group, int quota, bool deeper,
        Action<string, string, double, Say> offer, CancellationToken cancellation)
    {
        if (await affinity.FindArtistAsync(seeds[0].Title, seeds[0].Artists[0], cancellation) is not { } id) return;
        string own = Names.Key(group.Name);
        Say reason = T("Simile a ", "Similar to ") + group.Name;

        var radio = await affinity.RadioAsync(id, cancellation);
        for (int i = 0; i < radio.Count; i++)
            offer(radio[i].Title, radio[i].Artist, .8 - .3 * i / radio.Count,
                Names.Key(radio[i].Artist) == own ? T("Altro brano di ", "More from ") + group.Name : reason);

        var related = await affinity.RelatedAsync(id, cancellation);
        // Se molti brani sono da escludere, cerca tra più artisti e oltre i loro successi.
        int artists = Math.Min(related.Count, Math.Clamp(deeper ? quota * 2 : quota, 4, 20));
        if (artists == 0) return;
        int top = deeper ? 50 : Math.Clamp(quota * 3 / artists, 10, 50);
        for (int i = 0; i < artists; i++)
        {
            var tracks = await affinity.TopAsync(related[i].Id, top, cancellation);
            for (int j = 0; j < tracks.Count; j++)
                offer(tracks[j].Title, tracks[j].Artist, .9 - .4 * i / artists - .2 * j / tracks.Count, reason);
        }
    }

    /// <summary>Aggiunge fino a <paramref name="count"/> brani; ne trova meno solo se le affinità sono esaurite.</summary>
    public async Task FindAsync(SpotifyClient spotify, Func<Task<SpotifySession>> session, int count,
        Action<ShuffleTrack> onTrack, CancellationToken cancellation)
    {
        int found = 0;
        while (found < count)
        {
            var batch = new List<Pick>();
            while (batch.Count < Math.Min(10, count - found) && Next() is { } pick) batch.Add(pick);
            if (batch.Count == 0) return;

            var pending = new HashSet<Pick>(batch);
            try
            {
                var matches = new List<(Pick Pick, ShuffleTrack Track)>();
                foreach (var pick in batch)
                {
                    var track = await spotify.FindTrackAsync(await session(), pick.Suggestion.Title, pick.Suggestion.Artist, cancellation);
                    if (track is not null && usedUris.Add(track.Uri) && !IsKnown(track)) matches.Add((pick, track));
                }
                bool[] saved = excludeLiked && matches.Count > 0
                    ? await spotify.CheckSavedAsync(await session(), matches.Select(match => match.Track.Uri), cancellation)
                    : new bool[matches.Count];
                for (int i = 0; i < matches.Count; i++)
                {
                    if (saved[i]) continue;
                    var (pick, track) = matches[i];
                    pending.Remove(pick);
                    accepted[track.Uri] = pick;
                    found++;
                    onTrack(track with { Reason = pick.Suggestion.Reason, Sources = pick.Suggestion.Sources,
                        Strength = Math.Clamp(pick.Suggestion.Score / 1.6, 0, 1) });
                }
            }
            finally
            {
                foreach (var pick in pending) Release(pick);
            }
        }
    }

    private bool IsKnown(ShuffleTrack track) => known.Contains(track.Uri) ||
        track.Artists.Any(artist => known.Contains(Names.Track(track.Title, artist)));

    /// <summary>Libera il posto di un brano tolto dall'anteprima: il rimpiazzo arriva dallo stesso artista di partenza.</summary>
    public void Remove(string uri)
    {
        if (!accepted.Remove(uri, out var pick)) return;
        Release(pick);
        removed[uri] = pick;
    }

    /// <summary>Riprende un brano tolto con <see cref="Remove"/>.</summary>
    public void Restore(string uri)
    {
        if (!removed.Remove(uri, out var pick)) return;
        accepted[uri] = pick;
        pick.Group.Taken++;
        perArtist[pick.Artist]++;
        if (pick.Own) ownTaken++;
    }

    /// <summary>Riconosce un brano di un'anteprima ripresa, come se lo avesse trovato questa generazione.</summary>
    public void Adopt(ShuffleTrack track)
    {
        usedUris.Add(track.Uri);
        foreach (string name in track.Artists) used.Add(Names.Track(track.Title, name));
        string lead = Names.Key(track.Lead);
        if (track.Sources.Count == 0 || groups.FirstOrDefault(item => Names.Key(item.Name) == lead) is not { } group) return;
        string artist = Names.Key(track.Artists[0]);
        bool own = seedArtists.Contains(artist);
        perArtist[artist] = perArtist.GetValueOrDefault(artist) + 1;
        if (own) ownTaken++;
        group.Taken++;
        accepted[track.Uri] = new Pick(group, new Suggestion(track.Title, track.Artists[0], track.Strength, track.Reason ?? Say.None) { Sources = track.Sources }, artist, own);
    }

    private Pick? Next()
    {
        while (true)
        {
            // Metodo dei quozienti: ogni artista scelto riceve posti in proporzione ai suoi brani.
            var group = groups.Where(item => item.Ready.Count > 0)
                .OrderBy(item => (item.Taken + .5) / item.Weight).ThenByDescending(item => item.Weight).FirstOrDefault();
            if (group is null)
            {
                if (groups.All(item => item.Deferred.Count == 0)) return null;
                relaxed = true;
                foreach (var item in groups)
                {
                    item.Ready = new Queue<Suggestion>(item.Deferred);
                    item.Deferred.Clear();
                }
                continue;
            }

            var suggestion = group.Ready.Dequeue();
            string key = Names.Track(suggestion.Title, suggestion.Artist);
            if (used.Contains(key)) continue;
            string artist = Names.Key(suggestion.Artist);
            bool own = seedArtists.Contains(artist);
            int already = perArtist.GetValueOrDefault(artist);
            if (!relaxed && (already >= (own ? 2 : artistCap) || (own && ownTaken >= ownCap)))
            {
                group.Deferred.Add(suggestion);
                continue;
            }
            used.Add(key);
            perArtist[artist] = already + 1;
            if (own) ownTaken++;
            group.Taken++;
            return new Pick(group, suggestion, artist, own);
        }
    }

    private void Release(Pick pick)
    {
        pick.Group.Taken--;
        perArtist[pick.Artist]--;
        if (pick.Own) ownTaken--;
    }

    private static bool IsNetwork(Exception error, CancellationToken cancellation) => !cancellation.IsCancellationRequested &&
        error is HttpRequestException or InvalidDataException or JsonException or OperationCanceledException;
}

/// <summary>Confronto di titoli e artisti tra cataloghi diversi.</summary>
internal static partial class Names
{
    [GeneratedRegex(@"\s*[\(\[][^\)\]]*[\)\]]|\s+-\s+.*$|\s+(?:feat|ft)\.?\s.*$", RegexOptions.IgnoreCase)]
    private static partial Regex Version();

    /// <summary>Titolo senza versione: "Teardrop (Remastered 2019)" diventa "Teardrop".</summary>
    public static string Clean(string title)
    {
        string clean = Version().Replace(title, "").Trim();
        return clean.Length > 0 ? clean : title.Trim();
    }

    public static string Key(string value)
    {
        var text = new StringBuilder(value.Length);
        foreach (char ch in value.Normalize(NormalizationForm.FormKD))
        {
            if (char.IsLetterOrDigit(ch)) text.Append(char.ToLowerInvariant(ch));
            else if (ch == '&') text.Append("and");
        }
        return text.Length > 0 ? text.ToString() : value.Trim().ToLowerInvariant();
    }

    public static string Track(string title, string artist) => Key(Clean(title)) + "|" + Key(artist);
}
