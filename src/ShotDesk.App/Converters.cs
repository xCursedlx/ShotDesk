using System.IO;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace ShotDesk.UI;

/// <summary>Путь к файлу -> уменьшенная картинка. Загружается в фоне (IsAsync), файл не блокируется.</summary>
public sealed class ImageFileConverter : IValueConverter
{
    // Уже декодированные картинки (с учётом размера и времени изменения файла). Список миниатюр перестраивается
    // при каждом новом кадре; без кэша все картинки декодировались бы заново, отсюда лишняя нагрузка на процессор.
    static readonly ShotDesk.Core.ByteBudgetCache<string, BitmapSource> Cache = new(160L << 20);
    // Мелкие картинки декодируются не больше чем в несколько потоков сразу: иначе открытие большой папки занимает все ядра.
    static readonly System.Threading.SemaphoreSlim Gate = new(Math.Clamp(Environment.ProcessorCount / 2, 1, 3));

    // Дисковый кэш миниатюр: уменьшенная JPEG-копия читается за пару миллисекунд, а полноразмерный PNG раскодировался бы заново (десятки миллисекунд и нагрузка на ядра).
    static readonly string ThumbDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShotDesk", "thumbs");
    const long ThumbDirBudget = 400L << 20;
    static int _thumbWrites;

    static string ThumbFile(string key)
    {
        var hash = System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(key));
        return Path.Combine(ThumbDir, System.Convert.ToHexString(hash, 0, 12) + ".jpg");
    }

    static BitmapImage? LoadThumb(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.UriSource = new Uri(file);
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch { return null; }
    }

    // Сохраняем прямо в текущем фоновом потоке (миниатюры всегда готовятся в фоне): раньше на каждую картинку заводился отдельный поток.
    static void SaveThumb(string file, BitmapSource img)
    {
        try
        {
            Directory.CreateDirectory(ThumbDir);
            var enc = new JpegBitmapEncoder { QualityLevel = 88 };
            enc.Frames.Add(BitmapFrame.Create(img));
            var tmp = file + "." + Environment.CurrentManagedThreadId + ".tmp";
            using (var fs = File.Create(tmp)) enc.Save(fs);
            File.Move(tmp, file, true);
            if (System.Threading.Interlocked.Increment(ref _thumbWrites) % 150 == 0) TrimThumbs();
        }
        catch (Exception ex) { ShotDesk.Core.AppLog.WriteOnce("thumb-write", "Кэш миниатюр: не удалось сохранить файл (" + ex.GetType().Name + ": " + ex.Message + "). Повторы в этом запуске не пишутся."); }
    }

    /// <summary>Окно спрятано в трей: картинки в памяти не нужны (на диске они остаются, при открытии читаются быстро).</summary>
    public static void ReleaseMemory()
    {
        System.Threading.Interlocked.Increment(ref _prefetchVersion);       // фоновая заготовка тоже останавливается
        Cache.Clear();
    }

    static void TrimThumbs()
    {
        try
        {
            var files = new DirectoryInfo(ThumbDir).GetFiles("*.jpg").OrderBy(f => f.LastAccessTimeUtc).ToList();
            long total = files.Sum(f => f.Length);
            foreach (var f in files)
            {
                if (total <= ThumbDirBudget) break;
                try { total -= f.Length; f.Delete(); } catch { }   // файл занят или уже удалён: берём следующий
            }
        }
        catch (Exception ex) { ShotDesk.Core.AppLog.WriteOnce("thumb-trim", "Кэш миниатюр: не удалось почистить папку (" + ex.GetType().Name + ": " + ex.Message + ")."); }
    }

    static int _prefetchVersion;
    const int MemoryWarm = 240;      // первые карточки держим в памяти, остальные только готовим на диске (быстро читаются потом)

    /// <summary>Заранее готовит миниатюры в фоне (одним потоком с низким приоритетом), чтобы при прокрутке картинки уже лежали в кэше и не тормозили её.</summary>
    public static void Prefetch(IReadOnlyList<string> paths, int width)
    {
        int version = System.Threading.Interlocked.Increment(ref _prefetchVersion);
        var t = new System.Threading.Thread(() =>
        {
            var conv = new ImageFileConverter();
            int idx = 0;
            foreach (var p in paths)
            {
                if (version != System.Threading.Volatile.Read(ref _prefetchVersion)) return;     // открыли другую папку: эта очередь больше не нужна
                try { conv.Load(p, width, idx++ < MemoryWarm); } catch { }
                System.Threading.Thread.Sleep(4);
            }
        }) { IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal };
        t.Start();
    }

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string path) return null;
        int width = parameter is string p && int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 320;
        return Load(path, width, true);
    }

    /// <summary>Готовит миниатюру. memory=false: только кладёт JPEG-копию на диск, в память не сохраняет (для заготовки дальних кадров).</summary>
    object? Load(string path, int width, bool memory)
    {
        var th = System.Threading.Thread.CurrentThread;
        var prev = th.Priority;
        bool lower = th.IsThreadPoolThread && prev > System.Threading.ThreadPriority.BelowNormal;
        if (lower) th.Priority = System.Threading.ThreadPriority.BelowNormal;      // декодирование не должно отнимать время у окна
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return null;
            var key = path + "|" + width + "|" + info.LastWriteTimeUtc.Ticks + "|" + info.Length;
            if (Cache.TryGet(key, out var hit)) return hit;
            if (!memory && File.Exists(ThumbFile(key))) return null;                 // на диске уже есть

            bool small = width <= 600;
            if (small) Gate.Wait();
            try
            {
                if (Cache.TryGet(key, out hit)) return hit;     // пока ждали очередь, её уже могли декодировать
                var thumbFile = ThumbFile(key);
                if (LoadThumb(thumbFile) is { } cached)
                {
                    if (memory) Cache.Put(key, cached, (long)cached.PixelWidth * cached.PixelHeight * 4);
                    return cached;
                }
                var img = new BitmapImage();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.DecodePixelWidth = width;
                img.UriSource = new Uri(path);
                img.EndInit();
                img.Freeze();
                if (memory) Cache.Put(key, img, (long)img.PixelWidth * img.PixelHeight * 4);
                if (small) SaveThumb(thumbFile, img);
                return img;
            }
            finally { if (small) Gate.Release(); }
        }
        catch
        {
            return null;
        }
        finally { if (lower) th.Priority = prev; }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Ширина карточки -> высота области кадра 16:9 (параметр — сколько вычесть на отступы).</summary>
public sealed class FrameHeightConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var w = value is double d ? d : 0;
        var pad = parameter is string p && double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
        return Math.Max(90, (w - pad) * 9.0 / 16.0);
    }
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Доля 0..1 -> длина столбца сетки в звёздах (параметр "rest" даёт остаток). Для полосок значения.</summary>
public sealed class FractionToStarConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var f = value is double d ? Math.Clamp(d, 0, 1) : 0;
        if (f > 0 && f < 0.02) f = 0.02;
        return new System.Windows.GridLength(parameter as string == "rest" ? 1 - f : f, System.Windows.GridUnitType.Star);
    }
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Число в поле ввода: пустое или неразборчивое значение считается нулём (без красной рамки ошибки).</summary>
public sealed class IntOrZeroConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => System.Convert.ToString(value, CultureInfo.InvariantCulture) ?? "0";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => int.TryParse((value as string)?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? Math.Max(0, n) : 0;
}
