import SwiftUI

/// Le impostazioni della playlist: la barra blu di Kintune per Windows, in un foglio.
struct ComposeSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var number = ""
    @FocusState private var isTyping: Bool

    var body: some View {
        @Bindable var model = model
        NavigationStack {
            List {
                Group {
                    Section {
                        VStack(alignment: .leading, spacing: 6) {
                            HStack {
                                Text(T("Numero di brani", "Number of tracks").text)
                                Spacer()
                                step(-1, "minus", T("Un brano in meno", "One track fewer"))
                                TextField("", text: $number)
                                    .keyboardType(.numberPad)
                                    .multilineTextAlignment(.center)
                                    .font(.title2.weight(.semibold).monospacedDigit())
                                    .frame(width: 72, height: 44)
                                    .background(Palette.foot, in: .rect(cornerRadius: 12))
                                    .focused($isTyping)
                                    .accessibilityLabel(T("Numero di brani", "Number of tracks").text)
                                    .accessibilityIdentifier("count")
                                step(1, "plus", T("Un brano in più", "One track more"))
                            }
                            Slider(value: Binding(get: { position(model.count) }, set: { model.count = AppModel.stops[Int($0.rounded())] }),
                                   in: 0...Double(AppModel.stops.count - 1))
                                .tint(Palette.selected)
                                .sensoryFeedback(.selection, trigger: model.count)
                                .accessibilityValue("\(model.count)")
                                .accessibilityLabel(T("Numero di brani", "Number of tracks").text)
                        }
                        .padding(.vertical, 4)
                        HStack {
                            Text(T("Nome", "Name").text)
                            TextField(T("La mia playlist", "My playlist").text, text: $model.name)
                                .multilineTextAlignment(.trailing)
                                .submitLabel(.done)
                                .accessibilityIdentifier("name")
                        }
                        .frame(minHeight: 36)
                    }
                    Section {
                        Toggle(T("Includi i brani scelti", "Include picked songs").text, isOn: $model.includePicked)
                        Toggle(T("Escludi i Mi piace", "Exclude Liked Songs").text, isOn: $model.excludeLiked)
                        Toggle(T("Escludi le mie playlist", "Exclude my playlists").text, isOn: $model.excludePlaylists)
                    } footer: {
                        Text((model.lastFmKey == nil ? T("Deezer riceve titoli e artisti scelti.", "Deezer receives titles and artists.") : T("Deezer e Last.fm ricevono titoli e artisti scelti.", "Deezer and Last.fm receive your picked titles and artists.")).text)
                            .foregroundStyle(Palette.sideMuted)
                    }
                    Section {
                        ForEach(model.picked) { track in
                            HStack(spacing: 12) {
                                Marks(track: track)
                                Cover(address: track.cover, size: 40)
                                TrackText(track: track)
                            }
                        }
                        .onDelete { model.unpick(at: $0) }
                    } header: {
                        HStack {
                            Text(T("Brani scelti (\(Count.it(model.picked.count)))", "Picked songs (\(Count.en(model.picked.count)))").text)
                                .font(.headline).foregroundStyle(Palette.ink).textCase(nil)
                            Spacer()
                            if !model.picked.isEmpty {
                                Button(T("Svuota", "Clear").text) { model.clearPicks() }.font(.subheadline).textCase(nil).frame(minHeight: 44)
                            }
                        }
                    }
                }
                .listRowBackground(Palette.sideRaised)
            }
            .scrollContentBackground(.hidden)
            .background(Palette.side)
            .foregroundStyle(Palette.ink)
            .tint(Palette.selected)
            .disabled(model.isBusy)
            .navigationTitle(T("Componi", "Compose").text)
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button(T("Chiudi", "Close").text, systemImage: "xmark") { dismiss() } }
                ToolbarItemGroup(placement: .keyboard) {
                    Spacer()
                    Button(T("Fine", "Done").text) { hideKeyboard() }
                }
            }
            .safeAreaInset(edge: .bottom, spacing: 0) {
                Dock {
                    if let obstacle = model.obstacle {
                        Text(obstacle.text).font(.subheadline).foregroundStyle(Palette.ink).multilineTextAlignment(.center)
                    }
                    Button(T("Genera playlist", "Generate playlist").text) {
                        commit()
                        model.generate()
                    }
                    .buttonStyle(MainButton())
                    .disabled(model.obstacle != nil || model.isBusy)
                    .accessibilityIdentifier("generate")
                }
                .padding(.top, 10)
                .background(Palette.side.opacity(0.94))
            }
        }
        .presentationBackground(Palette.side)
        .onAppear { number = "\(model.count)" }
        .onChange(of: model.count) { if !isTyping { number = "\(model.count)" } }
        .onChange(of: number) {
            // Mentre si scrive vale già il numero, se è possibile.
            if isTyping, let value = Int(number), (1...AppModel.maxTracks).contains(value) { model.count = value }
        }
        .onChange(of: isTyping) { if !isTyping { commit() } }
    }

    // Un numero fuori misura torna nei limiti.
    private func commit() {
        if let value = Int(number) { model.count = min(max(value, 1), AppModel.maxTracks) }
        number = "\(model.count)"
    }

    private func step(_ change: Int, _ icon: String, _ label: Say) -> some View {
        Button(label.text, systemImage: icon) { model.count = min(max(model.count + change, 1), AppModel.maxTracks) }
            .labelStyle(.iconOnly)
            .font(.body.weight(.semibold))
            .frame(width: 44, height: 44)
            .contentShape(.rect)
            .buttonStyle(.borderless)
            .buttonRepeatBehavior(.enabled)
    }

    // Un numero scritto a mano resta com'è: la barra si mette solo nel punto giusto.
    private func position(_ count: Int) -> Double {
        let stops = AppModel.stops
        guard let next = stops.firstIndex(where: { $0 >= count }) else { return Double(stops.count - 1) }
        return stops[next] == count ? Double(next) : Double(next) - Double(stops[next] - count) / Double(stops[next] - stops[next - 1])
    }

    private func hideKeyboard() {
        UIApplication.shared.sendAction(#selector(UIResponder.resignFirstResponder), to: nil, from: nil, for: nil)
    }
}
