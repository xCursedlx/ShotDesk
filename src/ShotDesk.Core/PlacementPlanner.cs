using System.Globalization;

namespace ShotDesk.Core;

/// <summary>Приёмка кадра (4.4) и раскладка (5). Чистая логика, без файлов и OCR.</summary>
public sealed class PlacementPlanner
{
    readonly Settings _s;
    readonly PlateClassifier _plates;

    public PlacementPlanner(Settings s)
    {
        _s = s;
        _plates = new PlateClassifier(s);
    }

    public PlacementResult Plan(PlacementRequest r)
    {
        var week = TimeRules.WeekFolder(r.TakenAtMsk, r.ForcedWeekMonday);
        var action = _plates.PickBottom(r.Frame.Plates);
        var placeName = _s.PlaceNames[r.Place];

        PlacementResult Review(string reason) => PlanReview(r.TakenAtMsk, r.Place, r.ForcedWeekMonday, reason);

        if (action is { } act)
        {
            if (!r.Frame.HasBodycam) return Review("нет плашки бодикамеры");
            if (act == ActionKind.GovWave && !r.Frame.HasPhoneWithTime) return Review("на гос. волне нужен телефон с датой и временем");

            var dirs = new List<string> { ActionDir(week, act, r) };
            if (r.ActiveHad is { } hadCopy && r.Frame.HasPhoneWithTime)
                dirs.Add(HadDir(hadCopy));
            if (r.Frame.HasPhoneWithTime && r.ActiveDuty is { } duty)
                dirs.Add(Path.Combine(duty.Week, _s.DutyFolder, duty.Name));
            foreach (var b in r.ActiveBriefings ?? Array.Empty<FolderRef>())
                dirs.Add(Path.Combine(b.Week, _s.BriefingFolderIn(b.Week), b.Name));

            var shift = TimeRules.ShiftOf(r.TakenAtMsk, _s, r.Rank, act) == Shift.Day ? _s.DayName : _s.NightName;
            var summary = _s.SplitsByShift(act)
                ? $"{_s.LabelOf(act)} · {shift} · {placeName}"
                : $"{_s.LabelOf(act)} · {placeName}";
            if (dirs.Count > 1) summary += $" (+ копий: {dirs.Count - 1})";
            return new(dirs, FileName(r.TakenAtMsk, _s.LabelOf(act), placeName), null, summary);
        }

        if (r.ActiveHad is { } had)
        {
            // Событие HAD идёт: кадр без плашки действия принадлежит ему. Бодикамера и телефон нужны везде, кроме предметов и шага «Онлайн» (планшет закрывает плашку).
            if (HadSteps.NeedsBodycam(had.Kind, had.StepLabel) && !r.Frame.HasBodycam) return Review("нет плашки бодикамеры");
            if (HadSteps.NeedsPhone(had.Kind, had.StepLabel))
            {
                if (!r.Frame.HasPhoneWithTime) return Review("телефон не открыт: на дате и времени кадр не принять");
            }
            return new(new[] { HadDir(had) },
                FileName(r.TakenAtMsk, HadNaming.StepFile(_s.HadLabelOf(had.Kind) + "-" + had.StepLabel), placeName), null,
                $"{_s.HadLabelOf(had.Kind)} · {had.StepLabel} · {had.Name}");
        }

        if (r.Frame.HasPhoneWithTime)
        {
            if (r.ActiveDuty is not { } duty)
                return BriefingShot(r) ?? Review("телефон открыт вне назначенного дежурства");
            if (!r.Frame.HasBodycam) return Review("нет плашки бодикамеры");
            return new(new[] { Path.Combine(duty.Week, _s.DutyFolder, duty.Name) },
                FileName(r.TakenAtMsk, _s.DutyLabel, placeName), null, $"{_s.DutyLabel} · {duty.Name}");
        }

        // Начало дежурства: первые кадры просто больница (холл, стойка), без плашки действия и без телефона.
        if (r.ActiveDuty is { } hospital && r.Frame.HasBodycam && r.DutyShotCount < _s.DutyHospitalShots)
            return new(new[] { Path.Combine(hospital.Week, _s.DutyFolder, hospital.Name) },
                FileName(r.TakenAtMsk, _s.DutyLabel, placeName), null, $"{_s.DutyLabel} · {hospital.Name} · больница");

        // Брифинг: кадры без плашки действия (телефон без вызовов, отмена вызова, общий вид) идут в папку брифинга, а не на проверку.
        return BriefingShot(r) ?? Review("нет плашки действия");
    }

    string HadDir(HadRef h)
    {
        var parts = new List<string> { h.Week, _s.HadFolderOf(h.Kind), h.Name };
        if (h.PersonDir != null) parts.Add(h.PersonDir);
        return Path.Combine(parts.ToArray());
    }

    /// <summary>Кадр брифинга без плашки действия: нужна плашка бодикамеры и брифинг, идущий в момент снимка.</summary>
    PlacementResult? BriefingShot(PlacementRequest r)
    {
        // PreBriefings (только HAD): подготовка за ~20 минут до начала, кадры без плашки действия.
        var list = (r.ActiveBriefings ?? Array.Empty<FolderRef>()).Concat(r.PreBriefings ?? Array.Empty<FolderRef>()).ToList();
        // До начала брифинга (подготовка) бодикамера не обязательна: планшет и таблица брони закрывают плашку, и распознать её нельзя.
        if (list.Count == 0 || (!r.Frame.HasBodycam && !r.BeforeBriefingStart)) return null;
        var dirs = list.Select(b => Path.Combine(b.Week, _s.BriefingFolderIn(b.Week), b.Name)).ToList();
        return new(dirs, FileName(r.TakenAtMsk, _s.BriefingLabel, _s.PlaceNames[r.Place]), null, $"{_s.BriefingLabel} · {list[0].Name}");
    }

    /// <summary>Отправка кадра «На проверку» с указанной причиной.</summary>
    public PlacementResult PlanReview(DateTime takenMsk, Place place, DateTime? forcedMonday, string reason) => new(
        new[] { Path.Combine(TimeRules.WeekFolder(takenMsk, forcedMonday), _s.ReviewFolder) },
        FileName(takenMsk, "Проверка", _s.PlaceNames[place]),
        reason, $"На проверку: {reason}");

    string ActionDir(string week, ActionKind act, PlacementRequest r) =>
        ActionDirectory(week, act, r.Rank, r.Place, TimeRules.ShiftOf(r.TakenAtMsk, _s, r.Rank, act));

    /// <summary>Относительная папка действия: Неделя/Ранг/Действие[/Смена]/Место. Общая для съёмки и переноса.</summary>
    public string ActionDirectory(string week, ActionKind act, int rank, Place place, Shift shift)
    {
        var parts = new List<string> { week, $"Ранг_{rank.ToString("00", CultureInfo.InvariantCulture)}", _s.FolderOf(act) };
        if (_s.SplitsByShift(act)) parts.Add(shift == Shift.Day ? _s.DayName : _s.NightName);
        if (_s.SplitsByPlace(act)) parts.Add(_s.PlaceFolderOf(act, place));
        return Path.Combine(parts.ToArray());
    }

    static string FileName(DateTime t, string label, string place) =>
        $"{t.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture)}_{label}_{place}.png";
}
