using System.Text.Json.Serialization;
using System.Text.Json;

namespace ShotDesk.Core;

public sealed class PauseSpan
{
    public DateTime From { get; set; }
    /// <summary>Null — пауза ещё идёт.</summary>
    public DateTime? To { get; set; }
}

/// <summary>Роль в брифинге. Organizer — проводит (только HAD); Participant — соучастие в проведении (старший состав);
/// Attendee — участие (у HAD участия нет, такая запись считается соучастием). None — роль не выбиралась (у среднего состава других отделов это участие).
/// Имя Participant оставлено ради уже сохранённых расписаний.</summary>
public enum BriefingRole { None, Organizer, Participant, Attendee }

public sealed class Briefing
{
    public BriefingRole Role { get; set; } = BriefingRole.None;
    /// <summary>Отчёт по брифингу залит в Discord (заливается после конца брифинга).</summary>
    public bool ReportPosted { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Папка недели, в которой лежит папка брифинга (по времени начала).</summary>
    public string Week { get; set; } = "";
    public DateTime StartMsk { get; set; }
    public DateTime EndMsk { get; set; }
}

public sealed class Duty
{
    public string Name { get; set; } = "";
    public string Week { get; set; } = "";
    public DateTime StartMsk { get; set; }
    public DateTime EndMsk { get; set; }
    public int IntervalMin { get; set; } = 10;
    public int ToleranceMin { get; set; } = 4;
    /// <summary>Первый слот стоит в момент начала дежурства (у HAD: скриншот о начале, дальше по интервалу).</summary>
    public bool FirstAtStart { get; set; }
    public bool Sound { get; set; } = true;
    /// <summary>Где проходит дежурство (влияет на баллы).</summary>
    public Place Place { get; set; } = Place.City;
    public List<PauseSpan> Pauses { get; set; } = new();
    /// <summary>Дежурство завершено вручную раньше срока.</summary>
    public DateTime? EndedAtMsk { get; set; }

    /// <summary>Фактический конец: плановый, сдвинутый паузами, либо момент ручного завершения. now нужен, чтобы идущая пауза не считалась нулевой.</summary>
    public DateTime EffectiveEndAt(DateTime? now)
    {
        var e = DutyScheduler.Layout(this, now).End;
        return EndedAtMsk is { } x && x < e ? x : e;
    }
    [JsonIgnore] public DateTime EffectiveEnd => EffectiveEndAt(null);
    public bool IsActiveAt(DateTime t) => t >= StartMsk && t <= EffectiveEndAt(t);
    public bool IsPausedAt(DateTime t) => Pauses.Any(p => t >= p.From && (p.To == null || t < p.To));

    /// <summary>
    /// Последний слот стоит в самом конце дежурства, а его окно допуска продолжается ещё ToleranceMin минут. Пока оно не закрылось,
    /// дежурство, закончившееся по плану, остаётся принимающим скриншоты и напоминает про последний слот.
    /// Вручную завершённое дежурство хвоста не имеет.
    /// </summary>
    public bool IsClosingAt(DateTime t)
    {
        if (EndedAtMsk != null || t < StartMsk) return false;
        var end = EffectiveEndAt(t);
        return t > end && t <= end + TimeSpan.FromMinutes(Math.Max(0, ToleranceMin));
    }
}

public enum EndResult { Ended, Cancelled }

public sealed class ScheduleData
{
    public List<Briefing> Briefings { get; set; } = new();
    public List<Duty> Duties { get; set; } = new();
    public List<HadEvent> HadEvents { get; set; } = new();
    public List<PsedCheck> PsedChecks { get; set; } = new();
}

/// <summary>Брифинги и дежурства в файле schedule.json. Перечитывается, если файл изменила другая программа.</summary>
public sealed class ScheduleStore
{
    readonly string _path;
    readonly Settings _s;
    /// <summary>Расписание читают поток раскладки кадров и интерфейс; доступ к нему идёт под этой блокировкой.</summary>
    public readonly object Gate = new();
    ScheduleData _data = new();
    DateTime _loadedAt = DateTime.MinValue;

    public ScheduleStore(string path, Settings s)
    {
        _path = path;
        _s = s;
        Reload();
    }

    public ScheduleData Data { get { Refresh(); return _data; } }

    void Refresh()
    {
        if (File.Exists(_path) && File.GetLastWriteTimeUtc(_path) != _loadedAt) Reload();
    }

