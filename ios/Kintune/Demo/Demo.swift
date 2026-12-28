#if DEBUG
import SwiftUI

/// Catalogo inventato per provare le schermate nel simulatore: nessun artista, brano o copertina reale.
enum Demo {
    static func model() -> AppModel? {
        let options = ProcessInfo.processInfo.arguments
        guard options.contains("-demo") else { return nil }
        let store = Store(name: "KintuneDemo")
        if !options.contains("-keep") { store.erase() }
        if !options.contains("-new") {
            store.setSecret(.clientId, String(repeating: "a", count: 32))
            store.setSecret(.refreshToken, "demo")
        }
        return AppModel(web: DemoWeb(slow: options.contains("-slow")), store: store, pace: .milliseconds(20))
    }
}

final class DemoWeb: Web {
    private static let all: [(artist: String, songs: [String])] = [
        ("Luna Park Nord", ["Notte sul molo", "Insegne spente", "Giostra lenta", "Ultimo giro"]), ("Hollow Lanterns", ["Night Ferry", "Paper Moons", "Low Tide Radio", "Glasshouse"]),
        ("Vetro", ["Mezzanotte e un quarto", "Finestre", "Corrente alternata", "Vapore"]), ("Nova Calder", ["Night Garden", "Afterglow Avenue", "Silver Thread", "Halfway Home"]),
        ("Mare Dopo", ["Sale", "Barche di carta", "Fondale", "Libeccio"]), ("Slow Meridian", ["Long Shadows", "Blue Hour Drive", "Quiet Engines", "Northbound"]),
        ("Ottanta Fari", ["Tangenziale", "Benzina e stelle", "Autogrill", "Pioggia al neon"]), ("Paper Tide", ["Driftwood", "Harbour Lights", "Salt Letters", "Undertow"]),
        ("Cinema Aurora", ["Titoli di coda", "Ultima fila", "Intervallo", "Pellicola"]), ("Velvet Antenna", ["Signal Bloom", "Static Hearts", "Channel Nine", "Soft Reception"]),
        ("Radio Lontano", ["Onde medie", "Frequenza zero", "Voci di fondo", "Segnale orario"]), ("Marble Weather", ["Stone Rain", "Overcast", "Barometer", "Clear by Morning"]),
        ("Le Ore Piccole", ["Tre e mezza", "Lampioni", "Cucina accesa", "Quasi alba"]), ("Kite Season", ["Windward", "String Theory Club", "Field Day", "August Again"]),
        ("Polvere Fine", ["Controluce", "Deserto in tasca", "Vento caldo", "Sabbia"]), ("Amber Station", ["Platform Four", "Last Carriage", "Timetable", "Slow Arrival"])
    ]
    // Per le playlist lunghe ogni artista ha altri brani numerati.
    private static let extra = 60

    private let delay: Duration

    init(slow: Bool) { delay = .milliseconds(slow ? 140 : 25) }

    func send(_ request: URLRequest) async throws -> Reply {
        let url = request.url!, parts = URLComponents(url: url, resolvingAgainstBaseURL: false)!
        func field(_ name: String) -> String { parts.queryItems?.first { $0.name == name }?.value ?? "" }
        if url.host() == "i.scdn.co" { return Reply(data: Self.cover(Int(url.lastPathComponent) ?? 0)) }
        try await Task.sleep(for: delay)
        let path = url.path()
        if url.host() == "api.deezer.com" { return try json(["data": deezer(path, field("q"), Int(field("limit")) ?? 50)]) }
        if path == "/api/token" { return try json(["access_token": "a", "refresh_token": "r", "expires_in": 3600]) }
        if path.hasSuffix("/search") { return try json(["tracks": search(field("q"))]) }
        if path.hasSuffix("/contains") { return try json(field("uris").split(separator: ",").map { _ in false }) }
        if path.hasSuffix("/me/playlists") {
            if request.httpMethod == "POST" { return try json(["id": String(repeating: "c", count: 22)]) }
            let names = ["Sere d’inverno", "In treno", "Cucina la domenica", "Da riascoltare", "Corsa al parco"]
            return try json(["items": names.enumerated().map { ["id": String(repeating: "\($0.offset)", count: 22), "name": $0.element, "snapshot_id": "s"] }, "next": NSNull()])
        }
        if path.hasSuffix("/items"), request.httpMethod == "POST" { return try json(["snapshot_id": "x"]) }
        // Una playlist o i Mi piace: brani che la ricerca non deve riproporre.
        return try json(["items": Self.all.prefix(6).map { ["item": track($0.songs[1], $0.artist)] }, "next": NSNull()])
    }

