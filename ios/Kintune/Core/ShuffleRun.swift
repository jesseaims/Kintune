import Foundation

/// Il caso, sostituibile nelle prove.
class Chance {
    func next() -> Int { Int.random(in: 0..<Int(Int32.max)) }
    func nextDouble() -> Double { Double.random(in: 0..<1) }
}

/// Una generazione di Custom Shuffle. Resta viva dopo l'anteprima, così può fornire i rimpiazzi dei brani tolti.
/// È la stessa logica di ShuffleRun in src/ShuffleEngine.cs: Tests/ParityTests.swift controlla che scelga gli stessi brani.
final class ShuffleRun {
    static let maxArtists = 40
    private static let lastFmSeedsPerArtist = 10
    /// Quante richieste fare insieme. Le prove confrontano il risultato con una alla volta.
    private let lanes: Int

    private final class Group {
        let name: String
        let weight: Double
        var taken = 0
        var ready: ArraySlice<Suggestion> = []
        var deferred: [Suggestion] = []

        init(_ name: String, _ weight: Double) {
            self.name = name
            self.weight = weight
        }
    }

    private final class Pick {
        let group: Group
        let suggestion: Suggestion
        let artist: String
        let own: Bool

        init(group: Group, suggestion: Suggestion, artist: String, own: Bool) {
            self.group = group
            self.suggestion = suggestion
            self.artist = artist
            self.own = own
        }
    }

    /// Suggerimenti di un artista, nell'ordine in cui sono arrivati.
    private struct Pool {
        var keys: [String] = []
        var songs: [String: Suggestion] = [:]

        mutating func offer(_ key: String, _ song: Suggestion) {
            if let previous = songs[key] {
                if previous.score < song.score { songs[key] = song }
            } else {
                keys.append(key)
                songs[key] = song
            }
        }
    }

    private var groups: [Group] = []
    private var used: Set<String> = []
    private var usedUris: Set<String> = []
    private var seedArtists: Set<String> = []
    private var perArtist: [String: Int] = [:]
    private var accepted: [String: Pick] = [:]
    private var removed: [String: Pick] = [:]
    private let excludeLiked: Bool
    private let known: Set<String>
    private let artistCap: Int
    private let ownCap: Int
    private var ownTaken = 0
    private var relaxed = false

    /// Artisti scelti per cui nessun servizio ha trovato affinità.
    private(set) var unmatched: [String] = []
    /// Artisti scelti le cui affinità sono tutte tra i brani da escludere.
    private(set) var allKnown: [String] = []
    private(set) var skippedArtists = 0
    private(set) var lastFmFailed = false

    private init(count: Int, excludeLiked: Bool, known: Set<String>, lanes: Int) {
        self.lanes = lanes
        self.excludeLiked = excludeLiked
        self.known = known
        artistCap = count <= 20 ? 2 : 3
        ownCap = max(1, count / 5)
    }

