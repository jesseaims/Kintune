using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using static Kintune.Lang;

namespace Kintune;

/// <summary>Propone la nuova versione e, se l'utente accetta, la scarica accanto all'exe. ShowDialog è vero quando il file è pronto.</summary>
internal sealed class UpdateWindow : Window
{
    private readonly CancellationTokenSource cancel = new();
    private readonly ProgressBar bar = new() { Height = 6, Margin = new Thickness(0, 16, 0, 0), BorderThickness = new Thickness(0), Visibility = Visibility.Collapsed };
    private readonly TextBlock status;
    private bool failed;

    internal Button Go { get; } = new() { Margin = new Thickness(0, 0, 8, 0) };
    internal Button Later { get; } = new() { IsCancel = true };
    internal string Message => status.Text;

    public UpdateWindow(MainWindow owner, UpdateClient client, Update update, string exe)
    {
        Title = T("Aggiornamento disponibile", "Update available");
        (Width, SizeToContent, ResizeMode, WindowStartupLocation) = (485, SizeToContent.Height, ResizeMode.NoResize, WindowStartupLocation.CenterOwner);
        (Owner, FontSize, FontFamily) = (owner, 15, owner.FontFamily);
        Resources.MergedDictionaries.Add(owner.Resources);
        Background = (Brush)FindResource("Surface");
        Foreground = (Brush)FindResource("Ink");
        TitleBar.Blend(this, (Color)FindResource("CanvasColor"), (Color)FindResource("InkColor"));
        Closed += (_, _) => cancel.Cancel();

        long size = update.Manifest.Size;
        var body = new StackPanel { Margin = new Thickness(20) };
        body.Children.Add(Text(T($"È uscito Kintune {update.Manifest.Version}", $"Kintune {update.Manifest.Version} is out"), "Heading", 0));
        body.Children.Add(Text(T($"Stai usando la versione {UpdateClient.Installed}.", $"You’re using version {UpdateClient.Installed}."), "Support", 4));
        if (update.Notes is { } notes) body.Children.Add(new TextBlock { Text = notes, TextWrapping = TextWrapping.Wrap, LineHeight = 21, Margin = new Thickness(0, 16, 0, 0) });
        status = Text(T($"Scarica {Mb(size)} MB e riapre Kintune. Collegamento, scelte e anteprima restano.", $"Downloads {Mb(size)} MB and reopens Kintune. Your connection, choices and preview stay."), "Support", 16);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        body.Children.Add(status);
        bar.Foreground = (Brush)FindResource("Selected");
        bar.Background = (Brush)FindResource("RaisedSurface");
        AutomationProperties.SetName(bar, T("Avanzamento del download", "Download progress"));
        body.Children.Add(bar);

        Go.Content = (string)T("Aggiorna ora", "Update now");
        Go.Style = (Style)FindResource("Primary");
        Later.Content = (string)T("Più tardi", "Later");
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0), Children = { Go, Later } });
        Content = body;
        Loaded += (_, _) => Later.Focus(); // Compare da sola: Invio non deve avviare nulla per sbaglio.

        Go.Click += async (_, _) =>
        {
            if (failed)
            {
                owner.OpenUrl(UpdateClient.Page);
                Close();
                return;
            }
            Go.Visibility = Visibility.Collapsed;
            Later.Content = (string)T("Annulla", "Cancel");
            bar.Visibility = Visibility.Visible;
            bar.Maximum = size;
            Progress(0);
            try
            {
                await client.DownloadAsync(update, UpdateFiles.New(exe), new Progress<long>(Progress), cancel.Token);
                if (!cancel.IsCancellationRequested) DialogResult = true;
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is UpdateException or IOException or UnauthorizedAccessException)
            {
                if (!cancel.IsCancellationRequested) Fail(Reason(error));
            }
        };

        void Progress(long received)
        {
            if (failed) return;
            bar.Value = received;
            status.Text = T($"Download: {Mb(received)} di {Mb(size)} MB", $"Download: {Mb(received)} of {Mb(size)} MB");
        }
    }

    /// <summary>Il messaggio adatto a un errore: quelli di Windows sulla cartella dell'app hanno una spiegazione più utile.</summary>
    internal static Say Reason(Exception error) => error switch
    {
        UpdateException update => update.Reason,
        UnauthorizedAccessException => T("Kintune non può scrivere nella cartella in cui si trova. Spostalo in una cartella tua, per esempio Documenti, e riprova.",
            "Kintune can’t write to the folder it’s in. Move it to a folder of yours, such as Documents, and try again."),
        System.ComponentModel.Win32Exception => T("Windows non ha avviato la nuova versione: potrebbe averla bloccata l’antivirus. Continui a usare quella attuale.",
            "Windows didn’t start the new version: your antivirus may have blocked it. You’re still on the current one."),
        _ => T("Impossibile salvare il file: ", "Couldn’t save the file: ") + error.Message
    };

    /// <summary>Spiega che cosa non è andato e propone di scaricare a mano.</summary>
    internal void Fail(Say reason)
    {
        failed = true;
        bar.Visibility = Visibility.Collapsed;
        status.Text = reason;
        status.Foreground = (Brush)FindResource("ErrorInk");
        Later.Content = (string)T("Chiudi", "Close");
        Go.Content = (string)T("Scarica dal sito", "Download from the site");
        Go.Visibility = Visibility.Visible;
    }

    private TextBlock Text(Say text, string style, double top) =>
        new() { Text = text, Style = (Style)FindResource(style), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0) };

    private static long Mb(long bytes) => (bytes + (1 << 19)) >> 20;
}
