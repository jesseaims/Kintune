using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static Kintune.Lang;

namespace Kintune;

/// <summary>Aggiornamento non possibile, con la spiegazione per l'utente.</summary>
internal sealed class UpdateException(Say reason) : Exception(reason.It)
{
    public Say Reason => reason;
}

/// <summary>
/// Accompagna l'exe di ogni release (Kintune.exe.sig): versione, dimensione e SHA-256, firmati con ECDSA P-256.
/// La chiave privata sta solo sul PC da cui si pubblica: nemmeno chi controllasse la pagina delle release potrebbe far installare un altro exe.
/// </summary>
public sealed record UpdateManifest(Version Version, long Size, string Sha256)
{
    public const string FileName = "Kintune.exe", SignatureName = FileName + ".sig";
    private const string Header = "Kintune update v1", Mark = "signature: ";
    private const long MaxSize = 1L << 30;

    private string Body => $"{Header}\nversion: {Version}\nfile: {FileName}\nsize: {Size}\nsha256: {Sha256}\n";

    public string Sign(ECDsa key) => Body + Mark + Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(Body), HashAlgorithmName.SHA256)) + "\n";

    /// <summary>Nullo se la firma non è valida o il testo non è esattamente quello previsto.</summary>
    public static UpdateManifest? Verify(string text, ECDsa key)
    {
        var match = Regex.Match(text, $@"\A{Header}\nversion: (?<v>[0-9.]+)\nfile: {Regex.Escape(FileName)}\nsize: (?<s>[0-9]{{1,10}})\nsha256: (?<h>[0-9a-f]{{64}})\n{Mark}(?<sig>[A-Za-z0-9+/=]+)\n?\z", RegexOptions.CultureInvariant);
        if (!match.Success || ParseVersion(match.Groups["v"].Value) is not { } version) return null;
        var manifest = new UpdateManifest(version, long.Parse(match.Groups["s"].Value, CultureInfo.InvariantCulture), match.Groups["h"].Value);
        if (manifest.Size is 0 or > MaxSize) return null;
        try { return key.VerifyData(Encoding.UTF8.GetBytes(manifest.Body), Convert.FromBase64String(match.Groups["sig"].Value), HashAlgorithmName.SHA256) ? manifest : null; }
        catch (Exception error) when (error is FormatException or CryptographicException) { return null; }
    }

    /// <summary>Solo «1.2.3», con o senza «v» davanti: le versioni di prova non contano.</summary>
    public static Version? ParseVersion(string? text) =>
        Regex.Match(text ?? "", @"\Av?([0-9]{1,5})\.([0-9]{1,5})\.([0-9]{1,5})\z") is { Success: true } match
            ? new(int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value), int.Parse(match.Groups[3].Value)) : null;

    public static ECDsa PublicKey(string base64) => ECDsa.Create(new ECParameters
    {
        Curve = ECCurve.NamedCurves.nistP256,
        Q = Convert.FromBase64String(base64.Trim()) is { Length: 64 } point ? new() { X = point[..32], Y = point[32..] } : throw new CryptographicException()
    });

    public static string PublicText(ECDsa key) => key.ExportParameters(false).Q is var point ? Convert.ToBase64String([.. point.X!, .. point.Y!]) : "";
}

/// <param name="Notes">Novità in breve, prese dalle note della release. Solo da mostrare: non sono firmate.</param>
internal sealed record Update(UpdateManifest Manifest, string Url, Say? Notes);

/// <summary>Cerca e scarica gli aggiornamenti dalle release pubbliche. Non invia nulla sull'utente o sulle playlist.</summary>
internal sealed class UpdateClient(Version current, string publicKey, HttpMessageHandler? handler = null) : IDisposable
{
    public const string Page = "https://github.com/jesseaims/Kintune/releases/latest";
    private const string Api = "https://api.github.com/repos/jesseaims/Kintune/releases/latest", Files = "https://github.com/jesseaims/Kintune/releases/download";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly HttpClient http = Client(handler);

    public static Version Installed { get; } = typeof(UpdateClient).Assembly.GetName().Version is { } version ? new(version.Major, version.Minor, version.Build) : new(0, 0, 0);

    public static UpdateClient Default()
    {
        using var key = new StreamReader(typeof(UpdateClient).Assembly.GetManifestResourceStream("update-public-key.txt")!);
        return new(Installed, key.ReadToEnd());
    }

