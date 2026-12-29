import SwiftUI

/// Lo spartito decorativo: a riposo è fermo, durante una ricerca scorre.
struct Sketch: UIViewRepresentable {
    var isRolling: Bool
    /// Chi tiene attivo Riduci movimento può chiedere di farlo scorrere comunque, dalle impostazioni.
    @AppStorage(Self.always) private var rollsAlways = false

    static let always = "rollsAlways"

    func makeUIView(context: Context) -> SketchView { SketchView() }

    func updateUIView(_ view: SketchView, context: Context) {
        view.isRolling = isRolling && (rollsAlways || !context.environment.accessibilityReduceMotion)
    }
}

/// Lo scorrimento è affidato a Core Animation: resta alla frequenza dello schermo anche mentre l'app lavora.
final class SketchView: UIView {
    // Riga, riga dell'eventuale accordo, durata. Lo stesso disegno di ScoreSketch in src/ScoreStrip.cs.
    private static let pattern: [(lane: Int, chord: Int?, length: Double)] = [
        (2, nil, 2.4), (0, nil, 1), (3, nil, 1), (1, 3, 1.6), (4, nil, 3), (2, nil, 1), (0, 2, 1.4), (1, nil, 2.2), (3, nil, 1),
        (4, nil, 1), (2, 4, 1.8), (0, nil, 2.8), (3, nil, 1.2), (1, nil, 1), (2, nil, 1), (4, nil, 1.6), (0, 1, 1.2), (3, nil, 2.6)
    ]
    private static let rows = 5
    private static let turn = 16.0

    private let staff = CALayer(), band = CALayer(), edges = CAGradientLayer()
    private var drawn = CGSize.zero

    var isRolling = false { didSet { if isRolling != oldValue { roll() } } }

    override init(frame: CGRect) {
        super.init(frame: frame)
        isAccessibilityElement = false
        layer.addSublayer(staff)
        layer.addSublayer(band)
        edges.colors = [UIColor.clear, .black, .black, .clear].map(\.cgColor)
        edges.locations = [0, 0.08, 0.92, 1]
        edges.startPoint = CGPoint(x: 0, y: 0.5)
        edges.endPoint = CGPoint(x: 1, y: 0.5)
        layer.mask = edges
        // Tornando nell'app le animazioni sono state tolte da iOS.
        NotificationCenter.default.addObserver(self, selector: #selector(roll), name: UIApplication.willEnterForegroundNotification, object: nil)
    }

    required init?(coder: NSCoder) { fatalError("Non usata da storyboard") }

    override func didMoveToWindow() {
        super.didMoveToWindow()
        roll()
    }

    override func layoutSubviews() {
        super.layoutSubviews()
        guard bounds.size != drawn, bounds.width > 40, bounds.height > 20 else { return }
        drawn = bounds.size
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        edges.frame = bounds
        staff.frame = bounds
        let gap = bounds.height / CGFloat(Self.rows)
        staff.sublayers = (0..<Self.rows).map { row in
            let line = CALayer()
            line.backgroundColor = UIColor(Palette.divider).cgColor
            line.frame = CGRect(x: 0, y: (gap * (CGFloat(row) + 0.5)).rounded(), width: bounds.width, height: 1)
            return line
        }
        // Un giro è lungo quasi due schermi, così le note restano leggibili; ripetuto due volte scorre senza stacchi.
        let width = max(bounds.width * 1.7, 560)
        let image = Self.draw(CGSize(width: width, height: bounds.height), scale: traitCollection.displayScale)
        band.frame = CGRect(x: 0, y: 0, width: width * 2, height: bounds.height)
        band.sublayers = [0, 1].map { copy in
            let half = CALayer()
            half.contents = image.cgImage
            half.contentsScale = image.scale
            half.frame = CGRect(x: width * CGFloat(copy), y: 0, width: width, height: bounds.height)
            return half
        }
        CATransaction.commit()
        roll()
    }

    @objc private func roll() {
        band.removeAnimation(forKey: "roll")
        guard isRolling, window != nil, band.bounds.width > 0 else { return }
        let slide = CABasicAnimation(keyPath: "transform.translation.x")
        slide.fromValue = 0
        slide.toValue = -band.bounds.width / 2
        slide.duration = Self.turn
        slide.repeatCount = .infinity
        slide.isRemovedOnCompletion = false
        slide.preferredFrameRateRange = CAFrameRateRange(minimum: 60, maximum: 120, preferred: 120)
        band.add(slide, forKey: "roll")
    }

    private static func draw(_ size: CGSize, scale: CGFloat) -> UIImage {
        let format = UIGraphicsImageRendererFormat()
        format.scale = scale
        return UIGraphicsImageRenderer(size: size, format: format).image { _ in
            let gap = size.height / CGFloat(rows), unit = size.width / pattern.reduce(0) { $0 + $1.length + 0.45 }
            var x = unit * 0.2
            for note in pattern {
                let y = gap * (CGFloat(note.lane) + 0.5), width = unit * note.length, height = min(gap * 0.5, 14)
                UIColor(Palette.ink(note.lane)).setFill()
                if let chord = note.chord {
                    let other = gap * (CGFloat(chord) + 0.5)
                    UIRectFill(CGRect(x: x + width / 2 - 0.75, y: min(y, other), width: 1.5, height: abs(other - y)))
                    pill(chord, x, other, width, height)
                }
                pill(note.lane, x, y, width, height)
                x += width + unit * 0.45
            }
        }
    }

    private static func pill(_ lane: Int, _ x: CGFloat, _ y: CGFloat, _ width: CGFloat, _ height: CGFloat) {
        UIColor(Palette.ink(lane)).setFill()
        UIBezierPath(roundedRect: CGRect(x: x, y: y - height / 2, width: width, height: height), cornerRadius: min(width, height) / 2).fill()
    }
}

/// La playlist scritta come una partitura: ogni riga è un artista di partenza, ogni nota un brano.
/// Le note restano abbastanza larghe da toccarle: se non ci stanno tutte si scorre, anche dalla miniatura sotto.
struct Score: View {
    @Environment(AppModel.self) private var model
    @Environment(\.accessibilityReduceMotion) private var still
    let tracks: [ShuffleTrack]
    let chosen: String?
    let onChoose: (ShuffleTrack) -> Void

