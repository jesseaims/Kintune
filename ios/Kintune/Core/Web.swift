import Foundation

struct Reply {
    var status = 200
    var data = Data()
    var retryAfter: Double?
}

/// La rete. Le prove la sostituiscono con un catalogo inventato.
protocol Web: AnyObject {
    func send(_ request: URLRequest) async throws -> Reply
}

extension Web {
    func get(_ address: String) async throws -> Reply {
        guard let url = URL(string: address) else { throw URLError(.badURL) }
        return try await send(URLRequest(url: url))
    }
}

final class LiveWeb: Web {
    // Niente cookie né copie su disco delle risposte.
    private let session: URLSession = {
        let setup = URLSessionConfiguration.ephemeral
        setup.timeoutIntervalForRequest = 30
        setup.httpAdditionalHeaders = ["User-Agent": "Kintune"]
        return URLSession(configuration: setup)
    }()

    func send(_ request: URLRequest) async throws -> Reply {
        let (data, response) = try await session.data(for: request)
        guard let http = response as? HTTPURLResponse else { throw URLError(.badServerResponse) }
        return Reply(status: http.statusCode, data: data, retryAfter: http.value(forHTTPHeaderField: "Retry-After").flatMap(Double.init))
    }
}

func isCancelled(_ error: Error) -> Bool {
    Task.isCancelled || error is CancellationError || (error as? URLError)?.code == .cancelled
}
