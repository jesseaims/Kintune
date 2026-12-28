using System.Text.Json;

namespace Kintune;

/// <summary>Scelte e impostazioni riproposte al prossimo avvio.</summary>
internal sealed record SavedChoices
{
    internal sealed record Song(string Uri, string Title, string[] Artists, string? Cover = null, Say? Reason = null, string[]? Sources = null, double Strength = 1)
    {
        public static Song From(ShuffleTrack track) => new(track.Uri, track.Title, track.Artists.ToArray(), track.Cover, track.Reason,
            track.Sources.ToArray(), track.Strength);

        public static ShuffleTrack[] Load(Song?[]? songs) => (songs ?? [])
            .Where(song => song is { Title: not null, Artists.Length: > 0, Uri: not null } && PlaylistEngine.TrackUri().IsMatch(song.Uri) && song.Artists.All(name => name is not null))
            .DistinctBy(song => song!.Uri).Select(song => new ShuffleTrack(song!.Uri, song.Title, song.Artists, song.Reason)
            {
                Cover = song.Cover?.StartsWith("https://", StringComparison.Ordinal) == true ? song.Cover : "",
                Sources = song.Sources?.Where(name => name is not null).ToArray() ?? [],
                Strength = Math.Clamp(song.Strength, 0, 1)
            }).ToArray();
    }

    /// <summary>Anteprima di Custom Shuffle non ancora salvata, con quanto serve per continuare a modificarla.</summary>
    internal sealed record ShuffleDraft(Song[] Tracks, Song[] Seeds, Song[] Dropped, bool ExcludeLiked, int Expected, bool Submitted, string? Url,
        Say? Note, Dictionary<string, int>? Colors, bool ExcludePlaylists = false, bool ExcludePlayed = false);

    internal sealed record HistoryDraft(RankedTrack[] Tracks, int Saved, int Ignored, int Plays, PlaylistMode Mode, string? Title, Say? Caption,
        Say? Note, bool Stale, bool Submitted, string? Url);

    /// <summary>Accetta solo l'indirizzo di una playlist: verrà aperto nel browser.</summary>
    public static string? PlaylistUrl(string? url) => url?.StartsWith("https://open.spotify.com/playlist/", StringComparison.Ordinal) == true ? url : null;

    public Song[] Picked { get; init; } = [];
    public string ShuffleCount { get; init; } = "";
    public string ShuffleName { get; init; } = "";
    public bool IncludePicked { get; init; }
    public bool ExcludeLiked { get; init; } = true;
    public bool ExcludePlaylists { get; init; } = true;
    public bool ExcludePlayed { get; init; }
    public string HistoryCount { get; init; } = "";
    public string HistoryName { get; init; } = "";
    public int Period { get; init; }
    public int Source { get; init; }
    public string[] HistoryFiles { get; init; } = [];
    public string? LibraryFile { get; init; }
    public string? GenresFile { get; init; }
    public string? Language { get; init; }
    public bool ShuffleOpen { get; init; }
    public bool CheckUpdates { get; init; } = true;
    /// <summary>Chi sceglie Più tardi non riceve altre proposte fino a questo momento.</summary>
    public DateTimeOffset UpdatesAfter { get; init; }
    public ShuffleDraft? Shuffle { get; init; }
    public HistoryDraft? History { get; init; }

    public static SavedChoices? Read()
    {
        try { return LocalStore.Read(LocalStore.Choices) is { Length: > 0 } text ? JsonSerializer.Deserialize<SavedChoices>(text) : null; }
        catch (JsonException) { return null; }
    }

    public string Write() => JsonSerializer.Serialize(this);
}
