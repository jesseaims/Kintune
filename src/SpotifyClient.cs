using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Kintune.Lang;

namespace Kintune;

internal sealed record SpotifySession(string ClientId, string AccessToken, string RefreshToken, DateTimeOffset Expires);
internal sealed record PlaylistSummary(string? Id, Say Name, string Snapshot = "");
internal sealed record PublishResult(int Added, int Excluded);
internal sealed class SpotifyException : Exception
{
    public SpotifyException(Say message, HttpStatusCode status) : base(message)
    {
        Status = status;
        Data[nameof(Say)] = message;
    }

    public HttpStatusCode Status { get; }
}

internal sealed class SpotifyClient(HttpClient http)
{
    internal const string Redirect = "http://127.0.0.1:8765/callback";
    private const string Api = "https://api.spotify.com/v1";
    private const string Accounts = "https://accounts.spotify.com";
    private const string Scopes = "user-library-read playlist-modify-private playlist-read-private playlist-read-collaborative";

    public async Task<SpotifySession> AuthorizeAsync(string clientId, CancellationToken cancellation)
    {
        string verifier = Encode(RandomNumberGenerator.GetBytes(32));
        string state = Encode(RandomNumberGenerator.GetBytes(32));
        string challenge = Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromMinutes(4));
        var listener = new TcpListener(IPAddress.Loopback, 8765);
        try
        {
            listener.Start();
            string authorization = Accounts + "/authorize?" + Query(new()
            {
                ["client_id"] = clientId, ["response_type"] = "code", ["redirect_uri"] = Redirect,
                ["scope"] = Scopes, ["state"] = state, ["code_challenge_method"] = "S256",
                ["code_challenge"] = challenge
            });
            Process.Start(new ProcessStartInfo(authorization) { UseShellExecute = true });
            string code = await ReceiveCodeAsync(listener, state, timeout.Token);
            return await RequestTokenAsync(clientId, new()
            {
                ["grant_type"] = "authorization_code", ["code"] = code,
                ["redirect_uri"] = Redirect, ["code_verifier"] = verifier
            }, null, cancellation);
        }
        catch (SocketException error) when (error.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            throw Fault(T("La porta 8765 è già in uso. Chiudi la vecchia versione di Kintune o un’altra istanza.", "Port 8765 is already in use. Close any other copy of Kintune."), error);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw Fault(T("Attesa per il collegamento Spotify scaduta. Riprova.", "Timed out waiting for Spotify. Try again."));
        }
        finally
        {
            listener.Stop();
        }
    }

    public async Task<SpotifySession> RefreshAsync(SpotifySession session, CancellationToken cancellation)
    {
        try
        {
            return await RequestTokenAsync(session.ClientId, new()
            {
                ["grant_type"] = "refresh_token", ["refresh_token"] = session.RefreshToken
            }, session.RefreshToken, cancellation);
        }
        catch (SpotifyException error) when (error.Status == HttpStatusCode.BadRequest)
        {
            // Spotify risponde 400 quando il collegamento è scaduto o è stato revocato.
            throw new SpotifyException(T("Il collegamento a Spotify non è più valido. Collega di nuovo l’account.", "Your Spotify connection is no longer valid. Connect your account again."), HttpStatusCode.Unauthorized);
        }
    }

    public async Task<PublishResult> PublishAsync(SpotifySession session, string name, IEnumerable<string> uris,
        Action onCreate, Action<string> onPlaylist, Action<int> onAdded, CancellationToken cancellation,
        PlaylistMode mode = PlaylistMode.LikedOnly)
    {
        string? playlist = null;
        int added = 0;
        int excluded = 0;
        foreach (var batch in uris.Where(uri => PlaylistEngine.TrackUri().IsMatch(uri)).Distinct().Chunk(40))
        {
            var eligible = batch;
            if (mode != PlaylistMode.Mixed)
            {
                bool[] checks = await CheckSavedAsync(session, batch, cancellation);
                eligible = batch.Where((_, index) => checks[index]).ToArray();
            }
            excluded += batch.Length - eligible.Length;
            if (eligible.Length == 0) continue;

            if (playlist is null)
            {
                onCreate();
                var created = await RequestAsync(session, "/me/playlists", new { name, @public = false }, cancellation);
                playlist = TokenText(created, "id");
                if (!Regex.IsMatch(playlist, @"\A[a-zA-Z0-9]{22}\z"))
                    throw Fault(T("Spotify non ha restituito un ID valido per la playlist.", "Spotify didn’t return a valid playlist ID."));
                onPlaylist("https://open.spotify.com/playlist/" + playlist);
            }
            await RequestAsync(session, "/playlists/" + playlist + "/items", new { uris = eligible }, cancellation);
            added += eligible.Length;
            onAdded(added);
        }
        return new PublishResult(added, excluded);
    }

    public async Task<IReadOnlyList<RankedTrack>> FindCatalogTracksAsync(SpotifySession session, DiscoveryInput input,
        int requested, CancellationToken cancellation)
    {
        int wanted = Math.Min(30, Math.Max(1, requested / 3));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var groups = new List<RankedTrack[]>();
        int available = 0;
        foreach (string artist in input.Artists)
        {
            cancellation.ThrowIfCancellationRequested();
            string queryArtist = artist.Replace('"', ' ').Trim();
            if (queryArtist.Length == 0 || queryArtist.Length > 120) continue;
            var search = await RequestAsync(session, "/search?" + Query(new()
            {
                ["q"] = $"artist:\"{queryArtist}\"", ["type"] = "track", ["limit"] = "10"
            }), null, cancellation);
            if (search.ValueKind != JsonValueKind.Object || !search.TryGetProperty("tracks", out var tracks) ||
                tracks.ValueKind != JsonValueKind.Object ||
                !tracks.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                throw Fault(T("La ricerca nel catalogo Spotify ha restituito risultati non leggibili.", "The Spotify catalog search returned unreadable results."));

            var batch = new List<RankedTrack>();
            foreach (var item in items.EnumerateArray())
            {
                string uri = TokenText(item, "uri");
                string title = TokenText(item, "name").Trim();
                if (!PlaylistEngine.TrackUri().IsMatch(uri) || title.Length == 0 ||
                    input.KnownTracks.Contains(uri) || seen.Contains(uri) ||
                    (item.TryGetProperty("is_playable", out var playable) && playable.ValueKind == JsonValueKind.False) ||
                    (item.TryGetProperty("is_local", out var local) && local.ValueKind == JsonValueKind.True) ||
                    !item.TryGetProperty("artists", out var credits) || credits.ValueKind != JsonValueKind.Array)
                    continue;

                var names = credits.EnumerateArray().Select(credit => TokenText(credit, "name").Trim())
                    .Where(name => name.Length > 0).ToArray();
                if (!names.Contains(artist, StringComparer.OrdinalIgnoreCase)) continue;
                seen.Add(uri);
                batch.Add(new RankedTrack(uri, title, string.Join(", ", names), T("Stesso artista · Spotify", "Same artist · Spotify"), 0, IsSaved: false));
            }
            if (batch.Count == 0) continue;

            bool[] saved = await CheckSavedAsync(session, batch.Select(track => track.Uri), cancellation);
            var unsaved = batch.Where((_, index) => !saved[index]).ToArray();
            if (unsaved.Length > 0) groups.Add(unsaved);
            available += unsaved.Length;
            if (available >= wanted && (groups.Count >= 2 || wanted == 1)) break;
        }

        // Preserve Spotify's search order within each artist and alternate across artists.
        var matches = new List<RankedTrack>(Math.Min(available, wanted));
        for (int index = 0; matches.Count < Math.Min(available, wanted); index++)
        {
            foreach (var group in groups)
            {
                if (index >= group.Length) continue;
                matches.Add(group[index]);
                if (matches.Count == wanted) break;
            }
        }
        return matches;
    }

    public async Task<(IReadOnlyList<ShuffleTrack> Tracks, bool More)> SearchTracksAsync(SpotifySession session, string text,
        int offset, CancellationToken cancellation)
    {
        const int page = 10; // Massimo consentito da Spotify.
        var root = await RequestAsync(session, "/search?" + Query(new()
        {
            ["q"] = text, ["type"] = "track", ["limit"] = page.ToString(), ["offset"] = offset.ToString()
        }), null, cancellation);
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("tracks", out var tracks))
            throw Fault(T("La ricerca Spotify ha restituito risultati non leggibili.", "Spotify search returned unreadable results."));
        var (items, more) = Page(tracks);
        return (items.Select(ReadTrack).OfType<ShuffleTrack>().ToArray(), more && offset + 2 * page <= 1000);
    }

    /// <summary>Ritrova su Spotify un brano suggerito da un altro catalogo; null se non c’è una corrispondenza sicura.</summary>
    public async Task<ShuffleTrack?> FindTrackAsync(SpotifySession session, string title, string artist, CancellationToken cancellation)
    {
        string clean = Names.Clean(title);
        string query = $"track:\"{clean.Replace('"', ' ')}\" artist:\"{artist.Replace('"', ' ')}\"";
        if (query.Length > 240) return null;
        var (tracks, _) = await SearchTracksAsync(session, query, 0, cancellation);
        string key = Names.Track(title, artist);
        var matches = tracks.Where(track => track.Artists.Any(name => Names.Track(track.Title, name) == key)).ToArray();
        // A parità di brano, meglio la versione originale di live, remix e simili.
        return matches.FirstOrDefault(track => Names.Clean(track.Title) == track.Title) ?? matches.FirstOrDefault();
    }

    public async Task<IReadOnlyList<PlaylistSummary>> ReadPlaylistsAsync(SpotifySession session, CancellationToken cancellation)
    {
        var playlists = new List<PlaylistSummary>();
        for (int offset = 0; ; offset += 50)
        {
            var (items, more) = Page(await RequestAsync(session, $"/me/playlists?limit=50&offset={offset}", null, cancellation));
            foreach (var item in items)
            {
                string id = TokenText(item, "id");
                string name = TokenText(item, "name").Trim();
                if (Regex.IsMatch(id, @"\A[a-zA-Z0-9]{22}\z")) playlists.Add(new(id, name.Length > 0 ? Say.Same(name) : T("Playlist senza nome", "Untitled playlist"), TokenText(item, "snapshot_id")));
            }
            if (!more) return playlists;
        }
    }

    /// <summary>Legge una pagina di brani da una playlist, oppure dai Mi piace se <paramref name="playlist"/> è null.</summary>
    public async Task<(IReadOnlyList<ShuffleTrack> Tracks, bool More)> ReadTracksAsync(SpotifySession session, string? playlist,
        int offset, CancellationToken cancellation)
    {
        string path = playlist is null ? "/me/tracks" : $"/playlists/{playlist}/items";
        var (items, more) = Page(await RequestAsync(session, $"{path}?limit={TrackPage}&offset={offset}", null, cancellation));
        return (items.Select(row => row.ValueKind != JsonValueKind.Object ? null :
            row.TryGetProperty("item", out var item) && item.ValueKind == JsonValueKind.Object ? ReadTrack(item) :
            row.TryGetProperty("track", out var track) ? ReadTrack(track) : null).OfType<ShuffleTrack>().ToArray(), more);
    }

    /// <summary>Come <see cref="ReadTracksAsync"/>, ma restituisce URI e chiavi titolo-artista di tutti i brani, anche locali o non più disponibili.</summary>
    public async Task<(IReadOnlyList<string> Keys, bool More)> ReadSongKeysAsync(SpotifySession session, string playlist, int offset, CancellationToken cancellation)
    {
        var (items, more) = Page(await RequestAsync(session, $"/playlists/{playlist}/items?limit={TrackPage}&offset={offset}", null, cancellation));
        var keys = new List<string>();
        foreach (var row in items)
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            if (!(row.TryGetProperty("item", out var song) && song.ValueKind == JsonValueKind.Object) &&
                !(row.TryGetProperty("track", out song) && song.ValueKind == JsonValueKind.Object)) continue;
            string uri = TokenText(song, "uri");
            if (PlaylistEngine.TrackUri().IsMatch(uri)) keys.Add(uri);
            string title = TokenText(song, "name").Trim();
            if (title.Length == 0 || !song.TryGetProperty("artists", out var credits) || credits.ValueKind != JsonValueKind.Array) continue;
            keys.AddRange(credits.EnumerateArray().Select(credit => TokenText(credit, "name").Trim())
                .Where(name => name.Length > 0).Select(name => Names.Track(title, name)));
        }
        return (keys, more);
    }

    internal const int TrackPage = 50;

    private static (JsonElement[] Items, bool More) Page(JsonElement page)
    {
        if (page.ValueKind != JsonValueKind.Object || !page.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            throw Fault(T("Spotify ha restituito un elenco non leggibile.", "Spotify returned an unreadable list."));
        return (items.EnumerateArray().ToArray(), items.GetArrayLength() > 0 && TokenText(page, "next").Length > 0);
    }

    private static ShuffleTrack? ReadTrack(JsonElement item)
    {
        string uri = TokenText(item, "uri");
        string title = TokenText(item, "name").Trim();
        if (!PlaylistEngine.TrackUri().IsMatch(uri) || title.Length == 0 ||
            (item.TryGetProperty("is_playable", out var playable) && playable.ValueKind == JsonValueKind.False) ||
            !item.TryGetProperty("artists", out var credits) || credits.ValueKind != JsonValueKind.Array) return null;
        string[] names = credits.EnumerateArray().Select(credit => TokenText(credit, "name").Trim()).Where(name => name.Length > 0).ToArray();
        return names.Length == 0 ? null : new ShuffleTrack(uri, title, names) { Cover = ReadCover(item) };
    }

    // La più piccola che resti nitida accanto al titolo: Spotify offre di solito 640, 300 e 64 pixel.
    private static string ReadCover(JsonElement track)
    {
        if (!track.TryGetProperty("album", out var album) || album.ValueKind != JsonValueKind.Object ||
            !album.TryGetProperty("images", out var images) || images.ValueKind != JsonValueKind.Array) return "";
        int Width(JsonElement image) => image.TryGetProperty("width", out var width) && width.ValueKind == JsonValueKind.Number &&
            width.TryGetInt32(out int value) ? value : 0;
        var usable = images.EnumerateArray().Where(image => TokenText(image, "url").StartsWith("https://", StringComparison.Ordinal))
            .OrderBy(Width).ToArray();
        return usable.Length == 0 ? "" : TokenText(usable.FirstOrDefault(image => Width(image) >= 64, usable[^1]), "url");
    }

    public async Task<string> FindCoverAsync(SpotifySession session, string uri, CancellationToken cancellation) =>
        await RequestAsync(session, "/tracks/" + uri.Split(':')[^1], null, cancellation) is { ValueKind: JsonValueKind.Object } track ? ReadCover(track) : "";

    internal async Task<bool[]> CheckSavedAsync(SpotifySession session, IEnumerable<string> uris, CancellationToken cancellation)
    {
        string[] values = uris.ToArray();
        var checks = await RequestAsync(session, "/me/library/contains?" + Query(new()
            { ["uris"] = string.Join(",", values) }), null, cancellation);
        if (checks.ValueKind != JsonValueKind.Array || checks.GetArrayLength() != values.Length ||
            checks.EnumerateArray().Any(item => item.ValueKind is not (JsonValueKind.True or JsonValueKind.False)))
            throw Fault(T("Spotify non ha confermato quali brani sono nei Mi piace.", "Spotify didn’t confirm which tracks are in your Liked Songs."));
        return checks.EnumerateArray().Select(item => item.GetBoolean()).ToArray();
    }

    private async Task<SpotifySession> RequestTokenAsync(string clientId, Dictionary<string, string> fields,
        string? previousRefreshToken, CancellationToken cancellation)
    {
        fields["client_id"] = clientId;
        using var form = new FormUrlEncodedContent(fields);
        using var response = await http.PostAsync(Accounts + "/api/token", form, cancellation);
        var token = await ReadResponseAsync(response, cancellation);
        string access = TokenText(token, "access_token");
        string refresh = TokenText(token, "refresh_token");
        if (refresh.Length == 0) refresh = previousRefreshToken ?? "";
        string scope = TokenText(token, "scope");
        if (access.Length == 0 || refresh.Length == 0 || !token.TryGetProperty("expires_in", out var expiration) ||
            !expiration.TryGetInt32(out int seconds) || seconds <= 0 ||
            (scope.Length > 0 && Scopes.Split(' ').Except(scope.Split(' ')).Any()))
            throw Fault(T("Spotify non ha concesso i permessi necessari per leggere Mi piace e playlist e per salvare nuove playlist.", "Spotify didn’t grant the permissions needed to read Liked Songs and playlists and to save new playlists."));
        return new SpotifySession(clientId, access, refresh, DateTimeOffset.UtcNow.AddSeconds(Math.Max(0, seconds - 30)));
    }

    private async Task<JsonElement> RequestAsync(SpotifySession session, string path, object? body,
        CancellationToken cancellation)
    {
        for (int attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, Api + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
            if (body is not null) request.Content = JsonContent.Create(body);
            using var response = await http.SendAsync(request, cancellation);
            // Una richiesta respinta con 429 non è stata eseguita: se l’attesa è breve si può ripetere.
            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < 3 &&
                (response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(2)) is var wait && wait <= TimeSpan.FromSeconds(30))
            {
                await Task.Delay(wait + TimeSpan.FromMilliseconds(250), cancellation);
                continue;
            }
            return await ReadResponseAsync(response, cancellation);
        }
    }

    private static async Task<JsonElement> ReadResponseAsync(HttpResponseMessage response, CancellationToken cancellation)
    {
        if (!response.IsSuccessStatusCode)
        {
            Say message = response.StatusCode switch
            {
                HttpStatusCode.BadRequest => T("Spotify ha rifiutato la richiesta. Per il collegamento, verifica Client ID e Redirect URI.", "Spotify rejected the request. To connect, check your Client ID and Redirect URI."),
                HttpStatusCode.Unauthorized => T("La sessione Spotify è scaduta. Collega di nuovo l’account.", "Your Spotify session has expired. Connect your account again."),
                HttpStatusCode.Forbidden => T("Spotify ha negato l’accesso. Controlla i permessi e l’account autorizzato nel Dashboard.", "Spotify denied access. Check the permissions and the authorised account in the Dashboard."),
                HttpStatusCode.NotFound => T("Spotify non trova l’elemento richiesto o non lo rende disponibile alle app.", "Spotify can’t find this item or doesn’t make it available to apps."),
                HttpStatusCode.TooManyRequests => T("Spotify ha limitato le richieste. Attendi prima di riprovare.", "Spotify is limiting requests. Wait a moment before trying again."),
                _ => T($"Spotify ha restituito un errore ({(int)response.StatusCode}).", $"Spotify returned an error ({(int)response.StatusCode}).")
            };
            throw new SpotifyException(message, response.StatusCode);
        }
        return await response.Content.ReadFromJsonAsync<JsonElement>(cancellation);
    }

    private static async Task<string> ReceiveCodeAsync(TcpListener listener, string state, CancellationToken cancellation)
    {
        while (true)
        {
            using TcpClient connection = await listener.AcceptTcpClientAsync(cancellation);
            using NetworkStream stream = connection.GetStream();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            string? line;
            try { line = await reader.ReadLineAsync(timeout.Token); }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { continue; }
            catch (IOException) { continue; }
            if (line is null || line.Length > 8192) continue;
            string[] parts = line.Split(' ');
            if (parts.Length != 3 || parts[0] != "GET" || !parts[1].StartsWith("/callback?", StringComparison.Ordinal) ||
                !Uri.TryCreate("http://127.0.0.1:8765" + parts[1], UriKind.Absolute, out var callback))
            {
                await RespondAsync(stream, 404, T("Pagina non disponibile.", "Page not available."), cancellation);
                continue;
            }

            var values = new Dictionary<string, string>();
            foreach (string field in callback.Query.TrimStart('?').Split('&'))
            {
                string[] pair = field.Split('=', 2);
                if (pair.Length == 2) values[WebUtility.UrlDecode(pair[0])] = WebUtility.UrlDecode(pair[1]);
            }
            if (!values.TryGetValue("state", out var returnedState) || returnedState != state)
            {
                await RespondAsync(stream, 400, T("Richiesta non valida. Torna a Kintune.", "Invalid request. Go back to Kintune."), cancellation);
                continue;
            }
            if (values.ContainsKey("error") || !values.TryGetValue("code", out var code) || code.Length == 0)
            {
                await RespondAsync(stream, 200, T("Collegamento annullato. Puoi tornare a Kintune.", "Connection cancelled. You can go back to Kintune."), cancellation);
                throw Fault(T("Accesso a Spotify annullato.", "Spotify sign-in cancelled."));
            }
            await RespondAsync(stream, 200, T("Puoi chiudere questa scheda e tornare a Kintune.", "You can close this tab and go back to Kintune."), cancellation);
            return code;
        }
    }

    private static async Task RespondAsync(Stream stream, int status, string message, CancellationToken cancellation)
    {
        byte[] body = Encoding.UTF8.GetBytes(message);
        string reason = status == 200 ? "OK" : status == 404 ? "Not Found" : "Bad Request";
        byte[] header = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {reason}\r\nContent-Type: text/plain; charset=utf-8\r\n" +
            $"Content-Length: {body.Length}\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(header, cancellation);
        await stream.WriteAsync(body, cancellation);
    }

    private static string TokenText(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.String ? property.GetString() ?? "" : "";

    private static string Query(Dictionary<string, string> fields) => string.Join("&", fields.Select(pair =>
        Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));

    private static string Encode(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}



