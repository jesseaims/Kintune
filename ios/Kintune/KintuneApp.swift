import SwiftUI

@main struct KintuneApp: App {
    @State private var model = KintuneApp.start()

    var body: some Scene {
        WindowGroup {
            Root()
                .environment(model)
                .preferredColorScheme(.dark)
                .tint(Palette.selected)
        }
    }

    private static func start() -> AppModel {
        #if DEBUG
        if let demo = Demo.model() { return demo }
        #endif
        return AppModel(web: LiveWeb(), store: Store())
    }
}

struct Root: View {
    @Environment(AppModel.self) private var model
    @Environment(\.scenePhase) private var phase
    @State private var scanned: String?

    var body: some View {
        @Bindable var model = model
        Group {
            if model.isConnected {
                TabView(selection: $model.page) {
                    Tab(T("Canzoni", "Songs").text, systemImage: "magnifyingglass", value: AppModel.Page.songs) { SongsScreen() }
                    Tab("Playlist", systemImage: "music.note.list", value: AppModel.Page.playlist) { PlaylistScreen() }
                }
                .sheet(isPresented: $model.composing) { ComposeSheet() }
            } else {
                ConnectScreen(scanned: $scanned)
            }
        }
        .background(Palette.canvas)
        // Il QR di Kintune per Windows si può inquadrare anche dalla Fotocamera: il codice si conferma comunque a mano.
        .onOpenURL { scanned = AppModel.clientId(in: $0.absoluteString) }
        .onChange(of: phase) { if phase != .active { model.remember(now: true) } }
    }
}
