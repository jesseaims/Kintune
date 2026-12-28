import Foundation

/// Confronto di titoli e artisti tra cataloghi diversi. Deve dare gli stessi risultati di Names in src/ShuffleEngine.cs.
nonisolated enum Names {
    private static let version = try! NSRegularExpression(
        pattern: #"\s*[\(\[][^\)\]]*[\)\]]|\s+-\s+.*$|\s+(?:feat|ft)\.?\s.*$"#, options: .caseInsensitive)

    /// Titolo senza versione: "Teardrop (Remastered 2019)" diventa "Teardrop".
    static func clean(_ title: String) -> String {
        let range = NSRange(title.startIndex..., in: title)
        let clean = version.stringByReplacingMatches(in: title, range: range, withTemplate: "").trimmed
        return clean.isEmpty ? title.trimmed : clean
    }

    static func key(_ value: String) -> String {
        var text = ""
        for scalar in value.decomposedStringWithCompatibilityMapping.unicodeScalars where scalar.value <= 0xFFFF {
            switch scalar.properties.generalCategory {
            case .uppercaseLetter, .lowercaseLetter, .titlecaseLetter, .modifierLetter, .otherLetter, .decimalNumber:
                text += scalar.properties.lowercaseMapping
            default:
                if scalar == "&" { text += "and" }
            }
        }
        return text.isEmpty ? value.trimmed.lowercased() : text
    }

    static func track(_ title: String, _ artist: String) -> String { key(clean(title)) + "|" + key(artist) }
}
