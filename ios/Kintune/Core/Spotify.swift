import CryptoKit
import Foundation

nonisolated struct SpotifySession: Sendable {
    var clientId: String
    var accessToken: String
    var refreshToken: String
    var expires: Date
}

nonisolated struct PlaylistSummary: Hashable, Identifiable, Sendable {
    /// Nullo per i Mi piace.
    var playlist: String?
    var name: Say
    var snapshot = ""
    var id: String { playlist ?? "" }

    static let liked = PlaylistSummary(playlist: nil, name: T("Brani che ti piacciono", "Liked Songs"))
}

struct SpotifyFailure: Error {
    let say: Say
    let status: Int
}

final class SpotifyClient {
    static let scheme = "kintune-login"
    static let redirect = scheme + "://callback"
    static let trackPage = 50
    private static let api = "https://api.spotify.com/v1"
    private static let accounts = "https://accounts.spotify.com"
    private static let scopes = "user-library-read playlist-modify-private playlist-read-private playlist-read-collaborative"

    private let web: Web
    private var resume = ContinuousClock.now // Dopo un 429 si fermano tutte le richieste, non solo quella respinta.
    private var limited: ContinuousClock.Instant?

    init(web: Web) { self.web = web }

    /// Vero per dieci minuti dopo che Spotify ha limitato le richieste.
    var isLimited: Bool { limited.map { ContinuousClock.now < $0 } ?? false }

    // --- Accesso ---

    /// Apre la pagina di accesso con `open`, che restituisce l'indirizzo a cui Spotify rimanda.
    func authorize(clientId: String, open: (URL) async throws -> URL) async throws -> SpotifySession {
        let verifier = Self.random(), state = Self.random()
        let challenge = Self.encode(Data(SHA256.hash(data: Data(verifier.utf8))))
        let page = Self.accounts + "/authorize?" + Self.query([("client_id", clientId), ("response_type", "code"), ("redirect_uri", Self.redirect),
            ("scope", Self.scopes), ("state", state), ("code_challenge_method", "S256"), ("code_challenge", challenge)])
        let back = URLComponents(url: try await open(URL(string: page)!), resolvingAgainstBaseURL: false)?.queryItems ?? []
        func value(_ name: String) -> String { back.first { $0.name == name }?.value ?? "" }
        guard value("state") == state else {
            throw Fault(say: T("Risposta di Spotify non valida. Riprova.", "Invalid response from Spotify. Try again."))
        }
        guard value("error").isEmpty, !value("code").isEmpty else {
            throw Fault(say: T("Accesso a Spotify annullato.", "Spotify sign-in cancelled."))
        }
        return try await token(clientId, [("grant_type", "authorization_code"), ("code", value("code")),
            ("redirect_uri", Self.redirect), ("code_verifier", verifier)], previous: nil)
    }

    func refresh(clientId: String, refreshToken: String) async throws -> SpotifySession {
        do {
            return try await token(clientId, [("grant_type", "refresh_token"), ("refresh_token", refreshToken)], previous: refreshToken)
        } catch let error as SpotifyFailure where error.status == 400 {
            // Spotify risponde 400 quando il collegamento è scaduto o è stato revocato.
            throw SpotifyFailure(say: T("Il collegamento a Spotify non è più valido. Collega di nuovo l’account.", "Your Spotify connection is no longer valid. Connect your account again."), status: 401)
        }
    }

    private func token(_ clientId: String, _ fields: [(String, String)], previous: String?) async throws -> SpotifySession {
        var request = URLRequest(url: URL(string: Self.accounts + "/api/token")!)
        request.httpMethod = "POST"
        request.setValue("application/x-www-form-urlencoded", forHTTPHeaderField: "Content-Type")
        request.httpBody = Data(Self.query(fields + [("client_id", clientId)]).utf8)
        let reply = try Self.read(await web.send(request))
        let access = reply.text("access_token"), refresh = reply.text("refresh_token").nonEmpty ?? previous ?? ""
        let granted = Set(reply.text("scope").split(separator: " "))
        guard !access.isEmpty, !refresh.isEmpty, let seconds = reply["expires_in"]?.number?.doubleValue, seconds > 0,
              granted.isEmpty || granted.isSuperset(of: Self.scopes.split(separator: " ")) else {
            throw Fault(say: T("Spotify non ha concesso i permessi necessari per leggere Mi piace e playlist e per salvare nuove playlist.", "Spotify didn’t grant the permissions needed to read Liked Songs and playlists and to save new playlists."))
        }
        return SpotifySession(clientId: clientId, accessToken: access, refreshToken: refresh, expires: Date.now.addingTimeInterval(max(0, seconds - 30)))
    }

