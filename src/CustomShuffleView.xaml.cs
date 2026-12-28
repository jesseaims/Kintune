using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using static Kintune.Lang;

namespace Kintune;

internal sealed class SourceTrack(ShuffleTrack track, bool picked) : INotifyPropertyChanged
{
    private bool isPicked = picked;
    public ShuffleTrack Track { get; } = track;
    public string Label => $"{Track.Title}, {Track.Artist}";
    public bool IsPicked
    {
        get => isPicked;
        set
        {
            isPicked = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPicked)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class CustomShuffleView : UserControl
{
    private const int MaxTracks = 1000;
    private readonly ObservableCollection<ShuffleTrack> picked = [];
    private readonly HashSet<string> pickedUris = new(StringComparer.Ordinal);
    private readonly ObservableCollection<SourceTrack> found = [];
    private readonly ObservableCollection<SourceTrack> playlistRows = [];
    private readonly ObservableCollection<ShuffleTrack> preview = [];
    private readonly InkMap inks;
    private int expected;
    private MainWindow host = null!;
    private SpotifyClient spotify = null!;
    private AffinityClient affinity = null!;
    private ShuffleRun? run;
    // Bastano a ricreare la generazione di un'anteprima ripresa, quando si chiede un rimpiazzo.
    private ShuffleTrack[] seeds = [];
    private Exclusions exclusions = new(true, false, false);
    private PlaylistMemory playlistMemory = null!;
    // La cronologia può essere grande: si rilegge solo se cambiano i file.
    private (string Files, HashSet<string> Songs)? played;
    private readonly List<ShuffleTrack> dropped = [];
    private PreviewState? replaced;
    private bool filling;
    private bool coversAsked;
    private CancellationTokenSource? generating;
    private CancellationTokenSource? loading;
    private string query = "";
    private int searchOffset;
    private bool moreResults;
    private bool searching;
    private bool playlistsReady;
    private bool loadingRows;
    private bool submitted;
    private bool saved;
    private string? playlistUrl;
    private string? lastFmKey;
    private string? emptySearch;
    private Say? playlistProblem;

    public CustomShuffleView()
    {
        InitializeComponent();
        inks = (InkMap)FindResource("ArtistInks");
        Score.NoteChosen += index => PreviewList.ScrollIntoView(preview[index]);
        preview.CollectionChanged += (_, _) => { if (!filling && !Score.Working) WriteScore(); };
        Loaded += (_, _) => Refresh();
        PickedList.ItemsSource = picked;
        SearchList.ItemsSource = found;
        PlaylistTracks.ItemsSource = playlistRows;
        PreviewList.ItemsSource = preview;
        CollectionViewSource.GetDefaultView(playlistRows).Filter = item =>
            PlaylistFilter.Text.Trim() is not { Length: > 0 } text ||
            ((SourceTrack)item).Label.Contains(text, StringComparison.CurrentCultureIgnoreCase);
    }

    internal void Attach(MainWindow window, SpotifyClient client, AffinityClient affinityClient)
    {
        host = window;
        spotify = client;
        affinity = affinityClient;
        playlistMemory = new PlaylistMemory(client);
        lastFmKey = LocalStore.Read(LocalStore.LastFmKey);
        ShowLastFmState();
    }

    internal void Restore(SavedChoices choices)
    {
        if (choices.ShuffleCount.Length > 0) TrackCount.Text = choices.ShuffleCount;
        if (choices.ShuffleName.Trim().Length > 0) PlaylistName.Text = choices.ShuffleName;
        IncludePicked.IsChecked = choices.IncludePicked;
        ExcludeLiked.IsChecked = choices.ExcludeLiked;
        ExcludePlaylists.IsChecked = choices.ExcludePlaylists;
        ExcludePlayed.IsChecked = choices.ExcludePlayed;
        SetPicks(SavedChoices.Song.Load(choices.Picked));
        if (choices.Shuffle is { } draft && SavedChoices.Song.Load(draft.Tracks) is { Length: > 0 } tracks)
            PutPreview(new(tracks, null, draft.Expected, draft.Submitted, false, SavedChoices.PlaylistUrl(draft.Url), draft.Note ?? Say.None,
                (draft.Colors ?? []).Where(color => color.Value >= 0 && color.Value < Inks.All.Length).DistinctBy(color => color.Value).ToArray(),
                SavedChoices.Song.Load(draft.Seeds), new(draft.ExcludeLiked, draft.ExcludePlaylists, draft.ExcludePlayed), SavedChoices.Song.Load(draft.Dropped)));
    }

    internal SavedChoices Remember(SavedChoices choices) => choices with
    {
        Picked = picked.Select(SavedChoices.Song.From).ToArray(), Shuffle = Draft(),
        ShuffleCount = TrackCount.Text, ShuffleName = PlaylistName.Text,
        IncludePicked = IncludePicked.IsChecked == true, ExcludeLiked = ExcludeLiked.IsChecked == true,
        ExcludePlaylists = ExcludePlaylists.IsChecked == true, ExcludePlayed = ExcludePlayed.IsChecked == true
    };

    private SavedChoices.ShuffleDraft? Draft()
    {
        // Durante una generazione vale ancora l'anteprima completa di prima.
        var state = generating is not null || preview.Count == 0 ? replaced ?? TakePreview() : TakePreview();
        return state is null or { Saved: true } ? null : new(state.Tracks.Select(SavedChoices.Song.From).ToArray(),
            state.Seeds.Select(SavedChoices.Song.From).ToArray(), state.Dropped.Select(SavedChoices.Song.From).ToArray(), state.Exclusions.Liked,
            state.Expected, state.Submitted, state.Url, state.Note, state.Colors.ToDictionary(), state.Exclusions.Playlists, state.Exclusions.Played);
    }

    internal bool HasPreview => preview.Count > 0;

    /// <summary>Allinea i controlli allo stato della finestra (collegamento, operazioni in corso).</summary>
    internal void Refresh()
    {
        if (host is null) return;
        bool connected = host.IsConnected;
        bool idle = !host.IsBusy;
        if (!connected) playlistProblem = null;
        if (!connected && playlistsReady)
        {
            loading?.Cancel();
            playlistsReady = false;
            PlaylistPicker.ItemsSource = null;
            playlistRows.Clear();
            found.Clear();
            moreResults = false;
        }
        if (connected && idle && !playlistsReady && PlaylistsTab.IsChecked == true && IsVisible && playlistProblem is null) LoadPlaylists();
        if (connected && idle && !coversAsked && IsVisible && picked.Any(track => track.Cover.Length == 0)) FindCovers();

        PickedTitle.Show(picked.Count == 0 ? T("Brani scelti", "Picked songs") : T($"Brani scelti ({N(picked.Count)})", $"Picked songs ({E(picked.Count)})"));
        PickedEmpty.Visibility = picked.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearButton.Visibility = picked.Count == 0 ? Visibility.Hidden : Visibility.Visible;
        PickedList.IsEnabled = SearchList.IsEnabled = PlaylistTracks.IsEnabled = Settings.IsEnabled = ClearButton.IsEnabled = idle;

        bool chosen = host.HistoryFiles.Count > 0;
        PlayedFiles.Visibility = ExcludePlayed.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PlayedCaption.Show(!chosen ? T("Manca la cronologia estesa", "Extended history missing")
            : host.HistoryFiles.Count == 1 ? Say.Same(Path.GetFileName(host.HistoryFiles[0]))
            : T($"{N(host.HistoryFiles.Count)} file di cronologia", $"{E(host.HistoryFiles.Count)} history files"));
        PlayedCaption.ToolTip = chosen ? string.Join(Environment.NewLine, host.HistoryFiles) : null;
        PlayedButton.Show(chosen ? T("Cambia…", "Change…") : T("Scegli…", "Choose…"));

        GenerateButton.Show(generating is not null ? T("Annulla", "Cancel") : T("Genera playlist", "Generate playlist"));
        GenerateButton.IsEnabled = generating is not null || idle;
        GenerateButton.Style = (Style)FindResource(generating is not null || preview.Count > 0 ? typeof(Button) : "Primary");
        SearchButton.IsEnabled = SearchText.IsEnabled = connected && idle && !searching;
        MoreButton.Visibility = moreResults ? Visibility.Visible : Visibility.Collapsed;
        MoreButton.IsEnabled = connected && idle && !searching;
        PlaylistPicker.IsEnabled = PlaylistFilter.IsEnabled = connected && idle && playlistsReady;
        PickAllButton.IsEnabled = idle && !loadingRows && playlistRows.Count > 0;
        PickerHint.Visibility = PlaylistPicker.SelectedItem is null ? Visibility.Visible : Visibility.Collapsed;
        PreviewPane.Opacity = preview.Count > 0 ? 1 : 0;
        PreviewPane.IsEnabled = preview.Count > 0;
        FilterHint.Visibility = PlaylistFilter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        PreviewLock.IsEnabled = idle && !submitted;
        CopyButton.IsEnabled = idle && preview.Count > 0;
        SaveButton.IsEnabled = idle && preview.Count > 0 && !submitted && PlaylistName.Text.Trim().Length > 0;
        OpenButton.Visibility = playlistUrl is null ? Visibility.Collapsed : Visibility.Visible;
        SaveButton.Visibility = playlistUrl is null ? Visibility.Visible : Visibility.Collapsed;
        SavedMark.Visibility = saved ? Visibility.Visible : Visibility.Collapsed;
        PreviewCaption.Visibility = saved ? Visibility.Collapsed : Visibility.Visible;
        ShowPreviewCount();
        PreviewTitle.Show(PlaylistName.Text.Trim() is { Length: > 0 } name ? Say.Same(name) : T("Anteprima", "Preview"));
        if (generating is null && preview.Count > 0)
            PreviewCaption.Show(Tracks(preview.Count));
        RefreshEmpty(connected);
    }

    private void RefreshEmpty(bool connected)
    {
        (Say Title, Say Hint)? empty = null;
        bool offerConnect = false;
        if (PreviewTab.IsChecked == true)
        {
            if (preview.Count == 0)
                empty = generating is not null ? (T("Ricerca di brani affini…", "Finding related tracks…"), T("I primi brani compariranno qui tra poco.", "The first tracks will show up here shortly."))
                    : (T("La playlist prende forma qui", "Your playlist takes shape here"), T("Scegli una o più canzoni, poi premi Genera playlist.", "Pick one or more songs, then press Generate playlist."));
        }
        else if (!connected)
        {
            empty = (T("Collega Spotify per scegliere le canzoni", "Connect Spotify to pick songs"), T("Puoi cercarle nel catalogo o prenderle dalle tue playlist.", "Search the catalog or take them from your playlists."));
            offerConnect = true;
        }
        else if (SearchTab.IsChecked == true)
        {
            if (found.Count == 0)
                empty = searching ? (T("Ricerca…", "Searching…"), Say.None) : emptySearch is not null ? (T("Nessun risultato", "No results"), T($"Spotify non trova brani per “{emptySearch}”.", $"Spotify can’t find tracks for “{emptySearch}”."))
                    : (T("Da quale canzone partiamo?", "Which song do we start from?"), T("Scrivi un titolo, un artista o entrambi.", "Type a title, an artist or both."));
        }
        else if (playlistProblem is not null) empty = (T("Playlist non disponibile", "Playlist not available"), playlistProblem);
        else if (playlistRows.Count == 0)
            empty = loadingRows ? (T("Caricamento…", "Loading…"), Say.None) : PlaylistPicker.SelectedItem is null
                ? (T("Scegli una playlist", "Choose a playlist"), T("Poi spunta le canzoni che ti interessano.", "Then tick the songs you like.")) : (T("Nessun brano", "No tracks"), T("Questa playlist non contiene brani utilizzabili.", "This playlist has no usable tracks."));
        else if (CollectionViewSource.GetDefaultView(playlistRows).IsEmpty)
            empty = (T("Nessun brano corrisponde al filtro", "No tracks match the filter"), Say.None);

        Empty.Visibility = empty is null ? Visibility.Collapsed : Visibility.Visible;
        EmptyTitle.Show(empty?.Title ?? Say.None);
        EmptyHint.Show(empty?.Hint ?? Say.None);
        EmptyConnect.Visibility = offerConnect ? Visibility.Visible : Visibility.Collapsed;
        EmptyConnect.IsEnabled = !host.IsBusy;
    }

    private void ShowPreviewCount() =>
        PreviewTab.Show(preview.Count > 0 ? T($"Anteprima ({N(preview.Count)})", $"Preview ({E(preview.Count)})") : T("Anteprima", "Preview"));

    private void OpenGuide(object sender, RoutedEventArgs e) => host.OpenGuide(GuideView.Connecting);

    // Le impostazioni scorrono prima di coprire l’elenco dei brani scelti.
    private void FitSettings(object sender, SizeChangedEventArgs e) =>
        SettingsScroll.MaxHeight = Math.Max(120, e.NewSize.Height - 356);

    /// <summary>Nelle finestre basse la partitura si stringe per lasciare spazio ai brani.</summary>
    internal void FitScore(double height) => Score.Staves = height;

    internal void FitMascot(double mascot, double sketch)
    {
        Mascot.Height = mascot;
        Sketch.Height = sketch;
    }

    private void ShowPane(object sender, RoutedEventArgs e)
    {
        if (host is null) return;
        SearchPane.Visibility = SearchTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PlaylistsPane.Visibility = PlaylistsTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PreviewPane.Visibility = PreviewTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (!playlistsReady) playlistProblem = null;
        Refresh();
    }

    private void Connect(object sender, RoutedEventArgs e) => host.ConnectSpotify(sender, e);

    private void WriteScore() => Score.Show(preview.Select(track => new ScoreNote(
        (track.Sources.Count > 0 ? track.Sources : [track.Lead]).Select(inks.IndexOf).Distinct().ToArray(),
        track.Strength, $"{track.Title}, {track.Artist}")).ToArray(), expected);

    // I colori restano assegnati finché servono all'elenco delle scelte o all'anteprima.
    private void Recolor()
    {
        var before = inks.Copy();
        inks.Keep(picked.Select(item => item.Lead).Concat(preview.SelectMany(item => item.Sources.Append(item.Lead))));
        foreach (var track in picked) inks.Assign(track.Lead);
        if (!before.SequenceEqual(inks.Copy())) CollectionViewSource.GetDefaultView(picked).Refresh();
    }

    // Con più artisti che colori, i colori vanno a quelli con più brani scelti.
    private bool ColorMostPicked()
    {
        var artists = picked.GroupBy(track => Names.Key(track.Lead)).OrderByDescending(group => group.Count()).ToArray();
        if (artists.Length <= Inks.All.Length) { Recolor(); return false; }
        inks.Keep([]);
        foreach (var artist in artists) inks.Assign(artist.Key);
        CollectionViewSource.GetDefaultView(picked).Refresh();
        return true;
    }

    private void SetPicks(IReadOnlyList<ShuffleTrack> tracks)
    {
        picked.Clear();
        pickedUris.Clear();
        foreach (var track in tracks)
        {
            picked.Add(track);
            pickedUris.Add(track.Uri);
        }
        foreach (var row in found.Concat(playlistRows)) row.IsPicked = pickedUris.Contains(row.Track.Uri);
        Recolor();
        FormError.Visibility = Visibility.Collapsed;
        Refresh();
    }

    private void OfferPicksBack(Say message, ShuffleTrack[] before) => host.Offer(message, T("Ripristina", "Undo"), () => SetPicks(before));

    private void MoreTracks(object sender, RoutedEventArgs e) => MainWindow.StepCount(TrackCount, 1, MaxTracks);
    private void FewerTracks(object sender, RoutedEventArgs e) => MainWindow.StepCount(TrackCount, -1, MaxTracks);
    private void SearchTyped(object sender, TextChangedEventArgs e) =>
        SearchHint.Visibility = SearchText.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    // --- Scelta dei brani ---

    private void Pick(ShuffleTrack track)
    {
        if (!pickedUris.Add(track.Uri)) return;
        picked.Add(track);
        Recolor();
        Mark(track.Uri, true);
    }

    private void Unpick(ShuffleTrack track)
    {
        if (!pickedUris.Remove(track.Uri)) return;
        picked.Remove(picked.First(item => item.Uri == track.Uri));
        Recolor();
        Mark(track.Uri, false);
    }

    private void Mark(string uri, bool value)
    {
        foreach (var row in found.Concat(playlistRows))
            if (row.Track.Uri == uri) row.IsPicked = value;
    }

    private void TogglePick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SourceTrack row) return;
        host.DropOffer();
        if (row.IsPicked) Unpick(row.Track); else Pick(row.Track);
        ClearError(sender, e);
    }