    public void Reload()
    {
        lock (Gate)
        {
            if (File.Exists(_path))
            {
                _data = DataRecovery.LoadJson<ScheduleData>(_path, "Расписание (schedule.json)") ?? new();
                _loadedAt = File.GetLastWriteTimeUtc(_path);
            }
            else _data = new();

            // Остатки прежней ошибки: дежурство или брифинг «завершены» до собственного начала и висят в списке.
            int removed = _data.Duties.RemoveAll(d => d.EndedAtMsk is { } e && e <= d.StartMsk)
                          + _data.Briefings.RemoveAll(b => b.EndMsk <= b.StartMsk);
            // schedule.json правят и руками: нулевой интервал делил бы длительность на ноль на каждом такте.
            foreach (var d in _data.Duties)
            {
                if (d.IntervalMin < 1) { d.IntervalMin = 10; removed++; }
                if (d.ToleranceMin < 0) { d.ToleranceMin = 0; removed++; }
            }
            if (removed > 0) Save();
        }
    }

    public void Save()
    {
        lock (Gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            SafeFile.WriteAllText(_path, JsonSerializer.Serialize(_data, JsonDefaults.Options));
            _loadedAt = File.GetLastWriteTimeUtc(_path);
        }
    }

    /// <summary>Отметка «был / не был» на проверке даты; ссылка необязательна.</summary>
    public void SetPsedCheck(DateTime date, string org, bool attended, string link)
    {
        lock (Gate)
        {
            Refresh();
            var c = _data.PsedChecks.FirstOrDefault(x => x.Date.Date == date.Date && x.Org == org);
            if (c == null) { c = new PsedCheck { Date = date.Date, Org = org }; _data.PsedChecks.Add(c); }
            c.Attended = attended; c.Link = (link ?? "").Trim();
            Save();
        }
    }

    public IReadOnlyList<PsedCheck> PsedChecksSnapshot()
    {
        lock (Gate) { Refresh(); return _data.PsedChecks.Select(c => new PsedCheck { Date = c.Date, Org = c.Org, Attended = c.Attended, Link = c.Link }).ToList(); }
    }

    public Briefing AddBriefing(DateTime startMsk, int minutes, DateTime? forcedMonday = null, BriefingRole role = BriefingRole.None)
    {
        lock (Gate)
        {
            Refresh();
            var b = new Briefing
            {
                Name = UniqueName(TimeRules.BriefingFolderName(startMsk, _s), _data.Briefings.Select(x => x.Name)),
                Week = TimeRules.WeekFolder(startMsk, forcedMonday),
                StartMsk = startMsk,
                EndMsk = startMsk.AddMinutes(minutes),
                Role = role,
            };
            _data.Briefings.Add(b);
            Save();
            return b;
        }
    }

    public Duty AddDuty(DateTime startMsk, DateTime endMsk, int intervalMin = 10, int toleranceMin = 4,
        bool sound = true, DateTime? forcedMonday = null, Place place = Place.City, bool firstAtStart = false)
    {
        lock (Gate)
        {
            if (endMsk <= startMsk) throw new ArgumentException("Конец дежурства должен быть позже начала.");
            if (intervalMin < 1) throw new ArgumentException("Интервал должен быть не меньше минуты.");
            Refresh();
            var d = new Duty
            {
                Name = UniqueName(TimeRules.DutyFolderName(startMsk, _s), _data.Duties.Select(x => x.Name)),
                Week = TimeRules.WeekFolder(startMsk, forcedMonday),
                StartMsk = startMsk, EndMsk = endMsk,
                IntervalMin = intervalMin, ToleranceMin = toleranceMin, Sound = sound, Place = place, FirstAtStart = firstAtStart,
            };
            _data.Duties.Add(d);
            Save();
            return d;
        }
    }

    /// <summary>Дежурство или брифинг по имени его папки: когда заканчивается по расписанию и идёт ли ещё. Для имён папок в облаке. null — такого нет.</summary>
    public (DateTime End, bool Running)? ScheduledEventTimes(string folderName, DateTime now)
    {
        lock (Gate)
        {
            var d = Data.Duties.FirstOrDefault(x => string.Equals(x.Name, folderName, StringComparison.OrdinalIgnoreCase));
            if (d != null) return (d.EffectiveEndAt(now), d.IsActiveAt(now) || d.IsClosingAt(now));
            var b = Data.Briefings.FirstOrDefault(x => string.Equals(x.Name, folderName, StringComparison.OrdinalIgnoreCase));
            if (b != null) return (b.EndMsk, now >= b.StartMsk && now <= b.EndMsk);
        }
        return null;
    }

    public IReadOnlyList<Briefing> ActiveBriefings(DateTime at)
    {
        lock (Gate) return Data.Briefings.Where(b => at >= b.StartMsk && at <= b.EndMsk).ToList();
    }

