using System.Globalization;
using System.Text.RegularExpressions;

namespace ShotDesk.Core;

/// <summary>Один кадр, лежащий в папке несколько раз: оставляем <see cref="Keep"/>, остальные — лишние.</summary>
public sealed record AuditDuplicate(string Keep, IReadOnlyList<string> Extra);

/// <summary>Кадр из брифинга или дежурства, которого нет в папке своего действия: копируется из <see cref="Source"/> в <see cref="Target"/>.</summary>
public sealed record AuditMissing(string Source, string Target, ActionKind Action);

public sealed class AuditReport
{
    public int Scanned { get; init; }
    public IReadOnlyList<AuditDuplicate> Duplicates { get; init; } = Array.Empty<AuditDuplicate>();
    public IReadOnlyList<AuditMissing> Missing { get; init; } = Array.Empty<AuditMissing>();
    /// <summary>Кадры брифингов и дежурств, у которых действие по имени не определить («Проверка»): их не трогаем.</summary>
    public int Undetermined => UndeterminedNames.Count;
    /// <summary>Имена кадров, которые лежат только в брифинге или дежурстве и без действия (например, «Проверка»).</summary>
    public IReadOnlyList<string> UndeterminedNames { get; init; } = Array.Empty<string>();
    /// <summary>Из этих кадров можно вернуть копии в папки действий (кнопка «Вернуть в папки действий»).</summary>
    public IReadOnlyList<AuditMissing> Returnable { get; init; } = Array.Empty<AuditMissing>();
    /// <summary>Кадры брифингов и дежурств, которые вы сами убрали из папки действия («На проверку», своя папка): не возвращаем.</summary>
    public int MovedAway { get; init; }
    /// <summary>Имена этих кадров (для списка в отчёте).</summary>
    public IReadOnlyList<string> MovedAwayNames { get; init; } = Array.Empty<string>();
    public int ExtraCount => Duplicates.Sum(d => d.Extra.Count);
    public bool IsClean => ExtraCount == 0 && Missing.Count == 0;

    public string Summary()
    {
        var lines = new List<string> { $"Проверено кадров: {Scanned}." };
        lines.Add(ExtraCount == 0 ? "Дублей в папках нет." : $"Дублей (один кадр в папке несколько раз): {ExtraCount}.");
        lines.Add(Missing.Count == 0 ? "Все кадры брифингов и дежурств есть в папках своих действий."
                                     : $"Нет в папках действий (есть только в брифингах и дежурствах): {Missing.Count}.");
        if (Undetermined > 0)
        {
            lines.Add($"Были на проверке и остались только в брифинге или дежурстве, в папке действия их нет: {Undetermined}. Сами не возвращаем: проверьте список и, если нужно, нажмите «Вернуть в папки действий» (копии с прежним действием).");
            lines.AddRange(UndeterminedNames.Take(10).Select(n => "   · " + n));
            if (UndeterminedNames.Count > 10) lines.Add($"   … и ещё {UndeterminedNames.Count - 10}");
        }
        if (MovedAway > 0)
        {
            lines.Add($"Вы перенесли из папки действия в «На проверку» или свою папку (не возвращаем): {MovedAway}.");
            lines.AddRange(MovedAwayNames.Take(10).Select(n => "   · " + n));
            if (MovedAwayNames.Count > 10) lines.Add($"   … и ещё {MovedAwayNames.Count - 10}");
        }
        return string.Join("\n", lines);
    }
}

/// <summary>
/// Проверка библиотеки: лишние дубли (один кадр = одна секунда в имени) и кадры из брифингов и дежурств,
/// которых нет в основной папке своего действия.
/// </summary>
public sealed class LibraryAudit
{
    static readonly Regex Suffix = new(@"_\d+$");
    readonly Settings _s;
    readonly ITrash _trash;
    readonly PlacementPlanner _planner;

    public LibraryAudit(Settings s, ITrash trash) { _s = s; _trash = trash; _planner = new PlacementPlanner(s); }

    sealed record Item(string Path, string Dir, string Key, ShotMeta Meta, string? Label, ActionKind? LabelAction);

    public AuditReport Scan()
    {
        var root = _s.RootFolder;
        if (!Directory.Exists(root)) return new AuditReport();

        var items = new List<Item>();
        foreach (var f in Directory.EnumerateFiles(root, "*.png", SearchOption.AllDirectories))
        {
            var meta = ShotMetaReader.Read(root, f, _s);
            if (meta.Kind == ShotKind.Incoming) continue;
            var key = MoveService.KeyOf(System.IO.Path.GetFileName(f));
            if (key == null) continue;
            var (_, label, _) = ShotMetaReader.ParseName(System.IO.Path.GetFileName(f), _s);
            var act = label == null ? null : _s.Actions.Where(a => a.Label == label).Select(a => (ActionKind?)a.Kind).FirstOrDefault();
            items.Add(new Item(f, System.IO.Path.GetDirectoryName(f)!, key, meta, label, act));
        }

        // дубли: одна папка, одна секунда
        var dups = new List<AuditDuplicate>();
        var extras = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in items.GroupBy(i => (i.Dir.ToLowerInvariant(), i.Key)).Where(g => g.Count() > 1))
        {
            var ordered = g.OrderByDescending(i => i.LabelAction != null)            // имя с действием лучше «Проверка»
                           .ThenBy(i => Suffix.IsMatch(System.IO.Path.GetFileNameWithoutExtension(i.Path)))   // без _2
                           .ThenBy(i => System.IO.Path.GetFileName(i.Path).Length)
                           .ThenBy(i => File.GetLastWriteTimeUtc(i.Path))
                           .ToList();
            var extra = ordered.Skip(1).Select(i => i.Path).ToList();
            foreach (var e in extra) extras.Add(e);
            dups.Add(new AuditDuplicate(ordered[0].Path, extra));
        }

