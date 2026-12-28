using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using static Kintune.Lang;

namespace Kintune;

/// <summary>La guida dentro l'app: come collegare Spotify, preparare i file e creare una playlist.</summary>
public partial class GuideView : UserControl
{
    internal const string Dashboard = "https://developer.spotify.com/dashboard";
    internal const string Privacy = "https://www.spotify.com/account/privacy/";
    internal const int Start = 0, Connecting = 1, Files = 3;

    private readonly List<StackPanel> pages = [];
    private readonly List<Button> connects = [];
    private CheckBox? checks;
    private MainWindow host = null!;

    public GuideView() => InitializeComponent();

    internal void Attach(MainWindow window)
    {
        host = window;
        Version.Text = "Kintune " + typeof(GuideView).Assembly.GetName().Version!.ToString(3);
        Write();
        Open(Start);
    }

    internal void Open(int chapter) => ((RadioButton)Chapters.Children[chapter]).IsChecked = true;

    internal void Refresh()
    {
        if (checks is not null) checks.IsChecked = host.ChecksUpdates;
        foreach (var connect in connects)
        {
            connect.IsEnabled = !host.IsBusy && !host.IsConnected;
            connect.Show(host.IsConnected ? T("Spotify collegato", "Spotify connected") : T("Collega Spotify", "Connect Spotify"));
        }
    }