    // --- Catalogo e playlist ---

    func search(_ session: SpotifySession, _ text: String, offset: Int) async throws -> (tracks: [ShuffleTrack], more: Bool) {
        let page = 10 // Massimo consentito da Spotify.
        let root = try await request(session, "/search?" + Self.query([("q", text), ("type", "track"), ("limit", "\(page)"), ("offset", "\(offset)")]))
        guard let tracks = root["tracks"] else {
            throw Fault(say: T("La ricerca Spotify ha restituito risultati non leggibili.", "Spotify search returned unreadable results."))
        }
        let (items, more) = try Self.page(tracks)
        return (items.compactMap(Self.track), more && offset + 2 * page <= 1000)
    }

    /// Ritrova su Spotify un brano suggerito da un altro catalogo; nullo se non c'è una corrispondenza sicura.
    func findTrack(_ session: SpotifySession, title: String, artist: String) async throws -> ShuffleTrack? {
        let clean = Names.clean(title)
        let query = "track:\"\(clean.replacing("\"", with: " "))\" artist:\"\(artist.replacing("\"", with: " "))\""
        if query.utf16.count > 240 { return nil }
        let key = Names.track(title, artist)
        let matches = try await search(session, query, offset: 0).tracks.filter { track in
            track.artists.contains { Names.track(track.title, $0) == key }
        }
        // A parità di brano, meglio la versione originale di live, remix e simili.
        return matches.first { Names.clean($0.title) == $0.title } ?? matches.first
    }

    func playlists(_ session: SpotifySession) async throws -> [PlaylistSummary] {
        var playlists: [PlaylistSummary] = []
        var offset = 0
        while true {
            let (items, more) = try Self.page(await request(session, "/me/playlists?limit=50&offset=\(offset)"))
            for item in items where item.text("id").matches("[a-zA-Z0-9]{22}") {
                playlists.append(PlaylistSummary(playlist: item.text("id"),
                    name: item.text("name").trimmed.nonEmpty.map(Say.same) ?? T("Playlist senza nome", "Untitled playlist"), snapshot: item.text("snapshot_id")))
            }
            if !more { return playlists }
            offset += 50
        }
    }

    /// Una pagina di brani da una playlist, oppure dai Mi piace se `playlist` è nullo.
    func tracks(_ session: SpotifySession, playlist: String?, offset: Int) async throws -> (tracks: [ShuffleTrack], more: Bool) {
        let path = playlist.map { "/playlists/\($0)/items" } ?? "/me/tracks"
        let (items, more) = try Self.page(await request(session, "\(path)?limit=\(Self.trackPage)&offset=\(offset)"))
        return (items.compactMap { Self.song($0).flatMap(Self.track) }, more)
    }

    /// Come `tracks`, ma restituisce URI e chiavi titolo-artista di tutti i brani, anche locali o non più disponibili.
    func songKeys(_ session: SpotifySession, playlist: String, offset: Int) async throws -> (keys: [String], more: Bool) {
        let (items, more) = try Self.page(await request(session, "/playlists/\(playlist)/items?limit=\(Self.trackPage)&offset=\(offset)"))
        var keys: [String] = []
        for song in items.compactMap(Self.song) {
            if ShuffleTrack.isUri(song.text("uri")) { keys.append(song.text("uri")) }
            let title = song.text("name").trimmed
            if !title.isEmpty { keys += Self.credits(song).map { Names.track(title, $0) } }
        }
        return (keys, more)
    }

    func checkSaved(_ session: SpotifySession, _ uris: [String]) async throws -> [Bool] {
        let checks = try await request(session, "/me/library/contains?" + Self.query([("uris", uris.joined(separator: ","))]))
        let saved = (checks.array ?? []).compactMap(\.bool)
        guard saved.count == uris.count else {
            throw Fault(say: T("Spotify non ha confermato quali brani sono nei Mi piace.", "Spotify didn’t confirm which tracks are in your Liked Songs."))
        }
        return saved
    }

    /// Crea una playlist privata. `onCreate` scatta prima della richiesta: da lì in poi non è sicuro ripetere.
    func publish(_ session: SpotifySession, name: String, uris: [String], onCreate: () -> Void, onPlaylist: (String) -> Void, onAdded: (Int) -> Void) async throws {
        onCreate()
        let id = try await request(session, "/me/playlists", body: ["name": name, "public": false]).text("id")
        guard id.matches("[a-zA-Z0-9]{22}") else {
            throw Fault(say: T("Spotify non ha restituito un ID valido per la playlist.", "Spotify didn’t return a valid playlist ID."))
        }
        onPlaylist("https://open.spotify.com/playlist/" + id)
        for start in stride(from: 0, to: uris.count, by: 40) {
            let batch = Array(uris[start..<min(start + 40, uris.count)])
            _ = try await request(session, "/playlists/\(id)/items", body: ["uris": batch])
            onAdded(start + batch.count)
        }
    }

    // --- Lettura delle risposte ---

    private static func page(_ page: Json) throws -> (items: [Json], more: Bool) {
        guard let items = page["items"]?.array else {
            throw Fault(say: T("Spotify ha restituito un elenco non leggibile.", "Spotify returned an unreadable list."))
        }
        return (items, !items.isEmpty && !page.text("next").isEmpty)
    }

    private static func song(_ row: Json) -> Json? {
        [row["item"], row["track"]].compactMap { $0 }.first { $0.object != nil }
    }

    private static func credits(_ track: Json) -> [String] {
        (track["artists"]?.array ?? []).map { $0.text("name").trimmed }.filter { !$0.isEmpty }
    }

    private static func track(_ item: Json) -> ShuffleTrack? {
        let uri = item.text("uri"), title = item.text("name").trimmed, names = credits(item)
        guard ShuffleTrack.isUri(uri), !title.isEmpty, !names.isEmpty, item["is_playable"]?.bool != false else { return nil }
        return ShuffleTrack(uri: uri, title: title, artists: names, cover: cover(item))
    }

    // La più piccola che resti nitida sullo schermo del telefono: Spotify offre di solito 640, 300 e 64 pixel.
    private static func cover(_ track: Json) -> String {
        let images = (track["album"]?["images"]?.array ?? []).filter { $0.text("url").hasPrefix("https://") }
            .map { (url: $0.text("url"), width: $0["width"]?.number?.intValue ?? 0) }.sorted { $0.width < $1.width }
        return (images.first { $0.width >= 140 } ?? images.last)?.url ?? ""
    }

    private func request(_ session: SpotifySession, _ path: String, body: [String: Any]? = nil) async throws -> Json {
        var request = URLRequest(url: URL(string: Self.api + path)!)
        request.setValue("Bearer " + session.accessToken, forHTTPHeaderField: "Authorization")
        if let body {
            request.httpMethod = "POST"
            request.setValue("application/json", forHTTPHeaderField: "Content-Type")
            request.httpBody = try JSONSerialization.data(withJSONObject: body)
        }
        var attempt = 0
        while true {
            while resume > .now { try await Task.sleep(until: resume) }
            let reply = try await web.send(request)
            // Una richiesta respinta con 429 non è stata eseguita: se l'attesa è breve si può ripetere.
            let wait = reply.retryAfter ?? 2
            guard reply.status == 429, attempt < 3, wait <= 30 else { return try Self.read(reply) }
            resume = max(resume, .now + .seconds(wait + 0.25))
            limited = resume + .seconds(600)
            attempt += 1
        }
    }

    private static func read(_ reply: Reply) throws -> Json {
        guard !(200..<300).contains(reply.status) else { return try Json(data: reply.data) }
        let say = switch reply.status {
        case 400: T("Spotify ha rifiutato la richiesta. Per il collegamento, verifica Client ID e Redirect URI.", "Spotify rejected the request. To connect, check your Client ID and Redirect URI.")
        case 401: T("La sessione Spotify è scaduta. Collega di nuovo l’account.", "Your Spotify session has expired. Connect your account again.")
        case 403: T("Spotify ha negato l’accesso. Controlla i permessi e l’account autorizzato nel Dashboard.", "Spotify denied access. Check the permissions and the authorised account in the Dashboard.")
        case 404: T("Spotify non trova l’elemento richiesto o non lo rende disponibile alle app.", "Spotify can’t find this item or doesn’t make it available to apps.")
        case 429: T("Spotify ha limitato le richieste. Attendi prima di riprovare.", "Spotify is limiting requests. Wait a moment before trying again.")
        default: T("Spotify ha restituito un errore (\(reply.status)).", "Spotify returned an error (\(reply.status)).")
        }
        throw SpotifyFailure(say: say, status: reply.status)
    }

    private static func query(_ fields: [(String, String)]) -> String {
        fields.map { $0.0.escaped + "=" + $0.1.escaped }.joined(separator: "&")
    }

    private static func random() -> String {
        encode(Data(SymmetricKey(size: .bits256).withUnsafeBytes { Array($0) }))
    }

    private static func encode(_ data: Data) -> String {
        data.base64EncodedString().replacing("=", with: "").replacing("+", with: "-").replacing("/", with: "_")
    }
}
