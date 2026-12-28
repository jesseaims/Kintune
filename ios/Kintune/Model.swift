import Foundation
import Observation
import UIKit

/// Un avviso in basso, con un'eventuale azione per tornare indietro.
struct Notice: Identifiable {
    let id = UUID()
    let say: Say
    var isError = false
    var action: (label: Say, run: () -> Void)?
}

/// Una playlist proposta, con quanto serve per continuare a modificarla dopo un riavvio.
nonisolated struct Draft: Codable, Sendable {
    var tracks: [ShuffleTrack] = []
    var seeds: [ShuffleTrack] = []
    var dropped: [ShuffleTrack] = []
    var excludeLiked = true
    var excludePlaylists = true
    var submitted = false
    var saved = false
    var url: URL?
    var note = Say.none
    var inks = InkMap()
}

nonisolated struct Choices: Codable, Sendable {
    var picked: [ShuffleTrack] = []
    var count = 40
    var name = ""
    var includePicked = false
    var excludeLiked = true
    var excludePlaylists = true
    var draft: Draft?
}

@Observable final class AppModel {
    enum Page { case songs, playlist }
    static let maxTracks = 1000
    /// Di 1 fino a 20, di 5 fino a 100, di 10 fino a 300, di 50 fino a 1000: i numeri più usati occupano più spazio.
    static let stops = Array(1...20) + stride(from: 25, through: 100, by: 5) + stride(from: 110, through: 300, by: 10) + stride(from: 350, through: 1000, by: 50)

    let web: Web
    let spotify: SpotifyClient
    private let store: Store
    private let affinity: AffinityClient
    private let memory: PlaylistMemory

    var page = Page.songs
    var composing = false
    private(set) var notice: Notice?

    // Collegamento.
    private(set) var clientId: String
    private(set) var isConnected: Bool
    private(set) var lastFmKey: String?
    private var session: SpotifySession?
    private var refreshing: Task<SpotifySession, Error>?

    // Scelte.
    private(set) var picked: [ShuffleTrack]
    var count: Int { didSet { remember() } }
    var name: String { didSet { remember() } }
    var includePicked: Bool { didSet { remember() } }
    var excludeLiked: Bool { didSet { remember() } }
    var excludePlaylists: Bool { didSet { remember() } }

    // Playlist proposta.
    private(set) var draft: Draft
    private(set) var isGenerating = false
    private(set) var isSaving = false
    private(set) var replacing: String?
    private(set) var progress = Say.none
    private(set) var goal = 0
    private var run: ShuffleRun?
    private var work: Task<Void, Never>?
    private var complete: Draft? // Durante una generazione, l'anteprima di prima.
    private var remembering: Task<Void, Never>?

    init(web: Web, store: Store, pace: Duration = .milliseconds(110)) {
        self.web = web
        self.store = store
        spotify = SpotifyClient(web: web)
        affinity = AffinityClient(web: web, pace: pace)
        memory = PlaylistMemory(spotify: spotify, store: store)
        clientId = store.secret(.clientId) ?? ""
        isConnected = store.secret(.refreshToken) != nil
        lastFmKey = store.secret(.lastFmKey)
        let choices = store.read(.choices, as: Choices.self) ?? Choices()
        picked = choices.picked
        count = min(max(choices.count, 1), Self.maxTracks)
        name = choices.name
        includePicked = choices.includePicked
        excludeLiked = choices.excludeLiked
        excludePlaylists = choices.excludePlaylists
        draft = choices.draft ?? Draft()
        recolor()
        if !draft.tracks.isEmpty { page = .playlist }
    }

    var isBusy: Bool { isGenerating || isSaving || replacing != nil }
    var canEdit: Bool { !isBusy && !draft.submitted }
    var playlistName: String { name.trimmed.nonEmpty ?? T("La mia playlist", "My playlist").text }
    var inks: InkMap { draft.inks }

    // --- Avvisi ---

