using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;

namespace Kintune;

/// <summary>La lingua dell'interfaccia. Cambiarla aggiorna subito tutti i testi mostrati con <see cref="Show(TextBlock, Say)"/> o Tr.</summary>
public sealed class Lang : INotifyPropertyChanged
{
    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");
    private bool english;

    public static Lang Current { get; } = new();

    public bool English
    {
        get => english;
        set
        {
            if (english == value) return;
            english = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(English)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal static Say T(string italian, string english) => new(italian, english);
    internal static string N(int count) => count.ToString("N0", Italian);
    internal static string E(int count) => count.ToString("N0", CultureInfo.InvariantCulture);
    internal static Say Tracks(int count) => T(count == 1 ? "1 brano" : N(count) + " brani", count == 1 ? "1 track" : E(count) + " tracks");

    internal static InvalidDataException Fault(Say message, Exception? inner = null) => new(message, inner) { Data = { [nameof(Say)] = message } };
    internal static Say Why(Exception error) => error.Data[nameof(Say)] as Say ?? Say.Same(error.Message);
}

/// <summary>Un testo nelle due lingue.</summary>
[JsonConverter(typeof(SayJson))]
internal sealed record Say(string It, string En) : IValueConverter
{
    public static Say None { get; } = new("", "");
    public static Say Same(string text) => new(text, text);
    public static Say Join(IEnumerable<Say> parts) => new(string.Join(" ", parts.Select(part => part.It)), string.Join(" ", parts.Select(part => part.En)));
    public static Say Of(TextBlock field) => BindingOperations.GetBinding(field, TextBlock.TextProperty)?.Converter as Say ?? Same(field.Text);

    public static Say operator +(Say left, Say right) => new(left.It + right.It, left.En + right.En);
    public static Say operator +(Say left, string right) => new(left.It + right, left.En + right);
    public static implicit operator string(Say text) => text.ToString();
    public override string ToString() => Lang.Current.English ? En : It;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is true ? En : It;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();

    internal Binding Bind() => new(nameof(Lang.English)) { Source = Lang.Current, Mode = BindingMode.OneWay, Converter = this };
}

internal static class Showing
{
    public static void Show(this TextBlock field, Say text) => field.SetBinding(TextBlock.TextProperty, text.Bind());
    public static void Show(this ContentControl field, Say text) => field.SetBinding(ContentControl.ContentProperty, text.Bind());
}

/// <summary>Nelle pagine: {local:Tr 'italiano', 'inglese'}. Con Of, il testo contiene una proprietà della riga al posto di {0}.</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TrExtension : MarkupExtension, IMultiValueConverter
{
    private readonly Say text;

    public TrExtension() => text = Say.Same("{0}");
    public TrExtension(string italian, string english) => text = new(italian, english);

    public string? Of { get; set; }

    public override object ProvideValue(IServiceProvider services)
    {
        if (Of is null) return text.Bind().ProvideValue(services);
        var pair = new MultiBinding { Mode = BindingMode.OneWay, Converter = this };
        pair.Bindings.Add(new Binding(Of));
        pair.Bindings.Add(new Binding(nameof(Lang.English)) { Source = Lang.Current });
        return pair.ProvideValue(services);
    }

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        string value = values[0] is Say pair ? pair : values[0] as string ?? "";
        return ((string)text).Replace("{0}", value);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Salva la coppia; legge anche i motivi salvati quando l'app era solo in italiano.</summary>
internal sealed class SayJson : JsonConverter<Say>
{
    private static readonly Say[] Old =
    [
        new("Simile a ", "Similar to "), new("Affine a ", "Related to "), new("Altro brano di ", "More from "), new("Scelto da te", "Your pick"),
        new("Ascoltato nel periodo", "Played in this period"), new("Artista ascoltato", "Artist you play"), new("Genere affine", "Related genre"),
        new("Stesso artista", "Same artist")
    ];

    public override Say? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            string text = reader.GetString()!;
            return Old.FirstOrDefault(pair => text.StartsWith(pair.It, StringComparison.Ordinal)) is { } known
                ? new(text, known.En + text[known.It.Length..]) : Say.Same(text);
        }
        return JsonSerializer.Deserialize<string[]>(ref reader, options) is [{ } italian, { } english] ? new(italian, english) : null;
    }

    public override void Write(Utf8JsonWriter writer, Say value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, new[] { value.It, value.En }, options);
}
