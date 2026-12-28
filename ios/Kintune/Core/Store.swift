import Foundation
import Security

/// Conserva sul telefono il collegamento (nel portachiavi) e le scelte (in file protetti dal codice di sblocco).
final class Store {
    enum Secret: String { case clientId, refreshToken, lastFmKey }
    enum File: String { case choices, playlists }

    private let service: String
    private let folder: URL

    /// Le prove usano un nome diverso, per non toccare i dati veri.
    init(name: String = "Kintune") {
        service = name
        folder = URL.applicationSupportDirectory.appending(path: name)
    }

    func secret(_ name: Secret) -> String? {
        var found: CFTypeRef?
        let query = item(name).merging([kSecReturnData: true, kSecMatchLimit: kSecMatchLimitOne]) { $1 }
        guard SecItemCopyMatching(query as CFDictionary, &found) == errSecSuccess, let data = found as? Data else { return nil }
        return String(data: data, encoding: .utf8)
    }

    /// Un valore nullo cancella quello salvato. Restituisce false se il portachiavi rifiuta.
    @discardableResult func setSecret(_ name: Secret, _ value: String?) -> Bool {
        SecItemDelete(item(name) as CFDictionary)
        guard let value else { return true }
        let added = item(name).merging([kSecValueData: Data(value.utf8), kSecAttrAccessible: kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly]) { $1 }
        return SecItemAdd(added as CFDictionary, nil) == errSecSuccess
    }

    private func item(_ name: Secret) -> [CFString: Any] {
        [kSecClass: kSecClassGenericPassword, kSecAttrService: service, kSecAttrAccount: name.rawValue]
    }

    func read<Value: Decodable>(_ file: File, as type: Value.Type) -> Value? {
        (try? Data(contentsOf: url(file))).flatMap { try? JSONDecoder().decode(type, from: $0) }
    }

    // Se il disco non collabora si perde solo la comodità di ritrovare le scelte: l'app può continuare.
    func write<Value: Encodable>(_ file: File, _ value: Value?) {
        guard let value else {
            try? FileManager.default.removeItem(at: url(file))
            return
        }
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        try? JSONEncoder().encode(value).write(to: url(file), options: [.atomic, .completeFileProtectionUntilFirstUserAuthentication])
    }

    func erase() {
        try? FileManager.default.removeItem(at: folder)
        for name in [Secret.clientId, .refreshToken, .lastFmKey] { setSecret(name, nil) }
    }

    private func url(_ file: File) -> URL { folder.appending(path: file.rawValue + ".json") }
}
