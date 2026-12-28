import SwiftUI

/// La playlist proposta: spartito, elenco da modificare, salvataggio.
struct PlaylistScreen: View {
    @Environment(AppModel.self) private var model
    @Environment(\.openURL) private var openURL
    @State private var chosen: String?

    private var draft: Draft { model.draft }

    var body: some View {
        NavigationStack {
            Group {
                if draft.tracks.isEmpty { waiting } else { preview }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .background(Palette.canvas)
            .toolbar {
                ToolbarItemGroup(placement: .topBarTrailing) {
                    if !draft.tracks.isEmpty && !model.isBusy {
                        ShareLink(item: draft.url?.absoluteString ?? draft.tracks.map(\.link.absoluteString).joined(separator: "\n")) {
                            Label(T("Condividi", "Share").text, systemImage: "square.and.arrow.up")
                        }
                    }
                    if !model.isBusy {
                        Button(T("Componi", "Compose").text, systemImage: "slider.horizontal.3") { model.composing = true }
                    }
                }
            }
            .safeAreaInset(edge: .bottom, spacing: 0) { dock }
        }
        .sensoryFeedback(.success, trigger: draft.saved) { _, saved in saved }
    }

    // --- Prima dei brani ---

    private var waiting: some View {
        GeometryReader { area in
            VStack(alignment: .leading, spacing: 0) {
                Sketch(isRolling: model.isGenerating).frame(height: 130).padding(.horizontal, -20)
                Text((model.isGenerating ? T("Ricerca di brani affini…", "Finding related tracks…") : T("La playlist prende forma qui", "Your playlist takes shape here")).text)
                    .font(.title.weight(.light)).foregroundStyle(Palette.ink).padding(.top, 26)
                Text((model.isGenerating ? model.progress : T("Scegli una o più canzoni, poi premi Componi.", "Pick one or more songs, then press Compose.")).text)
                    .font(.body).monospacedDigit().foregroundStyle(Palette.muted).padding(.top, 6)
                Spacer(minLength: 0)
            }
            .padding(.horizontal, 20)
            .padding(.top, 12)
            Image("Mascot").resizable().scaledToFit()
                .frame(height: min(area.size.height * 0.46, 330))
                .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottomTrailing)
                .offset(y: 2)
                .accessibilityHidden(true)
        }
        .clipped()
    }

    // --- Con i brani ---

    private var preview: some View {
        VStack(alignment: .leading, spacing: 0) {
            VStack(alignment: .leading, spacing: 4) {
                Text(model.playlistName).font(.largeTitle.weight(.light)).foregroundStyle(Palette.ink).lineLimit(1).minimumScaleFactor(0.7)
                    .accessibilityAddTraits(.isHeader)
                caption.font(.subheadline).monospacedDigit().foregroundStyle(Palette.muted)
            }
            .padding(.horizontal, 20)
            Group {
                if model.isGenerating {
                    Sketch(isRolling: true).frame(height: 96)
                } else {
                    Score(tracks: draft.tracks, chosen: chosen) { chosen = $0.uri }.padding(.horizontal, 20)
                }
            }
            .padding(.vertical, 14)
            Rectangle().fill(Palette.divider).frame(height: 1)
            list
        }
    }

    @ViewBuilder private var caption: some View {
        if model.isGenerating {
            Text(T("\(Count.it(draft.tracks.count)) di \(Count.it(model.goal)) brani", "\(Count.en(draft.tracks.count)) of \(Count.en(model.goal)) tracks").text)
        } else if draft.saved {
            Label((T("Salvata su Spotify · ", "Saved to Spotify · ") + Count.tracks(draft.tracks.count)).text, systemImage: "checkmark.circle.fill")
                .foregroundStyle(Palette.inks[2])
        } else {
            Text(Count.tracks(draft.tracks.count).text)
        }
    }

    private var list: some View {
        ScrollViewReader { scroll in
            List {
                if !draft.note.isEmpty {
                    Text(draft.note.text).font(.footnote).foregroundStyle(Palette.muted)
                        .listRowBackground(Color.clear).listRowSeparator(.hidden)
                }
                ForEach(draft.tracks) { track in
                    row(track).id(track.uri)
                }
            }
            .listStyle(.plain)
            .scrollContentBackground(.hidden)
            .environment(\.defaultMinListRowHeight, 44)
            .animation(.snappy(duration: 0.3), value: draft.tracks)
            .onChange(of: chosen) {
                if let chosen { withAnimation(.snappy) { scroll.scrollTo(chosen, anchor: .center) } }
            }
        }
    }

    private func row(_ track: ShuffleTrack) -> some View {
        HStack(spacing: 12) {
            Marks(track: track)
            Cover(address: track.cover)
            TrackText(track: track, detail: track.reason)
            if model.replacing == track.uri { ProgressView() }
        }
        .contentShape(.rect)
        .accessibilityElement(children: .combine)
        .accessibilityIdentifier("result")
        .listRowBackground(chosen == track.uri ? Palette.raised : Color.clear)
        .listRowSeparatorTint(Palette.divider)
        .listRowInsets(EdgeInsets(top: 8, leading: 20, bottom: 8, trailing: 16))
        .swipeActions(edge: .trailing) {
            if model.canEdit {
                Button(T("Togli", "Remove").text, systemImage: "trash", role: .destructive) { model.remove(track) }
            }
        }
        .swipeActions(edge: .leading) {
            if model.canEdit {
                Button(T("Sostituisci", "Replace").text, systemImage: "arrow.clockwise") { model.replace(track) }.tint(Color(hex: 0x465A83))
            }
        }
        .contextMenu {
            Button(T("Apri in Spotify", "Open in Spotify").text, systemImage: "arrow.up.right") { openURL(track.link) }
            ShareLink(item: track.link) { Label(T("Condividi", "Share").text, systemImage: "square.and.arrow.up") }
            if model.canEdit {
                Button(T("Sostituisci", "Replace").text, systemImage: "arrow.clockwise") { model.replace(track) }
                Button(T("Togli dalla playlist", "Remove from the playlist").text, systemImage: "trash", role: .destructive) { model.remove(track) }
            }
        }
    }

    private var dock: some View {
        Dock {
            if model.isGenerating {
                Button(T("Annulla", "Cancel").text) { model.stop() }.buttonStyle(SoftButton()).background(Palette.canvas, in: .capsule)
            } else if let url = draft.url {
                Button(T("Apri in Spotify", "Open in Spotify").text) { openURL(url) }.buttonStyle(MainButton()).accessibilityIdentifier("open")
            } else if !draft.tracks.isEmpty {
                Button((model.isSaving ? T("Salvataggio…", "Saving…") : T("Salva su Spotify", "Save to Spotify")).text) { model.save() }
                    .buttonStyle(MainButton())
                    .disabled(!model.canEdit)
                    .accessibilityIdentifier("save")
            }
        }
    }
}
