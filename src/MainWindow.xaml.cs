using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using static Kintune.Lang;

namespace Kintune;

public partial class MainWindow : Window
{
    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");
    private readonly CancellationTokenSource lifetime = new();
    private readonly HttpClient http;
    private readonly SpotifyClient spotify;
    private readonly InkMap inks;
    private readonly SemaphoreSlim refreshing = new(1, 1);
    private SpotifySession? session;
    private string? clientId;
    private string[] historyFiles = [];
    private string? libraryFile;
    private string? genresFile;
    private PlaylistResult? preview;
    private string? playlistUrl;
    private bool submitted;
    private bool saved;
    private bool stale;
    private CancellationTokenSource? connecting;
    private Action? undo;
    private bool busy;
    private bool checking;
    private DateTimeOffset updatesAfter;

    public MainWindow() : this(new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
    {
        // Chi apre Kintune per la prima volta parte dalla guida.
        if (session is null && clientId is null && LocalStore.Read(LocalStore.Choices) is null) GuideTab.IsChecked = true;
        Loaded += (_, _) =>
        {
            if (App.JustUpdated) Tell(T($"Kintune è stato aggiornato alla versione {UpdateClient.Installed}.", $"Kintune has been updated to version {UpdateClient.Installed}."));
            _ = CheckUpdatesAsync(UpdateClient.Default(), asked: false);
        };
    }

    internal MainWindow(HttpClient http, SpotifySession? session = null)
    {
        this.http = http;
        this.session = session ?? RestoreSession();
        spotify = new SpotifyClient(http);
        CoverArt.Http = http;
        clientId = LocalStore.Read(LocalStore.ClientId);
        var choices = SavedChoices.Read();
        Lang.Current.English = choices?.Language is { } language ? language == "en" : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "it";
        InitializeComponent();
        TitleBar.Blend(this, (Color)FindResource("CanvasColor"), (Color)FindResource("InkColor"));
        inks = (InkMap)FindResource("ArtistInks");
        Score.NoteChosen += index =>
        {
            TrackList.SelectedIndex = index;
            TrackList.ScrollIntoView(TrackList.SelectedItem);
        };
        SizeChanged += (_, e) =>
        {
            Score.Staves = e.NewSize.Height < 680 ? 52 : 92;
            ShufflePage.FitScore(Score.Staves);
            // Il personaggio cresce con la finestra senza coprire testo e partitura.
            double room = Math.Clamp(e.NewSize.Height - 400, 180, 420);
            Mascot.Height = room;
            ShufflePage.FitMascot(room, e.NewSize.Height < 680 ? 72 : 120);
            Sketch.Height = e.NewSize.Height < 680 ? 72 : 120;
        };
        ShufflePage.Attach(this, spotify, new AffinityClient(http));
        GuidePage.Attach(this);
        ShowLanguage();
        if (choices is not null) Restore(choices);
        PlaylistName.TextChanged += (_, _) => RenamePreview();
        TrackCount.TextChanged += (_, _) =>
        {
            FieldError(CountError, null);
            SettingsChanged();
        };
        TrackCount.LostKeyboardFocus += (_, _) =>
        {
            if (!TryReadCount(out _)) FieldError(CountError, T("Inserisci un numero maggiore di zero.", "Enter a number greater than zero."));
        };
        Period.SelectionChanged += (_, _) => SettingsChanged();
        PlaylistSource.SelectionChanged += (_, _) => SettingsChanged();
        KeyDown += (_, e) =>
        {
            // I campi di testo hanno il loro Ctrl+Z, che ha la precedenza.
            if (e.Key != Key.Z || Keyboard.Modifiers != ModifierKeys.Control || !UndoButton.IsVisible || !UndoButton.IsEnabled) return;
            e.Handled = true;
            UndoLast(this, e);
        };
        Closed += (_, _) =>
        {
            RememberChoices();
            lifetime.Cancel();
            http.Dispose();
        };
        UpdateControls();
    }

    private void SwitchLanguage(object sender, RoutedEventArgs e)
    {
        Lang.Current.English = !Lang.Current.English;
        ShowLanguage();
        RememberChoices();
    }

    private void ShowLanguage()
    {
        bool english = Lang.Current.English;
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(english ? "en-GB" : "it-IT");
        foreach (var (mark, active) in new[] { (ItalianMark, !english), (EnglishMark, english) })
        {
            mark.SetResourceReference(Border.BackgroundProperty, active ? "Selected" : "SideSurface");
            mark.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, active ? "OnSelected" : "Muted");
        }
    }

    private void RememberChoices()
    {
        TryStore(LocalStore.Choices, ShufflePage.Remember(new SavedChoices
        {
            HistoryCount = TrackCount.Text, HistoryName = PlaylistName.Text, Period = Period.SelectedIndex, Source = PlaylistSource.SelectedIndex,
            HistoryFiles = historyFiles, LibraryFile = libraryFile, GenresFile = genresFile,
            Language = Lang.Current.English ? "en" : "it", ShuffleOpen = ShuffleTab.IsChecked == true, History = Draft(),
            CheckUpdates = ChecksUpdates, UpdatesAfter = updatesAfter
        }).Write());
    }

    private SavedChoices.HistoryDraft? Draft() => preview is not { Tracks.Count: > 0 } || saved ? null
        : new(preview.Tracks.ToArray(), preview.Saved, preview.Ignored, preview.Plays, preview.Mode, PreviewTitle.Text, Say.Of(PreviewCaption),
            PreviewNote.Visibility == Visibility.Visible ? Say.Of(PreviewNote) : null, stale, submitted, playlistUrl);