    /// <summary>Брифинги с обычным приёмом кадров (от начала до конца, действия копируются в папку брифинга).
    /// У HAD таких нет: у организатора своё окно (<see cref="BriefingsInPrep"/>), а при соучастии кадры не нужны.</summary>
    public IReadOnlyList<Briefing> OrdinaryBriefings(DateTime at) =>
        _s.Department == Department.HAD ? Array.Empty<Briefing>() : ActiveBriefings(at);

    /// <summary>
    /// Только для HAD: брифинги организатора, у которых сейчас идёт окно скриншотов: до 30 минут до начала (подготовка: таблица брони,
    /// бодикамера, планшет) и до 20 минут после начала. Кадры вне окна в папку брифинга не идут. У соучастника скриншотов нет вообще.
    /// Для других отделов (PM и т.д.) пусто: у них действует прежнее правило ActiveBriefings.
    /// </summary>
    public IReadOnlyList<Briefing> BriefingsInPrep(DateTime at)
    {
        if (_s.Department != Department.HAD) return Array.Empty<Briefing>();
        var before = TimeSpan.FromMinutes(HadRules.BriefingPrepWindowMin);
        var after = TimeSpan.FromMinutes(HadRules.BriefingAfterWindowMin);
        lock (Gate) return Data.Briefings.Where(b => b.Role is not (BriefingRole.Participant or BriefingRole.Attendee) && at >= b.StartMsk - before && at <= b.StartMsk + after).ToList();
    }

    /// <summary>
    /// Идущее дежурство (на паузе тоже: папка та же, слоты не считаются). Если идущего нет, а у только что закончившегося по плану
    /// дежурства ещё открыто окно последнего слота (см. Duty.IsClosingAt), то оно.
    /// </summary>
    public Duty? ActiveDuty(DateTime at)
    {
        lock (Gate)
        {
            Duty? Pick(Func<Duty, bool> test) => Data.Duties.Select((d, i) => (Duty: d, Index: i))
                .Where(x => test(x.Duty))
                .OrderByDescending(x => x.Duty.StartMsk).ThenByDescending(x => x.Index)   // при равном начале побеждает созданное позже
                .Select(x => x.Duty).FirstOrDefault();
            return Pick(d => d.IsActiveAt(at)) ?? Pick(d => d.IsClosingAt(at));
        }
    }

    public void Pause(Duty d, DateTime from)
    {
        lock (Gate)
        {
            Refresh();
            d = Resolve(d);
            if (d.Pauses.Any(p => p.To == null)) return;
            d.Pauses.Add(new PauseSpan { From = from });
            Save();
        }
    }

    public void Resume(Duty d, DateTime at)
    {
        lock (Gate)
        {
            Refresh();
            d = Resolve(d);
            var open = d.Pauses.FirstOrDefault(p => p.To == null);
            if (open == null) return;
            open.To = at < open.From ? open.From : at;
            Save();
        }
    }

    /// <summary>Пауза, отмеченная задним числом.</summary>
    public void AddPause(Duty d, DateTime from, DateTime to)
    {
        lock (Gate)
        {
            if (to <= from) throw new ArgumentException("Конец паузы должен быть позже начала.");
            Refresh();
            d = Resolve(d);
            d.Pauses.Add(new PauseSpan { From = from, To = to });
            Save();
        }
    }

    /// <summary>
    /// Завершает дежурство. Если оно ещё не началось, завершать нечего: его убирают из расписания
    /// (иначе «завершённое до начала» дежурство зависает в списке).
    /// </summary>
    public EndResult End(Duty d, DateTime at)
    {
        lock (Gate)
        {
            Refresh();
            d = Resolve(d);
            if (at <= d.StartMsk)
            {
                _data.Duties.RemoveAll(x => x.Name == d.Name);
                Save();
                return EndResult.Cancelled;
            }
            var open = d.Pauses.FirstOrDefault(p => p.To == null);
            if (open != null) open.To = at;
            d.EndedAtMsk = at;
            Save();
            return EndResult.Ended;
        }
    }

    // После перезагрузки файла прежние объекты устаревают: находим текущие по имени.
    Briefing Resolve(Briefing b) => _data.Briefings.FirstOrDefault(x => x.Name == b.Name) ?? b;
    Duty Resolve(Duty d) => _data.Duties.FirstOrDefault(x => x.Name == d.Name) ?? d;