    private func json(_ value: Any) throws -> Reply { Reply(data: try JSONSerialization.data(withJSONObject: value)) }

    private func songs(_ index: Int) -> [String] { Self.all[index].songs + (1...Self.extra).map { "\(Self.all[index].songs[$0 % 4]) n. \($0)" } }

    private func deezer(_ path: String, _ query: String, _ limit: Int) -> [[String: Any]] {
        let pieces = path.split(separator: "/")
        if pieces[0] == "search" {
            guard let index = Self.all.firstIndex(where: { query.contains($0.artist) }) else { return [] }
            return pieces[1] == "track" ? [["title": "x", "artist": ["id": index + 1, "name": Self.all[index].artist]]] : [["id": index + 1, "name": Self.all[index].artist]]
        }
        let index = Int(pieces[1])! - 1
        switch pieces[2] {
        case "related": return [4, 6, 8, 10, 12, 14, 15].map { (index + $0) % Self.all.count }.map { ["id": $0 + 1, "name": Self.all[$0].artist] }
        case "top": return songs(index).prefix(limit).map { ["title": $0, "artist": ["name": Self.all[index].artist]] }
        default: return []
        }
    }

    private func search(_ query: String) -> [String: Any] {
        var items: [[String: Any]] = []
        if query.hasPrefix("track:") {
            let pieces = query.split(separator: "\"")
            items = [track(String(pieces[1]), String(pieces[3]))]
        } else {
            for (index, entry) in Self.all.enumerated() {
                items += songs(index).prefix(4).filter { "\($0) \(entry.artist)".localizedStandardContains(query) }.map { track($0, entry.artist) }
            }
        }
        return ["items": Array(items.prefix(10)), "next": NSNull()]
    }

    private func track(_ title: String, _ artist: String) -> [String: Any] {
        var hash: UInt64 = 14_695_981_039_346_656_037
        for byte in (title + artist).utf8 { hash = (hash ^ UInt64(byte)) &* 1_099_511_628_211 }
        let id = String(repeating: "0", count: 6) + String(format: "%016llx", hash)
        return ["uri": "spotify:track:" + id, "name": title, "artists": [["name": artist]],
                "album": ["images": [["url": "https://i.scdn.co/image/\(hash % 48)", "width": 300]]]]
    }

    private static func cover(_ number: Int) -> Data {
        let grounds = [0xFF9A76, 0x0E4749, 0xF6C6AD, 0x5B1A36, 0xE2583E, 0xC5E063, 0x2B4C5E, 0xF2A93B].map { UIColor(Color(hex: $0)) }
        return UIGraphicsImageRenderer(size: CGSize(width: 150, height: 150)).pngData { context in
            grounds[number % 8].setFill()
            context.fill(CGRect(x: 0, y: 0, width: 150, height: 150))
            grounds[(number * 3 + 2) % 8].setFill()
            for i in 0..<5 {
                let step = CGFloat(i)
                switch number % 3 {
                case 0: context.fill(CGRect(x: 18 + step * 24, y: 75 - 12 * CGFloat((number + i * 5) % 5 + 1), width: 12, height: 24 * CGFloat((number + i * 5) % 5 + 1)))
                case 1: UIBezierPath(ovalIn: CGRect(x: 20 + step * 11, y: 20 + step * 11, width: 110 - step * 22, height: 110 - step * 22)).fill(with: i % 2 == 0 ? .normal : .clear, alpha: 1)
                default: context.fill(CGRect(x: 0, y: 30 + step * 24, width: 150, height: 8))
                }
            }
        }
    }
}
#endif
