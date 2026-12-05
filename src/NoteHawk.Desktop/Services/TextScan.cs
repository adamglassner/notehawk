using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Windows.Threading;
using NoteHawk.Models;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;

namespace NoteHawk.Services;

/// <summary>
/// Search inside pictures and PDFs. In the background, Windows' own text recognition reads the words in every picture
/// in your pages and in attached PDFs (and attached pictures). What it finds is kept in textscan.json on this PC
/// (never synced) and searched along with the page text.
/// </summary>
public static class TextScan
{
    public const int MaxPdfPages = 30;
    private static Dictionary<string, string> _index = new(StringComparer.OrdinalIgnoreCase);
    private static readonly DispatcherTimer Soon = new() { Interval = TimeSpan.FromSeconds(4) };
    private static bool _running, _started;
    private static OcrEngine? _engine;
    private static bool _engineChecked;

    private static string IndexPath => Path.Combine(AppSettings.Root, "textscan.json");

    /// <summary>Raised (on the UI thread) after new text was found.</summary>
    public static event EventHandler? Updated;

    /// <summary>False when Windows has no text recognition for your languages.</summary>
    public static bool Available => Engine != null;

    public static int Scanned => _index.Count;

    private static OcrEngine? Engine
    {
        get
        {
            if (_engineChecked) return _engine;
            _engineChecked = true;
            try
            {
                _engine = OcrEngine.TryCreateFromUserProfileLanguages();
                if (_engine == null)
                {
                    var en = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault(l => l.LanguageTag.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                             ?? OcrEngine.AvailableRecognizerLanguages.FirstOrDefault();
                    if (en != null) _engine = OcrEngine.TryCreateFromLanguage(en);
                }
            }
            catch { _engine = null; }
            return _engine;
        }
    }

    /// <summary>Loads what was found before and starts scanning new pictures and PDFs in the background.</summary>
    public static void Start()
    {
        if (_started) return;
        _started = true;
        try
        {
            if (File.Exists(IndexPath))
                _index = new(JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(IndexPath)) ?? [], StringComparer.OrdinalIgnoreCase);
        }
        catch { _index = new(StringComparer.OrdinalIgnoreCase); }
        Soon.Tick += async (_, _) => { Soon.Stop(); await ScanNewAsync(); };
        NoteStore.Changed += (_, _) => { Soon.Stop(); Soon.Start(); };
        Soon.Start();
    }

    /// <summary>The words found in this page's pictures and PDFs ("" if none).</summary>
    public static string TextFor(Note note)
    {
        if (_index.Count == 0 || string.IsNullOrEmpty(note.Xaml)) return "";
        var parts = FilesIn(note.Xaml).Select(f => _index.TryGetValue(f, out var t) ? t : "").Where(t => t.Length > 0).ToList();
        return parts.Count == 0 ? "" : string.Join("\n", parts);
    }

    /// <summary>Pictures ("images/…") and attached PDFs and pictures ("attachments/…") in a page.</summary>
    public static IEnumerable<string> FilesIn(string xaml)
    {
        foreach (var name in ImageStore.NamesIn(xaml)) yield return "images/" + name;
        foreach (var name in Attachments.NamesIn(xaml))
            if (Scannable(name)) yield return "attachments/" + name;
    }

    private static bool Scannable(string name) => Path.GetExtension(name).ToLowerInvariant() is ".pdf" or ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".tif" or ".tiff";

    /// <summary>Scans every picture and PDF that hasn't been read yet, one at a time.</summary>
    public static async Task<int> ScanNewAsync()
    {
        if (_running || Engine == null) return 0;
        _running = true;
        int found = 0;
        try
        {
            // Not pages in password-protected sections: what's found here is stored unencrypted.
            var todo = NoteStore.AllNotes.Where(x => x.Section.Lock == null).SelectMany(x => FilesIn(x.Note.Xaml)).Distinct(StringComparer.OrdinalIgnoreCase).Where(f => !_index.ContainsKey(f)).ToList();
            foreach (var file in todo)
            {
                string path = file.StartsWith("images/") ? ImageStore.PathOf(file[7..]) : Attachments.PathOf(file[12..]);
                if (!File.Exists(path)) continue; // not on this PC yet (sync)
                string text;
                try { text = await Task.Run(() => ScanFileAsync(path)); }
                catch { text = ""; }
                _index[file] = text.Trim(); // "" = scanned, no words (don't try again)
                if (text.Trim().Length > 0) found++;
            }
            if (todo.Count > 0) Save();
            if (found > 0) Updated?.Invoke(null, EventArgs.Empty);
        }
        finally { _running = false; }
        return found;
    }

    private static void Save()
    {
        try { File.WriteAllText(IndexPath, JsonSerializer.Serialize(_index)); } catch { }
    }

    /// <summary>Forget everything found (it's found again in the background).</summary>
    public static void Reset()
    {
        _index.Clear();
        try { File.Delete(IndexPath); } catch { }
    }

    public static async Task<string> ScanFileAsync(string path)
    {
        if (Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase)) return await ScanPdfAsync(path);
        var bytes = await File.ReadAllBytesAsync(path);
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(bytes.AsBuffer());
        stream.Seek(0);
        return await RecognizeAsync(stream);
    }

    private static async Task<string> ScanPdfAsync(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        PdfDocument pdf;
        try { pdf = await PdfDocument.LoadFromFileAsync(file); }
        catch { return ""; } // password protected or damaged
        var pages = new List<string>();
        for (uint i = 0; i < Math.Min(pdf.PageCount, MaxPdfPages); i++)
        {
            using var page = pdf.GetPage(i);
            using var stream = new InMemoryRandomAccessStream();
            uint width = (uint)Math.Min(2000, Math.Max(1000, page.Size.Width * 2));
            await page.RenderToStreamAsync(stream, new PdfPageRenderOptions { DestinationWidth = width, BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255) });
            stream.Seek(0);
            pages.Add(await RecognizeAsync(stream));
        }
        return string.Join("\n", pages.Where(p => p.Length > 0));
    }

    private static async Task<string> RecognizeAsync(IRandomAccessStream stream)
    {
        var engine = Engine;
        if (engine == null) return "";
        var decoder = await BitmapDecoder.CreateAsync(stream);
        uint max = OcrEngine.MaxImageDimension;
        double scale = Math.Min(1.0, (double)max / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        var transform = new BitmapTransform { ScaledWidth = (uint)(decoder.PixelWidth * scale), ScaledHeight = (uint)(decoder.PixelHeight * scale), InterpolationMode = BitmapInterpolationMode.Fant };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        var result = await engine.RecognizeAsync(bitmap);
        return string.Join("\n", result.Lines.Select(l => l.Text));
    }
}