    /// <summary>Переносит уже созданную папку при смене имени или недели; false, если перенести нельзя.</summary>
    bool MoveFolder(string kindFolder, string oldWeek, string oldName, string newWeek, string newName, string? newKindFolder = null)
    {
        if (oldWeek == newWeek && oldName == newName) return true;
        var from = Path.Combine(_s.RootFolder, oldWeek, kindFolder, oldName);
        if (!Directory.Exists(from)) return true;                    // скриншотов ещё нет, переносить нечего
        var toParent = Path.Combine(_s.RootFolder, newWeek, newKindFolder ?? kindFolder);
        var to = Path.Combine(toParent, newName);
        if (Directory.Exists(to)) return false;                      // чужую папку не затираем
        try
        {
            Directory.CreateDirectory(toParent);
            Directory.Move(from, to);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Write("Не удалось переименовать папку расписания: " + ex.Message);
            return false;
        }
    }

    public void UpdateBriefing(Briefing b, DateTime startMsk, int minutes, DateTime? forcedMonday = null, BriefingRole? role = null)
    {
        lock (Gate)
        {
            Refresh();
            b = Resolve(b);
            var newWeek = TimeRules.WeekFolder(startMsk, forcedMonday);
            var wanted = TimeRules.BriefingFolderName(startMsk, _s);
            var newName = wanted == b.Name ? b.Name
                : UniqueName(wanted, _data.Briefings.Where(x => !ReferenceEquals(x, b)).Select(x => x.Name));
            if (MoveFolder(_s.BriefingFolderIn(b.Week), b.Week, b.Name, newWeek, newName, _s.BriefingFolderIn(newWeek))) { b.Week = newWeek; b.Name = newName; }
            b.StartMsk = startMsk;
            b.EndMsk = startMsk.AddMinutes(minutes);
            if (role is { } r) b.Role = r;
            Save();
        }
    }

    public void UpdateDuty(Duty d, DateTime startMsk, DateTime endMsk, int intervalMin, int toleranceMin, bool sound,
        DateTime? forcedMonday = null, Place? place = null, bool? firstAtStart = null)
    {
        lock (Gate)
        {
            if (endMsk <= startMsk) throw new ArgumentException("Конец дежурства должен быть позже начала.");
            Refresh();
            d = Resolve(d);
            var newWeek = TimeRules.WeekFolder(startMsk, forcedMonday);
            var wanted = TimeRules.DutyFolderName(startMsk, _s);
            var newName = wanted == d.Name ? d.Name
                : UniqueName(wanted, _data.Duties.Where(x => !ReferenceEquals(x, d)).Select(x => x.Name));
            if (MoveFolder(_s.DutyFolder, d.Week, d.Name, newWeek, newName)) { d.Week = newWeek; d.Name = newName; }
            // Изменённое время снова делает дежурство незавершённым; правка только звука, допуска или места завершённое не оживляет.
            if (d.StartMsk != startMsk || d.EndMsk != endMsk) d.EndedAtMsk = null;
            d.StartMsk = startMsk; d.EndMsk = endMsk;
            d.IntervalMin = intervalMin; d.ToleranceMin = toleranceMin; d.Sound = sound;
            if (place != null) d.Place = place.Value;
            if (firstAtStart != null) d.FirstAtStart = firstAtStart.Value;
            Save();
        }
    }

    /// <summary>Завершает брифинг сейчас (окно закрывается). Папка и скриншоты остаются.</summary>
    public EndResult EndBriefing(Briefing b, DateTime at)
    {
        lock (Gate)
        {
            Refresh();
            b = Resolve(b);
            if (at <= b.StartMsk)   // ещё не начался: убираем из расписания
            {
                _data.Briefings.RemoveAll(x => x.Name == b.Name);
                Save();
                return EndResult.Cancelled;
            }
            b.EndMsk = at;
            Save();
            return EndResult.Ended;
        }
    }

    /// <summary>Убирает брифинг из расписания. Папка со скриншотами не удаляется.</summary>
    public void RemoveBriefing(Briefing b)
    {
        lock (Gate)
        {
            Refresh();
            _data.Briefings.RemoveAll(x => x.Name == b.Name);
            Save();
        }
    }

    public void RemoveDuty(Duty d)
    {
        lock (Gate)
        {
            Refresh();
            _data.Duties.RemoveAll(x => x.Name == d.Name);
            Save();
        }
    }

    /// <summary>
    /// Убирает из расписания дежурства и брифинги, закончившиеся больше keepDays дней назад.
    /// Папки со скриншотами не трогаются (их удаляет Retention). 0 дней — ничего не убирать. Возвращает число убранных записей.
    /// </summary>
    public int PurgeOld(DateTime nowMsk, int keepDays)
    {
        if (keepDays <= 0) return 0;
        lock (Gate)
        {
            Refresh();
            var cutoff = nowMsk.AddDays(-Math.Max(1, keepDays));
            int n = _data.Duties.RemoveAll(d => d.EffectiveEndAt(nowMsk) < cutoff)
                  + _data.Briefings.RemoveAll(b => b.EndMsk < cutoff)
                  + _data.HadEvents.RemoveAll(h => h.EffectiveEnd < cutoff)
                  + _data.PsedChecks.RemoveAll(c => c.Date.AddDays(1) < cutoff);
            if (n > 0) Save();
            return n;
        }
    }