    private void Unpick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ShuffleTrack track)
        {
            var before = picked.ToArray();
            Unpick(track);
            OfferPicksBack(T($"“{track.Title}” tolto dai brani scelti.", $"“{track.Title}” removed from your picks."), before);
        }
        ClearError(sender, e);
    }

    private void ClearPicks(object sender, RoutedEventArgs e)
    {
        var before = picked.ToArray();
        SetPicks([]);
        OfferPicksBack(T("Brani scelti svuotati.", "Picks cleared."), before);
    }

    private void PickAll(object sender, RoutedEventArgs e)
    {
        var before = picked.ToArray();
        SetPicks(before.Concat(CollectionViewSource.GetDefaultView(playlistRows).Cast<SourceTrack>().Select(row => row.Track))
            .DistinctBy(track => track.Uri).ToArray());
        int added = picked.Count - before.Length;
        if (added > 0) OfferPicksBack(added == 1 ? T("Aggiunto 1 brano.", "1 track added.") : T($"Aggiunti {N(added)} brani.", $"{E(added)} tracks added."), before);
    }

    private void SearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Search(sender, e);
    }

    private async void Search(object sender, RoutedEventArgs e)
    {
        if (SearchText.Text.Trim().Length == 0) return;
        query = SearchText.Text.Trim();
        searchOffset = 0;
        found.Clear();
        await SearchPageAsync();
    }

    private async void SearchMore(object sender, RoutedEventArgs e) => await SearchPageAsync();

    private async Task SearchPageAsync()
    {
        if (searching || host.IsBusy) return;
        searching = true;
        moreResults = false;
        emptySearch = null;
        Refresh();
        try
        {
            var (tracks, more) = await spotify.SearchTracksAsync(await host.SessionAsync(host.Lifetime), query, searchOffset, host.Lifetime);
            searchOffset += 10;
            moreResults = more;
            foreach (var track in tracks)
                if (found.All(row => row.Track.Uri != track.Uri)) found.Add(new SourceTrack(track, pickedUris.Contains(track.Uri)));
            if (found.Count == 0) emptySearch = query;
        }
        catch (Exception error) when (IsExpected(error)) { Report(error); }
        finally
        {
            searching = false;
            Refresh();
        }
    }

    /// <summary>Recupera le copertine dei brani scelti con una versione che non le salvava.</summary>
    private async void FindCovers()
    {
        coversAsked = true;
        try
        {
            foreach (var track in picked.Where(track => track.Cover.Length == 0).Take(50).ToArray())
            {
                string cover = await spotify.FindCoverAsync(await host.SessionAsync(host.Lifetime), track.Uri, host.Lifetime);
                int index = picked.IndexOf(track);
                if (index >= 0 && cover.Length > 0) picked[index] = track with { Cover = cover };
            }
        }
        catch (Exception error) when (IsExpected(error)) { } // Resta la nota al posto della copertina.
    }

    private async void LoadPlaylists()
    {
        if (loadingRows) return;
        loadingRows = true;
        try
        {
            var playlists = await spotify.ReadPlaylistsAsync(await host.SessionAsync(host.Lifetime), host.Lifetime);
            playlistsReady = true;
            PlaylistPicker.ItemsSource = new[] { new PlaylistSummary(null, T("Brani che ti piacciono", "Liked Songs")) }.Concat(playlists).ToArray();
        }
        catch (Exception error) when (IsExpected(error))
        {
            playlistProblem = Describe(error);
            Report(error);
        }
        finally
        {
            loadingRows = false;
            Refresh();
        }
    }

    private async void PlaylistChosen(object sender, SelectionChangedEventArgs e)
    {
        loading?.Cancel();
        playlistRows.Clear();
        playlistProblem = null;
        if (PlaylistPicker.SelectedItem is not PlaylistSummary playlist) return;
        using var current = CancellationTokenSource.CreateLinkedTokenSource(host.Lifetime);
        loading = current;
        loadingRows = true;
        Refresh();
        try
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int offset = 0; ; offset += SpotifyClient.TrackPage)
            {
                var (tracks, more) = await spotify.ReadTracksAsync(await host.SessionAsync(current.Token), playlist.Id, offset, current.Token);
                current.Token.ThrowIfCancellationRequested();
                foreach (var track in tracks)
                    if (seen.Add(track.Uri)) playlistRows.Add(new SourceTrack(track, pickedUris.Contains(track.Uri)));
                Refresh();
                if (!more) break;
            }
        }
        catch (Exception) when (current.IsCancellationRequested) { }
        catch (Exception error) when (IsExpected(error))
        {
            if (playlistRows.Count == 0) playlistProblem = Describe(error);
            Report(error);
        }
        finally
        {
            if (loading == current)
            {
                loading = null;
                loadingRows = false;
                Refresh();
            }
        }
    }

    private void FilterChanged(object sender, TextChangedEventArgs e)
    {
        CollectionViewSource.GetDefaultView(playlistRows).Refresh();
        Refresh();
    }

    // --- Brani da escludere ---

    private void PlayedToggled(object sender, RoutedEventArgs e)
    {
        if (ExcludePlayed.IsChecked == true && host.HistoryFiles.Count == 0)
        {
            host.ChooseHistory(sender, e);
            ExcludePlayed.IsChecked = host.HistoryFiles.Count > 0;
        }
        ClearError(sender, e);
    }

    private void ChoosePlayed(object sender, RoutedEventArgs e)
    {
        host.ChooseHistory(sender, e);
        ClearError(sender, e);
    }

    internal void ForgetPlaylists() => playlistMemory.Forget();

    /// <summary>I brani che la generazione non deve proporre, oltre ai Mi piace che si controllano uno per uno.</summary>
    private async Task<HashSet<string>> ReadKnownAsync(Exclusions wanted, Action<Say> progress, CancellationToken cancellation)
    {
        var known = new HashSet<string>(StringComparer.Ordinal);
        if (wanted.Played)
        {
            progress(T("Leggo la cronologia degli ascolti.", "Reading your listening history."));
            known.UnionWith(await ReadPlayedAsync(host.HistoryFiles.ToArray(), cancellation));
        }
        if (wanted.Playlists)
        {
            progress(T("Controllo le tue playlist.", "Checking your playlists."));
            known.UnionWith(await playlistMemory.ReadAsync(() => host.SessionAsync(cancellation),
                (index, total) => progress(T($"Leggo le tue playlist: {N(index)} di {N(total)}.", $"Reading your playlists: {E(index)} of {E(total)}.")), cancellation));
        }
        return known;
    }

    private async Task<HashSet<string>> ReadPlayedAsync(string[] files, CancellationToken cancellation)
    {
        if (files.Length == 0) throw Fault(T("Scegli di nuovo il file della cronologia estesa, oppure spegni Escludi i già ascoltati.", "Choose your extended history file again, or turn off Exclude played songs."));
        try
        {
            string key = string.Join('|', files.Select(file => $"{file}|{File.GetLastWriteTimeUtc(file).Ticks}"));
            if (played is not { } last || last.Files != key)
                played = last = (key, await Task.Run(() => PlaylistEngine.ReadPlayed(files, cancellation), cancellation));
            return last.Songs;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw Fault(T("Non riesco ad aprire il file della cronologia estesa. Sceglilo di nuovo.", "Can’t open your extended history file. Choose it again."), error);
        }
    }

    // --- Generazione ---

    private async void Generate(object sender, RoutedEventArgs e)
    {
        if (generating is not null)
        {
            generating.Cancel();
            return;
        }
        if (host.IsBusy) return;
        if (picked.Count == 0)
        {
            ShowError(T("Scegli almeno una canzone.", "Pick at least one song."));
            return;
        }
        if (PlaylistName.Text.Trim().Length == 0)
        {
            ShowError(T("Scrivi un nome per la playlist.", "Enter a playlist name."));
            PlaylistName.Focus();
            return;
        }
        if (!int.TryParse(TrackCount.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int count) || count is < 1 or > MaxTracks)
        {
            ShowError(T($"Inserisci un numero di brani da 1 a {N(MaxTracks)}.", $"Enter a number of tracks from 1 to {E(MaxTracks)}."));
            TrackCount.Focus();
            return;
        }
        bool include = IncludePicked.IsChecked == true;
        if (include && picked.Count >= count)
        {
            ShowError(T($"Hai scelto {N(picked.Count)} brani: per includerli serve un numero più alto.", $"You picked {E(picked.Count)} songs: enter a higher number to include them."));
            TrackCount.Focus();
            return;
        }
        if (ExcludePlayed.IsChecked == true && host.HistoryFiles.Count == 0)
        {
            ShowError(T("Scegli il file della cronologia estesa, oppure spegni Escludi i già ascoltati.", "Choose your extended history file, or turn off Exclude played songs."));
            PlayedButton.Focus();
            return;
        }
        if (!host.IsConnected)
        {
            host.Tell(T("Collega Spotify, poi torna a Genera playlist.", "Connect Spotify, then press Generate playlist again."));
            host.ConnectSpotify(sender, e);
            return;
        }

        var previous = replaced = TakePreview();
        run = null;
        seeds = picked.ToArray();
        exclusions = new(ExcludeLiked.IsChecked == true, ExcludePlaylists.IsChecked == true, ExcludePlayed.IsChecked == true);
        dropped.Clear();
        submitted = saved = false;
        playlistUrl = null;
        expected = count;
        preview.Clear();
        bool someNeutral = ColorMostPicked();
        PreviewNote.Visibility = Visibility.Collapsed;
        PreviewCaption.Text = "";
        PreviewTab.IsChecked = true;
        using var current = CancellationTokenSource.CreateLinkedTokenSource(host.Lifetime);
        generating = current;
        Sketch.Working = Score.Working = true;
        host.SetBusy(true);
        var notes = new List<Say>();
        try
        {
            if (exclusions.Playlists || exclusions.Played) host.Tell(T("Lettura dei brani che conosci già…", "Reading the songs you already know…"));
            var known = await ReadKnownAsync(exclusions, EmptyHint.Show, current.Token);
            host.Tell(T("Ricerca delle affinità…", "Finding related music…"));
            var created = await ShuffleRun.CreateAsync(affinity, seeds, count, exclusions.Liked, known, lastFmKey, Random.Shared,
                (done, total) => EmptyHint.Show(T($"Cerco affinità: artista {done} di {total}.", $"Finding related music: artist {done} of {total}.")), current.Token);
            run = created;
            if (include)
                foreach (var seed in seeds) preview.Add(seed with { Reason = T("Scelto da te", "Your pick") });
            void Count()
            {
                PreviewCaption.Show(T($"{N(preview.Count)} di {N(count)} brani", $"{E(preview.Count)} of {E(count)} tracks"));
                ShowPreviewCount();
            }
            Count();
            if (created.Unmatched.Count > 0)
                notes.Add(T("Nessuna affinità trovata per: ", "No related music found for: ") + $"{string.Join(", ", created.Unmatched.Take(5))}{(created.Unmatched.Count > 5 ? "…" : "")}.");
            if (created.AllKnown.Count > 0)
                notes.Add(T("I brani affini sono tutti tra quelli esclusi per: ", "All related tracks are among the excluded ones for: ") + $"{string.Join(", ", created.AllKnown.Take(5))}{(created.AllKnown.Count > 5 ? "…" : "")}.");
            if (created.SkippedArtists > 0)
                notes.Add(T($"Ho usato i {ShuffleRun.MaxArtists} artisti più presenti tra quelli scelti.", $"Used the {ShuffleRun.MaxArtists} artists you picked most."));
            if (created.LastFmFailed) notes.Add(T("Last.fm non ha risposto: controlla la chiave. Ho usato solo Deezer.", "Last.fm didn’t respond: check your key. Used Deezer only."));
            host.Tell(T("Ricerca dei brani su Spotify…", "Finding the tracks on Spotify…"));
            await created.FindAsync(spotify, () => host.SessionAsync(current.Token), count - preview.Count, track =>
            {
                preview.Add(track);
                Count();
                if (preview.Count == 1) Refresh();
            }, current.Token);
            if (preview.Count < count)
                notes.Add(T($"Trovati {N(preview.Count)} dei {N(count)} brani richiesti. Aggiungi altre canzoni di partenza per averne di più.", $"Found {E(preview.Count)} of the {E(count)} tracks requested. Pick more songs to get more.") +
                    (known.Count > 0 ? T(" Anche spegnere un’esclusione aiuta.", " Turning off an exclusion helps too.") : Say.None));
            if (someNeutral) notes.Add(T($"I colori indicano i {Inks.All.Length} artisti che hai scelto di più; gli altri sono in grigio.", $"Colours mark the {Inks.All.Length} artists you picked most; the rest are grey."));
            host.Tell(T("Anteprima pronta.", "Preview ready."));
        }
        catch (Exception) when (host.Lifetime.IsCancellationRequested) { }
        catch (OperationCanceledException) when (current.IsCancellationRequested)
        {
            host.Tell(preview.Count > 0 ? T("Generazione interrotta. I brani già trovati restano nell’anteprima.", "Generation stopped. The tracks found so far stay in the preview.") : T("Generazione annullata.", "Generation cancelled."));
        }
        catch (Exception error) when (IsExpected(error))
        {
            if (preview.Count > 0) notes.Add(T("Ricerca interrotta prima della fine: l’elenco è parziale.", "The search stopped early: this list is incomplete."));
            Report(error);
        }
        finally
        {
            generating = null;
            Sketch.Working = Score.Working = false;
            WriteScore();
            ShowNote(Say.Join(notes));
            host.SetBusy(false);
            if (previous is not null && !host.Lifetime.IsCancellationRequested)
            {
                // Senza nuovi brani torna subito l'anteprima di prima; altrimenti si può ancora riprendere.
                if (preview.Count == 0) PutPreview(previous);
                else host.Offer(null, T("Ripristina la precedente", "Restore the previous one"), () => PutPreview(previous));
            }
            if (!host.Lifetime.IsCancellationRequested) replaced = null;
        }
    }

    private sealed record PreviewState(ShuffleTrack[] Tracks, ShuffleRun? Run, int Expected, bool Submitted, bool Saved, string? Url,
        Say Note, KeyValuePair<string, int>[] Colors, ShuffleTrack[] Seeds, Exclusions Exclusions, ShuffleTrack[] Dropped);

    private PreviewState? TakePreview() => preview.Count == 0 ? null
        : new(preview.ToArray(), run, expected, submitted, saved, playlistUrl, Say.Of(PreviewNote), inks.Copy(), seeds, exclusions, dropped.ToArray());

    private void PutPreview(PreviewState state)
    {
        inks.Load(state.Colors);
        (run, expected, submitted, saved, playlistUrl) = (state.Run, state.Expected, state.Submitted, state.Saved, state.Url);
        (seeds, exclusions) = (state.Seeds, state.Exclusions);
        dropped.Clear();
        dropped.AddRange(state.Dropped);
        filling = true;
        preview.Clear();
        foreach (var track in state.Tracks) preview.Add(track);
        filling = false;
        Recolor();
        WriteScore();
        CollectionViewSource.GetDefaultView(picked).Refresh();
        ShowNote(state.Note);
        PreviewTab.IsChecked = true;
        Refresh();
    }

    private void ShowNote(Say note)
    {
        PreviewNote.Show(note);
        PreviewNote.Visibility = note.It.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RemoveTrack(object sender, RoutedEventArgs e)
    {
        if (host.IsBusy || submitted || (sender as FrameworkElement)?.DataContext is not ShuffleTrack track) return;
        int index = preview.IndexOf(track);
        if (index < 0) return;
        expected = preview.Count - 1;
        preview.RemoveAt(index);
        dropped.Add(track);
        run?.Remove(track.Uri);
        Refresh();
        host.Offer(T($"“{track.Title}” tolto dalla playlist.", $"“{track.Title}” removed from the playlist."), T("Ripristina", "Undo"), () =>
        {
            expected = preview.Count + 1;
            dropped.Remove(track);
            run?.Restore(track.Uri);
            preview.Insert(index, track);
            Refresh();
        });
    }

    private async void ReplaceTrack(object sender, RoutedEventArgs e)
    {
        if (host.IsBusy || submitted || (sender as FrameworkElement)?.DataContext is not ShuffleTrack track) return;
        int index = preview.IndexOf(track);
        if (index < 0) return;
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(host.Lifetime);
        generating = canceled;
        host.SetBusy(true);
        ShuffleTrack? replacement = null;
        try
        {
            if (run is null)
            {
                host.Tell(T("Riprendo le affinità di questa playlist…", "Picking up where this playlist left off…"));
                var known = await ReadKnownAsync(exclusions, text => host.Tell(text), canceled.Token);
                var resumed = await ShuffleRun.CreateAsync(affinity, seeds, preview.Count, exclusions.Liked, known, lastFmKey, Random.Shared, (_, _) => { }, canceled.Token);
                foreach (var shown in preview.Concat(dropped)) resumed.Adopt(shown);
                foreach (var gone in dropped) resumed.Remove(gone.Uri);
                run = resumed;
            }
            var current = run;
            current.Remove(track.Uri);
            host.Tell(T("Ricerca di un rimpiazzo…", "Finding a replacement…"));
            try { await current.FindAsync(spotify, () => host.SessionAsync(canceled.Token), 1, match => replacement = match, canceled.Token); }
            finally { if (replacement is null) current.Restore(track.Uri); }
            if (replacement is not { } next) host.Tell(T($"Non ci sono altri brani affini: “{track.Title}” resta nella playlist.", $"No more related tracks: “{track.Title}” stays in the playlist."));
            else
            {
                preview[index] = next;
                dropped.Add(track);
                host.Offer(T($"“{track.Title}” sostituito con “{next.Title}”.", $"“{track.Title}” replaced with “{next.Title}”."), T("Ripristina", "Undo"), () =>
                {
                    current.Remove(next.Uri);
                    current.Restore(track.Uri);
                    dropped.Remove(track);
                    dropped.Add(next);
                    preview[index] = track;
                });
            }
        }
        catch (OperationCanceledException) when (canceled.IsCancellationRequested) { if (!host.Lifetime.IsCancellationRequested) host.Tell(T("Sostituzione annullata.", "Replacement cancelled.")); }
        catch (Exception error) when (IsExpected(error)) { Report(error); }
        finally
        {
            generating = null;
            host.SetBusy(false);
        }
    }

    private async void Save(object sender, RoutedEventArgs e)
    {
        string name = PlaylistName.Text.Trim();
        if (host.IsBusy || preview.Count == 0 || submitted || name.Length == 0) return;
        if (!host.IsConnected)
        {
            host.Tell(T("Collega Spotify, poi torna a Salva su Spotify.", "Connect Spotify, then press Save to Spotify again."));
            host.ConnectSpotify(sender, e);
            return;
        }
        host.SetBusy(true);
        SaveButton.Show(T("Salvataggio…", "Saving…"));
        host.Tell(T("Salvo la playlist privata…", "Saving your private playlist…"));
        int added = 0;
        try
        {
            // Mixed: i brani sono volutamente fuori dai Mi piace e non vanno filtrati.
            await spotify.PublishAsync(await host.SessionAsync(host.Lifetime), name, preview.Select(track => track.Uri).ToArray(),
                () => submitted = true, url => playlistUrl = url, count => added = count, host.Lifetime, PlaylistMode.Mixed);
            saved = true;
            SavedText.Show(T("Salvata su Spotify · ", "Saved to Spotify · ") + Tracks(added));
            host.Tell(T($"Playlist privata salvata. Brani aggiunti: {N(added)}.", $"Private playlist saved. Tracks added: {E(added)}."));
        }
        catch (Exception error) when (IsExpected(error))
        {
            if (playlistUrl is null && error is SpotifyException api && (int)api.Status < 500) submitted = false;
            Report(error, playlistUrl is not null
                ? T($" Playlist creata. Brani confermati: {N(added)}. Controlla il contenuto su Spotify.", $" Playlist created. Tracks confirmed: {E(added)}. Check it on Spotify.")
                : submitted ? T(" Controlla su Spotify se la playlist è stata creata prima di riprovare.", " Check on Spotify whether the playlist was created before trying again.") : Say.None);
        }
        finally
        {
            SaveButton.Show(T("Salva su Spotify", "Save to Spotify"));
            host.SetBusy(false);
        }
    }

    private void CopyLinks(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, preview.Select(track => PlaylistEngine.TrackUrl(track.Uri))));
            host.Tell(T("Link copiati.", "Links copied."));
        }
        catch (System.Runtime.InteropServices.ExternalException) { host.Tell(T("Appunti non disponibili. Riprova.", "Clipboard not available. Try again."), isError: true); }
    }

    private void OpenPlaylist(object sender, RoutedEventArgs e) { if (playlistUrl is not null) host.OpenUrl(playlistUrl); }

    // --- Last.fm ---

    private void SaveLastFmKey(object sender, RoutedEventArgs e)
    {
        string key = LastFmKey.Text.Trim();
        if (key.Length > 0 && !Regex.IsMatch(key, @"\A[a-fA-F0-9]{32}\z"))
        {
            LastFmState.Show(T("La chiave API ha 32 caratteri. Ricontrollala.", "The API key has 32 characters. Check it again."));
            return;
        }
        try
        {
            LocalStore.Write(LocalStore.LastFmKey, key);
            lastFmKey = key.Length > 0 ? key : null;
            LastFmKey.Clear();
            ShowLastFmState();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        {
            LastFmState.Show(T("Impossibile salvare la chiave su questo computer.", "Couldn’t save the key on this computer."));
        }
    }

    private void ShowLastFmState()
    {
        LastFmState.Show(lastFmKey is null ? T("Non attivo: uso solo Deezer.", "Off: using Deezer only.") : T("Attivo. Per disattivarlo, salva il campo vuoto.", "On. To turn it off, save an empty field."));
        SharingNote.Show(lastFmKey is null ? T("Deezer riceve titoli e artisti scelti.", "Deezer receives titles and artists.") : T("Deezer e Last.fm ricevono titoli e artisti scelti.", "Deezer and Last.fm receive your picked titles and artists."));
    }

    private void OpenLastFm(object sender, RoutedEventArgs e) => host.OpenUrl("https://www.last.fm/api/account/create");

    // --- Messaggi ---

    private void NameChanged(object sender, TextChangedEventArgs e) => ClearError(sender, e);

    private void ClearError(object sender, RoutedEventArgs e)
    {
        if (host is null) return;
        FormError.Visibility = Visibility.Collapsed;
        Refresh();
    }

    private void ShowError(Say message)
    {
        FormError.Show(message);
        FormError.Visibility = Visibility.Visible;
        UpdateLayout();
        FormError.BringIntoView();
        host.Tell(message, isError: true);
    }

    private bool IsExpected(Exception error) => host.Lifetime.IsCancellationRequested ||
        error is SpotifyException or HttpRequestException or InvalidDataException or JsonException or OperationCanceledException;

    private static Say Describe(Exception error) => error switch
    {
        SpotifyException or InvalidDataException => Why(error),
        JsonException => T("Il servizio ha restituito una risposta non leggibile.", "The service returned an unreadable response."),
        _ => T("Connessione non riuscita. Controlla la rete e riprova.", "Connection failed. Check your network and try again.")
    };

    private void Report(Exception error, Say? suffix = null)
    {
        if (host.Lifetime.IsCancellationRequested) return;
        if (error is SpotifyException { Status: HttpStatusCode.Unauthorized }) host.DropSession();
        host.Tell(Describe(error) + (suffix ?? Say.None), isError: true);
    }
}
