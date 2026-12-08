using System.Runtime.InteropServices.WindowsRuntime;
using ShotDesk.Core;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace ShotDesk.Platform;

/// <summary>Распознавание кадра встроенным Windows OCR (русский язык). Зоны берутся из настроек.</summary>
public sealed class WinOcrRecognizer : IRecognizer, ICameraReader, IChatReader
{
    readonly OcrEngine _engine;
    readonly Settings _s;
    // Движок один, а снимки бывают почти подряд (и проверка камеры работает параллельно): читаем строго по очереди.
    readonly SemaphoreSlim _gate = new(1, 1);

    WinOcrRecognizer(OcrEngine engine, Settings s)
    {
        _engine = engine;
        _s = s;
    }

    /// <summary>null, если в Windows не установлен русский пакет распознавания.</summary>
    public static WinOcrRecognizer? TryCreate(Settings s)
    {
        var engine = OcrEngine.TryCreateFromLanguage(new Language("ru"));
        return engine == null ? null : new WinOcrRecognizer(engine, s);
    }

    public async Task<FrameAnalysis> AnalyzeAsync(byte[] png, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try { return await AnalyzeCoreAsync(png); }
        finally { _gate.Release(); }
    }

    /// <summary>Строки чата игры (левый верхний угол) для проверки рации: читаем в двух масштабах, мелкий шрифт.</summary>
    public async Task<IReadOnlyList<TextLine>> ReadChatAsync(byte[] png, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(png.AsBuffer());
            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            return await ReadZone(decoder, _s.ChatZone, new[] { 2560.0, 3840.0 });
        }
        finally { _gate.Release(); }
    }

    async Task<FrameAnalysis> AnalyzeCoreAsync(byte[] png)
    {
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(png.AsBuffer());
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);

        var plates = await ReadZone(decoder, _s.PlateZone, new[] { 2560.0, 5120.0 });
        var camera = await ReadZone(decoder, _s.BodycamZone, new[] { 2560.0, 5120.0 });
        // Не нашли счётчик в широкой зоне (над плашкой может висеть карточка вызова): читаем одну плашку, крупно.
        if (FrameParser.Parse(Array.Empty<TextLine>(), camera, Array.Empty<TextLine>()).BodycamCounterSec == null)
            camera.AddRange(await ReadZone(decoder, _s.BodycamTightZone, new[] { 2560.0, 3840.0, 5120.0 }));
        var phone = await ReadZone(decoder, _s.PhoneZone, new[] { 2560.0 });
        var frame = FrameParser.Parse(plates, camera, phone);
        // Яркие обои телефона сбивают распознавание мелкой даты и надписи разблокировки: пробуем крупнее.
        if (!frame.HasPhoneWithTime && frame.HasBodycam && plates.Count == 0)
        {
            phone.AddRange(await ReadZone(decoder, _s.PhoneZone, new[] { 3840.0, 5120.0 }));
            frame = FrameParser.Parse(plates, camera, phone);
            // Всё ещё нет: оставляем только белый текст экрана блокировки (обои не мешают), два порога яркости.
            foreach (var th in new[] { 205, 175 })
            {
                if (frame.HasPhoneWithTime) break;
                phone.AddRange(await ReadZone(decoder, _s.PhoneZone, new[] { 3840.0 }, th));
                frame = FrameParser.Parse(plates, camera, phone);
            }
            if (!frame.HasPhoneWithTime)
                AppLog.Write("Телефон не распознан; текст в зоне: " + string.Join(" | ", phone.Select(l => l.Text).Take(25)));
        }
        if (frame.HasBodycam && _s.VerifyRecordingDot)
            frame = frame with { BodycamRecording = await HasRecDotAsync(decoder, camera) };
        return frame;
    }

    /// <summary>
    /// Есть ли красный индикатор записи у плашки. null, если проверить не удалось (тогда кадр не отклоняется).
    /// Плашка стоит над миникартой и меняет и высоту, и ширину вместе с ней, поэтому индикатор ищется не в фиксированном месте,
    /// а в полосе по строке заголовка плашки, найденной распознаванием.
    /// </summary>
    async Task<bool?> HasRecDotAsync(BitmapDecoder decoder, IReadOnlyList<TextLine> cameraLines)
    {
        try
        {
            uint W = decoder.PixelWidth, H = decoder.PixelHeight;
            var titleY = FrameParser.BodycamTitleY(cameraLines, 0.0176 * H);
            if (titleY is not { } ty) return null;   // плашку не нашли: проверить нечем, кадр не отклоняем
            double top = Math.Max(0, ty - 0.02 * H), bottom = Math.Min(H, ty + 0.02 * H);
            double left = 0.08 * W, right = 0.40 * W;
            uint x = (uint)Math.Round(left), y = (uint)Math.Round(top);
            uint w = Math.Min((uint)Math.Round(right - left), W - x), h = Math.Min((uint)Math.Round(bottom - top), H - y);
            if (w == 0 || h == 0 || y >= H) return null;
            var transform = new BitmapTransform { Bounds = new BitmapBounds { X = x, Y = y, Width = w, Height = h } };
            using var bmp = await decoder.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            var buf = new byte[(int)(bmp.PixelWidth * bmp.PixelHeight * 4)];
            bmp.CopyToBuffer(buf.AsBuffer());
            return RecDotDetector.HasDot(buf);
        }
        catch { return null; }
    }

    /// <summary>Читает маленький кадр с областью плашки бодикамеры (для монитора камеры).</summary>
    public async Task<CameraReading> ReadAsync(byte[] zonePng, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try { return await ReadCoreAsync(zonePng); }
        finally { _gate.Release(); }
    }

    async Task<CameraReading> ReadCoreAsync(byte[] zonePng)
    {
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(zonePng.AsBuffer());
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        double w = decoder.PixelWidth;                       // кадр области уже в исходном масштабе: читаем в 1× и 2×
        var lines = await ReadZone(decoder, new Zone(0, 0, 1, 1), new[] { w, w * 2 });
        if (FrameParser.Parse(Array.Empty<TextLine>(), lines, Array.Empty<TextLine>()).BodycamCounterSec == null)
            lines.AddRange(await ReadZone(decoder, _s.BodycamTightZone.RelativeTo(_s.BodycamZone), new[] { w, w * 2, w * 3 }));
        var frame = FrameParser.Parse(Array.Empty<TextLine>(), lines, Array.Empty<TextLine>());
        return new CameraReading(frame.HasBodycam, frame.BodycamCounterSec);
    }

    // Вырезает зону после масштабирования кадра до targetWidth и читает строки.
    async Task<List<TextLine>> ReadZone(BitmapDecoder decoder, Zone z, double[] targetWidths, int whiteTextThreshold = 0)
    {
        var all = new List<TextLine>();
        foreach (var targetWidth in targetWidths)
        {
            double sc = targetWidth / decoder.PixelWidth;
            uint sw = (uint)Math.Round(decoder.PixelWidth * sc);
            uint sh = (uint)Math.Round(decoder.PixelHeight * sc);
            uint x = (uint)Math.Round(z.X0 * sw);
            uint y = (uint)Math.Round(z.Y0 * sh);
            uint w = Math.Min((uint)Math.Round((z.X1 - z.X0) * sw), sw - x);
            uint h = Math.Min((uint)Math.Round((z.Y1 - z.Y0) * sh), sh - y);
            var transform = new BitmapTransform
            {
                ScaledWidth = sw,
                ScaledHeight = sh,
                InterpolationMode = BitmapInterpolationMode.Fant,
                Bounds = new BitmapBounds { X = x, Y = y, Width = w, Height = h },
            };
            using var bmp = await decoder.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            SoftwareBitmap source = bmp;
            if (whiteTextThreshold > 0)
            {
                var buf = new byte[(int)(bmp.PixelWidth * bmp.PixelHeight * 4)];
                bmp.CopyToBuffer(buf.AsBuffer());
                PhoneTextMask.Apply(buf, whiteTextThreshold);
                source = SoftwareBitmap.CreateCopyFromBuffer(buf.AsBuffer(), BitmapPixelFormat.Bgra8, bmp.PixelWidth, bmp.PixelHeight, BitmapAlphaMode.Premultiplied);
            }
            var result = await _engine.RecognizeAsync(source);
            if (!ReferenceEquals(source, bmp)) source.Dispose();
            foreach (var line in result.Lines)
            {
                if (line.Words.Count == 0) continue;
                double lineY = line.Words.Average(word => word.BoundingRect.Y + word.BoundingRect.Height / 2) / sc;
                all.Add(new TextLine(line.Text, lineY + z.Y0 * decoder.PixelHeight));   // Y — в пикселях всего кадра
            }
        }
        return all;
    }
}