    private void Resume(SavedChoices.HistoryDraft draft)
    {
        var tracks = (draft.Tracks ?? []).Where(track => track is { Uri: not null, Title: not null, Artist: not null, Reason: not null } &&
            PlaylistEngine.TrackUri().IsMatch(track.Uri)).ToArray();
        if (tracks.Length == 0) return;
        preview = new PlaylistResult(tracks, draft.Saved, draft.Ignored, draft.Plays, draft.Mode);
        (stale, submitted, playlistUrl) = (draft.Stale, draft.Submitted, SavedChoices.PlaylistUrl(draft.Url));
        ShowTracks();
        PreviewTitle.Text = draft.Title;
        PreviewCaption.Show(draft.Caption ?? Say.None);
        PreviewNote.Show(draft.Note ?? Say.None);
        PreviewNote.Visibility = draft.Note is not { It.Length: > 0 } ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowTracks()
    {
        WriteScore(preview!.Tracks);
        TrackList.ItemsSource = preview.Tracks;
        TrackList.Visibility = preview.Tracks.Count > 0 ? Visibility.Visible : Visibility.Hidden;
        EmptyPreview.Visibility = preview.Tracks.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Restore(SavedChoices choices)
    {
        if (choices.HistoryCount.Length > 0) TrackCount.Text = choices.HistoryCount;
        if (choices.HistoryName.Trim().Length > 0) PlaylistName.Text = choices.HistoryName == "Riascolti" ? "Kintune" : choices.HistoryName; // Il nome proposto prima del cambio.
        Period.SelectedIndex = Math.Clamp(choices.Period, 0, Period.Items.Count - 1);
        PlaylistSource.SelectedIndex = Math.Clamp(choices.Source, 0, PlaylistSource.Items.Count - 1);
        // I file spostati o cancellati vanno scelti di nuovo.
        if (choices.HistoryFiles.Length > 0 && choices.HistoryFiles.All(File.Exists)) historyFiles = choices.HistoryFiles;
        if (File.Exists(choices.LibraryFile)) libraryFile = choices.LibraryFile;
        if (File.Exists(choices.GenresFile)) genresFile = choices.GenresFile;
        (ChecksUpdates, updatesAfter) = (choices.CheckUpdates, choices.UpdatesAfter);
        ShowFiles();
        InvalidatePreview();
        if (choices.History is { } draft) Resume(draft);
        ShufflePage.Restore(choices);
        if (choices.ShuffleOpen) ShuffleTab.IsChecked = true;
        if (choices.ShuffleOpen ? ShufflePage.HasPreview : preview is not null) Tell(T("Ho ripreso l’anteprima che non avevi salvato.", "Your unsaved preview is back."));
    }

    private void ShowFiles()
    {
        if (historyFiles.Length > 0)
        {
            HistoryCaption.Show(historyFiles.Length == 1 ? Say.Same(Path.GetFileName(historyFiles[0])) : T($"{historyFiles.Length} file selezionati", $"{historyFiles.Length} files selected"));
            HistoryCaption.ToolTip = string.Join(Environment.NewLine, historyFiles);
            HistoryButton.Show(T("Cambia…", "Change…"));
        }
        if (libraryFile is not null)
        {
            LibraryCaption.Text = Path.GetFileName(libraryFile);
            LibraryCaption.ToolTip = libraryFile;
            LibraryButton.Show(T("Cambia…", "Change…"));
        }
        GenresCaption.Show(genresFile is null ? T("Un file JSON che dice i generi di ogni artista aiuta a trovare brani affini.", "A JSON file listing each artist’s genres helps find related tracks.") : Say.Same(Path.GetFileName(genresFile)));
        GenresCaption.ToolTip = genresFile;
        RemoveGenresButton.Visibility = genresFile is null ? Visibility.Collapsed : Visibility.Visible;
    }

    internal bool IsConnected => session is not null;
    internal bool IsBusy => busy;
    internal CancellationToken Lifetime => lifetime.Token;

    internal async Task<SpotifySession> SessionAsync(CancellationToken cancellation)
    {
        // Una richiesta alla volta: ogni rinnovo può sostituire il token precedente.
        await refreshing.WaitAsync(cancellation);
        try
        {
            if (session is not { } current)
                throw new SpotifyException(T("Collega Spotify per continuare.", "Connect Spotify to continue."), HttpStatusCode.Unauthorized);
            if (current.Expires > DateTimeOffset.UtcNow) return current;
            // Annullare qui perderebbe il nuovo token, quindi il rinnovo si ferma solo alla chiusura dell'app.
            var renewed = await spotify.RefreshAsync(current, lifetime.Token);
            if (session is null) throw new SpotifyException(T("Spotify è stato scollegato.", "Spotify was disconnected."), HttpStatusCode.Unauthorized);
            session = renewed;
            RememberSession(renewed);
            return renewed;
        }
        finally { refreshing.Release(); }
    }

    internal void DropSession()
    {
        ForgetSession();
        UpdateControls();
    }

    // Si conserva solo il token di rinnovo: quello di accesso dura poco e si richiede al primo uso.
    private static SpotifySession? RestoreSession() =>
        LocalStore.Read(LocalStore.Session)?.Split('\n') is [{ Length: > 0 } client, { Length: > 0 } refresh]
            ? new SpotifySession(client, "", refresh, DateTimeOffset.MinValue) : null;

    private static bool RememberSession(SpotifySession value) => TryStore(LocalStore.Session, value.ClientId + "\n" + value.RefreshToken);

    private void ForgetSession()
    {
        // Un'altra finestra può aver già salvato un collegamento più recente: quello resta.
        if (session is not null && RestoreSession()?.RefreshToken == session.RefreshToken) TryStore(LocalStore.Session, "");
        session = null;
    }

    /// <summary>Cercare aggiornamenti all'avvio. Si spegne dalla guida.</summary>
    internal bool ChecksUpdates { get; set; } = true;

    /// <summary>
    /// Cerca una nuova versione e la propone. All'avvio lo fa senza disturbare se non riesce o se non c'è nulla di nuovo;
    /// con <paramref name="asked"/> l'ha chiesto l'utente, che riceve sempre una risposta.
    /// </summary>
    internal async Task CheckUpdatesAsync(UpdateClient client, bool asked)
    {
        using var _ = client;
        if (checking || !asked && (!ChecksUpdates || DateTimeOffset.Now < updatesAfter && updatesAfter < DateTimeOffset.Now.AddDays(1))) return;
        checking = true;
        try
        {
            if (asked) Tell(T("Cerco aggiornamenti…", "Checking for updates…"));
            Update? update;
            try { update = await Task.Run(() => client.CheckAsync(lifetime.Token)); }
            catch (UpdateException error)
            {
                if (asked) Tell(error.Reason, isError: true);
                return;
            }
            if (update is null)
            {
                if (asked) Tell(T($"Kintune è aggiornato: la {UpdateClient.Installed} è l’ultima versione.", $"Kintune is up to date: {UpdateClient.Installed} is the latest version."));
                return;
            }
            // Mai sopra un'altra finestra di dialogo o durante una generazione.
            while (busy || System.Windows.Interop.ComponentDispatcher.IsThreadModal) await Task.Delay(400, lifetime.Token);
            Propose(client, update, Environment.ProcessPath!);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally { checking = false; }
    }

    private void Propose(UpdateClient client, Update update, string exe)
    {
        var offer = new UpdateWindow(this, client, update, exe);
        if (offer.ShowDialog() != true)
        {
            updatesAfter = DateTimeOffset.Now.AddDays(1);
            RememberChoices();
            Tell(T("Aggiornamento rimandato. Puoi farlo quando vuoi dalla Guida, in Aggiornamenti.", "Update postponed. You can do it any time from the Guide, under Updates."));
            return;
        }
        // Prima dello scambio: dopo, l'exe aperto non è più al suo posto e .NET non può caricare le parti non ancora usate, come la cifratura.
        RememberChoices();
        bool swapped = false;
        try
        {
            UpdateFiles.Swap(exe);
            swapped = true;
            // La nuova versione aspetta che questa si chiuda, dopo aver salvato scelte e anteprima.
            App.Launch(exe);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            try { if (swapped) UpdateFiles.Undo(exe); }
            catch (Exception second) when (second is IOException or UnauthorizedAccessException) { error = second; }
            UpdateFiles.Delete(UpdateFiles.New(exe));
            var failure = new UpdateWindow(this, client, update, exe);
            failure.Fail(UpdateWindow.Reason(error));
            failure.ShowDialog();
            return;
        }
        Close();
    }

    private void ShowSection(object sender, RoutedEventArgs e)
    {
        if (Status is null) return; // La finestra è ancora in costruzione.
        bool shuffle = ShuffleTab.IsChecked == true;
        ShufflePage.Visibility = shuffle ? Visibility.Visible : Visibility.Collapsed;
        bool guide = GuideTab.IsChecked == true;
        GuidePage.Visibility = guide ? Visibility.Visible : Visibility.Collapsed;
        HistoryPage.Visibility = shuffle || guide ? Visibility.Collapsed : Visibility.Visible;
        if (!busy) Tell(guide ? T("Puoi tornare alla guida quando vuoi.", "You can come back to the guide whenever you like.") : shuffle ? T("Scegli le canzoni di partenza, poi premi Genera playlist.", "Pick your starting songs, then press Generate playlist.")
            : T("I file vengono elaborati sul dispositivo.", "Your files are processed on this device."));
    }

    internal void OpenGuide(int chapter)
    {
        GuidePage.Open(chapter);
        GuideTab.IsChecked = true;
    }

    private void OpenFilesGuide(object sender, RoutedEventArgs e) => OpenGuide(GuideView.Files);

    internal IReadOnlyList<string> HistoryFiles => historyFiles;

    internal void ChooseHistory(object sender, RoutedEventArgs e)
    {
        var dialog = Dialog(T("Scegli la cronologia estesa", "Choose your extended history"), T("Archivi Spotify (*.zip;*.json)|*.zip;*.json", "Spotify archives (*.zip;*.json)|*.zip;*.json"), multiple: true);
        if (dialog.ShowDialog(this) != true) return;
        historyFiles = dialog.FileNames;
        ShowFiles();
        FieldError(HistoryError, null);
        SettingsChanged();
    }

    private void ChooseLibrary(object sender, RoutedEventArgs e)
    {
        var dialog = Dialog(T("Scegli i brani con Mi piace", "Choose your Liked Songs"), T("Archivi Spotify (*.zip;*.json)|*.zip;*.json", "Spotify archives (*.zip;*.json)|*.zip;*.json"));
        if (dialog.ShowDialog(this) != true) return;
        libraryFile = dialog.FileName;
        ShowFiles();
        FieldError(LibraryError, null);
        SettingsChanged();
    }

    private void ChooseGenres(object sender, RoutedEventArgs e)
    {
        var dialog = Dialog(T("Scegli il file dei generi", "Choose the genres file"), "JSON (*.json)|*.json");
        if (dialog.ShowDialog(this) != true) return;
        genresFile = dialog.FileName;
        ShowFiles();
        SettingsChanged();
    }

    private void RemoveGenres(object sender, RoutedEventArgs e)
    {
        genresFile = null;
        ShowFiles();
        SettingsChanged();
    }

    private void CopyGenresExample(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText("""
                {
                  "Massive Attack": ["trip-hop", "electronic"],
                  "Metallica": ["metal"]
                }
                """);
            Tell(T("Esempio copiato. Incollalo in un file di testo e salvalo come .json.", "Example copied. Paste it into a text file and save it as .json."));
        }
        catch (System.Runtime.InteropServices.ExternalException) { Tell(T("Appunti non disponibili. Riprova.", "Clipboard not available. Try again."), isError: true); }
    }

    private static OpenFileDialog Dialog(string title, string filter, bool multiple = false) =>
        new() { Title = title, Filter = filter, Multiselect = multiple, CheckFileExists = true };

    private async void Generate(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        if (historyFiles.Length == 0 || libraryFile is null)
        {
            FieldError(HistoryError, historyFiles.Length == 0 ? T("Scegli un file di cronologia.", "Choose a history file.") : null);
            FieldError(LibraryError, libraryFile is null ? T("Scegli il file dei Mi piace.", "Choose your Liked Songs file.") : null);
            FocusField(historyFiles.Length == 0 ? HistoryButton : LibraryButton);
            return;
        }
        string name = PlaylistName.Text.Trim();
        if (name.Length == 0)
        {
            FieldError(NameError, T("Scrivi un nome per la playlist.", "Enter a playlist name."));
            FocusField(PlaylistName);
            return;
        }
        if (!TryReadCount(out int limit))
        {
            FieldError(CountError, T("Inserisci un numero maggiore di zero.", "Enter a number greater than zero."));
            FocusField(TrackCount);
            return;
        }

        var mode = SelectedMode;
        string[] history = historyFiles;
        string library = libraryFile;
        string? genres = genresFile;
        int period = int.Parse((string)((ComboBoxItem)Period.SelectedItem).Tag, CultureInfo.InvariantCulture);
        InvalidatePreview();
        SetBusy(true);
        Sketch.Working = Score.Working = true;
        GenerateButton.Show(T("Generazione…", "Generating…"));
        EmptyTitle.Show(T("Selezione dei brani…", "Selecting tracks…"));
        EmptyHint.Show(T("Kintune sta leggendo i file importati.", "Kintune is reading your files."));
        Tell(T("Lettura dei file e selezione dei brani…", "Reading files and selecting tracks…"));
        try
        {
            var result = await Task.Run(() => PlaylistEngine.Generate(history, library, genres, period, limit, lifetime.Token, mode));
            Say? catalogNote = null;
            if (result.Discovery is { Artists.Count: > 0 } discovery && session is not null &&
                (limit > 1 || result.Tracks.All(track => !track.IsSaved)))
            {
                EmptyTitle.Show(T("Ricerca di brani affini…", "Finding related tracks…"));
                EmptyHint.Show(T("Kintune sta cercando nel catalogo Spotify.", "Kintune is searching the Spotify catalog."));
                Tell(T("Ricerca nel catalogo Spotify…", "Searching the Spotify catalog…"));
                try
                {
                    var catalog = await spotify.FindCatalogTracksAsync(await SessionAsync(lifetime.Token), discovery, limit, lifetime.Token);
                    result = PlaylistEngine.WithCatalog(result, catalog, limit);
                }
                catch (Exception error) when (!lifetime.IsCancellationRequested &&
                    error is SpotifyException or HttpRequestException or InvalidDataException or System.Text.Json.JsonException or OperationCanceledException)
                {
                    if (error is SpotifyException { Status: HttpStatusCode.Unauthorized }) ForgetSession();
                    catalogNote = T("Catalogo Spotify non disponibile. Ho usato i file importati.", "Spotify catalog not available. Used your files only.");
                }
            }
            preview = result;
            ShowTracks();
            EmptyTitle.Show(T("Nessun brano corrispondente", "No matching tracks"));
            EmptyHint.Show(T("Prova un periodo più ampio o un’esportazione aggiornata dei Mi piace.", "Try a longer period or a newer Liked Songs export."));
            PreviewTitle.Text = name;
            int count = preview.Tracks.Count;
            int outside = preview.Tracks.Count(track => !track.IsSaved);
            PreviewCaption.Show(mode == PlaylistMode.Mixed
                ? Tracks(count) + T($" · {N(count - outside)} dai Mi piace · {(outside == 1 ? "1 affine" : N(outside) + " affini")}.",
                    $" · {E(count - outside)} from Liked Songs · {E(outside)} related.")
                : Tracks(count) + T($" · {N(preview.Saved)} Mi piace importati · {N(preview.Plays)} ascolti.",
                    $" · {E(preview.Saved)} Liked Songs imported · {E(preview.Plays)} plays."));
            var notes = new List<Say>(2);
            if (count < limit) notes.Add(T($"Disponibili {N(count)} dei {N(limit)} brani richiesti.", $"{E(count)} of the {E(limit)} tracks requested are available."));
            if (preview.Ignored > 0) notes.Add(T($"Esclusi senza link Spotify: {N(preview.Ignored)}.", $"Skipped, no Spotify link: {E(preview.Ignored)}."));
            if (catalogNote is not null) notes.Add(catalogNote);
            else if (mode == PlaylistMode.Mixed && session is null)
                notes.Add(T("Collega Spotify per cercare anche brani che non hai ancora ascoltato.", "Connect Spotify to also find tracks you haven’t played yet."));
            PreviewNote.Show(Say.Join(notes));
            PreviewNote.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            Tell(T("Anteprima aggiornata.", "Preview updated."));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            EmptyTitle.Show(T("Impossibile leggere i file", "Can’t read the files"));
            EmptyHint.Show(T("Controlla i file selezionati e genera di nuovo la playlist.", "Check the selected files and generate the playlist again."));
            Say detail = error switch
            {
                FileNotFoundException missing => T($"File non trovato: {Path.GetFileName(missing.FileName)}.", $"File not found: {Path.GetFileName(missing.FileName)}."),
                DirectoryNotFoundException => T("La cartella del file selezionato non è più disponibile.", "The selected file’s folder is no longer available."),
                UnauthorizedAccessException => T("Impossibile accedere al file. Controlla i permessi o scegli un altro file.", "Can’t access the file. Check its permissions or choose another one."),
                _ => Why(error)
            };
            Tell(detail, isError: true);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            Sketch.Working = Score.Working = false;
            GenerateButton.Show(T("Genera playlist", "Generate playlist"));
            SetBusy(false);
        }
    }

    /// <summary>Nella partitura della cronologia hanno un colore gli artisti più presenti; gli altri restano neutri.</summary>
    private void WriteScore(IReadOnlyList<RankedTrack> tracks)
    {
        inks.Keep([]);
        foreach (var artist in tracks.Where(track => track.Artist.Length > 0).GroupBy(track => Names.Key(track.Artist))
            .OrderByDescending(group => group.Count()).ThenByDescending(group => group.Max(track => track.Score)).Take(Inks.All.Length))
            inks.Assign(artist.Key);
        double top = tracks.Select(track => track.Score).DefaultIfEmpty().Max();
        Score.Show(tracks.Select(track => new ScoreNote([inks.IndexOf(track.Artist)], top > 0 ? track.Score / top : 0,
            $"{track.Title}, {track.Artist}")).ToArray(), tracks.Count);
        Score.Visibility = Actions.Visibility = tracks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MoreTracks(object sender, RoutedEventArgs e) => StepCount(TrackCount, 1, 999_999);
    private void FewerTracks(object sender, RoutedEventArgs e) => StepCount(TrackCount, -1, 999_999);

    internal static void StepCount(TextBox field, int step, int max)
    {
        int count = int.TryParse(field.Text, NumberStyles.None, Italian, out int value) ? value : 0;
        field.Text = Math.Clamp(count + step, 1, max).ToString(CultureInfo.InvariantCulture);
    }

    internal void ConnectSpotify(object sender, RoutedEventArgs e)
    {
        if (connecting is not null) connecting.Cancel();
        else if (busy) return;
        else if (session is not null) OpenOptions(sender, e);
        else if (clientId is not null) Connect(clientId);
        else ChangeClientId(sender, e);
    }

    private void OpenOptions(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        var target = session is null ? OptionsButton : ConnectButton;
        var menu = OptionsMenu();
        menu.PlacementTarget = target;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        // Il bordo destro del menu resta allineato al pulsante, dentro la finestra.
        menu.HorizontalOffset = target.ActualWidth + 14;
        menu.Loaded += (_, _) => menu.HorizontalOffset = target.ActualWidth - menu.ActualWidth + 14;
        menu.IsOpen = true;
    }

    private ContextMenu OptionsMenu()
    {
        var menu = new ContextMenu { Style = (Style)FindResource("Menu"), FontFamily = FontFamily };
        void Add(string header, RoutedEventHandler action)
        {
            var row = new MenuItem { Header = header, Style = (Style)FindResource("MenuRow") };
            row.Click += action;
            menu.Items.Add(row);
        }
        Add(T("Cambia Client ID…", "Change Client ID…"), ChangeClientId);
        if (clientId is not null) Add(T("Collega iPhone…", "Connect iPhone…"), (_, _) => PhoneDialog().ShowDialog());
        if (session is not null) Add(T("Scollega Spotify", "Disconnect Spotify"), Disconnect);
        return menu;
    }

    private void Disconnect(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        ForgetSession();
        ShufflePage.ForgetPlaylists();
        UpdateControls();
        Tell(T("Spotify scollegato. Kintune ha dimenticato il collegamento.", "Spotify disconnected. Kintune has forgotten the connection."));
    }

    private void ChangeClientId(object sender, RoutedEventArgs e)
    {
        if (!busy && AskClientId() is { } id) Connect(id);
    }

    private async void Connect(string id)
    {
        using var current = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        connecting = current;
        SetBusy(true);
        Tell(T("Completa il collegamento nel browser. Se Spotify segnala un errore, annulla e controlla il Client ID.", "Finish connecting in your browser. If Spotify shows an error, cancel and check your Client ID."));
        try
        {
            session = await spotify.AuthorizeAsync(id, current.Token);
            clientId = id;
            bool remembered = TryStore(LocalStore.ClientId, id) & RememberSession(session);
            Tell(remembered ? T("Spotify collegato.", "Spotify connected.") : T("Spotify collegato, ma non riesco a ricordarlo su questo PC: al prossimo avvio dovrai rifarlo.", "Spotify connected, but it can’t be remembered on this PC: you’ll need to connect again next time."));
        }
        catch (Exception) when (lifetime.IsCancellationRequested) { }
        catch (OperationCanceledException) when (current.IsCancellationRequested) { Tell(T("Collegamento annullato.", "Connection cancelled.")); }
        catch (Exception error) { Tell(Why(error), isError: true); }
        finally
        {
            connecting = null;
            SetBusy(false);
        }
    }

    private static bool TryStore(string name, string value) => LocalStore.TryWrite(name, value);

    private string? AskClientId()
    {
        var (dialog, input) = ClientIdDialog();
        dialog.Owner = this;
        return dialog.ShowDialog() == true ? input.Text.Trim() : null;
    }

    private (Window Dialog, TextBox Input) ClientIdDialog()
    {
        var dialog = new Window
        {
            Title = T("Collega Spotify", "Connect Spotify"), Width = 485, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (System.Windows.Media.Brush)FindResource("Surface"),
            Foreground = (System.Windows.Media.Brush)FindResource("Ink"), FontSize = 15
        };
        dialog.Resources.MergedDictionaries.Add(Resources);
        dialog.FontFamily = FontFamily;
        TitleBar.Blend(dialog, (Color)FindResource("CanvasColor"), (Color)FindResource("InkColor"));
        var body = new StackPanel { Margin = new Thickness(20) };
        dialog.Content = body;
        body.Children.Add(new TextBlock
        {
            Text = T("Serve un’app Spotify personale: si crea una volta sola, con un account Premium.\n\n1. Apri il Dashboard e premi Create app.\n2. Incolla questo indirizzo in Redirect URIs e salva.\n3. Copia il Client ID e incollalo qui sotto.", "You need a personal Spotify app: you create it only once, with a Premium account.\n\n1. Open the Dashboard and press Create app.\n2. Paste this address into Redirect URIs and save.\n3. Copy the Client ID and paste it below."),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8)
        });
        var address = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var copy = new Button { Content = T("Copia", "Copy"), Margin = new Thickness(8, 0, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetName(copy, T("Copia il Redirect URI", "Copy the Redirect URI"));
        copy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(SpotifyClient.Redirect);
                copy.Show(T("Copiato", "Copied"));
            }
            catch (System.Runtime.InteropServices.ExternalException) { copy.Show(T("Riprova", "Try again")); }
        };
        DockPanel.SetDock(copy, Dock.Right);
        address.Children.Add(copy);
        var redirect = new TextBox { Text = SpotifyClient.Redirect, IsReadOnly = true };
        System.Windows.Automation.AutomationProperties.SetName(redirect, "Redirect URI");
        address.Children.Add(redirect);
        body.Children.Add(address);
        var dashboard = new Button { Content = T("Apri Dashboard Spotify", "Open Spotify Dashboard"), Margin = new Thickness(0, 0, 8, 0) };
        dashboard.Click += (_, _) => OpenUrl(GuideView.Dashboard);
        var guide = new Button { Content = T("Guida passo passo", "Step-by-step guide"), Style = (Style)FindResource("Quiet") };
        guide.Click += (_, _) =>
        {
            dialog.Close();
            OpenGuide(GuideView.Connecting);
        };
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { dashboard, guide } });
        var input = new TextBox { Text = clientId ?? "", MaxLength = 64, Margin = new Thickness(0, 0, 0, 8) };
        body.Children.Add(new Label { Content = "_Client ID", Target = input, Margin = new Thickness(0, 8, 0, 0) });
        body.Children.Add(input);
        var validation = new TextBlock { Style = (Style)FindResource("FieldError"), Margin = new Thickness(0, 0, 0, 8) };
        body.Children.Add(validation);
        body.Children.Add(new TextBlock
        {
            Text = T("Client ID e collegamento restano su questo PC, cifrati.", "Your Client ID and connection stay on this PC, encrypted."), Style = (Style)FindResource("Support")
        });
        body.Children.Add(new Expander
        {
            Header = T("Quali dati vengono inviati", "What data is sent"), Margin = new Thickness(0, 0, 0, 10),
            Content = new TextBlock
            {
                Style = (Style)FindResource("Support"),
                Text = T("A Spotify: il nome della playlist e gli ID dei brani da salvare. Con “Mi piace + affini”, anche i nomi degli artisti che ascolti di più.\n\nA Deezer, e a Last.fm se lo attivi: titolo e artista dei brani scelti in Custom Shuffle.\n\nCustom Shuffle legge anche le tue playlist, per scegliere i brani e per escludere quelli che ci sono già.",
                    "To Spotify: the playlist name and the IDs of the tracks to save. With “Liked + related”, also the names of the artists you play most.\n\nTo Deezer, and Last.fm if you turn it on: title and artist of the songs you pick in Custom Shuffle.\n\nCustom Shuffle also reads your playlists, to pick songs and to leave out the ones already there.")
            }
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var confirm = new Button { Content = T("Continua", "Continue"), IsDefault = true, Style = (Style)FindResource("Primary"), Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = T("Annulla", "Cancel"), IsCancel = true };
        confirm.Click += (_, _) =>
        {
            if (Regex.IsMatch(input.Text.Trim(), @"\A[a-fA-F0-9]{32}\z")) dialog.DialogResult = true;
            else FieldError(validation, T("Il Client ID ha 32 caratteri, solo numeri e lettere da A a F. Copialo dal Dashboard Spotify.", "The Client ID has 32 characters, only digits and letters A to F. Copy it from the Spotify Dashboard."));
        };
        buttons.Children.Add(confirm);
        buttons.Children.Add(cancel);
        body.Children.Add(buttons);
        dialog.Loaded += (_, _) => input.Focus();
        return (dialog, input);
    }

    /// <summary>Il Client ID in un QR, da inquadrare con Kintune per iPhone. Contiene solo quello: l'accesso si fa sul telefono.</summary>
    private Window PhoneDialog()
    {
        var dialog = new Window
        {
            Title = T("Collega iPhone", "Connect iPhone"), Width = 400, SizeToContent = SizeToContent.Height, Owner = IsLoaded ? this : null,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            Background = (System.Windows.Media.Brush)FindResource("Surface"),
            Foreground = (System.Windows.Media.Brush)FindResource("Ink"), FontSize = 15
        };
        dialog.Resources.MergedDictionaries.Add(Resources);
        dialog.FontFamily = FontFamily;
        TitleBar.Blend(dialog, (Color)FindResource("CanvasColor"), (Color)FindResource("InkColor"));
        var body = new StackPanel { Margin = new Thickness(20) };
        dialog.Content = body;
        body.Children.Add(new TextBlock
        {
            Text = T("Apri Kintune sull’iPhone, premi Inquadra il QR e punta la fotocamera qui.", "Open Kintune on your iPhone, press Scan the QR code and point the camera here."),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16)
        });

        // Fondo chiaro e margine di quattro quadretti: servono alla fotocamera.
        const int Dot = 7;
        var dark = QrCode.Encode("kintune-login://setup?client=" + clientId);
        var squares = new System.Windows.Media.GeometryGroup { FillRule = System.Windows.Media.FillRule.Nonzero };
        for (int row = 0; row < QrCode.Size; row++)
            for (int column = 0; column < QrCode.Size; column++)
                if (dark[row, column]) squares.Children.Add(new System.Windows.Media.RectangleGeometry(new Rect(column * Dot, row * Dot, Dot, Dot)));
        squares.Freeze();
        var code = new System.Windows.Shapes.Path { Data = squares, Fill = System.Windows.Media.Brushes.Black, Width = QrCode.Size * Dot, Height = QrCode.Size * Dot, SnapsToDevicePixels = true };
        System.Windows.Media.RenderOptions.SetEdgeMode(code, System.Windows.Media.EdgeMode.Aliased);
        var plate = new Border { Background = System.Windows.Media.Brushes.White, CornerRadius = new CornerRadius(12), Padding = new Thickness(4 * Dot), HorizontalAlignment = HorizontalAlignment.Center, Child = code };
        System.Windows.Automation.AutomationProperties.SetName(plate, T("QR con il Client ID", "QR code with the Client ID"));
        body.Children.Add(plate);
        body.Children.Add(new TextBlock
        {
            Text = T("Il QR contiene solo il Client ID. L’accesso a Spotify si fa sull’iPhone.", "The QR code only contains your Client ID. You sign in to Spotify on the iPhone."),
            Style = (Style)FindResource("Support"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 16, 0, 16)
        });
        body.Children.Add(new Button { Content = T("Chiudi", "Close"), IsCancel = true, IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right });
        return dialog;
    }

    private async void SaveSpotify(object sender, RoutedEventArgs e)
    {
        if (busy || preview is null || preview.Tracks.Count == 0 || submitted) return;
        if (session is null)
        {
            Tell(T("Collega Spotify, poi torna a Salva su Spotify.", "Connect Spotify, then press Save to Spotify again."));
            ConnectSpotify(sender, e);
            return;
        }

        SetBusy(true);
        playlistUrl = null;
        SaveButton.Show(T("Salvataggio…", "Saving…"));
        Tell(preview.Mode == PlaylistMode.LikedOnly
            ? T("Ricontrollo i Mi piace e salvo una playlist privata…", "Rechecking Liked Songs and saving a private playlist…")
            : T("Salvo la selezione mista come playlist privata…", "Saving the mix as a private playlist…"));
        int added = 0;
        try
        {
            var outcome = await spotify.PublishAsync(await SessionAsync(lifetime.Token), PreviewTitle.Text, preview.Tracks.Select(row => row.Uri),
                () => submitted = true,
                url => playlistUrl = url,
                count => added = count, lifetime.Token, preview.Mode);
            if (outcome.Added == 0)
            {
                Tell(T("Nessuno dei brani selezionati è più nei Mi piace dell’account collegato.", "None of the selected tracks are still in the connected account’s Liked Songs."));
            }
            else
            {
                Say excluded = outcome.Excluded > 0 ? T($" Brani esclusi dai Mi piace: {N(outcome.Excluded)}.", $" Tracks no longer in Liked Songs: {E(outcome.Excluded)}.") : Say.None;
                saved = true;
                SavedText.Show(T("Salvata su Spotify · ", "Saved to Spotify · ") + Tracks(outcome.Added));
                Tell(T($"Playlist privata salvata. Brani aggiunti: {N(outcome.Added)}.", $"Private playlist saved. Tracks added: {E(outcome.Added)}.") + excluded);
            }
        }
        catch (Exception error) when (!lifetime.IsCancellationRequested)
        {
            if (error is SpotifyException { Status: HttpStatusCode.Unauthorized }) ForgetSession();
            if (playlistUrl is null && error is SpotifyException apiError && (int)apiError.Status < 500)
                submitted = false;
            Say outcome = playlistUrl is not null
                ? T($" Playlist creata. Brani confermati: {N(added)}. Controlla il contenuto su Spotify.", $" Playlist created. Tracks confirmed: {E(added)}. Check it on Spotify.")
                : submitted ? T(" Controlla su Spotify se la playlist è stata creata prima di riprovare.", " Check on Spotify whether the playlist was created before trying again.") : Say.None;
            Tell(Why(error) + outcome, isError: true);
        }
        catch (Exception) when (lifetime.IsCancellationRequested) { }
        finally
        {
            SaveButton.Show(T("Salva su Spotify", "Save to Spotify"));
            SetBusy(false);
        }
    }

    private async void Export(object sender, RoutedEventArgs e)
    {
        if (preview?.Tracks.Count is not > 0) return;
        string title = PreviewTitle.Text;
        var tracks = preview.Tracks;
        var safeName = string.Concat(title.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '-' : ch)).TrimEnd('.', ' ');
        if (safeName.Length == 0) safeName = "playlist";
        var dialog = new SaveFileDialog { Title = T("Esporta la playlist", "Export the playlist"), Filter = T("File di testo (*.txt)|*.txt", "Text file (*.txt)|*.txt"),
            FileName = safeName + ".txt", AddExtension = true, DefaultExt = ".txt" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var lines = tracks.Select(track => string.Join(" — ", new[] { track.Title, track.Artist, PlaylistEngine.TrackUrl(track.Uri) }
                .Where(part => part.Length > 0)));
            await File.WriteAllLinesAsync(dialog.FileName, new[] { title, "" }.Concat(lines), Encoding.UTF8, lifetime.Token);
            Tell(T("Elenco esportato.", "List exported."));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Tell(Why(error), isError: true); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    private void CopyLinks(object sender, RoutedEventArgs e)
    {
        if (preview?.Tracks.Count is not > 0) return;
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, preview.Tracks.Select(row => PlaylistEngine.TrackUrl(row.Uri))));
            Tell(T("Link copiati.", "Links copied."));
        }
        catch (System.Runtime.InteropServices.ExternalException) { Tell(T("Appunti non disponibili. Usa Esporta elenco.", "Clipboard not available. Use Export instead."), isError: true); }
    }

    private void TrackSelected(object sender, SelectionChangedEventArgs e) => UpdateControls();

    private void OpenTrack(object sender, RoutedEventArgs e)
    {
        if (TrackList.SelectedItem is RankedTrack track) OpenUrl(PlaylistEngine.TrackUrl(track.Uri));
    }

    private void OpenTrackFromRow(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject origin &&
            ItemsControl.ContainerFromElement(TrackList, origin) is DataGridRow { Item: RankedTrack track })
            OpenUrl(PlaylistEngine.TrackUrl(track.Uri));
    }

    private void TrackListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || TrackList.SelectedItem is not RankedTrack track) return;
        e.Handled = true;
        OpenUrl(PlaylistEngine.TrackUrl(track.Uri));
    }

    private void OpenPlaylist(object sender, RoutedEventArgs e) { if (playlistUrl is not null) OpenUrl(playlistUrl); }

    private void OpenPrivacy(object sender, RoutedEventArgs e) => OpenUrl(GuideView.Privacy);

    internal void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { Tell(T("Impossibile aprire il browser. Indirizzo: ", "Couldn’t open the browser. Address: ") + url); }
    }

    private void RenamePreview()
    {
        string name = PlaylistName.Text.Trim();
        FieldError(NameError, name.Length == 0 ? T("Scrivi un nome per la playlist.", "Enter a playlist name.") : null);
        if (preview is not null) PreviewTitle.Show(name.Length == 0 ? T("Anteprima", "Preview") : Say.Same(name));
        UpdateControls();
    }

    private bool TryReadCount(out int count) =>
        int.TryParse(TrackCount.Text, NumberStyles.None, Italian, out count) && count > 0;

    private static void FocusField(FrameworkElement field)
    {
        field.BringIntoView();
        field.Focus();
    }

    private static void FieldError(TextBlock field, Say? error)
    {
        field.Show(error ?? Say.None);
        field.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
        if (error is not null) Announce(field);
    }

    private PlaylistMode SelectedMode => PlaylistSource.SelectedIndex == 1 ? PlaylistMode.Mixed : PlaylistMode.LikedOnly;

    /// <summary>L'anteprima pronta resta visibile finché non se ne genera un'altra.</summary>
    private void SettingsChanged()
    {
        if (preview?.Tracks.Count is not > 0)
        {
            InvalidatePreview();
            return;
        }
        stale = true;
        UpdateControls();
        Tell(T("Impostazioni cambiate. Premi Genera playlist per aggiornare l’anteprima.", "Settings changed. Press Generate playlist to update the preview."));
    }

    private void InvalidatePreview()
    {
        preview = null;
        playlistUrl = null;
        submitted = saved = stale = false;
        TrackList.ItemsSource = null;
        Score.Visibility = Actions.Visibility = Visibility.Collapsed;
        PreviewTitle.Show(T("Anteprima", "Preview"));
        PreviewCaption.Show(SelectedMode == PlaylistMode.LikedOnly
            ? T("I brani proposti vengono scelti dai tuoi Mi piace.", "Suggested tracks come from your Liked Songs.")
            : T("Combina i Mi piace con brani affini dalla cronologia e dal catalogo Spotify.", "Mixes your Liked Songs with related tracks from your history and the Spotify catalog."));
        PreviewNote.Visibility = Visibility.Collapsed;
        TrackList.Visibility = Visibility.Hidden;
        EmptyPreview.Visibility = Visibility.Visible;
        EmptyGuide.Visibility = historyFiles.Length > 0 && libraryFile is not null ? Visibility.Collapsed : Visibility.Visible;
        EmptyTitle.Show(T("La playlist prende forma qui", "Your playlist takes shape here"));
        EmptyHint.Show(historyFiles.Length > 0 && libraryFile is not null
            ? T("Scegli le impostazioni e premi Genera playlist.", "Choose your settings and press Generate playlist.")
            : T("Scegli la cronologia estesa e il file dei Mi piace per iniziare.", "Choose your extended history and Liked Songs file to start."));
        UpdateControls();
    }

    internal void SetBusy(bool value)
    {
        busy = value;
        UpdateControls();
        // Anche un arresto improvviso del PC non fa perdere l'anteprima appena preparata.
        if (!busy && !lifetime.IsCancellationRequested) RememberChoices();
    }

    private void UpdateControls()
    {
        if (CopyButton is null) return;
        ConnectText.Show(connecting is not null ? T("Annulla collegamento", "Cancel connection") : session is null ? T("Collega Spotify", "Connect Spotify") : T("Spotify collegato", "Spotify connected"));
        ConnectArrow.Visibility = session is not null && connecting is null ? Visibility.Visible : Visibility.Collapsed;
        ConnectButton.IsEnabled = !busy || connecting is not null;
        OptionsButton.Visibility = session is null && clientId is not null && connecting is null ? Visibility.Visible : Visibility.Collapsed;
        OptionsButton.IsEnabled = UndoButton.IsEnabled = !busy;
        Inputs.IsEnabled = !busy;
        PlaylistSource.IsEnabled = !busy;
        GenerateButton.IsEnabled = !busy;
        GenerateButton.Style = (Style)FindResource(preview?.Tracks.Count > 0 && !stale ? typeof(Button) : "Primary");
        bool hasTracks = preview?.Tracks.Count > 0;
        PlaylistButton.Visibility = playlistUrl is null ? Visibility.Collapsed : Visibility.Visible;
        SaveButton.Visibility = playlistUrl is null ? Visibility.Visible : Visibility.Collapsed;
        SavedMark.Visibility = saved ? Visibility.Visible : Visibility.Collapsed;
        PreviewCaption.Visibility = saved ? Visibility.Collapsed : Visibility.Visible;
        TrackButton.IsEnabled = TrackList.SelectedItem is RankedTrack;
        bool hasName = !string.IsNullOrWhiteSpace(PlaylistName.Text);
        CopyButton.IsEnabled = hasTracks;
        ExportButton.IsEnabled = hasTracks && hasName;
        SaveButton.IsEnabled = !busy && hasTracks && hasName && !submitted;
        ShufflePage.Refresh();
        GuidePage.Refresh();
    }

    /// <summary>Mostra un messaggio con un comando per tornare indietro, valido fino al messaggio successivo.</summary>
    internal void Offer(Say? message, Say label, Action action)
    {
        if (message is not null) Tell(message);
        undo = action;
        UndoButton.Show(label);
        UndoButton.Visibility = Visibility.Visible;
    }

    internal void DropOffer()
    {
        undo = null;
        UndoButton.Visibility = Visibility.Collapsed;
    }

    private void UndoLast(object sender, RoutedEventArgs e)
    {
        if (busy || undo is not { } action) return;
        Tell(T("Ripristinato.", "Undone."));
        action();
    }

    internal void Tell(Say message, bool isError = false)
    {
        DropOffer();
        Status.Foreground = (System.Windows.Media.Brush)FindResource(isError ? "ErrorInk" : "Muted");
        Status.Show(message);
        Announce(Status);
    }

    private static void Announce(TextBlock field)
    {
        if (System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(field) is { } peer)
            peer.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
    }
}








