import AuthenticationServices
import AVFoundation
import SwiftUI
import VisionKit

/// Il primo avvio: indirizzo da aggiungere nel Dashboard, Client ID, accesso.
struct ConnectScreen: View {
    @Environment(AppModel.self) private var model
    @Environment(\.webAuthenticationSession) private var web
    @Environment(\.openURL) private var openURL
    @Binding var scanned: String?
    @State private var id = ""
    @State private var problem: Say?
    @State private var isConnecting = false
    @State private var isScanning = false
    @State private var hasCopied = false

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 30) {
                HStack(spacing: 16) {
                    Image("Logo").resizable().frame(width: 76, height: 76).clipShape(.rect(cornerRadius: 18)).accessibilityHidden(true)
                    Text("Kintune").font(.system(size: 42, weight: .semibold)).foregroundStyle(Palette.ink).accessibilityAddTraits(.isHeader)
                }
                .padding(.top, 24)

                step(1, T("Aggiungi questo indirizzo", "Add this address"),
                     T("Nel Dashboard Spotify apri la tua app, premi Settings, poi Edit, e aggiungilo ai Redirect URIs accanto a quello che c’è già. Salva in fondo alla pagina.", "In the Spotify Dashboard open your app, press Settings, then Edit, and add it to the Redirect URIs next to the one already there. Save at the bottom of the page.")) {
                    HStack {
                        Text(SpotifyClient.redirect).font(.callout.monospaced()).foregroundStyle(Palette.ink).textSelection(.enabled)
                            .lineLimit(1).minimumScaleFactor(0.7)
                        Spacer()
                        Button((hasCopied ? T("Copiato", "Copied") : T("Copia", "Copy")).text) {
                            UIPasteboard.general.string = SpotifyClient.redirect
                            hasCopied = true
                        }
                        .frame(minHeight: 44)
                    }
                    .padding(.horizontal, 14)
                    .frame(minHeight: 50)
                    .background(Palette.foot, in: .rect(cornerRadius: 14))
                    Button(T("Apri il Dashboard", "Open the Dashboard").text) { openURL(URL(string: "https://developer.spotify.com/dashboard")!) }
                        .frame(minHeight: 44)
                }

                step(2, T("Prendi il Client ID dal PC", "Get the Client ID from your PC"),
                     T("In Kintune per Windows apri il menu Spotify, scegli Collega iPhone e inquadra il QR. Puoi anche incollarlo a mano.", "In Kintune for Windows open the Spotify menu, choose Connect iPhone and scan the QR code. You can also paste it.")) {
                    if DataScannerViewController.isSupported {
                        Button { isScanning = true } label: { Label(T("Inquadra il QR", "Scan the QR code").text, systemImage: "qrcode.viewfinder") }
                            .buttonStyle(SoftButton())
                    }
                    TextField(T("Client ID, 32 caratteri", "Client ID, 32 characters").text, text: $id)
                        .font(.callout.monospaced())
                        .textInputAutocapitalization(.never)
                        .autocorrectionDisabled()
                        .submitLabel(.done)
                        .padding(.horizontal, 14)
                        .frame(minHeight: 50)
                        .background(Palette.foot, in: .rect(cornerRadius: 14))
                        .overlay { RoundedRectangle(cornerRadius: 14).strokeBorder(problem == nil ? Palette.outline : Palette.error) }
                        .accessibilityIdentifier("client")
                }

                VStack(alignment: .leading, spacing: 12) {
                    if let problem { Text(problem.text).font(.subheadline).foregroundStyle(Palette.error) }
                    Button((isConnecting ? T("Collegamento…", "Connecting…") : T("Collega Spotify", "Connect Spotify")).text) { connect() }
                        .buttonStyle(MainButton())
                        .disabled(isConnecting || id.trimmed.isEmpty)
                        .accessibilityIdentifier("connect")
                    Text(T("La password la vede solo Spotify. Client ID e collegamento restano su questo iPhone, nel portachiavi.", "Only Spotify sees your password. Your Client ID and connection stay on this iPhone, in the keychain.").text)
                        .font(.footnote).foregroundStyle(Palette.muted)
                }
            }
            .padding(.horizontal, 20)
            .padding(.bottom, 30)
        }
        .scrollDismissesKeyboard(.interactively)
        .background(Palette.canvas)
        .onAppear { id = scanned ?? model.clientId }
        .onChange(of: scanned) { if let scanned { id = scanned } }
        .onChange(of: id) { problem = nil }
        .sheet(isPresented: $isScanning) { ScanSheet { id = $0 } }
    }

    private func step(_ number: Int, _ title: Say, _ text: Say, @ViewBuilder content: () -> some View) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            Text("\(number). \(title.text)").font(.title3.weight(.semibold)).foregroundStyle(Palette.ink)
            Text(text.text).font(.body).foregroundStyle(Palette.muted)
            content()
        }
    }

    private func connect() {
        guard let clean = AppModel.clientId(in: id) else {
            problem = T("Il Client ID ha 32 caratteri, solo numeri e lettere da A a F. Copialo dal Dashboard Spotify.", "The Client ID has 32 characters, only digits and letters A to F. Copy it from the Spotify Dashboard.")
            return
        }
        isConnecting = true
        problem = nil
        Task {
            defer { isConnecting = false }
            do {
                try await model.connect(clean) { try await web.authenticate(using: $0, callbackURLScheme: SpotifyClient.scheme) }
            } catch let error as ASWebAuthenticationSessionError where error.code == .canceledLogin {
                problem = T("Accesso non completato. Se Spotify ha mostrato un errore sul redirect URI, controlla il passo 1.", "Sign-in not completed. If Spotify showed a redirect URI error, check step 1.")
            } catch { problem = AppModel.describe(error) }
        }
    }
}