    // ---- События HAD: рация, прогулы, предметы ----

    HadEvent Resolve(HadEvent e) => _data.HadEvents.FirstOrDefault(x => x.Name == e.Name && x.Week == e.Week) ?? e;

    /// <summary>Событие, в которое сейчас идут кадры: из идущих — выбранное «в работу» позже всех (на момент кадра).</summary>
    public HadEvent? ActiveHad(DateTime at)
    {
        lock (Gate) return Data.HadEvents.Where(e => e.IsActiveAt(at))
            .OrderByDescending(e => e.FocusKey <= at ? e.FocusKey : DateTime.MinValue).ThenByDescending(e => e.StartMsk).FirstOrDefault();
    }

    /// <summary>Событие, которое сейчас принимает кадры: выбранное в работу и не простаивающее дольше HadRules.IdleWindow. Иначе кадры идут по обычным правилам (дежурство, брифинг, на проверку).</summary>
    public HadEvent? ClaimingHad(DateTime at)
    {
        lock (Gate) return ActiveHad(at) is { EndedAtMsk: null, Paused: false } e && at - e.FocusKey <= HadRules.IdleWindow ? e : null;
    }

    /// <summary>Ставит событие на паузу или снимает её: на паузе кадры в него не идут (идут в дежурство, брифинг и т. д.), таймеры не останавливаются.</summary>
    public void SetHadPaused(HadEvent e, bool paused, DateTime now)
    {
        lock (Gate)
        {
            Refresh();
            e = Resolve(e);
            e.Paused = paused;
            if (!paused && now > e.FocusKey) e.FocusedAtMsk = now;
            Save();
        }
    }

    /// <summary>Отмечает действие с событием (кадр, шаг, сотрудник): оно остаётся «в работе» ещё HadRules.IdleWindow.</summary>
    public void TouchHad(HadEvent e, DateTime at)
    {
        lock (Gate)
        {
            e = Resolve(e);
            if (at <= e.FocusKey) return;
            e.FocusedAtMsk = at;
            Save();
        }
    }

    /// <summary>Все идущие и не завершённые события HAD (одновременно можно вести рацию, проверку предметов, прогулы), выбранное «в работу» первым.</summary>
    public List<HadEvent> RunningHad(DateTime at)
    {
        lock (Gate) return Data.HadEvents.Where(e => e.EndedAtMsk == null && e.IsActiveAt(at))
            .OrderByDescending(e => e.FocusKey <= at ? e.FocusKey : DateTime.MinValue).ThenByDescending(e => e.StartMsk).ToList();
    }

    /// <summary>Выбирает событие «в работу»: его шаги видны на странице, в его папки идут кадры.</summary>
    public void FocusHad(HadEvent e, DateTime now)
    {
        lock (Gate)
        {
            Refresh();
            e = Resolve(e);
            e.FocusedAtMsk = now;
            Save();
        }
    }

    /// <summary>Идущее событие HAD в виде папки для раскладки кадров (с текущим сотрудником и шагом).</summary>
    public HadRef? ActiveHadRef(DateTime at)
    {
        lock (Gate)
        {
            if (ClaimingHad(at) is not { } e) return null;
            var person = e.Kind == HadKind.Absence ? null : e.CurrentPerson;
            return new HadRef(e.Week, e.Kind, e.Name, person == null ? null : HadNaming.PersonDir(e, person), HadSteps.Label(e.Kind, e.Step));
        }
    }

    HadEvent? ResumableRadioLocked(string week, DateTime at) =>
        _data.HadEvents.Where(x => x.Kind == HadKind.Radio && x.Week == week && !x.ReportPosted && x.StartMsk <= at
                                   && HadRules.Units(x) < HadRules.RadioMinPeople && (x.EndedAtMsk != null || x.IsExpiredAt(at)))
            .OrderByDescending(x => x.StartMsk).FirstOrDefault();

    /// <summary>Рация этой недели, которую «Начать» продолжит в той же папке (в отчёте меньше трёх человек); null — начнётся новая.</summary>
    public HadEvent? ResumableRadio(string week, DateTime at)
    {
        lock (Gate) return ResumableRadioLocked(week, at);
    }