    func tell(_ say: Say, isError: Bool = false, action: (label: Say, run: () -> Void)? = nil) {
        let next = Notice(say: say, isError: isError, action: action)
        notice = next
        UIAccessibility.post(notification: .announcement, argument: say.text)
        Task {
            try? await Task.sleep(for: .seconds(isError || action != nil ? 7 : 4))
            if notice?.id == next.id { notice = nil }
        }
    }

    func dismissNotice() { notice = nil }

    func report(_ error: Error, _ suffix: Say = .none) {
        if let error = error as? SpotifyFailure, error.status == 401 { dropSession() }
        tell(Self.describe(error) + suffix, isError: true)
    }

    static func describe(_ error: Error) -> Say {
        switch error {
        case let error as Fault: error.say
        case let error as SpotifyFailure: error.say
        case is Json.Unreadable: T("Il servizio ha restituito una risposta non leggibile.", "The service returned an unreadable response.")
        default: T("Connessione non riuscita. Controlla la rete e riprova.", "Connection failed. Check your network and try again.")
        }
    }

    // --- Collegamento a Spotify ---

    static func isClientId(_ text: String) -> Bool { text.matches("[a-fA-F0-9]{32}") }

    /// Il Client ID contenuto nel QR di Kintune per Windows, oppure incollato così com'è.
    static func clientId(in text: String) -> String? {
        let plain = text.trimmed
        if isClientId(plain) { return plain.lowercased() }
        guard let parts = URLComponents(string: plain), parts.scheme == SpotifyClient.scheme, parts.host() == "setup",
              let id = parts.queryItems?.first(where: { $0.name == "client" })?.value, isClientId(id) else { return nil }
        return id.lowercased()
    }

    func connect(_ id: String, open: (URL) async throws -> URL) async throws {
        let fresh = try await spotify.authorize(clientId: id, open: open)
        if fresh.clientId != clientId { memory.forget() }
        clientId = id
        session = fresh
        isConnected = true
        if !(store.setSecret(.clientId, id) && store.setSecret(.refreshToken, fresh.refreshToken)) {
            tell(T("Collegato, ma non riesco a ricordarlo: alla prossima apertura dovrai rifarlo.", "Connected, but it can’t be remembered: you’ll have to do it again next time."), isError: true)
        }
    }

    func disconnect() {
        stop()
        memory.forget()
        dropSession()
    }

    private func dropSession() {
        session = nil
        isConnected = false
        store.setSecret(.refreshToken, nil)
    }

    /// Il collegamento attivo, rinnovato se è scaduto.
    func active() async throws -> SpotifySession {
        if let session, session.expires > .now { return session }
        if let refreshing { return try await refreshing.value }
        guard let token = session?.refreshToken ?? store.secret(.refreshToken) else {
            throw SpotifyFailure(say: T("Collega Spotify per continuare.", "Connect Spotify to continue."), status: 401)
        }
        // A parte: chi annulla l'attesa non deve far perdere il nuovo collegamento.
        let task = Task {
            defer { refreshing = nil }
            let fresh = try await spotify.refresh(clientId: clientId, refreshToken: token)
            session = fresh
            store.setSecret(.refreshToken, fresh.refreshToken)
            return fresh
        }
        refreshing = task
        return try await task.value
    }

    func setLastFmKey(_ key: String?) {
        store.setSecret(.lastFmKey, key)
        lastFmKey = key
    }

    // --- Scelta dei brani ---

    func isPicked(_ track: ShuffleTrack) -> Bool { picked.contains { $0.uri == track.uri } }

    func toggle(_ track: ShuffleTrack) {
        if isPicked(track) { setPicks(picked.filter { $0.uri != track.uri }) } else { setPicks(picked + [track]) }
    }

    func pickAll(_ tracks: [ShuffleTrack]) {
        let before = picked, known = Set(before.map(\.uri))
        let added = tracks.filter { !known.contains($0.uri) }
        guard !added.isEmpty else { return }
        setPicks(before + added)
        tell(added.count == 1 ? T("Aggiunto 1 brano.", "1 track added.") : T("Aggiunti \(Count.it(added.count)) brani.", "\(Count.en(added.count)) tracks added."), action: undo { self.setPicks(before) })
    }

