// ShotDesk.OcrProbe: распознавание кадров через встроенный Windows OCR.
// Результат пишется в JSON того же формата, что и prototype/evaluate.py (Tesseract),
// затем prototype/compare_json.py сверяет его с эталоном.
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;

Console.OutputEncoding = System.Text.Encoding.UTF8;
if (args.Length < 2)
{
    Console.WriteLine("Использование: OcrProbe <папка_с_кадрами> <папка_для_JSON>");
    return 1;
}

var inDir = args[0];
var outDir = args[1];
Directory.CreateDirectory(outDir);

var engine = OcrEngine.TryCreateFromLanguage(new Language("ru"));
if (engine == null)
{
    Console.WriteLine("Нет русского движка распознавания Windows OCR. В PowerShell от администратора выполните:");
    Console.WriteLine("  Add-WindowsCapability -Online -Name \"Language.OCR~~~ru-RU~0.0.1.0\"");
    return 2;
}
Console.WriteLine("Движок: " + engine.RecognizerLanguage.DisplayName);

// Зоны в долях кадра (x0, y0, x1, y1) — те же, что в прототипе.
var plates  = (x0: 0.38, y0: 0.78, x1: 0.62, y1: 1.00);
var bodycam = (x0: 0.00, y0: 0.40, x1: 0.36, y1: 0.86);
var phone   = (x0: 0.78, y0: 0.30, x1: 1.00, y1: 1.00);

var rec = new Regex(@"(\d{4})\s*[-–—.]\s*(\d{2})\s*[-–—.]\s*(\d{2})\s+(\d{2})\s*:\s*(\d{2})\s*:\s*(\d{2})");
var cnt = new Regex(@"(\d{2}):(\d{2}):(\d{2})\s*[сc]\s*нач", RegexOptions.IgnoreCase);
var lone = new Regex(@"^\s*(\d{2}):(\d{2}):(\d{2})\b");
var head = new Regex(@"b[o0]dy|бод[уыь]", RegexOptions.IgnoreCase);
var hashId = new Regex(@"#\s*\d{4,}");
var unlock = new Regex(@"разблок|нажмите на экран", RegexOptions.IgnoreCase);
var clock = new Regex(@"\b([01]?\d|2[0-3])\s*[:;.,•·°0OоО]\s*[0-5]\d\b");
var lockDate = new Regex(@"(понедельник|вторник|среда|четверг|пятница|суббота|воскресенье)\W{0,3}\d{1,2}\s+(январ|феврал|март|апрел|ма[яй]|июн|июл|август|сентябр|октябр|ноябр|декабр)", RegexOptions.IgnoreCase);

var jsonOpts = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

foreach (var file in Directory.GetFiles(inDir, "*.png").OrderBy(f => f))
{
    var sw = Stopwatch.StartNew();
    var plateLines = await ReadZone(engine, file, plates, new[] { 2560.0, 5120.0 });
    var camLines   = await ReadZone(engine, file, bodycam, new[] { 2560.0, 5120.0 });
    var phoneLines = await ReadZone(engine, file, phone, new[] { 2560.0 });
    sw.Stop();

    // Плашки: убираем повторы одной и той же строки из двух масштабов.
    var plateTexts = new List<string>();
    (string Text, double Y)? prev = null;
    foreach (var l in plateLines)
    {
        if (prev is { } p && p.Text == l.Text && Math.Abs(p.Y - l.Y) < 10) continue;
        plateTexts.Add(l.Text);
        prev = l;
    }

    // Бодикамера: «Rec from ...» и счётчик «чч:мм:сс с начала записи».
    var camTexts = camLines.Select(l => l.Text).ToList();
    var recM = camTexts.Select(t => rec.Match(t)).FirstOrDefault(m => m.Success);
    bool hasHead = camTexts.Any(t => head.IsMatch(t) && hashId.IsMatch(t));
    bool hasBodycam = recM != null || hasHead;
    string? recFrom = recM == null ? null :
        $"{recM.Groups[1]}-{recM.Groups[2]}-{recM.Groups[3]} {recM.Groups[4]}:{recM.Groups[5]}:{recM.Groups[6]}";

    var votes = new Dictionary<int, int>();
    void Vote(Match m, int w)
    {
        int s = int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + int.Parse(m.Groups[3].Value);
        votes[s] = votes.GetValueOrDefault(s) + w;
    }
    foreach (var t in camTexts) { var m = cnt.Match(t); if (m.Success && !rec.IsMatch(t)) Vote(m, 2); }
    if (votes.Count == 0 && recM != null)
        foreach (var t in camTexts) { var m = lone.Match(t); if (m.Success && !rec.IsMatch(t)) Vote(m, 1); }
    int? counter = votes.Count == 0 ? null : votes.OrderByDescending(v => v.Value).First().Key;

    // Телефон: экран блокировки и время.
    var phoneText = string.Join(" ", phoneLines.Select(l => l.Text));
    bool phoneOk = (clock.IsMatch(phoneText) && (unlock.IsMatch(phoneText) || lockDate.IsMatch(phoneText))) || (unlock.IsMatch(phoneText) && lockDate.IsMatch(phoneText));

    // Запасные способы прочитать плашку, если широкая зона её не дала (карточки вызовов и чат рядом путают распознавание).
    var tight = (x0: 0.00, y0: 0.715, x1: 0.22, y1: 0.815);
    var variants = new Dictionary<string, object>();
    var summary = new List<string>();
    async Task Try(string name, (double x0, double y0, double x1, double y1) z, double[] widths, bool bin)
    {
        var lines = await ReadZone(engine, file, z, widths, bin);
        var texts = lines.Select(l => l.Text).ToList();
        var v = new Dictionary<int, int>();
        foreach (var t in texts) { var m = cnt.Match(t); if (m.Success) { int sec = int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + int.Parse(m.Groups[3].Value); v[sec] = v.GetValueOrDefault(sec) + 1; } }
        int? c = v.Count == 0 ? null : v.OrderByDescending(x => x.Value).First().Key;
        bool plate = texts.Any(t => rec.IsMatch(t) || (head.IsMatch(t) && hashId.IsMatch(t)));
        variants[name] = new { counter = c, plate, raw = texts.Where(t => t.Length > 2).Take(10).ToList() };
        summary.Add($"{name}: {(c != null ? "счётчик " + c : plate ? "плашка без счётчика" : "нет")}");
    }
    await Try("широкая", bodycam, new[] { 2560.0, 5120.0 }, false);
    await Try("узкая", tight, new[] { 2560.0, 3840.0, 5120.0 }, false);
    await Try("узкая+ч/б", tight, new[] { 2560.0, 3840.0 }, true);
    await Try("широкая+ч/б", bodycam, new[] { 2560.0 }, true);

    var result = new
    {
        plates = plateTexts,
        hasBodycam,
        hasPhoneWithTime = phoneOk,
        bodycamCounterSec = counter,
        bodycamRecFrom = recFrom,
        bodycamRaw = camTexts.Where(t => t.Length > 3).Take(12).ToList(),
        phoneRaw = phoneLines.Select(l => l.Text).ToList(),
        ms = sw.ElapsedMilliseconds,
        variants,
    };
    var name = Path.GetFileNameWithoutExtension(file);
    File.WriteAllText(Path.Combine(outDir, name + ".json"), JsonSerializer.Serialize(result, jsonOpts));
    Console.WriteLine($"{name,-42} {sw.ElapsedMilliseconds,5} мс  счётчик={counter}  камера={hasBodycam}");
    Console.WriteLine("    " + string.Join("  |  ", summary));
}
return 0;