    /// <summary>Начинает событие HAD. Одновременно идёт одно; откат между событиями проверяйте через HadRules.EventWait.</summary>
    public HadEvent StartHad(HadKind kind, DateTime startMsk, HadRoute? route = null, DateTime? forcedMonday = null)
    {
        lock (Gate)
        {
            Refresh();
            if (_data.HadEvents.Any(e => e.Kind == kind && e.IsActiveAt(startMsk) && e.EndedAtMsk == null))
                throw new InvalidOperationException($"{_s.HadLabelOf(kind)} уже идёт: выберите её во вкладках или завершите.");
            var week = TimeRules.WeekFolder(startMsk, forcedMonday);
            // Рация с неполным отчётом (меньше трёх человек), законченная или забытая, продолжается в той же папке, если она с этой недели.
            if (kind == HadKind.Radio)
            {
                var old = ResumableRadioLocked(week, startMsk);
                if (old != null)
                {
                    old.EndedAtMsk = null; old.ResumedAtMsk = startMsk; old.FocusedAtMsk = startMsk; old.Paused = false;
                    Save();
                    return old;
                }
            }
            var e = new HadEvent
            {
                Name = UniqueName(TimeRules.HadFolderName(kind, startMsk, _s), _data.HadEvents.Where(x => x.Kind == kind).Select(x => x.Name)),
                Week = week,
                Kind = kind, StartMsk = startMsk, FocusedAtMsk = startMsk,
                Route = kind == HadKind.Absence ? route ?? HadRoute.LosSantos : null,
            };
            _data.HadEvents.Add(e);
            Save();
            return e;
        }
    }

    /// <summary>Добавляет проверяемого сотрудника с проверкой откатов; при отказе бросает InvalidOperationException с причиной.</summary>
    public HadPerson AddHadPerson(HadEvent e, string name, DateTime now)
    {
        lock (Gate)
        {
            Refresh();
            e = Resolve(e);
            if (HadRules.PersonBlock(e.Kind, e, _data.HadEvents, name, now) is { } block)
                throw new InvalidOperationException(block.Wait > TimeSpan.Zero ? $"{block.Reason} Осталось {Math.Ceiling(block.Wait.TotalMinutes)} мин." : block.Reason);
            var p = new HadPerson { Name = name.Trim(), StartedMsk = now };
            var prev = e.CurrentPerson;
            if (now > e.FocusKey) e.FocusedAtMsk = now;
            e.People.Add(p);
            // Рация: человека можно добавить заранее, пока идёт круг предыдущего; кадры переходят к нему, когда круг пройден.
            if (e.Kind != HadKind.Radio) e.Step = 0;
            else if (prev == null || prev.DoneMsk != null) { e.ActiveIndex = e.People.Count - 1; e.Step = 0; }
            Save();
            return p;
        }
    }

    /// <summary>Переключает шаг идущего события на delta (клавиши шага). Возвращает подпись нового шага; null — события нет или шаг уже крайний.</summary>
    public string? StepActiveHad(DateTime now, int delta)
    {
        lock (Gate)
        {
            Refresh();
            var e = RunningHad(now).FirstOrDefault();
            if (e == null) return null;
            if (now > e.FocusKey) { e.FocusedAtMsk = now; Save(); }     // шаг — действие с событием: оно снова принимает кадры
            var next = e.Step + delta;
            if (e.Kind == HadKind.Radio && delta > 0 && next >= HadSteps.For(e.Kind).Count)
                return CompleteCircleCore(e, now) ? HadSteps.Label(e.Kind, 0) + " (следующий сотрудник)" : "Круг завершён";
            if (next < 0 || next >= HadSteps.For(e.Kind).Count) return null;
            e.Step = next;
            Save();
            return HadSteps.Label(e.Kind, e.Step);
        }
    }

    public void SetHadStep(HadEvent e, int step, DateTime? at = null)
    {
        lock (Gate)
        {
            Refresh();
            e = Resolve(e);
            if (at is { } t && t > e.FocusKey) e.FocusedAtMsk = t;
            e.Step = Math.Clamp(step, 0, HadSteps.For(e.Kind).Count - 1);
            Save();
        }
    }

    /// <summary>
    /// Записывает вызов сотрудника по кадру шага «Вызов»: первый кадр фиксирует время первого вызова, дальше кадры с разницей
    /// не меньше двух минут считаются повторными вызовами (до трёх). Кадры одного вызова (рация и телефон, снятые подряд) в счёт не идут.
    /// </summary>
    public bool RegisterRadioCall(HadEvent e, HadPerson p, DateTime at)
    {
        lock (Gate)
        {
            Refresh();
            e = Resolve(e);
            var found = e.People.FirstOrDefault(x => x.Name == p.Name && x.StartedMsk == p.StartedMsk);
            if (found == null || found.Outcome == HadOutcome.Answered || found.DoneMsk != null) return false;
            if (found.LastCallMsk == null) { found.LastCallMsk = at; Save(); return true; }   // первый вызов: Calls уже 1
            if (found.Calls >= HadRules.RadioMaxCalls || at - found.LastCallMsk.Value < HadRules.RadioSameCallWindow) return false;
            found.Calls++;
            found.LastCallMsk = at;
            Save();
            return true;
        }
    }