    func unpick(at offsets: IndexSet) {
        let before = picked
        guard let first = offsets.first else { return }
        let title = picked[first].title
        setPicks(picked.enumerated().filter { !offsets.contains($0.offset) }.map(\.element))
        tell(T("“\(title)” tolto dai brani scelti.", "“\(title)” removed from your picks."), action: undo { self.setPicks(before) })
    }

    func clearPicks() {
        let before = picked
        setPicks([])
        tell(T("Brani scelti svuotati.", "Picks cleared."), action: undo { self.setPicks(before) })
    }

    private func setPicks(_ tracks: [ShuffleTrack]) {
        picked = tracks
        recolor()
        remember()
    }

    private func undo(_ run: @escaping () -> Void) -> (label: Say, run: () -> Void) { (T("Ripristina", "Undo"), run) }

    // I colori restano assegnati finché servono all'elenco delle scelte o all'anteprima.
    private func recolor() {
        draft.inks.keep(picked.map(\.lead) + draft.tracks.flatMap(\.marks))
        for track in picked { draft.inks.assign(track.lead) }
    }

    // Con più artisti che colori, i colori vanno a quelli con più brani scelti.
    private func colorMostPicked() -> Bool {
        let groups = Dictionary(grouping: picked.enumerated(), by: { Names.key($0.element.lead) })
        guard groups.count > InkMap.count else { recolor(); return false }
        draft.inks = InkMap()
        for group in groups.values.sorted(by: { ($1.count, $0[0].offset) < ($0.count, $1[0].offset) }) { draft.inks.assign(group[0].element.lead) }
        return true
    }

    // --- Generazione ---

    /// Cosa impedisce di generare, o nullo se è tutto a posto.
    var obstacle: Say? {
        if picked.isEmpty { return T("Scegli almeno una canzone.", "Pick at least one song.") }
        if includePicked && picked.count >= count {
            return T("Hai scelto \(Count.it(picked.count)) brani: per includerli serve un numero più alto.", "You picked \(Count.en(picked.count)) songs: choose a higher number to include them.")
        }
        return nil
    }

    func generate() {
        guard !isBusy, obstacle == nil else { return }
        let previous = draft.tracks.isEmpty ? nil : draft, previousRun = run, wanted = count
        complete = previous
        run = nil
        draft = Draft(seeds: picked, excludeLiked: excludeLiked, excludePlaylists: excludePlaylists, inks: draft.inks)
        let someNeutral = colorMostPicked()
        goal = wanted
        progress = T("Preparo la ricerca.", "Getting ready.")
        composing = false
        page = .playlist
        notice = nil
        isGenerating = true
        remember()

        work = Task {
            let awake = Awake()
            var notes: [Say] = []
            do {
                let known = try await readKnown()
                let created = try await ShuffleRun.create(affinity: affinity, seeds: draft.seeds, count: wanted, excludeLiked: draft.excludeLiked, known: known,
                    lastFmKey: lastFmKey, chance: Chance()) { done, total in
                        progress = T("Cerco affinità: artista \(done) di \(total).", "Finding related music: artist \(done) of \(total).")
                    }
                run = created
                if includePicked {
                    draft.tracks = draft.seeds.map { seed in
                        var track = seed
                        track.reason = T("Scelto da te", "Your pick")
                        return track
                    }
                }
                notes += Self.notes(on: created)
                progress = T("Cerco i brani su Spotify.", "Finding the tracks on Spotify.")
                try await created.find(spotify: spotify, session: active, count: wanted - draft.tracks.count) { draft.tracks.append($0) }
                if draft.tracks.count < wanted {
                    notes.append(T("Trovati \(Count.it(draft.tracks.count)) dei \(Count.it(wanted)) brani richiesti. Aggiungi altre canzoni di partenza per averne di più.", "Found \(Count.en(draft.tracks.count)) of the \(Count.en(wanted)) tracks requested. Pick more songs to get more.") +
                        (known.isEmpty ? .none : T(" Anche spegnere un’esclusione aiuta.", " Turning off an exclusion helps too.")))
                }
                if someNeutral {
                    notes.append(T("I colori indicano i \(InkMap.count) artisti che hai scelto di più; gli altri sono in grigio.", "Colours mark the \(InkMap.count) artists you picked most; the rest are grey."))
                }
            } catch {
                if isCancelled(error) {
                    if !draft.tracks.isEmpty { tell(T("Ricerca interrotta. I brani già trovati restano.", "Search stopped. The tracks found so far stay.")) }
                } else {
                    if !draft.tracks.isEmpty { notes.append(T("Ricerca interrotta prima della fine: l’elenco è parziale.", "The search stopped early: this list is incomplete.")) }
                    report(error)
                }
            }
            draft.note = Say(it: notes.map(\.it).joined(separator: " "), en: notes.map(\.en).joined(separator: " "))
            isGenerating = false
            complete = nil
            work = nil
            if let previous {
                // Senza nuovi brani torna subito l'anteprima di prima; altrimenti si può ancora riprendere.
                if draft.tracks.isEmpty { put(previous, previousRun) }
                else if notice == nil {
                    tell(T("Nuova playlist pronta.", "New playlist ready."), action: (T("Torna alla precedente", "Go back to the previous one"), { self.put(previous, previousRun) }))
                }
            }
            remember()
            awake.end()
        }
    }

