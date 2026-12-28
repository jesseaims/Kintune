using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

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
/// Le note restano abbastanza larghe da cliccarle: se non ci stanno tutte la partitura si scorre, con la rotella o dalla miniatura in basso.
/// </summary>
public sealed class ScoreStrip : FrameworkElement
{
    private const double Narrowest = 18, Widest = 34;       // Spazio di una nota.
    private const double Rail = 22, RailMap = 12;           // Fascia della miniatura e altezza del suo disegno.
    private const double Fade = 28;

    private static readonly DependencyProperty GrowthProperty = DependencyProperty.Register("Growth", typeof(double), typeof(ScoreStrip),
        new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty RevealProperty = DependencyProperty.Register("Reveal", typeof(double), typeof(ScoreStrip),
        new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty OffsetProperty = DependencyProperty.Register("Offset", typeof(double), typeof(ScoreStrip),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender, (strip, _) => ((ScoreStrip)strip).FollowMouse()));
    public static readonly DependencyProperty StaffProperty = DependencyProperty.Register(nameof(Staff), typeof(Brush), typeof(ScoreStrip),
        new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MarkerProperty = DependencyProperty.Register(nameof(Marker), typeof(Brush), typeof(ScoreStrip),
        new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty HandleProperty = DependencyProperty.Register(nameof(Handle), typeof(Brush), typeof(ScoreStrip),
        new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty IsSketchProperty = DependencyProperty.Register(nameof(IsSketch), typeof(bool), typeof(ScoreStrip),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    private IReadOnlyList<ScoreNote> notes = [];
    private int[] lanes = [];
    private int expected;
    private int hovered = -1;
    private bool working;
    private long started;
    private ScoreReel? reel;
    private bool rolling;               // La partitura che scorre è già sullo schermo.
    private double staves;
    private double target;              // Dove sta andando lo scorrimento con la rotella.
    private double? grip;               // Punto in cui si è presa la miniatura.
    private DrawingGroup? map;
    private double mapWidth;

    public ScoreStrip() => IsVisibleChanged += (_, _) => Roll();

    public Brush Staff { get => (Brush)GetValue(StaffProperty); set => SetValue(StaffProperty, value); }
    public Brush Marker { get => (Brush)GetValue(MarkerProperty); set => SetValue(MarkerProperty, value); }
    public Brush Handle { get => (Brush)GetValue(HandleProperty); set => SetValue(HandleProperty, value); }
    public bool IsSketch { get => (bool)GetValue(IsSketchProperty); set => SetValue(IsSketchProperty, value); }

    /// <summary>Altezza dei righi. La miniatura, quando serve, si aggiunge sotto.</summary>
    public double Staves
    {
        get => staves;
        set { staves = value; Fit(); }
    }

    internal event Action<int>? NoteChosen;

    /// <summary>
    /// Durante una generazione la partitura scorre senza fine; al termine compaiono le note vere, da sinistra a destra.
    /// Con le animazioni di Windows spente resta ferma.
    /// </summary>
    internal bool Working
    {
        get => working;
        set
        {
            if (working == value) return;
            working = value;
            Hover(-1);
            grip = null;
            if (working)
            {
                started = Environment.TickCount64;
                Go(0, animate: false);
                Roll();
            }
            else if (IsSketch && reel is { } last)
                // Il disegno degli stati vuoti torna al suo posto, poi si ferma.
                last.Rest(() => { if (reel == last && !working) StopReel(); });
            else
            {
                StopReel();
                if (!IsSketch && SystemParameters.ClientAreaAnimation) BeginAnimation(RevealProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(900)));
            }
            Fit();
            InvalidateVisual();
        }
    }

    // Scorre solo ciò che si vede. Chi compare dopo riparte dal punto in cui sono gli altri.
    private void Roll()
    {
        if (!working || !IsVisible || !SystemParameters.ClientAreaAnimation || ActualWidth < 40 || ActualHeight < 20) { StopReel(); return; }
        if (reel is null)
        {
            var next = reel = new ScoreReel(() => { rolling = reel is not null; InvalidateVisual(); });
            AddVisualChild(next.Host);
        }
        reel.Roll(new Size(ActualWidth, StaffHeight), TimeSpan.FromMilliseconds(Environment.TickCount64 - started));
    }

    private void StopReel()
    {
        if (reel is not { } last) return;
        reel = null;
        rolling = false;
        RemoveVisualChild(last.Host);
        last.Dispose();
        InvalidateVisual();
    }

    protected override int VisualChildrenCount => reel is null ? 0 : 1;
    protected override Visual GetVisualChild(int index) => reel?.Host ?? throw new ArgumentOutOfRangeException(nameof(index));

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        Fit();
        Go(Offset, animate: false);
        if (working) Roll();
        else StopReel();
    }

    /// <param name="total">Brani attesi: durante la ricerca la partitura si riempie fino a quel punto.</param>
    internal void Show(IReadOnlyList<ScoreNote> score, int total)
    {
        bool grown = score.Count == notes.Count + 1;
        notes = score;
        expected = Math.Max(total, score.Count);
        lanes = score.SelectMany(note => note.Lanes).Distinct().OrderBy(lane => lane < 0 ? int.MaxValue : lane).ToArray(); // I neutri in fondo.
        map = null;
        Hover(-1);
        Fit();
        Go(Offset, animate: false);
        if (grown && SystemParameters.ClientAreaAnimation)
            BeginAnimation(GrowthProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
                { EasingFunction = new QuarticEase { EasingMode = EasingMode.EaseOut } });
        else
        {
            BeginAnimation(GrowthProperty, null);
            InvalidateVisual();
        }
    }

    private double Step => Math.Clamp(ActualWidth / Math.Max(1, expected), Narrowest, Widest);
    private double Content => Step * (working ? expected : notes.Count);
    private bool Scrolls => !IsSketch && staves > 0 && Content > ActualWidth + 1;
    private double StaffHeight => Scrolls ? Math.Max(0, ActualHeight - Rail) : ActualHeight;
    private double Furthest => Scrolls ? Content - ActualWidth : 0;
    private double Offset => Math.Clamp((double)GetValue(OffsetProperty), 0, Furthest);
    private double Thumb => Math.Max(28, ActualWidth * ActualWidth / Content);

    private void Fit()
    {
        if (staves <= 0) return;
        double height = staves + (Scrolls ? Rail : 0);
        if (Height != height) Height = height;
    }

    private void Go(double offset, bool animate)
    {
        target = Math.Clamp(offset, 0, Furthest);
        if (animate && SystemParameters.ClientAreaAnimation)
            BeginAnimation(OffsetProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(220))
                { EasingFunction = new QuarticEase { EasingMode = EasingMode.EaseOut } });
        else
        {
            BeginAnimation(OffsetProperty, null);
            SetValue(OffsetProperty, target);
        }
    }

    protected override void OnRender(DrawingContext drawing)
    {
        drawing.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        double height = StaffHeight;
        if (ActualWidth < 40 || height < 20) return;
        if (IsSketch || working)
        {
            for (int i = 0; i < ScoreSketch.Rows; i++) DrawStaff(drawing, height / ScoreSketch.Rows * (i + .5));
            if (!rolling) ScoreSketch.Draw(drawing, new Size(ActualWidth, height), 0);
            return;
        }
        if (lanes.Length == 0) return;

        double gap = height / lanes.Length, offset = Offset, furthest = Furthest;
        for (int i = 0; i < lanes.Length; i++) DrawStaff(drawing, gap * (i + .5));
        if (furthest > 0)
        {
            drawing.PushClip(new RectangleGeometry(new Rect(0, 0, ActualWidth, height)));
            drawing.PushOpacityMask(Edges(ActualWidth, offset, furthest - offset));
        }
        DrawNotes(drawing, gap, height, offset);
        if (furthest <= 0) return;
        drawing.Pop();
        drawing.Pop();
        DrawRail(drawing, offset / furthest);
    }

    private void DrawNotes(DrawingContext drawing, double gap, double height, double offset)
    {
        double step = Step;
        double length = step - Math.Min(5, step * .3);
        double growth = (double)GetValue(GrowthProperty);
        double reveal = (double)GetValue(RevealProperty);
        int first = Math.Max(0, (int)(offset / step)), last = Math.Min(notes.Count - 1, (int)((offset + ActualWidth) / step));
        int shown = last - first + 1;
        double wave = Math.Max(4, shown * .4); // Note che crescono insieme.
        for (int i = first; i <= last; i++)
        {
            var note = notes[i];
            double x = i * step - offset;
            double scale = i == notes.Count - 1 ? growth : 1;
            if (reveal < 1)
            {
                double part = Math.Clamp((reveal * (shown + wave) - (i - first)) / wave, 0, 1);
                scale *= 1 - (1 - part) * (1 - part) * (1 - part);
            }
            double thick = Math.Min(gap * .72, 7 + 7 * Math.Clamp(note.Strength, 0, 1)) * scale;
            if (i == hovered) drawing.DrawRoundedRectangle(Marker, null, new Rect(x - 2, 0, length + 4, height), 4, 4);
            double[] rows = note.Lanes.Select(lane => gap * (Array.IndexOf(lanes, lane) + .5)).ToArray();
            if (rows.Length > 1 && scale > 0)
                drawing.DrawRectangle(Inks.At(note.Lanes[0]), null,
                    new Rect(x + length / 2 - .75, rows.Min(), 1.5, rows.Max() - rows.Min()));
            for (int j = 0; j < rows.Length; j++) ScoreSketch.Note(drawing, note.Lanes[j], x, rows[j], length * scale, thick);
        }
    }

    /// <summary>Tutta la playlist in piccolo: la parte in evidenza è quella che si vede sopra.</summary>
    private void DrawRail(DrawingContext drawing, double position)
    {
        double top = ActualHeight - RailMap, thumb = Thumb;
        var window = new Rect(position * (ActualWidth - thumb), top - 2, thumb, RailMap + 2);
        drawing.PushOpacity((double)GetValue(RevealProperty));
        drawing.DrawRoundedRectangle(Marker, null, window, 5, 5);
        if (map is null || mapWidth != ActualWidth) (map, mapWidth) = (Map(), ActualWidth);
        drawing.PushTransform(new TranslateTransform(0, top));
        drawing.DrawDrawing(map);
        drawing.Pop();
        var pen = new Pen(Handle, 1.5);
        drawing.DrawRoundedRectangle(null, pen, Rect.Inflate(window, -.75, -.75), 5, 5);
        drawing.Pop();
    }

    private DrawingGroup Map()
    {
        var group = new DrawingGroup();
        using (var drawing = group.Open())
        {
            double step = ActualWidth / notes.Count, gap = (RailMap - 2) / lanes.Length;
            for (int i = 0; i < notes.Count; i++)
                foreach (int lane in notes[i].Lanes)
                    drawing.DrawRectangle(Inks.At(lane), null, new Rect(i * step, gap * Array.IndexOf(lanes, lane) + gap * .15, Math.Max(1, step * .75), Math.Min(3, gap * .7)));
        }
        group.Freeze();
        return group;
    }

    // Le note sfumano solo dal lato in cui ce ne sono altre.
    private static LinearGradientBrush Edges(double width, double before, double after)
    {
        static Color Shade(double hidden) => Color.FromArgb((byte)(255 * (1 - Math.Clamp(hidden / Fade, 0, 1))), 0, 0, 0);
        var brush = new LinearGradientBrush(new GradientStopCollection
        {
            new(Shade(before), 0), new(Colors.Black, Fade / width), new(Colors.Black, 1 - Fade / width), new(Shade(after), 1)
        }, new Point(0, 0), new Point(width, 0)) { MappingMode = BrushMappingMode.Absolute };
        brush.Freeze();
        return brush;
    }

    private void DrawStaff(DrawingContext drawing, double y) =>
        drawing.DrawRectangle(Staff, null, new Rect(0, Math.Round(y) - .5, ActualWidth, 1));

    private bool OnRail(Point point) => !working && Furthest > 0 && point.Y >= StaffHeight;

    private int NoteAt(Point point) => !IsSketch && !working && !OnRail(point) && point.X >= 0 && point.X < ActualWidth &&
        (int)((point.X + Offset) / Step) is var index && index < notes.Count ? index : -1;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var point = e.GetPosition(this);
        if (grip is { } held) Slide(point.X - held);
        else Hover(NoteAt(point));
        if (hovered < 0) Cursor = grip is not null || OnRail(point) ? Cursors.Hand : null;
    }

    protected override void OnMouseLeave(MouseEventArgs e) => Hover(-1);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var point = e.GetPosition(this);
        if (!OnRail(point)) return;
        double thumb = Thumb, left = Offset / Furthest * (ActualWidth - thumb);
        // Fuori dalla parte in evidenza si salta lì, poi si può trascinare.
        grip = point.X >= left && point.X <= left + thumb ? point.X - left : thumb / 2;
        CaptureMouse();
        Slide(point.X - grip.Value);
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (grip is not null) ReleaseMouseCapture();
        else if (NoteAt(e.GetPosition(this)) is >= 0 and var index) NoteChosen?.Invoke(index);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) => grip = null;

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (working || Furthest <= 0) return;
        Go(target - e.Delta / 120d * Step * 6, animate: true);
        e.Handled = true;
    }

    private void Slide(double left) => Go(left / Math.Max(1, ActualWidth - Thumb) * Furthest, animate: false);

    // Scorrendo, sotto il puntatore passa un'altra nota.
    private void FollowMouse()
    {
        if (IsMouseOver && grip is null) Hover(NoteAt(Mouse.GetPosition(this)));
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

/// <summary>Il disegno degli stati vuoti, lo stesso che scorre durante una generazione.</summary>
internal static class ScoreSketch
{
    public const int Rows = 5;

    // Riga, riga dell'eventuale accordo, durata.
    private static readonly (int Lane, int Chord, double Length)[] Pattern =
    [
        (2, -1, 2.4), (0, -1, 1), (3, -1, 1), (1, 3, 1.6), (4, -1, 3), (2, -1, 1), (0, 2, 1.4), (1, -1, 2.2), (3, -1, 1),
        (4, -1, 1), (2, 4, 1.8), (0, -1, 2.8), (3, -1, 1.2), (1, -1, 1), (2, -1, 1), (4, -1, 1.6), (0, 1, 1.2), (3, -1, 2.6)
    ];

    public static void Draw(DrawingContext drawing, Size size, double from)
    {
        double gap = size.Height / Rows;
        double unit = size.Width / Pattern.Sum(note => note.Length + .45);
        double x = from + unit * .2;
        foreach (var (lane, chord, length) in Pattern)
        {
            double y = gap * (lane + .5), width = unit * length, height = Math.Min(gap * .5, 14);
            if (chord >= 0)
            {
                double other = gap * (chord + .5);
                drawing.DrawRectangle(Inks.At(lane), null, new Rect(x + width / 2 - .75, Math.Min(y, other), 1.5, Math.Abs(other - y)));
                Note(drawing, chord, x, other, width, height);
            }
            Note(drawing, lane, x, y, width, height);
            x += width + unit * .45;
        }
    }

    public static void Note(DrawingContext drawing, int lane, double x, double y, double length, double height)
    {
        if (length <= 0 || height <= 0) return;
        double radius = Math.Min(length, height) / 2;
        drawing.DrawRoundedRectangle(Inks.At(lane), null, new Rect(x, y - height / 2, length, height), radius, radius);
    }
}

/// <summary>
/// La partitura che scorre, disegnata da un thread suo: resta fluida, alla frequenza dello schermo,
/// anche mentre la finestra è occupata ad aggiungere brani e copertine.
/// </summary>
internal sealed class ScoreReel(Action shown) : IDisposable
{
    private static readonly TimeSpan Turn = TimeSpan.FromSeconds(14);
    private static readonly Lazy<Dispatcher> Stage = new(Open);

    private readonly Dispatcher owner = Dispatcher.CurrentDispatcher;
    // Da qui in poi, solo sul thread di disegno.
    private readonly TranslateTransform slide = Stage.Value.Invoke(() => new TranslateTransform());
    private VisualTarget? target;
    private ContainerVisual? frame;
    private DrawingVisual? band;
    private Size size;

    public HostVisual Host { get; } = new();

    private static Dispatcher Open()
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        }) { IsBackground = true, Name = "Partitura" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.Result;
    }

    /// <param name="elapsed">Da quanto dura la generazione: decide il punto da cui si riparte.</param>
    public void Roll(Size area, TimeSpan elapsed) => Stage.Value.BeginInvoke(() =>
    {
        bool first = target is null;
        if (first)
        {
            target = new VisualTarget(Host);
            band = new DrawingVisual { Transform = slide };
            frame = new ContainerVisual { Children = { band } };
            target.RootVisual = frame;
        }
        size = area;
        frame!.Clip = new RectangleGeometry(new Rect(area));
        // Le note entrano ed escono sfumando ai bordi.
        frame.OpacityMask = new LinearGradientBrush(new GradientStopCollection
        {
            new(Colors.Transparent, 0), new(Colors.Black, .06), new(Colors.Black, .94), new(Colors.Transparent, 1)
        }, new Point(0, 0), new Point(area.Width, 0)) { MappingMode = BrushMappingMode.Absolute };
        using (var drawing = band!.RenderOpen())
        {
            ScoreSketch.Draw(drawing, area, 0);
            ScoreSketch.Draw(drawing, area, area.Width);
        }
        slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, -area.Width, Turn)
            { BeginTime = -TimeSpan.FromTicks(elapsed.Ticks % Turn.Ticks), RepeatBehavior = RepeatBehavior.Forever });
        if (first) Stage.Value.BeginInvoke(() => owner.BeginInvoke(shown), DispatcherPriority.ContextIdle);
    });

    /// <summary>Torna alla posizione di partenza per la via più breve.</summary>
    public void Rest(Action done) => Stage.Value.BeginInvoke(() =>
    {
        if (target is null) { owner.BeginInvoke(done); return; }
        frame!.OpacityMask = null;
        var home = new DoubleAnimation(slide.X, slide.X > -size.Width / 2 ? 0 : -size.Width, TimeSpan.FromMilliseconds(700))
            { EasingFunction = new QuarticEase { EasingMode = EasingMode.EaseOut } };
        home.Completed += (_, _) => owner.BeginInvoke(done);
        slide.BeginAnimation(TranslateTransform.XProperty, home);
    });

    public void Dispose() => Stage.Value.BeginInvoke(() =>
    {
        slide.BeginAnimation(TranslateTransform.XProperty, null);
        target?.Dispose();
    });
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