/// La fotocamera, finché non trova il QR di Kintune.
private struct ScanSheet: View {
    @Environment(\.dismiss) private var dismiss
    let onFound: (String) -> Void

    var body: some View {
        NavigationStack {
            Group {
                if DataScannerViewController.isAvailable {
                    Scanner { text in
                        guard let id = AppModel.clientId(in: text) else { return }
                        onFound(id)
                        dismiss()
                    }
                    .ignoresSafeArea()
                } else {
                    ContentUnavailableView(T("Fotocamera non disponibile", "Camera not available").text, systemImage: "camera",
                        description: Text(T("Consenti l’accesso in Impostazioni > Kintune, oppure incolla il Client ID.", "Allow access in Settings > Kintune, or paste the Client ID.").text))
                }
            }
            .navigationTitle(T("Inquadra il QR", "Scan the QR code").text)
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button(T("Chiudi", "Close").text, systemImage: "xmark") { dismiss() } } }
        }
        // La prima volta iOS chiede il permesso.
        .task { if await AVCaptureDevice.requestAccess(for: .video) { refresh += 1 } }
        .id(refresh)
    }

    @State private var refresh = 0
}

private struct Scanner: UIViewControllerRepresentable {
    let onText: (String) -> Void

    func makeCoordinator() -> Coordinator { Coordinator(onText) }

    func makeUIViewController(context: Context) -> DataScannerViewController {
        let scanner = DataScannerViewController(recognizedDataTypes: [.barcode(symbologies: [.qr])], isHighlightingEnabled: true)
        scanner.delegate = context.coordinator
        try? scanner.startScanning()
        return scanner
    }

    func updateUIViewController(_ scanner: DataScannerViewController, context: Context) {}

    static func dismantleUIViewController(_ scanner: DataScannerViewController, coordinator: Coordinator) { scanner.stopScanning() }

    final class Coordinator: NSObject, DataScannerViewControllerDelegate {
        private let onText: (String) -> Void

        init(_ onText: @escaping (String) -> Void) { self.onText = onText }

        func dataScanner(_ scanner: DataScannerViewController, didAdd items: [RecognizedItem], allItems: [RecognizedItem]) {
            for case .barcode(let code) in items { if let text = code.payloadStringValue { onText(text) } }
        }
    }
}
