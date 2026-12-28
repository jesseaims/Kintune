import SwiftUI

/// I colori di Kintune per Windows (src/Theme.xaml e SideTheme.xaml), presi dal logo.
enum Palette {
    static let canvas = Color(hex: 0x22262F)
    static let foot = Color(hex: 0x1C2028)
    static let raised = Color(hex: 0x343A48)
    static let divider = Color(hex: 0x3A404E)
    static let ink = Color(hex: 0xEADFD3)
    static let muted = Color(hex: 0xB9B7C0)
    static let error = Color(hex: 0xF0A08E)
    static let outline = Color(hex: 0x7B8296)
    static let selected = Color(hex: 0xA9BEE6)
    static let action = Color(hex: 0xE3C9B3)
    static let onAction = Color(hex: 0x22262F)
    /// Il blu della barra laterale: qui è il fondo di Componi.
    static let side = Color(hex: 0x2A3956)
    static let sideRaised = Color(hex: 0x334466)
    static let sideMuted = Color(hex: 0xBECAE1)

    /// Ognuno identifica un artista, mai un comando. Restano distinti anche nelle forme più comuni di daltonismo.
    static let inks = [0xECA851, 0x9675CC, 0x78BFA6, 0xF9C0E5, 0x9C8A04, 0xE9D397].map { Color(hex: $0) }
    static let neutral = Color(hex: 0x8A8D9A)
    static func ink(_ index: Int?) -> Color { index.map { inks[$0] } ?? neutral }
}

extension Color {
    init(hex: Int) {
        self.init(.sRGB, red: Double(hex >> 16 & 255) / 255, green: Double(hex >> 8 & 255) / 255, blue: Double(hex & 255) / 255)
    }
}

/// L'azione principale: una sola per schermata.
struct MainButton: ButtonStyle {
    @Environment(\.isEnabled) private var isEnabled
    var wide = true

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.headline)
            .foregroundStyle(Palette.onAction)
            .lineLimit(1)
            .minimumScaleFactor(0.7)
            .fixedSize(horizontal: !wide, vertical: false)
            .padding(.horizontal, 22)
            .frame(maxWidth: wide ? .infinity : nil, minHeight: wide ? 52 : 44)
            .background(Palette.action, in: .capsule)
            .opacity(isEnabled ? 1 : 0.45)
            .scaleEffect(configuration.isPressed ? 0.96 : 1)
            .animation(.snappy(duration: 0.2), value: configuration.isPressed)
            .contentShape(.capsule)
    }
}

/// Azioni secondarie.
struct SoftButton: ButtonStyle {
    @Environment(\.isEnabled) private var isEnabled

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.headline)
            .foregroundStyle(Palette.ink)
            .padding(.horizontal, 20)
            .frame(maxWidth: .infinity, minHeight: 50)
            .background(Palette.ink.opacity(0.12), in: .capsule)
            .opacity(isEnabled ? 1 : 0.45)
            .scaleEffect(configuration.isPressed ? 0.96 : 1)
            .animation(.snappy(duration: 0.2), value: configuration.isPressed)
            .contentShape(.capsule)
    }
}

/// Le tacche di colore accanto a un brano: una per artista da cui nasce.
struct Marks: View {
    @Environment(AppModel.self) private var model
    let track: ShuffleTrack

    var body: some View {
        VStack(spacing: 4) {
            ForEach(Array(track.marks.prefix(3).enumerated()), id: \.offset) { _, artist in
                Capsule().fill(Palette.ink(model.inks.index(artist))).frame(width: 12, height: 7)
            }
        }
        .accessibilityHidden(true)
    }
}

struct TrackText: View {
    let track: ShuffleTrack
    var detail: Say?

    var body: some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(track.title).font(.body.weight(.medium)).foregroundStyle(Palette.ink).lineLimit(1)
            Text(track.artist).font(.subheadline).foregroundStyle(Palette.muted).lineLimit(1)
            if let detail, !detail.isEmpty {
                Text(detail.text).font(.caption).foregroundStyle(Palette.muted).lineLimit(1)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }
}

/// Le copertine, tenute in memoria finché l'app è aperta.
struct Cover: View {
    @Environment(AppModel.self) private var model
    let address: String
    var size: CGFloat = 48
    @State private var image: UIImage?

    private static let shelf: NSCache<NSString, UIImage> = {
        let cache = NSCache<NSString, UIImage>()
        cache.countLimit = 400
        return cache
    }()

    var body: some View {
        ZStack {
            Palette.raised
            if let image {
                Image(uiImage: image).resizable().scaledToFill()
            } else {
                Image(systemName: "music.note").font(.system(size: size * 0.36)).foregroundStyle(Palette.muted)
            }
        }
        .frame(width: size, height: size)
        .clipShape(.rect(cornerRadius: size * 0.17))
        .overlay { RoundedRectangle(cornerRadius: size * 0.17).strokeBorder(.white.opacity(0.1), lineWidth: 1) }
        .accessibilityHidden(true)
        .task(id: address) {
            if let ready = Self.shelf.object(forKey: address as NSString) {
                image = ready
                return
            }
            image = nil
            guard !address.isEmpty, let data = try? await model.web.get(address).data,
                  let ready = await UIImage(data: data)?.byPreparingForDisplay() else { return }
            Self.shelf.setObject(ready, forKey: address as NSString)
            if !Task.isCancelled { image = ready }
        }
    }
}

/// L'avviso in basso e, sotto, i comandi della schermata.
struct Dock<Content: View>: View {
    @Environment(AppModel.self) private var model
    var ground = Palette.canvas
    @ViewBuilder var content: Content

    var body: some View {
        VStack(spacing: 10) {
            if let notice = model.notice {
                HStack(spacing: 12) {
                    Text(notice.say.text)
                        .font(.subheadline)
                        .foregroundStyle(notice.isError ? Palette.error : Palette.ink)
                        .frame(maxWidth: .infinity, alignment: .leading)
                    if let action = notice.action {
                        Button(action.label.text) {
                            model.dismissNotice()
                            action.run()
                        }
                        .font(.subheadline.weight(.semibold))
                        .foregroundStyle(Palette.selected)
                        .frame(minHeight: 44)
                        .accessibilityIdentifier("undo")
                    }
                }
                .padding(.horizontal, 16)
                .padding(.vertical, notice.action == nil ? 13 : 3)
                .background(Palette.raised, in: .rect(cornerRadius: 18))
                .overlay { RoundedRectangle(cornerRadius: 18).strokeBorder(.white.opacity(0.08)) }
                .onTapGesture { model.dismissNotice() }
                .transition(.move(edge: .bottom).combined(with: .opacity))
            }
            content
        }
        .padding(.horizontal, 16)
        .padding(.top, 22)
        .padding(.bottom, 10)
        .frame(maxWidth: .infinity)
        // L'elenco sfuma prima dei comandi.
        .background {
            LinearGradient(stops: [.init(color: ground.opacity(0), location: 0), .init(color: ground.opacity(0.94), location: 0.45)], startPoint: .top, endPoint: .bottom)
                .ignoresSafeArea()
                .allowsHitTesting(false)
        }
        .animation(.snappy(duration: 0.28), value: model.notice?.id)
    }
}
