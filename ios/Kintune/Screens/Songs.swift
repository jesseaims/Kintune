import SwiftUI

/// Da dove si parte: una ricerca nel catalogo oppure le proprie playlist.
struct SongsScreen: View {
    @Environment(AppModel.self) private var model
    @State private var text = ""
    @State private var query = ""
    @State private var found: [ShuffleTrack] = []
    @State private var hasMore = false
    @State private var isSearching = false
    @State private var playlists: [PlaylistSummary]?
    @State private var problem: Say?
    @State private var showsSettings = false

    var body: some View {
        NavigationStack {
            List {
                if text.trimmed.isEmpty { library } else { results }
            }
            .listStyle(.plain)
            .scrollContentBackground(.hidden)
            .scrollDismissesKeyboard(.immediately)
            .background(Palette.canvas)
            .navigationTitle(T("Da quale canzone partiamo?", "Which song do we start from?").text)
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .topBarTrailing) {
                    Button(T("Impostazioni", "Settings").text, systemImage: "gearshape") { showsSettings = true }
                }
            }
            .searchable(text: $text, placement: .navigationBarDrawer(displayMode: .always), prompt: T("Titolo, artista o entrambi", "Title, artist or both").text)
            .autocorrectionDisabled()
            .task(id: text) { await search() }
            .task { await loadPlaylists() }
            .refreshable { await loadPlaylists() }
            .navigationDestination(for: PlaylistSummary.self) { PlaylistTracks(playlist: $0) }
            .safeAreaInset(edge: .bottom, spacing: 0) { PicksDock() }
            .sheet(isPresented: $showsSettings) { SettingsSheet() }
        }
    }

    @ViewBuilder private var library: some View {
        Section {
            row(.liked, icon: "heart.fill")
            if let playlists {
                ForEach(playlists) { row($0, icon: "music.note.list") }
            } else if let problem {
                VStack(alignment: .leading, spacing: 8) {
                    Text(problem.text).foregroundStyle(Palette.error)
                    Button(T("Riprova", "Try again").text) { Task { await loadPlaylists() } }.frame(minHeight: 44)
                }
                .listRowBackground(Color.clear)
            } else {
                ProgressView().frame(maxWidth: .infinity, minHeight: 60).listRowBackground(Color.clear).listRowSeparator(.hidden)
            }
        } header: {
            Text(T("Oppure dalle tue playlist", "Or from your playlists").text).font(.subheadline.weight(.semibold)).foregroundStyle(Palette.muted).textCase(nil)
        }
    }

    private func row(_ playlist: PlaylistSummary, icon: String) -> some View {
        NavigationLink(value: playlist) {
            Label {
                Text(playlist.name.text).foregroundStyle(Palette.ink).lineLimit(1)
            } icon: {
                Image(systemName: icon).foregroundStyle(Palette.selected)
            }
            .frame(minHeight: 40)
        }
        .listRowBackground(Color.clear)
        .listRowSeparatorTint(Palette.divider)
    }

    @ViewBuilder private var results: some View {
        ForEach(found) { track in
            TrackChoice(track: track)
                .onAppear { if track.id == found.last?.id { Task { await more() } } }
        }
        if isSearching {
            ProgressView().frame(maxWidth: .infinity, minHeight: 60).listRowBackground(Color.clear).listRowSeparator(.hidden)
        } else if found.isEmpty, !query.isEmpty, query == text.trimmed {
            ContentUnavailableView(T("Nessun risultato", "No results").text, systemImage: "magnifyingglass",
                description: Text(T("Spotify non trova brani per “\(query)”.", "Spotify can’t find tracks for “\(query)”.").text))
                .listRowBackground(Color.clear).listRowSeparator(.hidden)
        }
    }

    // Aspetta che si smetta di scrivere: Spotify limita il numero di ricerche.
    private func search() async {
        let wanted = text.trimmed
        guard wanted != query else { return }
        guard wanted.count > 1 else {
            if wanted.isEmpty { (query, found, hasMore) = ("", [], false) }
            return
        }
        do {
            try await Task.sleep(for: .seconds(0.45))
            isSearching = true
            defer { isSearching = false }
            let (tracks, more) = try await model.spotify.search(model.active(), wanted, offset: 0)
            try Task.checkCancellation()
            (query, found, hasMore) = (wanted, tracks.uniqued(), more)
        } catch { fail(error) }
    }

    private func more() async {
        guard hasMore, !isSearching else { return }
        isSearching = true
        defer { isSearching = false }
        let wanted = query, start = offset
        do {
            let (tracks, more) = try await model.spotify.search(model.active(), wanted, offset: start)
            guard wanted == query else { return }
            offsets[wanted] = start
            found = (found + tracks).uniqued()
            hasMore = more
        } catch { fail(error) }
    }

    @State private var offsets: [String: Int] = [:]
    private var offset: Int { (offsets[query] ?? 0) + 10 }

    private func loadPlaylists() async {
        problem = nil
        do { playlists = try await model.spotify.playlists(model.active()).uniqued() }
        catch {
            guard !isCancelled(error) else { return }
            if playlists == nil { problem = AppModel.describe(error) } else { fail(error) }
        }
    }

    private func fail(_ error: Error) {
        if !isCancelled(error) { model.report(error) }
    }
}

