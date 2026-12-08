using System.Text.Json;

namespace ShotDesk.Core;

public sealed record ImportReport(int Total, int Placed, int Review, int Skipped, int Failed);

/// <summary>
/// Импорт старых скриншотов (например, Greenshot): время — изменение файла в UTC плюс 3 часа,
/// раскладка по тем же правилам, нераспознанное уходит «На проверку». Оригиналы не удаляются.
/// Уже импортированные (по хэшу) пропускаются.
/// </summary>
public sealed class ImportService
{
    readonly ShotPipeline _pipeline;
    readonly string _hashesPath;

    public ImportService(ShotPipeline pipeline, string hashesPath)
    {
        _pipeline = pipeline;
        _hashesPath = hashesPath;
    }

    public async Task<ImportReport> ImportAsync(
        string folder, Place place, bool recursive, Action<string>? progress = null, CancellationToken ct = default)
    {
        var known = LoadHashes();
        var files = Directory.EnumerateFiles(folder, "*.png",
            recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly).OrderBy(f => f).ToList();
        int placed = 0, review = 0, skipped = 0, failed = 0;
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var hash = DuplicateFinder.Hash(f);
                if (known.Contains(hash)) { skipped++; progress?.Invoke($"пропуск (уже импортирован): {Path.GetFileName(f)}"); continue; }
                var taken = MoveService.FileTimeMsk(f);
                var r = await _pipeline.ProcessAsync(File.ReadAllBytes(f), place, taken, ct);
                if (r.Plan.IsReview) review++; else placed++;
                known.Add(hash);
                SaveHashes(known);
                progress?.Invoke($"{Path.GetFileName(f)}: {r.Plan.Summary}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                AppLog.Write($"Импорт {f}: {ex}");
                progress?.Invoke($"ошибка: {Path.GetFileName(f)}: {ex.Message}");
            }
        }
        return new ImportReport(files.Count, placed, review, skipped, failed);
    }

    HashSet<string> LoadHashes() =>
        DataRecovery.LoadJson<HashSet<string>>(_hashesPath, "Список импортированных (hashes)") ?? new();

    void SaveHashes(HashSet<string> h)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_hashesPath))!);
        SafeFile.WriteAllText(_hashesPath, JsonSerializer.Serialize(h, JsonDefaults.Options));
    }
}