    @State private var width: CGFloat = 0
    @State private var offset: CGFloat = 0
    @State private var position = ScrollPosition(edge: .leading)
    @State private var revealed = false
    @State private var grip: CGFloat?

    private static let height: CGFloat = 96
    private static let rail: CGFloat = 26

    private struct Note: Identifiable {
        let id: String
        let index: Int
        let track: ShuffleTrack
        let lanes: [Int] // -1 per gli artisti senza colore.
    }

    var body: some View {
        let notes = tracks.enumerated().map { index, track in
            Note(id: track.uri, index: index, track: track, lanes: track.marks.map { model.inks.index($0) ?? -1 }.uniqued())
        }
        // I neutri in fondo.
        let lanes = Set(notes.flatMap(\.lanes)).sorted { ($0 < 0 ? .max : $0) < ($1 < 0 ? .max : $1) }
        let step = min(max(width / CGFloat(max(1, notes.count)), 24), 40)
        let content = step * CGFloat(notes.count)

        VStack(spacing: 6) {
            ScrollView(.horizontal) {
                LazyHStack(spacing: 0) {
                    ForEach(notes) { note in
                        NoteShape(note: note, lanes: lanes, step: step, height: Self.height, isChosen: note.id == chosen)
                            .scaleEffect(revealed || still ? 1 : 0.01)
                            .opacity(revealed ? 1 : 0)
                            .animation(still ? nil : .spring(duration: 0.45, bounce: 0.2).delay(Double(min(note.index, 24)) * 0.018), value: revealed)
                            .contentShape(.rect)
                            .onTapGesture { onChoose(note.track) }
                    }
                }
            }
            .scrollIndicators(.hidden)
            .scrollPosition($position)
            .scrollBounceBehavior(.basedOnSize)
            .onScrollGeometryChange(for: CGFloat.self) { $0.contentOffset.x } action: { _, x in offset = x }
            .frame(height: Self.height)
            .background { staves(lanes.count) }
            .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { width = $0 }

            if content > width + 1 && width > 0 { map(notes, lanes, content) }
        }
        .sensoryFeedback(.selection, trigger: chosen)
        // L'elenco sotto dice le stesse cose, con titolo e artista.
        .accessibilityHidden(true)
        .onAppear { revealed = true }
    }