/// I brani di una playlist, da spuntare.
struct PlaylistTracks: View {
    @Environment(AppModel.self) private var model
    let playlist: PlaylistSummary
    @State private var tracks: [ShuffleTrack] = []
    @State private var isLoading = true
    @State private var problem: Say?
    @State private var filter = ""

    private var shown: [ShuffleTrack] {
        let text = filter.trimmed
        return text.isEmpty ? tracks : tracks.filter { "\($0.title) \($0.artist)".localizedStandardContains(text) }
    }

    var body: some View {
        let shown = shown
        List {
            ForEach(shown) { TrackChoice(track: $0) }
            if isLoading {
                ProgressView().frame(maxWidth: .infinity, minHeight: 60).listRowBackground(Color.clear).listRowSeparator(.hidden)
            } else if shown.isEmpty {
                ContentUnavailableView((problem == nil ? T("Nessun brano", "No tracks") : T("Playlist non disponibile", "Playlist not available")).text, systemImage: "music.note",
                    description: Text((problem ?? (tracks.isEmpty ? T("Questa playlist non contiene brani utilizzabili.", "This playlist has no usable tracks.") : T("Nessun brano corrisponde al filtro.", "No tracks match the filter."))).text))
                    .listRowBackground(Color.clear).listRowSeparator(.hidden)
            }
        }
        .listStyle(.plain)
        .scrollContentBackground(.hidden)
        .scrollDismissesKeyboard(.immediately)
        .background(Palette.canvas)
        .navigationTitle(playlist.name.text)
        .navigationBarTitleDisplayMode(.inline)
        .searchable(text: $filter, prompt: T("Filtra i brani", "Filter tracks").text)
        .autocorrectionDisabled()
        .toolbar {
            Button(T("Scegli tutti", "Pick all").text) { model.pickAll(shown) }.disabled(shown.isEmpty || isLoading)
        }
        .safeAreaInset(edge: .bottom, spacing: 0) { PicksDock() }
        .task { await load() }
    }

    private func load() async {
        guard isLoading else { return }
        var seen: Set<String> = [], offset = 0
        do {
            while true {
                let (page, more) = try await model.spotify.tracks(model.active(), playlist: playlist.playlist, offset: offset)
                try Task.checkCancellation()
                tracks += page.filter { seen.insert($0.uri).inserted }
                if !more { break }
                offset += SpotifyClient.trackPage
            }
        } catch {
            if isCancelled(error) {
                tracks = []
                return
            }
            if tracks.isEmpty { problem = AppModel.describe(error) }
            model.report(error)
        }
        isLoading = false
    }
}

struct TrackChoice: View {
    @Environment(AppModel.self) private var model
    let track: ShuffleTrack

    var body: some View {
        let isPicked = model.isPicked(track)
        Button { model.toggle(track) } label: {
            HStack(spacing: 12) {
                Cover(address: track.cover)
                TrackText(track: track)
                Image(systemName: isPicked ? "checkmark.circle.fill" : "circle")
                    .font(.title2)
                    .symbolRenderingMode(.palette)
                    .foregroundStyle(isPicked ? Palette.canvas : Palette.outline, isPicked ? Palette.ink(model.inks.index(track.lead)) : .clear)
                    .contentTransition(.symbolEffect(.replace))
            }
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .sensoryFeedback(.selection, trigger: isPicked)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("\(track.title), \(track.artist)")
        .accessibilityAddTraits(isPicked ? [.isButton, .isSelected] : .isButton)
        .accessibilityIdentifier("track")
        .listRowBackground(Color.clear)
        .listRowSeparatorTint(Palette.divider)
        .listRowInsets(EdgeInsets(top: 8, leading: 16, bottom: 8, trailing: 16))
    }
}

/// Le canzoni scelte finora: da qui si passa a comporre la playlist.
struct PicksDock: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        Dock {
            if !model.picked.isEmpty {
                HStack(spacing: 12) {
                    HStack(spacing: -16) {
                        ForEach(model.picked.suffix(3)) { Cover(address: $0.cover, size: 38).shadow(color: .black.opacity(0.35), radius: 3) }
                    }
                    Text((model.picked.count == 1 ? T("1 scelta", "1 picked") : T("\(Count.it(model.picked.count)) scelte", "\(Count.en(model.picked.count)) picked")).text)
                        .font(.headline).monospacedDigit().foregroundStyle(Palette.ink)
                        .contentTransition(.numericText())
                        .frame(maxWidth: .infinity, alignment: .leading)
                    Button(T("Componi", "Compose").text) { model.composing = true }
                        .buttonStyle(MainButton(wide: false))
                        .accessibilityIdentifier("compose")
                }
                .dynamicTypeSize(...DynamicTypeSize.accessibility1)
                .padding(.leading, 14)
                .padding([.vertical, .trailing], 7)
                .glassEffect(.regular.tint(Palette.side.opacity(0.75)), in: .capsule)
                .transition(.move(edge: .bottom).combined(with: .opacity))
            }
        }
        .animation(.snappy(duration: 0.28), value: model.picked.count)
    }
}
