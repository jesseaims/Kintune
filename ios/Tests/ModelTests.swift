import CoreImage
import Foundation
import Testing
@testable import Kintune

/// Una rete con le risposte decise dalla prova.
final class Stub: Web {
    var answer: (URLRequest) async throws -> Reply
    var sent: [URLRequest] = []
    init(_ answer: @escaping (URLRequest) async throws -> Reply) { self.answer = answer }
    func send(_ request: URLRequest) async throws -> Reply {
        sent.append(request)
        return try await answer(request)
    }
}

func reply(_ value: Any, _ status: Int = 200) -> Reply { Reply(status: status, data: try! JSONSerialization.data(withJSONObject: value)) }

func until(_ seconds: Double = 20, _ done: () -> Bool) async throws {
    let end = ContinuousClock.now + .seconds(seconds)
    while !done() {
        try #require(ContinuousClock.now < end, "Attesa scaduta")
        try await Task.sleep(for: .milliseconds(20))
    }
}

@Suite(.serialized) struct ModelTests {
    private let store = Store(name: "KintuneTests")
    private let id = String(repeating: "a", count: 32)

    private func connected(_ web: Web) -> AppModel {
        store.erase()
        store.setSecret(.clientId, id)
        store.setSecret(.refreshToken, "vecchio")
        return AppModel(web: web, store: store, pace: .zero)
    }

    private func picks(_ model: AppModel, _ text: String) async throws -> [ShuffleTrack] {
        try await model.spotify.search(model.active(), text, offset: 0).tracks
    }

    @Test func clientIdFromQr() {
        #expect(AppModel.clientId(in: " \(id.uppercased()) ") == id)
        #expect(AppModel.clientId(in: "kintune-login://setup?client=\(id)") == id)
        #expect(AppModel.clientId(in: "https://example.com/setup?client=\(id)") == nil)
        #expect(AppModel.clientId(in: "kintune-login://setup?client=abc") == nil)
        #expect(AppModel.clientId(in: "ciao") == nil)
    }

    @Test func signIn() async throws {
        store.erase()
        let web = Stub { _ in reply(["access_token": "a", "refresh_token": "nuovo", "expires_in": 3600, "scope": "user-library-read playlist-modify-private playlist-read-private playlist-read-collaborative"]) }
        let model = AppModel(web: web, store: store)
        #expect(!model.isConnected)
        try await model.connect(id) { page in
            let query = URLComponents(url: page, resolvingAgainstBaseURL: false)!.queryItems!
            #expect(query.first { $0.name == "redirect_uri" }?.value == "kintune-login://callback")
            #expect(query.first { $0.name == "code_challenge" }?.value?.count == 43)
            return URL(string: "kintune-login://callback?code=c&state=" + query.first { $0.name == "state" }!.value!)!
        }
        #expect(model.isConnected)
        #expect(store.secret(.refreshToken) == "nuovo")
        #expect(String(data: web.sent[0].httpBody!, encoding: .utf8)!.contains("code_verifier="))
        // Una risposta con uno stato diverso non viene accettata.
        await #expect(throws: Fault.self) { try await model.connect(id) { _ in URL(string: "kintune-login://callback?code=c&state=altro")! } }
        model.disconnect()
        #expect(store.secret(.refreshToken) == nil)
    }

    @Test func refreshOnce() async throws {
        let web = Stub { _ in
            try await Task.sleep(for: .milliseconds(80))
            return reply(["access_token": "a", "refresh_token": "ruotato", "expires_in": 3600])
        }
        let model = connected(web)
        async let first = model.active()
        async let second = model.active()
        _ = try await (first, second)
        #expect(web.sent.count == 1)
        #expect(store.secret(.refreshToken) == "ruotato")
    }

    @Test func revokedConnection() async throws {
        let model = connected(Stub { _ in reply(["error": "invalid_grant"], 400) })
        do { _ = try await model.active() } catch { model.report(error) }
        #expect(!model.isConnected)
        #expect(model.notice?.isError == true)
    }