    private void Write()
    {
        var start = Chapter(T("Primi passi", "Getting started"),
            T("Kintune crea playlist private sul tuo account Spotify. Ci sono due modi per farlo.", "Kintune creates private playlists in your Spotify account. There are two ways to do it."));
        Topic(start, Say.Same("Custom Shuffle"), T("Scegli una o più canzoni e Kintune trova brani affini. È il modo più rapido: basta collegare Spotify.",
            "Pick one or more songs and Kintune finds related tracks. It’s the quickest way: you only need to connect Spotify."));
        Topic(start, T("Dalla cronologia", "From history"), T("Kintune legge i file con i tuoi ascolti e sceglie tra i brani che ti piacciono. Prima devi chiedere i file a Spotify.",
            "Kintune reads the files with your listening history and chooses from the songs you like. You need to request the files from Spotify first."));
        Topic(start, T("Cosa ti serve", "What you need"), T("Un account Spotify Premium: Spotify lo richiede per collegare app come questa. Il collegamento si prepara una volta sola, in pochi minuti.",
            "A Spotify Premium account: Spotify requires it to connect apps like this one. You set up the connection only once, in a few minutes."));
        Row(start, Link(T("Come collegare Spotify", "How to connect Spotify"), () => Open(Connecting), primary: true));

        var connect = Chapter(T("Collegare Spotify", "Connecting Spotify"),
            T("Kintune usa un’app Spotify tua, gratuita e personale. Serve solo a ottenere un codice, il Client ID. Non devi programmare niente.",
                "Kintune uses a Spotify app of your own, free and personal. You only need it to get a code, the Client ID. There’s nothing to program."));
        Step(connect, 1, T("Apri il Dashboard Spotify", "Open the Spotify Dashboard"),
            T("Accedi con il tuo account Premium e, se richiesto, accetta i termini per sviluppatori.", "Sign in with your Premium account and accept the developer terms if asked."),
            Link(T("Apri il Dashboard", "Open the Dashboard"), () => host.OpenUrl(Dashboard)));
        Step(connect, 2, T("Premi Create app", "Press Create app"),
            T("Nome e descrizione sono liberi: per esempio Kintune e Le mie playlist. Se ti chiede quali API vuoi usare, spunta Web API.",
                "The name and description are up to you: for example Kintune and My playlists. If it asks which APIs you want to use, tick Web API."));
        Step(connect, 3, T("Incolla l’indirizzo in Redirect URIs", "Paste the address into Redirect URIs"),
            T("Deve essere identico, compreso 127.0.0.1. Premi Add, poi Save in fondo alla pagina.", "It must match exactly, including 127.0.0.1. Press Add, then Save at the bottom of the page."),
            Address());
        Step(connect, 4, T("Copia il Client ID", "Copy the Client ID"),
            T("Lo trovi nella pagina dell’app appena creata: 32 caratteri tra numeri e lettere. Il Client secret non serve: non darlo a nessuno.",
                "You’ll find it on the page of the app you just created: 32 digits and letters. You don’t need the Client secret: don’t share it with anyone."));
        var button = Link(T("Collega Spotify", "Connect Spotify"), () => host.ConnectSpotify(this, new RoutedEventArgs()), primary: true);
        connects.Add(button);
        Step(connect, 5, T("Collega Kintune", "Connect Kintune"),
            T("Incolla il Client ID e premi Continua. Si apre il browser: conferma con Accetta e torna qui. Kintune resta collegato anche dopo la chiusura.",
                "Paste the Client ID and press Continue. Your browser opens: confirm with Agree and come back here. Kintune stays connected after you close it."),
            button);

        var shuffle = Chapter(Say.Same("Custom Shuffle"), T("Una playlist nuova che parte dalle canzoni che scegli tu.", "A new playlist that starts from the songs you choose."));
        Step(shuffle, 1, T("Scegli le canzoni di partenza", "Pick your starting songs"),
            T("Cercale per titolo o artista, oppure spuntale da una tua playlist o dai Mi piace. Ogni artista prende un colore.",
                "Search by title or artist, or tick them in one of your playlists or in Liked Songs. Each artist gets a colour."));
        Step(shuffle, 2, T("Decidi quanti brani vuoi", "Decide how many tracks you want"),
            T("Trascina la barra, usa − e +, o scrivi il numero: da 1 a 1.000. Puoi includere anche i brani scelti.",
                "Drag the slider, use − and +, or type the number: from 1 to 1,000. You can include the songs you picked too."));
        Step(shuffle, 3, T("Scegli cosa escludere", "Choose what to leave out"),
            T("Kintune può scartare i brani che hai nei Mi piace, quelli già nelle tue playlist e quelli già ascoltati. Per gli ascolti serve il file della cronologia estesa: vedi Dalla cronologia.",
                "Kintune can skip songs in your Liked Songs, songs already in your playlists and songs you’ve already played. For played songs it needs your extended history file: see From history."));
        Step(shuffle, 4, T("Premi Genera playlist", "Press Generate playlist"),
            T("Kintune cerca artisti e brani affini su Deezer, poi li ritrova nel catalogo Spotify. Più brani chiedi, più tempo serve.",
                "Kintune looks for related artists and tracks on Deezer, then finds them in the Spotify catalog. The more tracks you ask for, the longer it takes."));
        Topic(shuffle, T("I colori", "The colours"), T("Accanto a ogni brano trovi il colore dell’artista da cui nasce. Due colori vogliono dire che è affine a più artisti di partenza.",
            "Next to each track you’ll see the colour of the artist it comes from. Two colours mean it’s related to more than one of your starting artists."));
        Topic(shuffle, T("Last.fm, facoltativo", "Last.fm, optional"), T("Se hai già una chiave API di Last.fm puoi aggiungerla per avere più suggerimenti. Senza, Custom Shuffle funziona lo stesso.",
            "If you already have a Last.fm API key you can add it for more suggestions. Custom Shuffle works without it."));

        var history = Chapter(T("Dalla cronologia", "From history"),
            T("Una playlist fatta con gli artisti che ascolti di più, partendo dai file che Spotify ti dà su richiesta.", "A playlist built around the artists you play most, using the files Spotify gives you on request."));
        Step(history, 1, T("Chiedi i tuoi dati a Spotify", "Request your data from Spotify"),
            T("Nella pagina Privacy dell’account scarica due pacchetti: Dati dell’account e Cronologia di streaming estesa. Poi conferma dal messaggio che ricevi per email.",
                "On your account’s Privacy page, request two packages: Account data and Extended streaming history. Then confirm from the email you receive."),
            Link(T("Apri la pagina Privacy", "Open the Privacy page"), () => host.OpenUrl(Privacy)));
        Step(history, 2, T("Aspetta l’email di Spotify", "Wait for Spotify’s email"),
            T("I file non arrivano subito: possono servire giorni, di più per la cronologia estesa. Intanto puoi usare Custom Shuffle.",
                "The files don’t arrive right away: it can take days, longer for the extended history. You can use Custom Shuffle in the meantime."));
        Step(history, 3, T("Scegli i file in Kintune", "Choose the files in Kintune"),
            T("In Cronologia estesa scegli lo ZIP ricevuto o i suoi file JSON. In Brani con Mi piace scegli lo ZIP dei dati dell’account, oppure YourLibrary.json.",
                "Under Extended history choose the ZIP you received or its JSON files. Under Liked Songs choose the account data ZIP, or YourLibrary.json."));
        Step(history, 4, T("Imposta e genera", "Choose settings and generate"),
            T("Scegli numero di brani e periodo. Solo Mi piace usa i brani che hai salvato; Mi piace + affini aggiunge brani nuovi, e trova di più se Spotify è collegato.",
                "Choose the number of tracks and the period. Liked Songs only uses the tracks you saved; Liked + related adds new ones, and finds more if Spotify is connected."));

        var save = Chapter(T("Modificare e salvare", "Editing and saving"), T("Niente arriva su Spotify finché non premi Salva su Spotify.", "Nothing reaches Spotify until you press Save to Spotify."));
        Topic(save, T("Cambia un brano", "Change a track"), T("In Custom Shuffle la freccia circolare sostituisce il brano con un altro affine, la × lo toglie. Con Ripristina, o Ctrl+Z, torni indietro.",
            "In Custom Shuffle the circular arrow swaps a track for another related one, and × removes it. Use Undo, or Ctrl+Z, to go back."));
        Topic(save, T("Salva", "Save"), T("La playlist è sempre privata: la vedi solo tu, nella tua libreria. Dopo il salvataggio la apri con Apri playlist.",
            "The playlist is always private: only you can see it, in your library. Once it’s saved, open it with Open playlist."));
        Topic(save, T("Continua più tardi", "Continue later"), T("Se chiudi l’app senza salvare, la prossima volta ritrovi l’anteprima com’era.", "If you close the app without saving, your preview will be there next time."));

        var help = Chapter(T("Se qualcosa non va", "If something goes wrong"), T("Le cause più comuni e come risolverle.", "The most common causes and how to fix them."));
        Topic(help, T("Il browser mostra un errore su redirect URI", "The browser shows a redirect URI error"),
            T("L’indirizzo salvato nella tua app Spotify non è identico a quello di Kintune. Copialo di nuovo, salvalo e riprova.", "The address saved in your Spotify app doesn’t match the one Kintune uses. Copy it again, save it and retry."), Address());
        Topic(help, T("Il browser dice che il client non è valido", "The browser says the client is invalid"),
            T("Il Client ID è sbagliato. Premi Annulla collegamento, poi la freccia accanto a Collega Spotify e scegli Cambia Client ID.", "The Client ID is wrong. Press Cancel connection, then the arrow next to Connect Spotify and choose Change Client ID."));
        Topic(help, T("Spotify rifiuta le richieste", "Spotify rejects requests"),
            T("Controlla che l’account che ha creato l’app sia Premium. Se colleghi un account diverso, aggiungilo prima in User Management nel Dashboard.",
                "Check that the account that created the app has Premium. If you connect a different account, add it first under User Management in the Dashboard."));
        Topic(help, T("Trovo meno brani di quelli chiesti", "I get fewer tracks than I asked for"),
            T("Aggiungi canzoni di artisti diversi, oppure spegni una delle esclusioni. Alcuni brani affini non esistono nel catalogo Spotify.",
                "Add songs by different artists, or turn off one of the exclusions. Some related tracks aren’t in the Spotify catalog."));
        Topic(help, T("Mi propone un brano che ho già in una playlist", "It suggests a song I already have in a playlist"),
            T("Spotify fa leggere a Kintune solo le playlist create da te o collaborative: quelle di altri che segui non vengono controllate.",
                "Spotify only lets Kintune read playlists you created or collaborate on: other people’s playlists you follow aren’t checked."));
        Topic(help, T("I file della cronologia non vengono letti", "The history files can’t be read"),
            T("Usa lo ZIP così come arriva da Spotify, senza rinominare i file al suo interno.", "Use the ZIP exactly as Spotify sent it, without renaming the files inside."));

        var updates = Chapter(T("Aggiornamenti", "Updates"), T("Quando esce una nuova versione, Kintune te la propone all’avvio.", "When a new version comes out, Kintune offers it to you at startup."));
        Topic(updates, T("Come funziona", "How it works"), T("Aggiorna ora scarica la nuova versione, la mette al posto di questa e riapre Kintune. Collegamento, scelte e anteprima restano. Con Più tardi te lo richiede dopo un giorno.",
            "Update now downloads the new version, puts it in place of this one and reopens Kintune. Your connection, choices and preview stay. With Later, it asks again after a day."));
        Topic(updates, T("È sicuro", "It’s safe"), T("Ogni versione è firmata da chi sviluppa Kintune. Se la firma non corrisponde non viene installato nulla. Senza il tuo consenso non cambia niente.",
            "Every version is signed by Kintune’s developer. If the signature doesn’t match, nothing is installed. Nothing changes without your consent."));
        checks = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = true, MinWidth = 330 };
        checks.Show(T("Cerca aggiornamenti all’avvio", "Check for updates at startup"));
        checks.Click += (_, _) => host.ChecksUpdates = checks.IsChecked == true;
        Row(updates, checks);
        Row(updates, Link(T("Cerca ora", "Check now"), () => _ = host.CheckUpdatesAsync(UpdateClient.Default(), asked: true)));

