using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Kintune;

/// <summary>I colori della partitura: ognuno identifica un artista, mai un comando.</summary>
internal static class Inks
{
    public static readonly Brush Neutral = Freeze("#8A8D9A");
    /// <summary>Niente blu: è il colore dei comandi. Le tinte restano distinte anche nelle forme più comuni di daltonismo.</summary>
    public static readonly Brush[] All =
        new[] { "#ECA851", "#9675CC", "#78BFA6", "#F9C0E5", "#9C8A04", "#E9D397" }.Select(Freeze).ToArray();

    public static Brush At(int index) => index < 0 ? Neutral : All[index];

    private static Brush Freeze(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }
}

/// <summary>Associa a ogni artista il suo colore e lo fornisce agli elenchi.</summary>
public sealed class InkMap : IValueConverter
{
    private readonly Dictionary<string, int> assigned = new(StringComparer.Ordinal);

    internal int IndexOf(string artist) => assigned.GetValueOrDefault(Names.Key(artist), -1);

    /// <summary>Assegna il primo colore libero, così i colori già in uso non cambiano. Finiti i colori, l'artista resta neutro.</summary>
    internal void Assign(string artist)
    {
        string key = Names.Key(artist);
        if (assigned.Count >= Inks.All.Length || assigned.ContainsKey(key)) return;
        int index = 0;
        while (assigned.ContainsValue(index)) index++;
        assigned[key] = index;
    }

    internal KeyValuePair<string, int>[] Copy() => assigned.ToArray();

    internal void Load(IEnumerable<KeyValuePair<string, int>> colors)
    {
        assigned.Clear();
        foreach (var (artist, index) in colors) assigned[artist] = index;
    }

