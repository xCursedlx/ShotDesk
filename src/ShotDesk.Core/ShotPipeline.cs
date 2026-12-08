namespace ShotDesk.Core;

/// <summary>Кадр -> сохранить сразу -> распознать -> разложить -> убрать временную копию.</summary>
public sealed class ShotPipeline
{
    readonly Settings _s;
    readonly AppState _state;
    readonly IRecognizer _recognizer;
    readonly PlacementPlanner _planner;
    readonly FileStore _store;
    readonly ScheduleStore? _schedule;

    public ShotPipeline(Settings s, AppState state, IRecognizer recognizer, ScheduleStore? schedule = null)
    {
        _schedule = schedule;
        _s = s;
        _state = state;
        _recognizer = recognizer;
        _planner = new PlacementPlanner(s);
        _store = new FileStore(s.RootFolder, s.IncomingFolder);
    }

    /// <summary>Последнее показание счётчика камеры: общее для снимков и проверок монитора.</summary>
    public CameraTracker Tracker { get; } = new();

    /// <summary>Пауза между чтениями счётчика бодикамеры при проверке «идёт ли запись».</summary>
    public static readonly TimeSpan CameraGap = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Счётчик камеры сверяется с прошлым показанием (Tracker): не идёт или сильно отстаёт от часов — кадр уходит «На проверку»,
    /// даже когда плашка видна. lookAgain нужен только для необязательного перечитывания, когда сверить не с чем.
    /// </summary>
    public async Task<PipelineResult> ProcessAsync(
        byte[] png, Place place, DateTime takenMsk, CancellationToken ct = default,
        Func<Task<CameraReading>>? lookAgain = null, Func<TimeSpan, Task>? delay = null)
    {
        var incoming = _store.SaveIncoming(png, takenMsk);   // кадр уже не потеряется
        PlacementResult plan;
        var nothing = false;
        var cameraOff = false;
        var offReason = "";
        bool? cameraSeen = null;
        try
        {
            var frame = await _recognizer.AnalyzeAsync(png, ct);
            nothing = frame.Plates.Count == 0 && !frame.HasBodycam && !frame.HasPhoneWithTime;
            var hadNow = _schedule?.ActiveHadRef(takenMsk);
            // На шаге «Онлайн» (и в предметах) планшет закрывает правый край плашки, где горит индикатор: без него камеру выключенной не считаем.
            // То же при подготовке к брифингу (кадры до его начала): планшет с таблицей закрывает правый край плашки с индикатором.
            var prepNow = _schedule?.BriefingsInPrep(takenMsk);
            // Окно своего брифинга важнее незавершённой проверки на прогулы: её забыли завершить, а кадры уже про брифинг
            // (планшет с таблицей уходил «На проверку», объявление в /f — в прогулы).
            if (hadNow is { Kind: HadKind.Absence } && prepNow is { Count: > 0 }) hadNow = null;
            var beforeStart = prepNow != null && prepNow.Any(b => takenMsk < b.StartMsk);   // подготовка: планшет закрывает плашку бодикамеры
            var dotVisible = !beforeStart && (hadNow == null || HadSteps.NeedsBodycam(hadNow.Kind, hadNow.StepLabel));
            // Самый прямой признак: у выключенной камеры нет красного индикатора записи.
            if (_s.VerifyBodycamRunning && _s.VerifyRecordingDot && dotVisible && frame.HasBodycam && frame.BodycamRecording == false)
            {
                cameraOff = true;
                offReason = "бодикамера выключена: нет красного индикатора записи";
                cameraSeen = false;
                if (frame.BodycamCounterSec is { } stuck) Tracker.Record(takenMsk, stuck);
            }
            else if (_s.VerifyBodycamRunning && frame.HasBodycam && frame.BodycamCounterSec is { } first)
            {
                // Сверяем с прошлым показанием (снимок или проверка монитора): ничего не ждём.
                var track = Tracker.Observe(takenMsk, first);
                // «Rec from» не используем: после перезапуска камеры он остаётся прежним, а счётчик начинается заново.
                // Отставание счётчика («Lagging») кадр не отклоняет: счётчик в игре может замирать на лагах при включённой камере.
                if (track.Verdict == TrackVerdict.Stalled) { cameraOff = true; offReason = track.Reason; cameraSeen = false; }
                else if (track.Verdict is TrackVerdict.On or TrackVerdict.Lagging || frame.BodycamRecording == true) cameraSeen = true;
                else if (track.Verdict == TrackVerdict.Unknown && _s.RecheckUnsureCameraShots && lookAgain != null)
                {
                    // Сверить не с чем: по желанию перечитываем счётчик ещё раз через несколько секунд.
                    var readings = new List<CameraReading> { new(true, first) };
                    CameraVerdict? verdict = null;
                    for (int i = 0; i < 2 && verdict == null; i++)
                    {
                        await (delay ?? (t => Task.Delay(t, ct)))(CameraGap);
                        readings.Add(await lookAgain());
                        verdict = CameraMonitorLogic.Decide(readings);
                    }
                    cameraOff = verdict == CameraVerdict.Off;
                    if (cameraOff) offReason = "бодикамера выключена: счётчик не идёт";
                    if (readings[^1].CounterSec is { } last) Tracker.Record(takenMsk.AddSeconds(CameraGap.TotalSeconds * (readings.Count - 1)), last);
                }
            }
            var duty = _schedule?.ActiveDuty(takenMsk);
            // HAD: в папку брифинга идут только его кадры (окно вокруг начала), действия туда не копируются; PM — как раньше.
            var briefings = _s.Department == Department.HAD ? null
                : _schedule?.ActiveBriefings(takenMsk).Select(b => new FolderRef(b.Week, b.Name)).ToList();
            var preBriefings = prepNow?.Select(b => new FolderRef(b.Week, b.Name)).ToList();
            // Рация: читаем чат и ищем ответ сотрудника текущего круга. Ответ в скобках (OOC) не засчитывается и уходит «На проверку».
            // Кадры идут в папку сотрудника по порядку: пока круг не пройден, это первый в списке, затем следующий.
            RadioReply? radio = null; HadEvent? radioEvent = null; HadPerson? radioPerson = null;
            if (hadNow != null && HadSteps.ReadsChat(hadNow.Kind, hadNow.StepLabel) && _recognizer is IChatReader chatReader && _schedule != null)
            {
                radioEvent = _schedule.ClaimingHad(takenMsk);
                radioPerson = radioEvent?.CurrentPerson;
                if (radioPerson != null)
                {
                    try
                    {
                        radio = RadioChat.Latest(await chatReader.ReadChatAsync(png, ct), radioPerson.Name);
                        AppLog.Write($"Чат рации: шаг «{hadNow.StepLabel}», {radioPerson.Name}: {radio.Kind}");
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException) { AppLog.Write("Чат не прочитан: " + ex.Message); }
                }
            }
            var dutyShots = 0;
            if (duty != null)
            {
                try { dutyShots = DutyScheduler.ShotTimes(_s.RootFolder, _s, duty).Count; } catch { }
            }
            plan = _planner.Plan(new PlacementRequest(frame, place, takenMsk, _s.Rank,
                duty == null ? null : new FolderRef(duty.Week, duty.Name), _state.ForcedMonday, briefings, dutyShots,
                hadNow, preBriefings, beforeStart));
            if (radio is { Kind: RadioReplyKind.OutOfCharacter } && !plan.IsReview)
                plan = _planner.PlanReview(takenMsk, place, _state.ForcedMonday, "ответ в рации написан в скобках (OOC): не засчитывается");
            else if (radio is { Kind: RadioReplyKind.InCharacter } && !plan.IsReview && !cameraOff
                     && radioEvent != null && radioPerson is { Outcome: HadOutcome.Pending })
                _schedule!.SetHadOutcome(radioEvent, radioPerson, HadOutcome.Answered, takenMsk);
            else if (radio is not { Kind: RadioReplyKind.OutOfCharacter } && !plan.IsReview && !cameraOff
                     && radioEvent != null && radioPerson is { Outcome: HadOutcome.Pending }
                     && hadNow != null && HadSteps.ImpliesAnswer(hadNow.Kind, hadNow.StepLabel))
            {
                // строку чата не распознали, но шаг «10-20» и дальше уже сам говорит, что ответ был
                AppLog.Write($"Ответ засчитан по шагу «{hadNow.StepLabel}» без распознавания чата: {radioPerson.Name}");
                _schedule!.SetHadOutcome(radioEvent, radioPerson, HadOutcome.Answered, takenMsk);
            }
            if (hadNow is { Kind: HadKind.Radio, StepLabel: "Вызов" } && !plan.IsReview && !cameraOff && _schedule != null)
            {
                var ev = radioEvent ?? _schedule.ActiveHad(takenMsk);
                var caller = radioPerson ?? ev?.CurrentPerson;
                if (ev != null && caller != null) _schedule.RegisterRadioCall(ev, caller, takenMsk);
            }
            if (hadNow != null && !plan.IsReview && !cameraOff && _schedule?.ClaimingHad(takenMsk) is { } alive)
                _schedule.TouchHad(alive, takenMsk);                  // кадр продлевает «работу» события
            if (cameraOff && !plan.IsReview)
                plan = _planner.PlanReview(takenMsk, place, _state.ForcedMonday, offReason);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Write("Ошибка распознавания: " + ex);
            nothing = true;
            plan = _planner.PlanReview(takenMsk, place, _state.ForcedMonday, "ошибка распознавания: " + ex.Message);
        }
        var saved = _store.Save(plan, png);
        if (saved.Count > 0)
        {
            // Кадр уже разложен: сбой удаления временной копии (занята антивирусом) не должен выглядеть как ошибка раскладки.
            try { File.Delete(incoming); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { AppLog.Write($"Временная копия {incoming} не удалена: {ex.Message}"); }
        }
        AppLog.Write($"{plan.Summary} -> {string.Join("; ", saved)}");
        return new PipelineResult(plan, saved, nothing, cameraOff ? false : cameraSeen);
    }
}