    /// <summary>
    /// Рация: круг сотрудника пройден (переход дальше с последнего шага). Запускает паузу до вызова следующего и переводит кадры
    /// на следующего по списку. true — есть следующий сотрудник, false — круг был последним.
    /// </summary>
    public bool CompleteRadioCircle(HadEvent e, DateTime now)
    {
        lock (Gate)
        {
            Refresh();
            e = Resolve(e);
            return CompleteCircleCore(e, now);
        }
    }

    bool CompleteCircleCore(HadEvent e, DateTime now)
    {
        if (e.CurrentPerson is not { } p) return false;
        p.DoneMsk ??= now;
        if (now > e.FocusKey) e.FocusedAtMsk = now;
        bool next = e.ActiveIndex + 1 < e.People.Count;
        if (next) { e.ActiveIndex++; e.Step = 0; }
        Save();
        return next;
    }

    public void SetHadOutcome(HadEvent e, HadPerson p, HadOutcome outcome, DateTime? at = null)
    {
        lock (Gate)
        {
            Refresh();
            e = Resolve(e);
            var found = e.People.FirstOrDefault(x => x.Name == p.Name && x.StartedMsk == p.StartedMsk);
            if (found == null) return;
            found.Outcome = outcome;
            found.OutcomeAtMsk = at;
            if (at is { } ot && ot > e.FocusKey) e.FocusedAtMsk = ot;
            Save();
        }
    }

    public void SetBriefingReport(Briefing b, bool posted)
    {
        lock (Gate)
        {
            Refresh();
            b = Resolve(b);
            b.ReportPosted = posted;
            Save();
        }
    }

    public void RenameHadPerson(HadEvent e, HadPerson p, string name)
    {
        lock (Gate)
        {
            Refresh();
            e = Resolve(e);
            var found = e.People.FirstOrDefault(x => x.Name == p.Name && x.StartedMsk == p.StartedMsk);
            if (found == null) return;
            found.Name = name.Trim();
            Save();
        }
    }

    /// <summary>Убирает сотрудника из события; текущий круг рации сдвигается так, чтобы кадры шли тому же человеку (или ближайшему).</summary>
    public void RemoveHadPerson(HadEvent e, HadPerson p)
    {
        lock (Gate)
        {
            Refresh();
            e = Resolve(e);
            int i = e.People.FindIndex(x => x.Name == p.Name && x.StartedMsk == p.StartedMsk);
            if (i < 0) return;
            e.People.RemoveAt(i);
            if (i < e.ActiveIndex) e.ActiveIndex--;
            else if (i == e.ActiveIndex) e.Step = 0;
            e.ActiveIndex = Math.Clamp(e.ActiveIndex, 0, Math.Max(0, e.People.Count - 1));
            Save();
        }
    }

    public void ExcludeHadPerson(HadEvent e, HadPerson p)
    {
        lock (Gate)
        {
            Refresh();
            e = Resolve(e);
            var found = e.People.FirstOrDefault(x => x.Name == p.Name && x.StartedMsk == p.StartedMsk);
            if (found == null) return;
            found.Excluded = true;
            Save();
        }
    }

    public void SetHadReport(HadEvent e, bool posted, string link, DateTime? at = null)
    {
        lock (Gate)
        {
            Refresh();
            e = Resolve(e);
            if (posted && !e.ReportPosted) e.ReportPostedAtMsk = at;
            if (!posted) e.ReportPostedAtMsk = null;
            e.ReportPosted = posted; e.ReportLink = link.Trim();
            Save();
        }
    }

    /// <summary>Резервная кнопка: сбрасывает откат проверок этого вида (все прошлые события перестают его задерживать).</summary>
    public void ResetHadCooldown(HadKind kind, DateTime now)
    {
        lock (Gate)
        {
            Refresh();
            foreach (var e in _data.HadEvents.Where(x => x.Kind == kind && x.StartMsk <= now)) e.CooldownCleared = true;
            Save();
        }
    }

    /// <summary>Завершает событие HAD. Пустое событие (без людей) убирается из расписания.</summary>
    public EndResult EndHad(HadEvent e, DateTime at)
    {
        lock (Gate)
        {
            Refresh();
            e = Resolve(e);
            bool empty = at <= e.StartMsk || (e.Kind != HadKind.Absence && e.People.Count == 0);
            if (empty)
            {
                _data.HadEvents.Remove(e);
                Save();
                return EndResult.Cancelled;
            }
            e.EndedAtMsk = at;
            Save();
            return EndResult.Ended;
        }
    }