    internal void Keep(IEnumerable<string> artists)
    {
        var live = artists.Select(Names.Key).ToHashSet(StringComparer.Ordinal);
        foreach (string key in assigned.Keys.Where(key => !live.Contains(key)).ToArray()) assigned.Remove(key);
    }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string { Length: > 0 } artist ? Inks.At(IndexOf(artist)) : Brushes.Transparent;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <param name="Lanes">Colori degli artisti da cui arriva il brano: più di uno forma un accordo.</param>
internal sealed record ScoreNote(IReadOnlyList<int> Lanes, double Strength, string Label);

/// <summary>
/// La playlist scritta come una partitura: il tempo va da sinistra a destra, ogni riga è un artista di partenza.
/// </summary>
public sealed class ScoreStrip : FrameworkElement
{
    private static readonly DependencyProperty GrowthProperty = DependencyProperty.Register("Growth", typeof(double), typeof(ScoreStrip),
        new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty StaffProperty = DependencyProperty.Register(nameof(Staff), typeof(Brush), typeof(ScoreStrip),
        new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MarkerProperty = DependencyProperty.Register(nameof(Marker), typeof(Brush), typeof(ScoreStrip),
        new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty IsSketchProperty = DependencyProperty.Register(nameof(IsSketch), typeof(bool), typeof(ScoreStrip),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    // Disegno degli stati vuoti: riga, riga dell'eventuale accordo, durata.
    private static readonly (int Lane, int Chord, double Length)[] Sketch =
    [
        (2, -1, 2.4), (0, -1, 1), (3, -1, 1), (1, 3, 1.6), (4, -1, 3), (2, -1, 1), (0, 2, 1.4), (1, -1, 2.2), (3, -1, 1),
        (4, -1, 1), (2, 4, 1.8), (0, -1, 2.8), (3, -1, 1.2), (1, -1, 1), (2, -1, 1), (4, -1, 1.6), (0, 1, 1.2), (3, -1, 2.6)
    ];

    private IReadOnlyList<ScoreNote> notes = [];
    private int[] lanes = [];
    private int expected;
    private int hovered = -1;

    public Brush Staff { get => (Brush)GetValue(StaffProperty); set => SetValue(StaffProperty, value); }
    public Brush Marker { get => (Brush)GetValue(MarkerProperty); set => SetValue(MarkerProperty, value); }
    public bool IsSketch { get => (bool)GetValue(IsSketchProperty); set => SetValue(IsSketchProperty, value); }

    internal event Action<int>? NoteChosen;

    /// <param name="total">Brani attesi: durante la ricerca la partitura si riempie fino a quel punto.</param>
    internal void Show(IReadOnlyList<ScoreNote> score, int total)
    {
        bool grown = score.Count == notes.Count + 1;
        notes = score;
        expected = Math.Max(total, score.Count);
        lanes = score.SelectMany(note => note.Lanes).Distinct().OrderBy(lane => lane < 0 ? int.MaxValue : lane).ToArray(); // I neutri in fondo.
        Hover(-1);
        if (grown && SystemParameters.ClientAreaAnimation)
            BeginAnimation(GrowthProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
                { EasingFunction = new QuarticEase { EasingMode = EasingMode.EaseOut } });
        else
        {
            BeginAnimation(GrowthProperty, null);
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext drawing)
    {
        drawing.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (ActualWidth < 40 || ActualHeight < 20) return;
        if (IsSketch) { DrawSketch(drawing); return; }
        if (lanes.Length == 0) return;

        double gap = ActualHeight / lanes.Length;
        for (int i = 0; i < lanes.Length; i++) DrawStaff(drawing, gap * (i + .5));
        double step = Step;
        double length = Math.Max(1.5, step - Math.Min(5, step * .3));
        double growth = (double)GetValue(GrowthProperty);
        for (int i = 0; i < notes.Count; i++)
        {
            var note = notes[i];
            double x = i * step;
            double scale = i == notes.Count - 1 ? growth : 1;
            double height = Math.Min(gap * .72, 7 + 7 * Math.Clamp(note.Strength, 0, 1)) * scale;
            if (i == hovered) drawing.DrawRoundedRectangle(Marker, null, new Rect(x - 2, 0, length + 4, ActualHeight), 4, 4);
            double[] rows = note.Lanes.Select(lane => gap * (Array.IndexOf(lanes, lane) + .5)).ToArray();
            if (rows.Length > 1 && scale > 0)
                drawing.DrawRectangle(Inks.At(note.Lanes[0]), null,
                    new Rect(x + length / 2 - .75, rows.Min(), 1.5, rows.Max() - rows.Min()));
            for (int j = 0; j < rows.Length; j++) DrawNote(drawing, note.Lanes[j], x, rows[j], length * scale, height);
        }
    }

    private void DrawSketch(DrawingContext drawing)
    {
        const int rows = 5;
        double gap = ActualHeight / rows;
        for (int i = 0; i < rows; i++) DrawStaff(drawing, gap * (i + .5));
        double unit = ActualWidth / Sketch.Sum(note => note.Length + .45);
        double x = unit * .2;
        foreach (var (lane, chord, length) in Sketch)
        {
            double y = gap * (lane + .5), width = unit * length, height = Math.Min(gap * .5, 14);
            if (chord >= 0)
            {
                double other = gap * (chord + .5);
                drawing.DrawRectangle(Inks.At(lane), null, new Rect(x + width / 2 - .75, Math.Min(y, other), 1.5, Math.Abs(other - y)));
                DrawNote(drawing, chord, x, other, width, height);
            }
            DrawNote(drawing, lane, x, y, width, height);
            x += width + unit * .45;
        }
    }

    private void DrawStaff(DrawingContext drawing, double y) =>
        drawing.DrawRectangle(Staff, null, new Rect(0, Math.Round(y) - .5, ActualWidth, 1));

    private static void DrawNote(DrawingContext drawing, int lane, double x, double y, double length, double height)
    {
        if (length <= 0 || height <= 0) return;
        double radius = Math.Min(length, height) / 2;
        drawing.DrawRoundedRectangle(Inks.At(lane), null, new Rect(x, y - height / 2, length, height), radius, radius);
    }

    private double Step => Math.Min(34, ActualWidth / Math.Max(1, expected));

    private int NoteAt(Point point) => !IsSketch && (int)(point.X / Step) is var index && index >= 0 && index < notes.Count ? index : -1;

    protected override void OnMouseMove(MouseEventArgs e) => Hover(NoteAt(e.GetPosition(this)));
    protected override void OnMouseLeave(MouseEventArgs e) => Hover(-1);
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (NoteAt(e.GetPosition(this)) is >= 0 and var index) NoteChosen?.Invoke(index);
    }

    private void Hover(int index)
    {
        if (index == hovered) return;
        hovered = index;
        Cursor = index >= 0 ? Cursors.Hand : null;
        ToolTip = index >= 0 ? notes[index].Label : null;
        InvalidateVisual();
    }
}

internal static class TitleBar
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    /// <summary>Su Windows 11 la barra del titolo prende il colore dell'app; altrove resta quella di sistema.</summary>
    public static void Blend(Window window, Color ground, Color text) => window.SourceInitialized += (_, _) =>
    {
        var handle = new WindowInteropHelper(window).Handle;
        int caption = ground.R | ground.G << 8 | ground.B << 16;
        int ink = text.R | text.G << 8 | text.B << 16;
        _ = DwmSetWindowAttribute(handle, 35, ref caption, sizeof(int));
        _ = DwmSetWindowAttribute(handle, 36, ref ink, sizeof(int));
    };
}