    private func staves(_ count: Int) -> some View {
        VStack(spacing: 0) {
            ForEach(0..<count, id: \.self) { _ in
                Rectangle().fill(Palette.divider).frame(height: 1).frame(maxHeight: .infinity)
            }
        }
    }

    /// Tutta la playlist in piccolo: la parte in evidenza è quella che si vede sopra.
    private func map(_ notes: [Note], _ lanes: [Int], _ content: CGFloat) -> some View {
        let furthest = content - width, thumb = max(44, width * width / content), travel = width - thumb
        let left = min(max(offset / furthest, 0), 1) * travel
        return Canvas { context, size in
            let step = size.width / CGFloat(notes.count), gap = (size.height - 10) / CGFloat(lanes.count)
            for note in notes {
                for lane in note.lanes {
                    let row = CGFloat(lanes.firstIndex(of: lane) ?? 0)
                    context.fill(Path(CGRect(x: CGFloat(note.index) * step, y: 5 + gap * row + gap * 0.15, width: max(1, step * 0.75), height: min(3, gap * 0.7))),
                                 with: .color(Palette.ink(lane < 0 ? nil : lane)))
                }
            }
        }
        .frame(height: Self.rail)
        .overlay(alignment: .leading) {
            RoundedRectangle(cornerRadius: 7).fill(Palette.ink.opacity(0.12))
                .strokeBorder(Palette.outline, lineWidth: 1.5)
                .frame(width: thumb).offset(x: left)
        }
        .padding(.vertical, 9) // Area da toccare più alta del disegno.
        .contentShape(.rect)
        .gesture(DragGesture(minimumDistance: 0).onChanged { drag in
            // Presa sul riquadro lo trascina; altrove il riquadro salta sotto il dito.
            let start = drag.startLocation.x
            let hold = grip ?? (start >= left && start <= left + thumb ? start - left : thumb / 2)
            grip = hold
            position.scrollTo(x: min(max((drag.location.x - hold) / travel, 0), 1) * furthest)
        }.onEnded { _ in grip = nil })
        .padding(.vertical, -9)
    }

    private struct NoteShape: View {
        let note: Note
        let lanes: [Int]
        let step: CGFloat
        let height: CGFloat
        let isChosen: Bool

        var body: some View {
            let gap = height / CGFloat(max(1, lanes.count)), length = step - min(6, step * 0.25)
            let thick = min(gap * 0.72, 8 + 7 * note.track.strength)
            let rows = note.lanes.map { gap * (CGFloat(lanes.firstIndex(of: $0) ?? 0) + 0.5) }
            ZStack(alignment: .topLeading) {
                if isChosen { RoundedRectangle(cornerRadius: 7).fill(Palette.ink.opacity(0.16)).frame(width: step, height: height) }
                if let top = rows.min(), let bottom = rows.max(), top < bottom {
                    Rectangle().fill(color(note.lanes[0])).frame(width: 1.5, height: bottom - top).offset(x: step / 2 - 0.75, y: top)
                }
                ForEach(Array(zip(note.lanes, rows)), id: \.0) { lane, y in
                    Capsule().fill(color(lane)).frame(width: length, height: thick).offset(x: (step - length) / 2, y: y - thick / 2)
                }
            }
            .frame(width: step, height: height, alignment: .topLeading)
        }

        private func color(_ lane: Int) -> Color { Palette.ink(lane < 0 ? nil : lane) }
    }
}

extension Array where Element: Hashable {
    func uniqued() -> [Element] {
        var seen: Set<Element> = []
        return filter { seen.insert($0).inserted }
    }
}
