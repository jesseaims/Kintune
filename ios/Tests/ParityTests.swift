import CoreImage
import Foundation
import Testing
import UIKit
@testable import Kintune

/// parity.json contiene richieste, risposte inventate e scelte di Kintune per Windows: qui devono uscire identiche.
@Suite(.serialized) struct ParityTests {
    struct Record: Decodable {
        struct Name: Decodable { let value, clean, key: String }
        struct Track: Decodable, Equatable { let uri, title, it, en: String; let sources: [String]; let strength: Double }
        struct Seed: Decodable { let uri, title: String; let artists: [String] }
        struct Case: Decodable {
            let name: String, seeds: [Seed], count: Int, liked: Bool, known: [String], key: String?, seed: Int, first: Int
            let tracks: [Track], resumed: [Track], unmatched: [String], allKnown: [String], skippedArtists: Int, replies: [String: String]
        }
        let qr: [String], names: [Name], cases: [Case]
    }

    static let record: Record = {
        final class Here {}
        let file = Bundle(for: Here.self).url(forResource: "parity", withExtension: "json")!
        return try! JSONDecoder().decode(Record.self, from: Data(contentsOf: file))
    }()

    final class Replay: Web {
        let replies: [String: String]
        var asked: Set<String> = [], unknown: [String] = []
        init(_ replies: [String: String]) { self.replies = replies }
        func send(_ request: URLRequest) async throws -> Reply {
            let url = request.url!.absoluteString
            asked.insert(url)
            guard let body = replies[url] else {
                unknown.append(url)
                throw URLError(.fileDoesNotExist)
            }
            return Reply(data: Data(body.utf8))
        }
    }

    nonisolated final class Fixed: Chance {
        nonisolated(unsafe) var state: Int
        init(_ seed: Int) { state = seed }
        override func next() -> Int {
            state = (state * 1_103_515_245 + 12345) & 0x7FFF_FFFF
            return state
        }
        override func nextDouble() -> Double { Double(next()) / 2_147_483_648 }
    }

    @Test func names() {
        for name in Self.record.names {
            #expect(Names.clean(name.value) == name.clean, "\(name.value)")
            #expect(Names.key(name.value) == name.key, "\(name.value)")
        }
    }

    /// Il QR disegnato da Kintune per Windows si legge con gli strumenti di Apple e contiene il Client ID.
    @Test func qrFromWindows() throws {
        let rows = Self.record.qr, dot = 8, side = CGFloat((rows.count + 8) * dot)
        let picture = UIGraphicsImageRenderer(size: CGSize(width: side, height: side)).image { context in
            UIColor.white.setFill()
            context.fill(CGRect(x: 0, y: 0, width: side, height: side))
            UIColor.black.setFill()
            for (y, row) in rows.enumerated() {
                for (x, mark) in row.enumerated() where mark == "#" { context.fill(CGRect(x: (x + 4) * dot, y: (y + 4) * dot, width: dot, height: dot)) }
            }
        }
        let detector = try #require(CIDetector(ofType: CIDetectorTypeQRCode, context: nil, options: [CIDetectorAccuracy: CIDetectorAccuracyHigh]))
        let found = detector.features(in: CIImage(cgImage: picture.cgImage!)).compactMap { ($0 as? CIQRCodeFeature)?.messageString }
        #expect(found == ["kintune-login://setup?client=0123456789abcdef0123456789abcdef"])
        #expect(AppModel.clientId(in: found.first ?? "") == "0123456789abcdef0123456789abcdef")
    }

    /// Risponde con i tempi di una rete vera e, se richiesto, limita le richieste a Spotify come fa Spotify.
    final class Paced: Web {
        let inner: Replay, limit: Int?, window = 3.0
        var recent: [ContinuousClock.Instant] = [], refused = 0
        init(_ inner: Replay, limit: Int?) { (self.inner, self.limit) = (inner, limit) }
        func send(_ request: URLRequest) async throws -> Reply {
            // Tempi stabili per ogni indirizzo, tra 120 e 260 ms: quelli misurati verso Deezer.
            let jitter = request.url!.absoluteString.utf8.reduce(7) { ($0 * 31 + Int($1)) & 0xFFFF } % 140
            try await Task.sleep(for: .milliseconds(120 + jitter))
            if let limit, request.url!.host() == "api.spotify.com" {
                recent.removeAll { ContinuousClock.now - $0 > .seconds(window) }
                if recent.count >= limit {
                    refused += 1
                    return Reply(status: 429, retryAfter: 1)
                }
                recent.append(.now)
            }
            return try await inner.send(request)
        }
    }

