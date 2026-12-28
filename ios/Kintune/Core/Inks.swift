import Foundation

/// Associa a ogni artista il suo colore. L'indice è una posizione in `Palette.inks`.
nonisolated struct InkMap: Codable, Equatable, Sendable {
    static let count = 6
    private var assigned: [String: Int] = [:]

    /// Nullo se l'artista resta neutro.
    func index(_ artist: String) -> Int? { assigned[Names.key(artist)] }

    /// Assegna il primo colore libero, così i colori già in uso non cambiano. Finiti i colori, l'artista resta neutro.
    mutating func assign(_ artist: String) {
        let key = Names.key(artist)
        guard assigned[key] == nil, let free = (0..<Self.count).first(where: { !assigned.values.contains($0) }) else { return }
        assigned[key] = free
    }

    mutating func keep(_ artists: some Sequence<String>) {
        let live = Set(artists.map(Names.key))
        assigned = assigned.filter { live.contains($0.key) }
    }
}