    /// <summary>
    /// Восстанавливает события HAD по папкам на диске, если записи о них пропали (убрали по ошибке, папку вернули из корзины).
    /// Время берётся из имён кадров, сотрудники из подпапок «01 Имя». Возвращает, сколько событий восстановлено.
    /// </summary>
    public int RecoverHadFromFolders()
    {
        lock (Gate)
        {
            Refresh();
            int made = 0;
            if (!Directory.Exists(_s.RootFolder)) return 0;
            var person = new System.Text.RegularExpressions.Regex(@"^\d+ (?<n>.+)$");
            foreach (var weekDir in Directory.EnumerateDirectories(_s.RootFolder).Where(d => LibraryScanner.IsWeekFolder(Path.GetFileName(d))))
            {
                var week = Path.GetFileName(weekDir);
                foreach (HadKind kind in Enum.GetValues<HadKind>())
                {
                    var kindDir = Path.Combine(weekDir, _s.HadFolderOf(kind));
                    if (!Directory.Exists(kindDir)) continue;
                    foreach (var evDir in Directory.EnumerateDirectories(kindDir))
                    {
                        var name = Path.GetFileName(evDir);
                        if (_data.HadEvents.Any(x => x.Week == week && x.Name == name)) continue;
                        DateTime? Time(string f) => ShotMetaReader.ParseName(Path.GetFileName(f), _s).Time;
                        var all = Directory.EnumerateFiles(evDir, "*.png", SearchOption.AllDirectories).ToList();
                        if (all.Count == 0) continue;
                        var times = all.Select(Time).Where(t => t != null).Select(t => t!.Value).OrderBy(t => t).ToList();
                        var start = times.Count > 0 ? times[0] : MoveService.FileTimeMsk(all[0]);
                        var e = new HadEvent
                        {
                            Name = name, Week = week, Kind = kind, StartMsk = start,
                            EndedAtMsk = (times.Count > 0 ? times[^1] : start).AddMinutes(1),
                            Route = kind == HadKind.Absence ? RouteByMajority(all, _s) : null,
                        };
                        foreach (var pd in Directory.EnumerateDirectories(evDir).OrderBy(d => Path.GetFileName(d), StringComparer.Ordinal))
                        {
                            var m = person.Match(Path.GetFileName(pd));
                            if (!m.Success) continue;
                            var files = Directory.EnumerateFiles(pd, "*.png").ToList();
                            var pt = files.Select(Time).Where(t => t != null).Select(t => t!.Value).OrderBy(t => t).ToList();
                            var p = new HadPerson { Name = m.Groups["n"].Value, StartedMsk = pt.Count > 0 ? pt[0] : start, Excluded = files.Count == 0 };
                            if (pt.Count > 0) p.DoneMsk = pt[^1];
                            if (files.Any(f => Path.GetFileName(f).Contains("Ответ", StringComparison.OrdinalIgnoreCase))) p.Outcome = HadOutcome.Answered;
                            e.People.Add(p);
                        }
                        if (e.People.Count > 0) e.Step = HadSteps.For(kind).Count - 1;
                        _data.HadEvents.Add(e);
                        made++;
                    }
                }
            }
            if (made > 0) Save();
            return made;
        }
    }

    /// <summary>Маршрут прогулов по местам в именах кадров (Город / Сэнди-Шорс / Палето): у кого больше кадров. Не определилось — Лос-Сантос.</summary>
    public static HadRoute RouteByMajority(IEnumerable<string> files, Settings s)
    {
        var counts = new int[3];
        foreach (var f in files)
        {
            var place = ShotMetaReader.ParseName(Path.GetFileName(f), s).Place;
            if (place is { } pl) counts[(int)pl]++;
        }
        int best = 0;
        for (int i = 1; i < 3; i++) if (counts[i] > counts[best]) best = i;
        return counts[best] == 0 ? HadRoute.LosSantos : best switch { 1 => HadRoute.SandyShores, 2 => HadRoute.Paleto, _ => HadRoute.LosSantos };
    }

    public void RemoveHad(HadEvent e)
    {
        lock (Gate)
        {
            Refresh();
            _data.HadEvents.RemoveAll(x => x.Name == e.Name && x.Week == e.Week);
            Save();
        }
    }

    static string UniqueName(string name, IEnumerable<string> existing)
    {
        var set = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!set.Contains(name)) return name;
        for (int i = 2; ; i++)
            if (!set.Contains($"{name}_{i}")) return $"{name}_{i}";
    }
}