        var live = items.Where(i => !extras.Contains(i.Path)).ToList();

        // что уже лежит в папках действий: неделя + действие + секунда
        var placed = new HashSet<(string, ActionKind, string)>();
        foreach (var i in live)
            if (i.Meta.Kind == ShotKind.Action && i.Meta.Action is { } a && i.Meta.Week != null)
                placed.Add((i.Meta.Week, a, i.Key));

        // кадр лежит в «На проверку» или в своей папке: его убрали из папки действия сами, возвращать не надо
        var movedAway = new HashSet<(string, string)>();
        foreach (var i in live)
            if (i.Meta.Kind is ShotKind.Review or ShotKind.Unknown && i.Meta.Week != null)
                movedAway.Add((i.Meta.Week, i.Key));

        var missing = new List<AuditMissing>();
        var undeterminedNames = new List<string>(); var returnable = new List<AuditMissing>(); var movedNames = new List<string>();
        foreach (var i in live.Where(i => i.Meta.Kind is ShotKind.Briefing or ShotKind.Duty))
        {
            if (i.LabelAction is { } viaAct && MoveService.ViaReview(System.IO.Path.GetFileNameWithoutExtension(i.Path)) && i.Meta.Week != null)
            {
                // был в «На проверку», потом ушёл сюда: действие в имени осталось, но подтверждено не было — сами не копируем
                bool inActions = placed.Any(p => p.Item1 == i.Meta.Week && p.Item3 == i.Key);
                if (!inActions && !movedAway.Contains((i.Meta.Week, i.Key)))
                {
                    undeterminedNames.Add($"{System.IO.Path.GetFileName(i.Path)}  (было «{i.Label}»)");
                    if (i.Meta.Time is { } rt && !(_s.SplitsByPlace(viaAct) && i.Meta.Place == null))
                    {
                        var dir2 = _planner.ActionDirectory(i.Meta.Week, viaAct, RankFor(i.Meta.Week), i.Meta.Place ?? Place.City, TimeRules.ShiftOf(rt, _s, RankFor(i.Meta.Week), viaAct));
                        var clean = string.Join("_", System.IO.Path.GetFileNameWithoutExtension(i.Path).Split('_').Where((p, ix) => !(ix >= 4 && p == "Проверка"))) + System.IO.Path.GetExtension(i.Path);
                        returnable.Add(new AuditMissing(i.Path, System.IO.Path.Combine(root, dir2, clean), viaAct));
                    }
                }
                continue;
            }
            // без действия в имени (скриншоты с телефоном и бодикамерой во время брифинга, отмена вызова): так и задумано, не трогаем
            if (i.LabelAction is not { } act || i.Meta.Week == null || i.Meta.Time == null) continue;
            if (placed.Contains((i.Meta.Week, act, i.Key))) continue;
            if (movedAway.Contains((i.Meta.Week, i.Key))) { movedNames.Add(System.IO.Path.GetFileName(i.Path)); continue; }
            Place place = i.Meta.Place ?? Place.City;
            if (_s.SplitsByPlace(act) && i.Meta.Place == null) continue;
            var time = i.Meta.Time.Value;
            var shift = TimeRules.ShiftOf(time, _s, RankFor(i.Meta.Week), act);
            var dir = _planner.ActionDirectory(i.Meta.Week, act, RankFor(i.Meta.Week), place, shift);
            var target = System.IO.Path.Combine(root, dir, System.IO.Path.GetFileName(i.Path));
            missing.Add(new AuditMissing(i.Path, target, act));
            placed.Add((i.Meta.Week, act, i.Key));      // из брифинга и дежурства сразу не копируем дважды
        }
        return new AuditReport { Scanned = items.Count, Duplicates = dups, Missing = missing, UndeterminedNames = undeterminedNames, Returnable = returnable, MovedAway = movedNames.Count, MovedAwayNames = movedNames };
    }

    /// <summary>Ранг для папки недели: текущий из настроек, а если в этой неделе была только другая папка ранга — она.</summary>
    int RankFor(string week)
    {
        var dir = System.IO.Path.Combine(_s.RootFolder, week);
        if (!Directory.Exists(dir)) return _s.Rank;
        var ranks = Directory.EnumerateDirectories(dir).Select(d => System.IO.Path.GetFileName(d))
            .Select(n => Regex.Match(n, @"^Ранг_(\d{1,2})$")).Where(m => m.Success)
            .Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
        return ranks.Contains(_s.Rank) || ranks.Count != 1 ? _s.Rank : ranks[0];
    }

    /// <summary>Убирает лишние дубли в корзину и копирует недостающие кадры в папки действий.</summary>
    public (int Trashed, int Copied) Fix(AuditReport r, bool restoreReviewed = false)
    {
        int trashed = 0, copied = 0;
        foreach (var d in r.Duplicates)
            foreach (var e in d.Extra)
                try { if (File.Exists(e)) { _trash.Delete(e); trashed++; } }
                catch (Exception ex) { AppLog.Write("Проверка папок: не удалось убрать дубль " + e + ": " + ex.Message); }
        foreach (var m in restoreReviewed ? r.Missing.Concat(r.Returnable) : r.Missing)
            try
            {
                if (!File.Exists(m.Source) || File.Exists(m.Target)) continue;
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(m.Target)!);
                File.Copy(m.Source, m.Target);
                copied++;
            }
            catch (Exception ex) { AppLog.Write("Проверка папок: не удалось скопировать " + m.Source + ": " + ex.Message); }
        AppLog.Write($"Проверка папок: убрано дублей {trashed}, скопировано в папки действий {copied}");
        return (trashed, copied);
    }
}