    @Test func generateEditSaveAndResume() async throws {
        let web = DemoWeb(slow: false)
        let model = connected(web)
        for track in try await picks(model, "Not").prefix(2) { model.toggle(track) }
        model.count = 60
        model.name = "Prova"
        model.generate()
        #expect(model.isGenerating)
        try await until { !model.isGenerating }
        #expect(model.draft.tracks.count == 60)
        #expect(Set(model.draft.tracks.map(\.uri)).count == 60)

        let first = model.draft.tracks[0]
        model.remove(first)
        #expect(model.draft.tracks.count == 59)
        model.notice?.action?.run()
        #expect(model.draft.tracks.first == first)

        model.replace(first)
        try await until { model.replacing == nil }
        #expect(model.draft.tracks[0] != first)
        #expect(model.draft.tracks.count == 60)
        model.notice?.action?.run()
        #expect(model.draft.tracks[0] == first)

        // Dopo un riavvio restano scelte e playlist, che si può ancora modificare.
        model.remember(now: true)
        let later = AppModel(web: web, store: store, pace: .zero)
        #expect(later.draft.tracks == model.draft.tracks)
        #expect(later.picked == model.picked)
        #expect(later.name == "Prova")
        #expect(later.page == .playlist)
        later.replace(first)
        try await until { later.replacing == nil }
        #expect(later.draft.tracks[0] != first)

        later.save()
        try await until { !later.isSaving }
        #expect(later.draft.saved)
        #expect(!later.canEdit)
        #expect(later.draft.url?.absoluteString.hasPrefix("https://open.spotify.com/playlist/") == true)
    }

    @Test func cancelRestoresPrevious() async throws {
        let model = connected(DemoWeb(slow: false))
        model.toggle(try #require(try await picks(model, "Night").first))
        model.count = 12
        model.generate()
        try await until { !model.isGenerating }
        let before = model.draft.tracks
        model.generate()
        model.stop()
        try await until { !model.isGenerating }
        #expect(model.draft.tracks == before)
        #expect(model.canEdit)
    }

    @Test func offline() async throws {
        let demo = DemoWeb(slow: false)
        let web = Stub { try await demo.send($0) }
        let model = connected(web)
        model.toggle(try #require(try await picks(model, "Night").first))
        web.answer = { _ in throw URLError(.notConnectedToInternet) }
        model.generate()
        try await until { !model.isGenerating }
        #expect(model.draft.tracks.isEmpty)
        #expect(model.notice?.isError == true)
        #expect(model.isConnected)
    }

    @Test func failedSaveIsNotRepeatedBlindly() async throws {
        let demo = DemoWeb(slow: false)
        let web = Stub { try await demo.send($0) }
        let model = connected(web)
        model.toggle(try #require(try await picks(model, "Night").first))
        model.count = 5
        model.generate()
        try await until { !model.isGenerating }
        // Rifiutata: si può riprovare.
        web.answer = { $0.httpMethod == "POST" ? reply([:], 403) : try await demo.send($0) }
        model.save()
        try await until { !model.isSaving }
        #expect(model.canEdit)
        // Caduta a metà: la playlist potrebbe esistere già.
        web.answer = { _ in throw URLError(.networkConnectionLost) }
        model.save()
        try await until { !model.isSaving }
        #expect(!model.canEdit)
        #expect(!model.draft.saved)
    }

    @Test func colours() {
        var inks = InkMap()
        for name in ["A", "B", "C", "D", "E", "F", "G"] { inks.assign(name) }
        #expect(inks.index("a") == 0)
        #expect(inks.index("G") == nil)
        inks.keep(["B", "C"])
        inks.assign("G")
        #expect(inks.index("G") == 0)
        #expect(inks.index("B") == 1)
    }
}