    func stop() { work?.cancel() }

    private static func notes(on run: ShuffleRun) -> [Say] {
        func list(_ names: [String]) -> String { names.prefix(5).joined(separator: ", ") + (names.count > 5 ? "…" : ".") }
        var notes: [Say] = []
        if !run.unmatched.isEmpty { notes.append(T("Nessuna affinità trovata per: ", "No related music found for: ") + list(run.unmatched)) }
        if !run.allKnown.isEmpty { notes.append(T("I brani affini sono tutti tra quelli esclusi per: ", "All related tracks are among the excluded ones for: ") + list(run.allKnown)) }
        if run.skippedArtists > 0 { notes.append(T("Ho usato i \(ShuffleRun.maxArtists) artisti più presenti tra quelli scelti.", "Used the \(ShuffleRun.maxArtists) artists you picked most.")) }
        if run.lastFmFailed { notes.append(T("Last.fm non ha risposto: controlla la chiave. Ho usato solo Deezer.", "Last.fm didn’t respond: check your key. Used Deezer only.")) }
        return notes
    }

    /// I brani che la generazione non deve proporre, oltre ai Mi piace che si controllano uno per uno.
    private func readKnown() async throws -> Set<String> {
        guard draft.excludePlaylists else { return [] }
        progress = T("Controllo le tue playlist.", "Checking your playlists.")
        return try await memory.read(session: active) { index, total in
            progress = T("Leggo le tue playlist: \(Count.it(index)) di \(Count.it(total)).", "Reading your playlists: \(Count.en(index)) of \(Count.en(total)).")
        }
    }

    private func put(_ state: Draft, _ oldRun: ShuffleRun?) {
        guard !isBusy else { return }
        draft = state
        run = oldRun
        recolor()
        remember()
    }

    // --- Modifica della playlist ---

    func remove(_ track: ShuffleTrack) {
        guard canEdit, let index = draft.tracks.firstIndex(of: track) else { return }
        draft.tracks.remove(at: index)
        draft.dropped.append(track)
        run?.remove(track.uri)
        remember()
        tell(T("“\(track.title)” tolto dalla playlist.", "“\(track.title)” removed from the playlist."), action: undo { [self] in
            guard canEdit, draft.dropped.contains(track) else { return }
            draft.dropped.removeAll { $0.uri == track.uri }
            run?.restore(track.uri)
            draft.tracks.insert(track, at: min(index, draft.tracks.count))
            remember()
        })
    }