    /// `known`: brani da non proporre, come URI e chiavi `Names.track`.
    static func create(affinity: AffinityClient, seeds: [ShuffleTrack], count: Int, excludeLiked: Bool, known: Set<String>,
                       lastFmKey: String?, chance: Chance, lanes: Int = 3, progress: (Int, Int) -> Void) async throws -> ShuffleRun {
        let run = ShuffleRun(count: count, excludeLiked: excludeLiked, known: known, lanes: lanes)
        for seed in seeds {
            run.usedUris.insert(seed.uri)
            for artist in seed.artists {
                run.used.insert(Names.track(seed.title, artist))
                run.seedArtists.insert(Names.key(artist))
            }
        }

        var order: [String] = [], byArtist: [String: [ShuffleTrack]] = [:]
        for seed in seeds {
            guard let first = seed.artists.first else { continue }
            let key = Names.key(first)
            if byArtist[key] == nil { order.append(key) }
            byArtist[key, default: []].append(seed)
        }
        var artists = order.map { byArtist[$0]! }
        // Come .NET, con un solo artista non si estrae nessun numero.
        if artists.count > 1 { artists = shuffled(artists, chance) { $0.count > $1.count } }
        run.skippedArtists = max(0, artists.count - maxArtists)
        artists = Array(artists.prefix(maxArtists))
        let total = Double(artists.reduce(0) { $0 + $1.count })

        var pools: [(group: Group, pool: Pool)] = []
        var failed = false
        for (index, own) in artists.enumerated() {
            progress(index + 1, artists.count)
            let group = Group(own[0].artists[0], Double(own.count) / total)
            var pool = Pool()
            var heard = false
            func offer(_ title: String, _ artist: String, _ score: Double, _ reason: Say) {
                let key = Names.track(title, artist)
                if run.used.contains(key) { return }
                if known.contains(key) { heard = true } else {
                    pool.offer(key, Suggestion(title: title, artist: artist, score: score, reason: reason))
                }
            }

            do {
                try await collectDeezer(affinity, own, group, quota: Int((Double(count) * group.weight).rounded(.up)), deeper: !known.isEmpty, lanes: lanes, offer)
            } catch {
                if isCancelled(error) { throw CancellationError() }
                failed = true
            }

            if let lastFmKey, !run.lastFmFailed {
                do {
                    for seed in shuffled(own, chance, { _, _ in false }).prefix(lastFmSeedsPerArtist) {
                        for song in try await affinity.lastFmSimilar(title: seed.title, artist: seed.artists[0], key: lastFmKey) {
                            offer(song.title, song.artist, 0.6 + 0.6 * song.match, T("Affine a “\(seed.title)”", "Related to “\(seed.title)”"))
                        }
                    }
                } catch {
                    if isCancelled(error) { throw CancellationError() }
                    run.lastFmFailed = true
                }
            }

            if !pool.keys.isEmpty { pools.append((group, pool)) }
            else if heard { run.allKnown.append(group.name) }
            else { run.unmatched.append(group.name) }
        }
        if pools.isEmpty {
            throw Fault(say: failed
                ? T("Deezer non è raggiungibile. Controlla la connessione e riprova.", "Can’t reach Deezer. Check your connection and try again.")
                : !run.allKnown.isEmpty
                ? T("I brani affini trovati sono tutti tra quelli esclusi. Aggiungi canzoni di altri artisti o spegni un’esclusione.", "All the related tracks found are among the excluded ones. Pick songs by other artists or turn off an exclusion.")
                : T("Non ho trovato affinità per i brani scelti. Prova ad aggiungerne altri.", "No related music found for your picks. Try adding more."))
        }

        // Un brano affine a più artisti scelti passa davanti; un po' di caso rende diversa ogni generazione.
        var shared: [String: [Group]] = [:]
        for (group, pool) in pools { for key in pool.keys { shared[key, default: []].append(group) } }
        for (group, pool) in pools {
            let ready = pool.keys.map { key -> Suggestion in
                var song = pool.songs[key]!
                let fans = stable(shared[key]!) { $0.weight > $1.weight }.prefix(3).map(\.name)
                if fans.count > 1 { song.reason = T("Affine a ", "Related to ") + fans.joined(separator: ", ") }
                song.score = song.score + (fans.count > 1 ? 0.4 : 0) + chance.nextDouble() * 0.3
                song.sources = fans
                return song
            }
            group.ready = stable(ready) { $0.score > $1.score }[...]
            run.groups.append(group)
        }
        return run
    }

    private static func collectDeezer(_ affinity: AffinityClient, _ seeds: [ShuffleTrack], _ group: Group, quota: Int, deeper: Bool, lanes: Int,
                                      _ offer: (String, String, Double, Say) -> Void) async throws {
        guard let id = try await affinity.findArtist(title: seeds[0].title, artist: seeds[0].artists[0]) else { return }
        let own = Names.key(group.name)
        let reason = T("Simile a ", "Similar to ") + group.name

        let radio = try await affinity.radio(id)
        for (i, song) in radio.enumerated() {
            offer(song.title, song.artist, 0.8 - 0.3 * Double(i) / Double(radio.count),
                  Names.key(song.artist) == own ? T("Altro brano di ", "More from ") + group.name : reason)
        }

        let related = try await affinity.related(id)
        // Se molti brani sono da escludere, cerca tra più artisti e oltre i loro successi.
        let artists = min(related.count, min(max(deeper ? quota * 2 : quota, 4), 20))
        if artists == 0 { return }
        let top = deeper ? 50 : min(max(quota * 3 / artists, 10), 50)
        // Un errore vale solo dal punto in cui è arrivato: i suggerimenti precedenti restano.
        let tops = try await together(Array(related.prefix(artists)), lanes: lanes) { id -> Result<[AffinityClient.Song], any Error> in
            do { return .success(try await affinity.top(id, limit: top)) } catch { return .failure(error) }
        }
        for i in 0..<artists {
            let tracks = try tops[i].get()
            for (j, song) in tracks.enumerated() {
                offer(song.title, song.artist, 0.9 - 0.4 * Double(i) / Double(artists) - 0.2 * Double(j) / Double(tracks.count), reason)
            }
        }
    }