        var data = Chapter(T("I tuoi dati", "Your data"), T("Kintune non ha un suo server e non raccoglie statistiche.", "Kintune has no server of its own and collects no statistics."));
        Topic(data, T("Restano sul PC", "What stays on your PC"), T("I file della cronologia vengono letti sul tuo dispositivo. Client ID, collegamento, scelte, anteprima ed elenco dei brani nelle tue playlist sono cifrati per il tuo utente Windows.",
            "Your history files are read on your device. The Client ID, connection, choices, preview and the list of songs in your playlists are encrypted for your Windows user."));
        Topic(data, T("Vengono inviati", "What is sent"), T("A Spotify: le ricerche, il nome della playlist e i brani da salvare. A Deezer, e a Last.fm se lo attivi: titolo e artista dei brani scelti. A GitHub Kintune chiede solo qual è l’ultima versione.",
            "To Spotify: your searches, the playlist name and the tracks to save. To Deezer, and to Last.fm if you turn it on: the title and artist of the songs you pick. Kintune only asks GitHub which version is the latest."));
        Topic(data, T("Scollegare Spotify", "Disconnecting Spotify"), T("Premi Spotify collegato in alto e scegli Scollega Spotify. Puoi anche rimuovere l’accesso dalla pagina App del tuo account Spotify.",
            "Press Spotify connected at the top and choose Disconnect Spotify. You can also remove access from the Apps page of your Spotify account."));
    }

    private StackPanel Chapter(Say title, Say lead)
    {
        var page = new StackPanel { Visibility = Visibility.Collapsed };
        page.Children.Add(Text(title, "Title"));
        var intro = Text(lead, "Support");
        intro.Margin = new Thickness(0, 6, 0, 6);
        page.Children.Add(intro);
        pages.Add(page);
        Page.Children.Add(page);
        var tab = new RadioButton { Style = (Style)FindResource("SubTab"), GroupName = "GuideChapter", HorizontalAlignment = HorizontalAlignment.Left };
        tab.Show(title);
        tab.Checked += (_, _) =>
        {
            foreach (var other in pages) other.Visibility = other == page ? Visibility.Visible : Visibility.Collapsed;
            PageScroll.ScrollToTop();
        };
        Chapters.Children.Add(tab);
        return page;
    }

    private void Topic(StackPanel page, Say title, Say body, UIElement? extra = null)
    {
        var block = Block(title, body, extra);
        block.Margin = new Thickness(0, 20, 0, 0);
        page.Children.Add(block);
    }

    private void Step(StackPanel page, int number, Say title, Say body, UIElement? extra = null)
    {
        var mark = new Border
        {
            Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Margin = new Thickness(0, -2, 14, 0), VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock { Text = number.ToString(), FontSize = 14, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        };
        mark.SetResourceReference(Border.BackgroundProperty, "RaisedSurface");
        DockPanel.SetDock(mark, Dock.Left);
        page.Children.Add(new DockPanel { Margin = new Thickness(0, 22, 0, 0), Children = { mark, Block(title, body, extra) } });
    }

    private StackPanel Block(Say title, Say body, UIElement? extra)
    {
        var block = new StackPanel();
        var heading = Text(title, "Heading");
        heading.TextWrapping = TextWrapping.Wrap;
        block.Children.Add(heading);
        var text = Text(body, "Support");
        text.Margin = new Thickness(0, 4, 0, 0);
        block.Children.Add(text);
        if (extra is not null) Row(block, extra);
        return block;
    }

    private static void Row(StackPanel block, UIElement item) =>
        block.Children.Add(new Border { Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Child = item });

    private TextBlock Text(Say text, string style)
    {
        var block = new TextBlock { Style = (Style)FindResource(style) };
        block.Show(text);
        return block;
    }

    private Button Link(Say label, Action action, bool primary = false)
    {
        var button = new Button();
        if (primary) button.Style = (Style)FindResource("Primary");
        button.Show(label);
        button.Click += (_, _) => action();
        return button;
    }

    private DockPanel Address()
    {
        var copy = new Button { Margin = new Thickness(8, 0, 0, 0), MinWidth = 86 };
        copy.Show(T("Copia", "Copy"));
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
        var address = new TextBox { Text = SpotifyClient.Redirect, IsReadOnly = true, Width = 268 };
        AutomationProperties.SetName(address, "Redirect URI");
        return new DockPanel { Children = { copy, address } };
    }
}