    func replace(_ track: ShuffleTrack) {
        guard canEdit, draft.tracks.contains(track) else { return }
        replacing = track.uri
        notice = nil
        work = Task {
            defer {
                replacing = nil
                work = nil
            }
            do {
                let current = try await resumedRun()
                current.remove(track.uri)
                var found: ShuffleTrack?
                defer { if found == nil { current.restore(track.uri) } }
                try await current.find(spotify: spotify, session: active, count: 1) { found = $0 }
                guard let next = found, let index = draft.tracks.firstIndex(of: track) else {
                    tell(T("Non ci sono altri brani affini: “\(track.title)” resta nella playlist.", "No more related tracks: “\(track.title)” stays in the playlist."))
                    return
                }
                draft.tracks[index] = next
                draft.dropped.append(track)
                remember()
                tell(T("“\(track.title)” sostituito con “\(next.title)”.", "“\(track.title)” replaced with “\(next.title)”."), action: undo { [self] in
                    guard canEdit, let index = draft.tracks.firstIndex(of: next) else { return }
                    current.remove(next.uri)
                    current.restore(track.uri)
                    draft.dropped.removeAll { $0.uri == track.uri }
                    draft.dropped.append(next)
                    draft.tracks[index] = track
                    remember()
                })
            } catch {
                if !isCancelled(error) { report(error) }
            }
        }
    }

    /// Dopo un riavvio la generazione si ricrea, per poter dare altri rimpiazzi.
    private func resumedRun() async throws -> ShuffleRun {
        if let run { return run }
        let known = try await readKnown()
        let resumed = try await ShuffleRun.create(affinity: affinity, seeds: draft.seeds, count: draft.tracks.count, excludeLiked: draft.excludeLiked, known: known,
            lastFmKey: lastFmKey, chance: Chance()) { _, _ in }
        for track in draft.tracks + draft.dropped { resumed.adopt(track) }
        for track in draft.dropped { resumed.remove(track.uri) }
        run = resumed
        return resumed
    }

    func save() {
        guard canEdit, !draft.tracks.isEmpty else { return }
        isSaving = true
        notice = nil
        let title = playlistName
        work = Task {
            let awake = Awake()
            var added = 0
            do {
                try await spotify.publish(active(), name: title, uris: draft.tracks.map(\.uri), onCreate: {
                    draft.submitted = true
                    remember(now: true)
                }, onPlaylist: { draft.url = URL(string: $0) }, onAdded: { added = $0 })
                draft.saved = true
            } catch {
                if draft.url == nil, let error = error as? SpotifyFailure, error.status < 500 { draft.submitted = false }
                report(error, draft.url != nil
                    ? T(" Playlist creata. Brani confermati: \(Count.it(added)). Controlla il contenuto su Spotify.", " Playlist created. Tracks confirmed: \(Count.en(added)). Check it on Spotify.")
                    : draft.submitted ? T(" Controlla su Spotify se la playlist è stata creata prima di riprovare.", " Check on Spotify whether the playlist was created before trying again.") : .none)
            }
            isSaving = false
            work = nil
            remember()
            awake.end()
        }
    }

    // --- Memoria ---

    /// Salva le scelte poco dopo l'ultima modifica, oppure subito.
    func remember(now: Bool = false) {
        remembering?.cancel()
        if now { return write() }
        remembering = Task {
            try? await Task.sleep(for: .seconds(0.5))
            if !Task.isCancelled { write() }
        }
    }

    private func write() {
        let shown = isGenerating ? complete : draft
        store.write(.choices, Choices(picked: picked, count: count, name: name, includePicked: includePicked, excludeLiked: excludeLiked,
            excludePlaylists: excludePlaylists, draft: shown.flatMap { $0.tracks.isEmpty ? nil : $0 }))
    }
}

/// Tiene acceso lo schermo durante un lavoro e chiede a iOS un po' di tempo se si passa a un'altra app.
private final class Awake {
    private var task = UIBackgroundTaskIdentifier.invalid

    init() {
        UIApplication.shared.isIdleTimerDisabled = true
        task = UIApplication.shared.beginBackgroundTask { [weak self] in self?.release() }
    }

    func end() {
        UIApplication.shared.isIdleTimerDisabled = false
        release()
    }

    private func release() {
        guard task != .invalid else { return }
        UIApplication.shared.endBackgroundTask(task)
        task = .invalid
    }
}
