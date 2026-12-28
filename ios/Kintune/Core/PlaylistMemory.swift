import Foundation

/// I brani presenti nelle playlist dell'account, come URI e come chiavi `Names.track`.
/// Li ricorda sul telefono: si rileggono solo le playlist cambiate.
final class PlaylistMemory {
    private nonisolated struct Entry: Codable {
        var snapshot: String
        var songs: [String]
    }

    private let spotify: SpotifyClient
    private let store: Store
    // Spotify non apre alle app le playlist di altri: finché l'app è aperta non si richiedono più.
    private var closed: Set<String> = []

    init(spotify: SpotifyClient, store: Store) {
        self.spotify = spotify
        self.store = store
    }

    func read(session: () async throws -> SpotifySession, progress: (Int, Int) -> Void) async throws -> Set<String> {
        let remembered = store.read(.playlists, as: [String: Entry].self) ?? [:]
        var current: [String: Entry] = [:]
        var songs: Set<String> = [], changed: [(id: String, snapshot: String)] = [], seen: Set<String> = []
        for playlist in try await spotify.playlists(session()) {
            guard let id = playlist.playlist, seen.insert(id).inserted, !closed.contains(id) else { continue }
            if !playlist.snapshot.isEmpty, let entry = remembered[id], entry.snapshot == playlist.snapshot {
                current[id] = entry
                songs.formUnion(entry.songs)
            } else { changed.append((id, playlist.snapshot)) }
        }

        // Anche se ci si ferma a metà, le playlist già lette non vanno rilette.
        defer { if !changed.isEmpty || current.count != remembered.count { store.write(.playlists, current) } }
        for (index, playlist) in changed.enumerated() {
            progress(index + 1, changed.count)
            var own: Set<String> = []
            do {
                var offset = 0
                while true {
                    let (keys, more) = try await spotify.songKeys(session(), playlist: playlist.id, offset: offset)
                    own.formUnion(keys)
                    if !more { break }
                    offset += SpotifyClient.trackPage
                }
            } catch let error as SpotifyFailure where error.status == 403 || error.status == 404 {
                closed.insert(playlist.id)
                continue
            }
            songs.formUnion(own)
            if !playlist.snapshot.isEmpty { current[playlist.id] = Entry(snapshot: playlist.snapshot, songs: Array(own)) }
        }
        return songs
    }

    func forget() {
        closed = []
        store.write(.playlists, [String: Entry]?.none)
    }
}