// Вырезает зону и масштабирует кадр до targetWidth по ширине (масштаб применяется до обрезки).
static async Task<(SoftwareBitmap Bmp, double Scale)> LoadCrop(
    string path, (double x0, double y0, double x1, double y1) z, double targetWidth, bool binarize = false)
{
    var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));
    using IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.Read);
    var dec = await BitmapDecoder.CreateAsync(stream);
    double sc = targetWidth / dec.PixelWidth;
    uint sw = (uint)Math.Round(dec.PixelWidth * sc), sh = (uint)Math.Round(dec.PixelHeight * sc);
    uint x = (uint)Math.Round(z.x0 * sw), y = (uint)Math.Round(z.y0 * sh);
    uint w = Math.Min((uint)Math.Round((z.x1 - z.x0) * sw), sw - x);
    uint h = Math.Min((uint)Math.Round((z.y1 - z.y0) * sh), sh - y);
    var tr = new BitmapTransform
    {
        ScaledWidth = sw,
        ScaledHeight = sh,
        InterpolationMode = BitmapInterpolationMode.Fant,
        Bounds = new BitmapBounds { X = x, Y = y, Width = w, Height = h },
    };
    var bmp = await dec.GetSoftwareBitmapAsync(
        BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, tr,
        ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
    return (binarize ? Binarize(bmp) : bmp, sc);
}

// Светлый малонасыщенный текст плашки становится чёрным на белом: так Windows OCR читает надёжнее, чем белое на прозрачной тёмной плашке.
static SoftwareBitmap Binarize(SoftwareBitmap src)
{
    int w = src.PixelWidth, h = src.PixelHeight;
    var buf = new Windows.Storage.Streams.Buffer((uint)(w * h * 4));
    src.CopyToBuffer(buf);
    var px = buf.ToArray();
    for (int i = 0; i + 3 < px.Length; i += 4)
    {
        int b = px[i], g = px[i + 1], r = px[i + 2];
        int max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        byte v = (byte)((min > 150 && max - min < 60) ? 0 : 255);
        px[i] = v; px[i + 1] = v; px[i + 2] = v; px[i + 3] = 255;
    }
    src.Dispose();
    return SoftwareBitmap.CreateCopyFromBuffer(px.AsBuffer(), BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Premultiplied);
}

static async Task<List<(string Text, double Y)>> ReadZone(
    OcrEngine eng, string path, (double x0, double y0, double x1, double y1) z, double[] targetWidths, bool binarize = false)
{
    var all = new List<(string Text, double Y)>();
    foreach (var tw in targetWidths)
    {
        var (bmp, sc) = await LoadCrop(path, z, tw, binarize);
        using (bmp)
        {
            var res = await eng.RecognizeAsync(bmp);
            foreach (var line in res.Lines)
            {
                if (line.Words.Count == 0) continue;
                double y = line.Words.Average(w => w.BoundingRect.Y + w.BoundingRect.Height / 2) / sc;
                all.Add((line.Text, y));
            }
        }
    }
    return all.OrderBy(a => a.Y).ToList();
}
