import SwiftUI

struct SettingsSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @Environment(\.accessibilityReduceMotion) private var reducesMotion
    @AppStorage(Sketch.always) private var rollsAlways = false
    @State private var key = ""
    @State private var keyProblem = false
    @State private var asksDisconnect = false

    var body: some View {
        @Bindable var lang = Lang.current
        NavigationStack {
            List {
                Group {
                    Section {
                        LabeledContent("Client ID") { Text(model.clientId.prefix(6) + "…").monospaced() }
                        Button(T("Scollega Spotify", "Disconnect Spotify").text, role: .destructive) { asksDisconnect = true }
                            .foregroundStyle(Palette.error)
                            .confirmationDialog(T("Scollegare Spotify?", "Disconnect Spotify?").text, isPresented: $asksDisconnect, titleVisibility: .visible) {
                                Button(T("Scollega", "Disconnect").text, role: .destructive) {
                                    dismiss()
                                    model.disconnect()
                                }
                            } message: {
                                Text(T("Le canzoni scelte e la playlist proposta restano.", "Your picked songs and proposed playlist stay.").text)
                            }
                    } header: { Text("Spotify").textCase(nil) }
                    Section {
                        Picker(T("Lingua", "Language").text, selection: $lang.choice) {
                            Text(T("Come l’iPhone", "Same as iPhone").text).tag(Lang.Choice.system)
                            Text("Italiano").tag(Lang.Choice.italian)
                            Text("English").tag(Lang.Choice.english)
                        }
                    }
                    if reducesMotion {
                        Section {
                            Toggle(T("Fai scorrere lo spartito", "Keep the score moving").text, isOn: $rollsAlways)
                                .tint(Palette.selected)
                        } footer: {
                            Text(T("Sull’iPhone è attivo Riduci movimento. Con questa opzione lo spartito scorre comunque durante la ricerca.", "Reduce Motion is on for this iPhone. With this option the score still moves while searching.").text)
                                .foregroundStyle(Palette.muted)
                        }
                    }
                    Section {
                        if model.lastFmKey == nil {
                            TextField(T("Chiave API", "API key").text, text: $key)
                                .textInputAutocapitalization(.never).autocorrectionDisabled().font(.callout.monospaced())
                            Button(T("Attiva", "Turn on").text) {
                                keyProblem = !AppModel.isClientId(key.trimmed)
                                if !keyProblem {
                                    model.setLastFmKey(key.trimmed)
                                    key = ""
                                }
                            }
                            .disabled(key.trimmed.isEmpty)
                            .foregroundStyle(key.trimmed.isEmpty ? Palette.neutral : Palette.selected)
                        } else {
                            Button(T("Disattiva", "Turn off").text, role: .destructive) { model.setLastFmKey(nil) }
                                .foregroundStyle(Palette.error)
                        }
                    } header: { Text("Last.fm").textCase(nil) } footer: {
                        Text((keyProblem ? T("La chiave API ha 32 caratteri. Ricontrollala.", "The API key has 32 characters. Check it again.")
                            : T("Facoltativo: se hai già una chiave API, aggiunge altri suggerimenti a quelli di Deezer.", "Optional: if you already have an API key, it adds more suggestions to Deezer’s.")).text)
                            .foregroundStyle(keyProblem ? Palette.error : Palette.muted)
                    }
                    Section {
                        Text(T("A Spotify vanno le ricerche, il nome della playlist e i brani da salvare. A Deezer, e a Last.fm se lo attivi, titolo e artista dei brani scelti. Kintune non ha un server suo e non raccoglie statistiche.", "Spotify receives the searches, the playlist name and the tracks to save. Deezer, and Last.fm if you turn it on, receive the title and artist of the songs you picked. Kintune has no server of its own and collects no statistics.").text)
                            .font(.subheadline).foregroundStyle(Palette.muted)
                        Link(T("Codice su GitHub", "Source on GitHub").text, destination: URL(string: "https://github.com/jesseaims/Kintune")!)
                            .foregroundStyle(Palette.selected)
                    } header: { Text(T("Dati inviati", "Data sent").text).textCase(nil) } footer: {
                        Text(T("Kintune \(version). Progetto indipendente, non affiliato a Spotify, Deezer o Last.fm.", "Kintune \(version). An independent project, not affiliated with Spotify, Deezer or Last.fm.").text)
                    }
                }
                .listRowBackground(Palette.raised)
            }
            .scrollContentBackground(.hidden)
            .background(Palette.canvas)
            .foregroundStyle(Palette.ink)
            .navigationTitle(T("Impostazioni", "Settings").text)
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .confirmationAction) { Button(T("Fine", "Done").text) { dismiss() } } }
        }
        .presentationBackground(Palette.canvas)
    }

    private var version: String { Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "" }
}
