using System.Globalization;
using System.Text.RegularExpressions;

namespace ShotDesk.Core;

public enum ShotKind { Action, Duty, Briefing, Review, Incoming, Unknown, Had }

/// <summary>Что известно о файле по его пути и имени (для панели «Перенос» и свойств).</summary>
public sealed record ShotMeta(
    string Path, ShotKind Kind, string? Week, int? Rank, ActionKind? Action,
    Shift? FolderShift, Place? Place, DateTime? Time, string? SubFolder);

public static class ShotMetaReader
{
    static readonly Regex RankDir = new(@"^Ранг_(\d{1,2})$");

    public static ShotMeta Read(string root, string fullPath, Settings s)
    {
        var rel = System.IO.Path.GetRelativePath(root, fullPath);
        var seg = rel.Split(new[] { System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar });
        var (time, label, place) = ParseName(System.IO.Path.GetFileName(fullPath), s);

        ActionKind? labelAction = label == null ? null
            : s.Actions.Where(a => a.Label == label).Select(a => (ActionKind?)a.Kind).FirstOrDefault();

        if (seg.Length > 0 && seg[0] == s.IncomingFolder)
            return new(fullPath, ShotKind.Incoming, null, null, null, null, place, time, null);

        string? week = seg.Length > 1 && LibraryScanner.IsWeekFolder(seg[0]) ? seg[0] : null;
        if (seg.Length > 2 && seg[1] == s.ReviewFolder)
            return new(fullPath, ShotKind.Review, week, null, null, null, place, time, null);
        if (seg.Length > 3 && seg[1] == s.DutyFolder)
            return new(fullPath, ShotKind.Duty, week, null, null, null, place, time, seg[2]);
        if (seg.Length > 3 && s.IsHadFolder(seg[1]))
            return new(fullPath, ShotKind.Had, week, null, null, null, place, time, seg[2]);
        if (seg.Length > 3 && s.IsBriefingFolder(seg[1]))
            return new(fullPath, ShotKind.Briefing, week, null, null, null, place, time, seg[2]);

        if (seg.Length > 3)
        {
            var m = RankDir.Match(seg[1]);
            if (m.Success)
            {
                int rank = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                ActionKind? act = s.Actions.Where(a => a.Folder == seg[2]).Select(a => (ActionKind?)a.Kind).FirstOrDefault();
                Shift? shift = null;
                if (act is { } known && s.SplitsByShift(known) && seg.Length > 4)
                    shift = seg[3] == s.DayName ? Shift.Day : seg[3] == s.NightName ? Shift.Night : null;
                return new(fullPath, ShotKind.Action, week, rank, act ?? labelAction, shift, place, time, null);
            }
        }
        return new(fullPath, ShotKind.Unknown, week, null, labelAction, null, place, time, null);
    }

    /// <summary>Имя вида 2026-10-12_19-20-41_ПМП_Город[_2].png.</summary>
    public static (DateTime? Time, string? Label, Place? Place) ParseName(string fileName, Settings s)
    {
        var parts = System.IO.Path.GetFileNameWithoutExtension(fileName).Split('_');
        DateTime? time = null;
        if (parts.Length >= 2 && DateTime.TryParseExact(parts[0] + "_" + parts[1], "yyyy-MM-dd_HH-mm-ss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
            time = t;
        string? label = parts.Length >= 3 ? parts[2] : null;
        Place? place = parts.Length >= 4
            ? s.PlaceNames.Where(kv => kv.Value == parts[3]).Select(kv => (Place?)kv.Key).FirstOrDefault()
            : null;
        return (time, label, place);
    }
}
