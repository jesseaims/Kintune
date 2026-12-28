import Foundation

/// JSON di servizi esterni: ogni lettura tollera valori mancanti o di tipo diverso.
nonisolated struct Json {
    let raw: Any

    init(_ raw: Any) { self.raw = raw }

    init(data: Data) throws {
        do { raw = try JSONSerialization.jsonObject(with: data, options: .fragmentsAllowed) }
        catch { throw Unreadable() }
    }

    struct Unreadable: Error {}

    var object: [String: Any]? { raw as? [String: Any] }
    var array: [Json]? { (raw as? [Any])?.map { Json($0) } }
    subscript(_ name: String) -> Json? { object?[name].map { Json($0) } }

    /// Il testo di un campo, vuoto se manca o non è testo.
    func text(_ name: String) -> String { object?[name] as? String ?? "" }

    var bool: Bool? {
        guard let number = raw as? NSNumber, CFGetTypeID(number) == CFBooleanGetTypeID() else { return nil }
        return number.boolValue
    }

    var number: NSNumber? {
        guard let number = raw as? NSNumber, CFGetTypeID(number) != CFBooleanGetTypeID() else { return nil }
        return number
    }
}

nonisolated extension String {
    var trimmed: String { trimmingCharacters(in: .whitespacesAndNewlines) }
    var nonEmpty: String? { isEmpty ? nil : self }

    func matches(_ pattern: String) -> Bool { range(of: "\\A(?:\(pattern))\\z", options: .regularExpression) != nil }

    var escaped: String {
        addingPercentEncoding(withAllowedCharacters: String.unreserved) ?? ""
    }

    private static let unreserved = CharacterSet(charactersIn: "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~")
}