    /// Aggiunge fino a `count` brani; ne trova meno solo se le affinità sono esaurite.
    func find(spotify: SpotifyClient, session: @escaping () async throws -> SpotifySession, count: Int, onTrack: (ShuffleTrack) -> Void) async throws {
        var found = 0
        while found < count {
            var batch: [Pick] = []
            while batch.count < min(10, count - found), let pick = next() { batch.append(pick) }
            if batch.isEmpty { return }

            var placed: Set<ObjectIdentifier> = []
            defer { for pick in batch where !placed.contains(ObjectIdentifier(pick)) { release(pick) } }
            var matches: [(pick: Pick, track: ShuffleTrack)] = []
            // Se Spotify ha appena chiesto di rallentare, si torna a una ricerca alla volta.
            let tracks = try await together(batch.map(\.suggestion), lanes: spotify.isLimited ? 1 : lanes) { song in
                try Task.checkCancellation()
                return try await spotify.findTrack(session(), title: song.title, artist: song.artist)
            }
            for (pick, track) in zip(batch, tracks) {
                if let track, usedUris.insert(track.uri).inserted, !isKnown(track) { matches.append((pick, track)) }
            }
            let saved = excludeLiked && !matches.isEmpty
                ? try await spotify.checkSaved(session(), matches.map(\.track.uri)) : Array(repeating: false, count: matches.count)
            for (match, liked) in zip(matches, saved) where !liked {
                placed.insert(ObjectIdentifier(match.pick))
                accepted[match.track.uri] = match.pick
                found += 1
                var track = match.track
                track.reason = match.pick.suggestion.reason
                track.sources = match.pick.suggestion.sources
                track.strength = min(max(match.pick.suggestion.score / 1.6, 0), 1)
                onTrack(track)
            }
        }
    }

    private func isKnown(_ track: ShuffleTrack) -> Bool {
        known.contains(track.uri) || track.artists.contains { known.contains(Names.track(track.title, $0)) }
    }

    /// Libera il posto di un brano tolto dall'anteprima: il rimpiazzo arriva dallo stesso artista di partenza.
    func remove(_ uri: String) {
        guard let pick = accepted.removeValue(forKey: uri) else { return }
        release(pick)
        removed[uri] = pick
    }

    /// Riprende un brano tolto con `remove`.
    func restore(_ uri: String) {
        guard let pick = removed.removeValue(forKey: uri) else { return }
        accepted[uri] = pick
        pick.group.taken += 1
        perArtist[pick.artist, default: 0] += 1
        if pick.own { ownTaken += 1 }
    }

    /// Riconosce un brano di un'anteprima ripresa, come se lo avesse trovato questa generazione.
    func adopt(_ track: ShuffleTrack) {
        usedUris.insert(track.uri)
        for name in track.artists { used.insert(Names.track(track.title, name)) }
        let lead = Names.key(track.lead)
        guard !track.sources.isEmpty, let group = groups.first(where: { Names.key($0.name) == lead }) else { return }
        let artist = Names.key(track.artists[0])
        let own = seedArtists.contains(artist)
        perArtist[artist, default: 0] += 1
        if own { ownTaken += 1 }
        group.taken += 1
        accepted[track.uri] = Pick(group: group, suggestion: Suggestion(title: track.title, artist: track.artists[0], score: track.strength,
            reason: track.reason ?? .none, sources: track.sources), artist: artist, own: own)
    }

    private func next() -> Pick? {
        while true {
            // Metodo dei quozienti: ogni artista scelto riceve posti in proporzione ai suoi brani.
            var best: (group: Group, quotient: Double)?
            for group in groups where !group.ready.isEmpty {
                let quotient = (Double(group.taken) + 0.5) / group.weight
                if let current = best, quotient > current.quotient || (quotient == current.quotient && group.weight <= current.group.weight) { continue }
                best = (group, quotient)
            }
            guard let group = best?.group else {
                if groups.allSatisfy(\.deferred.isEmpty) { return nil }
                relaxed = true
                for item in groups {
                    item.ready = item.deferred[...]
                    item.deferred = []
                }
                continue
            }

            let suggestion = group.ready.removeFirst()
            let key = Names.track(suggestion.title, suggestion.artist)
            if used.contains(key) { continue }
            let artist = Names.key(suggestion.artist)
            let own = seedArtists.contains(artist)
            let already = perArtist[artist] ?? 0
            if !relaxed && (already >= (own ? 2 : artistCap) || (own && ownTaken >= ownCap)) {
                group.deferred.append(suggestion)
                continue
            }
            used.insert(key)
            perArtist[artist] = already + 1
            if own { ownTaken += 1 }
            group.taken += 1
            return Pick(group: group, suggestion: suggestion, artist: artist, own: own)
        }
    }

    private func release(_ pick: Pick) {
        pick.group.taken -= 1
        perArtist[pick.artist, default: 0] -= 1
        if pick.own { ownTaken -= 1 }
    }

    /// Ordina senza scambiare gli elementi alla pari.
    private static func stable<Item>(_ items: [Item], _ before: (Item, Item) -> Bool) -> [Item] {
        items.enumerated().sorted { left, right in
            before(left.element, right.element) || (!before(right.element, left.element) && left.offset < right.offset)
        }.map(\.element)
    }

    /// Come `stable`, ma gli elementi alla pari finiscono in ordine casuale.
    private static func shuffled<Item>(_ items: [Item], _ chance: Chance, _ before: (Item, Item) -> Bool) -> [Item] {
        let keyed = items.map { (item: $0, key: chance.next()) }
        return stable(keyed) { before($0.item, $1.item) || (!before($1.item, $0.item) && $0.key < $1.key) }.map(\.item)
    }
}
