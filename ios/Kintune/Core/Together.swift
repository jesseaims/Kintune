import Foundation

/// Svolge un lavoro su ogni elemento, al massimo `lanes` alla volta. I risultati restano nell'ordine degli elementi.
func together<Item: Sendable, Output: Sendable>(_ items: [Item], lanes: Int, _ work: @escaping @MainActor (Item) async throws -> Output) async throws -> [Output] {
    try await withThrowingTaskGroup(of: (Int, Output).self) { group in
        var results: [Output?] = Array(repeating: nil, count: items.count)
        var next = 0
        func start() {
            guard next < items.count else { return }
            let index = next, item = items[index]
            next += 1
            group.addTask { (index, try await work(item)) }
        }
        for _ in 0..<max(1, lanes) { start() }
        while let (index, output) = try await group.next() {
            results[index] = output
            start()
        }
        return results.map { $0! }
    }
}
