import Foundation

nonisolated struct ShuffleTrack: Hashable, Codable, Identifiable, Sendable {
    var uri: String
    var title: String
    var artists: [String]
    var reason: Say?
    /// Artisti scelti da cui arriva il brano; vuoto se il brano è stato scelto direttamente.
    var sources: [String] = []
    var strength: Double = 1
    /// Indirizzo della copertina su Spotify; vuoto se manca.
    var cover = ""

    var id: String { uri }
    var lead: String { sources.first ?? artists[0] }
    var artist: String { artists.joined(separator: ", ") }
    /// Artisti di cui il brano mostra il colore.
    var marks: [String] { sources.isEmpty ? [lead] : sources }
    var link: URL { URL(string: "https://open.spotify.com/track/" + (uri.split(separator: ":").last ?? ""))! }

    static func isUri(_ text: String) -> Bool { text.matches("spotify:track:[a-zA-Z0-9]{22}") }
}

/// Brano affine suggerito da Deezer o Last.fm, ancora da ritrovare su Spotify.
nonisolated struct Suggestion: Sendable {
    var title: String
    var artist: String
    var score: Double
    var reason: Say
    var sources: [String] = []
}

/// Chiede a Deezer (senza chiave) e, se c'è una chiave, a Last.fm quali brani sono affini.
final class AffinityClient {
    typealias Song = (title: String, artist: String)

    private let web: Web
    private let pace: Duration // Deezer accetta 50 richieste ogni 5 secondi.
    private var next = ContinuousClock.now

    init(web: Web, pace: Duration = .milliseconds(110)) {
        self.web = web
        self.pace = pace
    }

    func findArtist(title: String, artist: String) async throws -> Int64? {
        let name = Names.key(artist)
        let track = Names.clean(title).replacing("\"", with: " ")
        let quoted = artist.replacing("\"", with: " ")
        for item in try await deezer("search/track?limit=10&q=" + "artist:\"\(quoted)\" track:\"\(track)\"".escaped) {
            if let credit = item["artist"], Names.key(credit.text("name").trimmed) == name { return id(credit) }
        }
        for item in try await deezer("search/artist?limit=10&q=" + artist.escaped) where Names.key(item.text("name").trimmed) == name {
            return id(item)
        }
        return nil
    }

    func related(_ artist: Int64) async throws -> [Int64] {
        try await deezer("artist/\(artist)/related?limit=20").filter { id($0) > 0 && !$0.text("name").trimmed.isEmpty }.map(id)
    }

    func radio(_ artist: Int64) async throws -> [Song] { try await tracks("artist/\(artist)/radio?limit=50") }
    func top(_ artist: Int64, limit: Int) async throws -> [Song] { try await tracks("artist/\(artist)/top?limit=\(limit)") }

    func lastFmSimilar(title: String, artist: String, key: String) async throws -> [(title: String, artist: String, match: Double)] {
        let reply = try await web.get("https://ws.audioscrobbler.com/2.0/?method=track.getsimilar&autocorrect=1&limit=100&format=json" +
            "&artist=\(artist.escaped)&track=\(Names.clean(title).escaped)&api_key=\(key.escaped)")
        let root = try Json(data: reply.data)
        if let error = root["error"] {
            // 6 = brano sconosciuto a Last.fm: non è un guasto.
            if error.number?.intValue == 6 { return [] }
            throw Fault(say: T("Last.fm ha rifiutato la richiesta.", "Last.fm rejected the request."))
        }
        guard reply.status < 300 else { throw URLError(.badServerResponse) }
        return (root["similartracks"]?["track"]?.array ?? []).compactMap { row in
            let title = row.text("name").trimmed, artist = row["artist"]?.text("name").trimmed ?? ""
            guard !title.isEmpty, !artist.isEmpty else { return nil }
            let match = row["match"]?.number?.doubleValue ?? Double(row.text("match")) ?? 0
            return (title, artist, min(max(match, 0), 1))
        }
    }

    private func tracks(_ path: String) async throws -> [Song] {
        try await deezer(path).compactMap { item in
            let title = item.text("title").trimmed, artist = item["artist"]?.text("name").trimmed ?? ""
            return title.isEmpty || artist.isEmpty ? nil : (title, artist)
        }
    }

    private func deezer(_ path: String) async throws -> [Json] {
        var attempt = 0
        while true {
            let now = ContinuousClock.now
            // Il turno si prenota prima di attendere: così anche più richieste insieme restano distanziate.
            let turn = max(next, now)
            next = turn.advanced(by: pace)
            if turn > now { try await Task.sleep(until: turn) }
            let reply = try await web.get("https://api.deezer.com/" + path)
            guard reply.status < 300 else { throw URLError(.badServerResponse) }
            let root = try Json(data: reply.data)
            guard let error = root["error"], error.object != nil else {
                return (root["data"]?.array ?? []).filter { $0.object != nil }
            }
            // Deezer segnala il limite di richieste con codice 4 e stato HTTP 200.
            guard error["code"]?.number?.intValue == 4 else { return [] }
            if attempt == 3 { throw URLError(.badServerResponse) }
            try await Task.sleep(for: .seconds(2 + attempt))
            attempt += 1
        }
    }

    private func id(_ item: Json) -> Int64 { item["id"]?.number?.int64Value ?? 0 }
}