    private static HttpClient Client(HttpMessageHandler? handler)
    {
        var client = new HttpClient(handler ?? new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(15) }) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Kintune-Updater");
        return client;
    }

    public void Dispose() => http.Dispose();

    /// <summary>L'ultima release, se è più nuova e firmata. Nullo se questa è già l'ultima.</summary>
    public async Task<Update?> CheckAsync(CancellationToken cancellation)
    {
        // 404: nessuna release pubblicata.
        if (await TextAsync(Api, 1 << 20, cancellation).ConfigureAwait(false) is not { } json) return null;
        JsonNode? release;
        try { release = JsonNode.Parse(json); }
        catch (JsonException) { throw Unreachable(); }
        if (release is not JsonObject fields || Text(fields["tag_name"]) is not { } tag || UpdateManifest.ParseVersion(tag) is not { } version) throw Unreachable();
        if (version <= current) return null;

        // L'indirizzo si costruisce qui: quelli nella risposta non vengono seguiti.
        string signature = await TextAsync($"{Files}/{tag}/{UpdateManifest.SignatureName}", 4096, cancellation).ConfigureAwait(false)
            ?? throw new UpdateException(T($"La versione {version} non ha la firma per l’aggiornamento automatico.", $"Version {version} has no signature for automatic updates."));
        using var key = UpdateManifest.PublicKey(publicKey);
        // La versione firmata deve essere quella annunciata, altrimenti si potrebbe riproporre un vecchio exe come nuovo.
        if (UpdateManifest.Verify(signature, key) is not { } manifest || manifest.Version != version)
            throw new UpdateException(T("La firma dell’aggiornamento non è valida. Non è stato installato nulla.", "The update’s signature isn’t valid. Nothing was installed."));
        return new(manifest, $"{Files}/{tag}/{UpdateManifest.FileName}", Notes(Text(fields["body"])));
    }

    /// <summary>Scarica in <paramref name="path"/>. Se il contenuto non è quello firmato, o se si annulla, non resta alcun file.</summary>
    public async Task DownloadAsync(Update update, string path, IProgress<long>? progress, CancellationToken cancellation)
    {
        long size = update.Manifest.Size;
        bool created = false;
        try
        {
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            stall.CancelAfter(Patience);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long received = 0;
            // Prima il file: se la cartella non è scrivibile lo si scopre senza scaricare nulla.
            await using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                created = true;
                using var response = await http.GetAsync(update.Url, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
                var buffer = new byte[128 * 1024];
                while (true)
                {
                    int count;
                    try { count = await source.ReadAsync(buffer, stall.Token).ConfigureAwait(false); }
                    catch (IOException) { throw Interrupted(); }
                    if (count == 0) break;
                    stall.CancelAfter(Patience); // Conta il tempo senza ricevere nulla, non la durata totale.
                    if ((received += count) > size) throw Different();
                    hash.AppendData(buffer, 0, count);
                    await file.WriteAsync(buffer.AsMemory(0, count), cancellation).ConfigureAwait(false);
                    progress?.Report(received);
                }
                file.Flush(flushToDisk: true);
            }
            if (received < size) throw Interrupted();
            if (Convert.ToHexStringLower(hash.GetHashAndReset()) != update.Manifest.Sha256) throw Different();
        }
        catch (Exception error)
        {
            if (created) UpdateFiles.Delete(path);
            if (error is HttpRequestException || error is OperationCanceledException && !cancellation.IsCancellationRequested) throw Interrupted();
            throw;
        }

        static UpdateException Interrupted() => new(T("Il download si è interrotto. Controlla la connessione e riprova.", "The download was interrupted. Check your connection and try again."));
        static UpdateException Different() => new(T("Il file scaricato non corrisponde alla firma ed è stato eliminato.", "The downloaded file doesn’t match its signature and was deleted."));
    }

    private static UpdateException Unreachable() => new(T("Non riesco a cercare aggiornamenti su GitHub. Controlla la connessione e riprova più tardi.", "Can’t check GitHub for updates. Check your connection and try again later."));

    private async Task<string?> TextAsync(string url, int max, CancellationToken cancellation)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(Patience);
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(max, limit.Token).ConfigureAwait(false);
            return await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is HttpRequestException or IOException || error is OperationCanceledException && !cancellation.IsCancellationRequested) { throw Unreachable(); }
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    /// <summary>Le note delle release finiscono con un blocco «samware»: un testo breve per lingua.</summary>
    private static Say? Notes(string? body)
    {
        try
        {
            if (Regex.Match(body ?? "", @"```samware\s*(\{.*?\})\s*```", RegexOptions.Singleline) is { Success: true } match && JsonNode.Parse(match.Groups[1].Value) is JsonObject notes &&
                Text(notes["it"]) is { Length: > 0 } italian && Text(notes["en"]) is { Length: > 0 } english) return new(Clean(italian), Clean(english));
        }
        catch (Exception error) when (error is JsonException or ArgumentException) { }
        return null;

        static string Clean(string text) => new([.. text.Where(letter => !char.IsControl(letter)).Take(600)]);
    }
}

/// <summary>Sostituzione dell'exe. Windows non lascia sovrascrivere un programma aperto, ma lascia rinominarlo.</summary>
internal static class UpdateFiles
{
    public static string New(string exe) => exe + ".new";
    public static string Old(string exe) => exe + ".old";

    /// <summary>Mette la nuova versione al posto di quella in uso, che resta accanto. Se non riesce, tutto torna come prima.</summary>
    public static void Swap(string exe)
    {
        File.Move(exe, Old(exe), overwrite: true);
        try { File.Move(New(exe), exe); }
        catch { File.Move(Old(exe), exe); throw; }
    }

    public static void Undo(string exe) => File.Move(Old(exe), exe, overwrite: true);

    /// <summary>Elimina ciò che resta di un aggiornamento riuscito o interrotto.</summary>
    public static void Clean(string exe)
    {
        if (!File.Exists(exe)) return;
        Delete(New(exe));
        Delete(Old(exe));
    }

    public static void Delete(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