    /// Una richiesta alla volta contro tre insieme: stessi brani, tempo minore.
    @Test(arguments: [nil, 30, 12] as [Int?]) func faster(_ limit: Int?) async throws {
        let wanted = Self.record.cases[1]
        let seeds = wanted.seeds.map { ShuffleTrack(uri: $0.uri, title: $0.title, artists: $0.artists) }
        let session = SpotifySession(clientId: "x", accessToken: "x", refreshToken: "x", expires: .distantFuture)
        func measure(_ lanes: Int) async throws -> (uris: [String], related: Duration, tracks: Duration, refused: Int) {
            let web = Paced(Replay(wanted.replies), limit: limit), clock = ContinuousClock(), start = clock.now
            let run = try await ShuffleRun.create(affinity: AffinityClient(web: web), seeds: seeds, count: wanted.count, excludeLiked: wanted.liked,
                known: Set(wanted.known), lastFmKey: wanted.key, chance: Fixed(wanted.seed), lanes: lanes) { _, _ in }
            let middle = clock.now
            var uris: [String] = []
            try await run.find(spotify: SpotifyClient(web: web), session: { session }, count: wanted.count) { uris.append($0.uri) }
            return (uris, middle - start, clock.now - middle, web.refused)
        }
        let one = try await measure(1), three = try await measure(3)
        print("MISURA limite \(limit.map(String.init) ?? "nessuno"): affinita' \(one.related) -> \(three.related), brani \(one.tracks) -> \(three.tracks), respinte \(one.refused) -> \(three.refused)")
        #expect(one.uris == three.uris)
        #expect(three.uris == Array(wanted.tracks.map(\.uri).prefix(wanted.first)))
        #expect(three.related + three.tracks < one.related + one.tracks)
    }

    @Test(arguments: 0..<7, [1, 3]) func choices(_ index: Int, lanes: Int) async throws {
        let wanted = Self.record.cases[index]
        let web = Replay(wanted.replies), spotify = SpotifyClient(web: web)
        let session = SpotifySession(clientId: "x", accessToken: "x", refreshToken: "x", expires: .distantFuture)
        let seeds = wanted.seeds.map { ShuffleTrack(uri: $0.uri, title: $0.title, artists: $0.artists) }
        func start(_ count: Int, _ seed: Int) async throws -> ShuffleRun {
            try await ShuffleRun.create(affinity: AffinityClient(web: web, pace: .zero), seeds: seeds, count: count, excludeLiked: wanted.liked,
                known: Set(wanted.known), lastFmKey: wanted.key, chance: Fixed(seed), lanes: lanes) { _, _ in }
        }
        func plain(_ track: ShuffleTrack) -> Record.Track {
            .init(uri: track.uri, title: track.title, it: track.reason!.it, en: track.reason!.en, sources: track.sources, strength: track.strength)
        }

        let run = try await start(wanted.count, wanted.seed)
        var tracks: [ShuffleTrack] = []
        func find(_ count: Int) async throws { try await run.find(spotify: spotify, session: { session }, count: count) { tracks.append($0) } }
        try await find(wanted.count)
        #expect(tracks.count == wanted.first)
        for i in [2, 5, 9] { run.remove(tracks[i].uri) }
        try await find(2)
        run.restore(tracks[5].uri)
        try await find(1)

        let again = try await start(wanted.first, wanted.seed + 50)
        for track in tracks { again.adopt(track) }
        again.remove(tracks[0].uri)
        var resumed: [ShuffleTrack] = []
        try await again.find(spotify: spotify, session: { session }, count: 3) { resumed.append($0) }

        #expect(web.unknown.isEmpty, "Richieste diverse: \(web.unknown.prefix(3))")
        #expect(web.asked.count == wanted.replies.count)
        #expect(tracks.map(plain) == wanted.tracks)
        #expect(resumed.map(plain) == wanted.resumed)
        #expect(run.unmatched == wanted.unmatched)
        #expect(run.allKnown == wanted.allKnown)
        #expect(run.skippedArtists == wanted.skippedArtists)
    }
}
