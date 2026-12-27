using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kintune;

/// <summary>Copertina di un brano. Finché non arriva, o se manca, resta una nota su fondo neutro.</summary>
public sealed class CoverArt : FrameworkElement
{
    public static readonly DependencyProperty UrlProperty = DependencyProperty.Register(nameof(Url), typeof(string), typeof(CoverArt),
        new FrameworkPropertyMetadata("", (item, _) => ((CoverArt)item).Load()));
    public static readonly DependencyProperty GroundProperty = DependencyProperty.Register(nameof(Ground), typeof(Brush), typeof(CoverArt),
        new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MarkProperty = DependencyProperty.Register(nameof(Mark), typeof(Brush), typeof(CoverArt),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    private const int Kept = 800;
    private static readonly Geometry Note = Geometry.Parse("M6,14 V2.5 L14,0.8 V12.2 M6,14 A2.4,2 0 1 1 5.99,13.4 M14,12.2 A2.4,2 0 1 1 13.99,11.6");
    private static readonly Dictionary<string, Task<ImageSource?>> covers = new(StringComparer.Ordinal);
    private static readonly SemaphoreSlim downloads = new(6);
    private ImageSource? cover;

    internal static HttpClient? Http { get; set; }

    public string Url { get => (string)GetValue(UrlProperty); set => SetValue(UrlProperty, value); }
    public Brush Ground { get => (Brush)GetValue(GroundProperty); set => SetValue(GroundProperty, value); }
    public Brush Mark { get => (Brush)GetValue(MarkProperty); set => SetValue(MarkProperty, value); }

    public CoverArt() => RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);

    private async void Load()
    {
        string url = Url ?? "";
        cover = null;
        InvalidateVisual();
        if (url.Length == 0 || Http is null) return;
        if (!covers.TryGetValue(url, out var request))
        {
            if (covers.Count >= Kept) covers.Clear();
            covers[url] = request = DownloadAsync(Http, url);
        }
        var image = await request;
        if (image is null && covers.GetValueOrDefault(url) == request) covers.Remove(url); // Si riprova alla prossima occasione.
        if (Url != url) return; // Nel frattempo la riga è passata a un altro brano.
        cover = image;
        InvalidateVisual();
    }

    private static async Task<ImageSource?> DownloadAsync(HttpClient http, string url)
    {
        await downloads.WaitAsync();
        try
        {
            byte[] data = await http.GetByteArrayAsync(url);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(data);
            image.EndInit();
            image.Freeze();
            return image;
        }
        // Una copertina mancante non deve mai fermare la scelta dei brani.
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or InvalidOperationException
            or NotSupportedException or IOException or ArgumentException or System.Runtime.InteropServices.COMException) { return null; }
        finally { downloads.Release(); }
    }

    protected override void OnRender(DrawingContext drawing)
    {
        var area = new Rect(RenderSize);
        // Angoli da 4: la misura chiesta da Spotify per le copertine piccole.
        if (cover is not null)
        {
            drawing.DrawRoundedRectangle(new ImageBrush(cover) { Stretch = Stretch.Uniform }, null, area, 4, 4);
            return;
        }
        drawing.DrawRoundedRectangle(Ground, null, area, 4, 4);
        drawing.PushTransform(new TranslateTransform(Math.Round(area.Width / 2 - 9), Math.Round(area.Height / 2 - 8)));
        drawing.DrawGeometry(null, new Pen(Mark, 1.4), Note);
        drawing.Pop();
    }
}
