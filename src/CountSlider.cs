using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Kintune;

/// <summary>
/// Barra collegata al campo del numero di brani. I valori piccoli, i più usati, occupano più spazio;
/// i numeri intermedi si scrivono nel campo.
/// </summary>
public sealed class CountSlider : Slider
{
    public static readonly DependencyProperty FieldProperty = DependencyProperty.Register(nameof(Field), typeof(TextBox), typeof(CountSlider),
        new PropertyMetadata(null, (item, change) => ((CountSlider)item).Attach(change.OldValue as TextBox, change.NewValue as TextBox)));

    // Di 1 fino a 20, di 5 fino a 100, di 10 fino a 300, di 50 fino a 1000.
    internal static readonly int[] Stops = [.. Steps(1, 20, 1), .. Steps(25, 100, 5), .. Steps(110, 300, 10), .. Steps(350, 1000, 50)];

    private bool following;
    private double grip;

    public CountSlider()
    {
        Maximum = Stops.Length - 1;
        SmallChange = 1;
        LargeChange = 5;
    }

    public TextBox? Field { get => (TextBox?)GetValue(FieldProperty); set => SetValue(FieldProperty, value); }

    private static IEnumerable<int> Steps(int from, int to, int step)
    {
        for (int value = from; value <= to; value += step) yield return value;
    }

    private void Attach(TextBox? old, TextBox? field)
    {
        if (old is not null) old.TextChanged -= Follow;
        if (field is null) return;
        field.TextChanged += Follow;
        Follow(field, null);
    }

    // Un numero scritto a mano resta com'è: la barra si mette solo nel punto giusto.
    private void Follow(object sender, TextChangedEventArgs? e)
    {
        if (IsMouseCaptured || !int.TryParse(Field!.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int count) || count < 1) return;
        following = true;
        Value = Position(count);
        following = false;
    }

    internal static double Position(int count)
    {
        int next = Array.FindIndex(Stops, stop => stop >= count);
        if (next < 0) return Stops.Length - 1;
        return Stops[next] == count ? next : next - (double)(Stops[next] - count) / (Stops[next] - Stops[next - 1]);
    }

    protected override void OnValueChanged(double oldValue, double newValue)
    {
        base.OnValueChanged(oldValue, newValue);
        if (following || Field is null) return;
        string count = Stops[(int)Math.Round(newValue)].ToString(CultureInfo.InvariantCulture);
        if (Field.Text != count) Field.Text = count;
    }

    // Si può premere in qualsiasi punto e trascinare senza rilasciare.
    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Template.FindName("PART_Track", this) is not Track { Thumb: { } thumb } track) return;
        e.Handled = true;
        Focus();
        double offset = e.GetPosition(thumb).X - thumb.ActualWidth / 2;
        grip = Math.Abs(offset) <= thumb.ActualWidth / 2 ? offset : 0;
        CaptureMouse();
        MoveTo(track, e.GetPosition(track).X);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsMouseCaptured && Template.FindName("PART_Track", this) is Track track) MoveTo(track, e.GetPosition(track).X);
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        e.Handled = true;
        ReleaseMouseCapture();
    }

    internal void MoveTo(Track track, double x)
    {
        double room = track.ActualWidth - track.Thumb.ActualWidth;
        if (room > 0) Value = Math.Clamp((x - grip - track.Thumb.ActualWidth / 2) / room, 0, 1) * Maximum;
    }
}
