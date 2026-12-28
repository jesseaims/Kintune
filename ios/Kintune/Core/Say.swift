import Foundation
import Observation

/// Un testo nelle due lingue.
nonisolated struct Say: Hashable, Codable, Sendable {
    var it: String
    var en: String

    static let none = Say(it: "", en: "")
    static func same(_ text: String) -> Say { Say(it: text, en: text) }
    static func + (left: Say, right: Say) -> Say { Say(it: left.it + right.it, en: left.en + right.en) }
    static func + (left: Say, right: String) -> Say { Say(it: left.it + right, en: left.en + right) }

    var isEmpty: Bool { it.isEmpty }
    @MainActor var text: String { Lang.current.english ? en : it }
}

nonisolated func T(_ italian: String, _ english: String) -> Say { Say(it: italian, en: english) }

/// La lingua dell'interfaccia. Le schermate che leggono `Say.text` si aggiornano quando cambia.
@Observable final class Lang {
    enum Choice: String, CaseIterable { case system, italian, english }

    static let current = Lang()

    var choice: Choice {
        didSet { UserDefaults.standard.set(choice.rawValue, forKey: "language") }
    }

    var english: Bool {
        switch choice {
        case .italian: false
        case .english: true
        case .system: !(Locale.preferredLanguages.first ?? "en").hasPrefix("it")
        }
    }

    private init() {
        choice = UserDefaults.standard.string(forKey: "language").flatMap(Choice.init) ?? .system
    }
}

nonisolated enum Count {
    static func it(_ value: Int) -> String { value.formatted(.number.locale(Locale(identifier: "it_IT")).grouping(.automatic)) }
    static func en(_ value: Int) -> String { value.formatted(.number.locale(Locale(identifier: "en_US"))) }
    static func tracks(_ value: Int) -> Say {
        T(value == 1 ? "1 brano" : it(value) + " brani", value == 1 ? "1 track" : en(value) + " tracks")
    }
}

/// Un problema già spiegato all'utente.
nonisolated struct Fault: Error { let say: Say }
