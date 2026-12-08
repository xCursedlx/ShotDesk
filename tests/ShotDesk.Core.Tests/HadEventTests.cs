using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public class HadEventTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "shotdesk_had_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    public HadEventTests() { Directory.CreateDirectory(_root); _s = new Settings { RootFolder = _root, Rank = 7, Department = Department.HAD }; }
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    static DateTime T(string s) => DateTime.Parse("2026-11-10 " + s);
    ScheduleStore Store() => new(Path.Combine(_root, "schedule.json"), _s);

    /// <summary>Кладёт кадр в папку сотрудника события (имитация сохранённого снимка).</summary>
    void Shot(HadEvent e, int person)
    {
        var dir = Path.Combine(HadFinish.EventDir(_s, e), person > 0 ? HadNaming.PersonDir(e, e.People[person - 1]) : "");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "x.png"), new byte[] { 1 });
    }

    [Fact]
    public void Radio_event_gets_its_own_folder_and_person_dirs()
    {
        var st = Store();
        var e = st.StartHad(HadKind.Radio, T("20:15"));
        Assert.Equal("Рация_10.11_20-15", e.Name);
        Assert.Equal("09.11_15.11", e.Week);
        st.AddHadPerson(e, "Иван Иванов", T("20:16"));
        var r = st.ActiveHadRef(T("20:17"))!;
        Assert.Equal("01 Иван Иванов", r.PersonDir);
        Assert.Equal("Онлайн", r.StepLabel);
        st.SetHadStep(e, 1);
        Assert.Equal("Вызов", st.ActiveHadRef(T("20:18"))!.StepLabel);
        Assert.Null(st.ActiveHadRef(T("23:30")));                    // 30 минут без действий: событие на паузе и не перехватывает кадры дежурства
        st.SetHadStep(e, 2, T("23:30"));
        Assert.NotNull(st.ActiveHadRef(T("23:31")));                 // действие с событием возвращает его в работу
        Assert.Null(st.ActiveHadRef(T("20:15").AddDays(4)));         // забытое событие перестаёт принимать кадры совсем
    }

    [Fact]
    public void Radio_cooldowns_between_people_same_person_and_limit()
    {
        var st = Store();
        var e = st.StartHad(HadKind.Radio, T("20:00"));
        st.AddHadPerson(e, "Аня", T("20:00"));
        st.AddHadPerson(e, "Боря", T("20:04"));                     // паузу задаёт таймер после круга, добавлять можно заранее
        var same = Assert.Throws<InvalidOperationException>(() => st.AddHadPerson(e, " аня ", T("20:10")));
        Assert.Contains("через час", same.Message);
        st.AddHadPerson(e, "Вера", T("20:08")); st.AddHadPerson(e, "Глеб", T("20:12")); st.AddHadPerson(e, "Дима", T("20:16"));
        var max = Assert.Throws<InvalidOperationException>(() => st.AddHadPerson(e, "Егор", T("20:20")));
        Assert.Contains("до 5", max.Message);
    }

    [Fact]
    public void Radio_cooldown_starts_from_posted_report_and_only_for_three_people()
    {
        var st = Store();
        var e = st.StartHad(HadKind.Radio, T("19:00"));
        st.AddHadPerson(e, "Аня", T("19:00"));
        Assert.Throws<InvalidOperationException>(() => st.StartHad(HadKind.Radio, T("19:10")));   // вторая рация одновременно не идёт
        Assert.Single(st.Data.HadEvents);
        st.AddHadPerson(e, "Боря", T("19:20")); st.AddHadPerson(e, "Вера", T("19:25"));
        Assert.Equal(EndResult.Ended, st.EndHad(e, T("19:30")));
        Assert.Equal(TimeSpan.Zero, HadRules.EventWait(HadKind.Radio, st.Data.HadEvents, T("20:00")));   // отчёт ещё не залит: отката нет
        st.SetHadReport(e, true, "", T("19:45"));
        Assert.Equal(TimeSpan.FromMinutes(45), HadRules.EventWait(HadKind.Radio, st.Data.HadEvents, T("20:00")));
        Assert.Equal(TimeSpan.Zero, HadRules.EventWait(HadKind.Radio, st.Data.HadEvents, T("20:46")));
        Assert.Equal(TimeSpan.Zero, HadRules.EventWait(HadKind.Items, st.Data.HadEvents, T("19:31")));
        st.ResetHadCooldown(HadKind.Radio, T("20:00"));
        Assert.Equal(TimeSpan.Zero, HadRules.EventWait(HadKind.Radio, st.Data.HadEvents, T("20:00")));
    }

    [Fact]
    public void Radio_with_less_than_three_people_has_no_cooldown_and_is_continued_in_same_folder()
    {
        var st = Store();
        var e = st.StartHad(HadKind.Radio, T("19:00"));
        st.AddHadPerson(e, "Аня", T("19:00")); st.AddHadPerson(e, "Боря", T("19:10"));
        st.EndHad(e, T("19:30"));
        Assert.Equal(TimeSpan.Zero, HadRules.EventWait(HadKind.Radio, st.Data.HadEvents, T("19:40")));
        var again = st.StartHad(HadKind.Radio, T("20:00"));
        Assert.Same(e, again);
        Assert.Single(st.Data.HadEvents);
        Assert.Null(again.EndedAtMsk);
        Assert.Equal(2, again.People.Count);
    }

    [Fact]
    public void Forgotten_radio_with_expired_limit_has_no_cooldown_and_can_be_continued()
    {
        var st = Store();
        var f = st.StartHad(HadKind.Radio, T("19:00"));
        st.AddHadPerson(f, "Аня", T("19:00"));
        var after = T("19:00").AddHours(72).AddMinutes(10);
        Assert.True(f.IsExpiredAt(after));
        Assert.Empty(st.RunningHad(after));
        Assert.Equal(TimeSpan.Zero, HadRules.EventWait(HadKind.Radio, st.Data.HadEvents, after));
        var again = st.StartHad(HadKind.Radio, after);
        Assert.Same(f, again);
        Assert.Single(st.RunningHad(after));
        Assert.False(again.IsExpiredAt(after.AddHours(70)));
    }

    [Fact]
    public void Items_cooldown_is_30_minutes_and_empty_event_is_cancelled()
    {
        var st = Store();
        var e = st.StartHad(HadKind.Items, T("13:00"));
        st.AddHadPerson(e, "Аня", T("13:00"));
        Assert.Throws<InvalidOperationException>(() => st.AddHadPerson(e, "Боря", T("13:20")));
        st.AddHadPerson(e, "Боря", T("13:31"));
        Assert.Equal(EndResult.Ended, st.EndHad(e, T("14:00")));
        var empty = st.StartHad(HadKind.Radio, T("15:00"));
        Assert.Equal(EndResult.Cancelled, st.EndHad(empty, T("15:05")));
        Assert.DoesNotContain(st.Data.HadEvents, x => x.Name == empty.Name);
    }

    [Fact]
    public void Planner_routes_had_shots_by_kind()
    {
        var planner = new PlacementPlanner(_s);
        var radio = new HadRef("09.11_15.11", HadKind.Radio, "Рация_10.11_20-15", "01 Аня", "Вызов");
        var phone = new FrameAnalysis(Array.Empty<string>(), true, true);
        var r = planner.Plan(new PlacementRequest(phone, Place.City, T("20:20"), 7, ActiveHad: radio));
        Assert.Single(r.Directories);
        Assert.EndsWith(Path.Combine("Рация", "Рация_10.11_20-15", "01 Аня"), r.Directories[0]);
        Assert.Contains("Рация-Вызов", r.FileName);

        Assert.True(planner.Plan(new PlacementRequest(new FrameAnalysis(Array.Empty<string>(), true, false), Place.City, T("20:20"), 7, ActiveHad: radio)).IsReview);
        Assert.True(planner.Plan(new PlacementRequest(new FrameAnalysis(Array.Empty<string>(), false, true), Place.City, T("20:20"), 7, ActiveHad: radio)).IsReview);

        // Планшет с онлайном: плашка перекрыта планшетом, телефона нет — кадр всё равно принимается на шаге «Онлайн».
        var online = new HadRef("09.11_15.11", HadKind.Radio, "Рация_10.11_20-15", null, "Онлайн");
        Assert.False(planner.Plan(new PlacementRequest(new FrameAnalysis(Array.Empty<string>(), true, false), Place.City, T("20:16"), 7, ActiveHad: online)).IsReview);
        Assert.False(planner.Plan(new PlacementRequest(new FrameAnalysis(Array.Empty<string>(), false, false), Place.City, T("20:16"), 7, ActiveHad: online)).IsReview);

        var items = new HadRef("09.11_15.11", HadKind.Items, "Предметы_10.11_13-00", "01 Аня", "Сообщение");
        var noPhone = planner.Plan(new PlacementRequest(new FrameAnalysis(Array.Empty<string>(), false, false), Place.City, T("13:05"), 7, ActiveHad: items));
        Assert.False(noPhone.IsReview);                                   // кадр сообщения: без телефона и бодикамеры
        Assert.EndsWith(Path.Combine("Предметы", "Предметы_10.11_13-00", "01 Аня"), noPhone.Directories[0]);

        var absence = new HadRef("09.11_15.11", HadKind.Absence, "Прогулы_10.11_14-00", null, "Место");
        var a = planner.Plan(new PlacementRequest(phone, Place.City, T("14:05"), 7, ActiveHad: absence));
        Assert.EndsWith(Path.Combine("Прогулы", "Прогулы_10.11_14-00"), a.Directories[0]);
    }

    [Fact]
    public void Action_shot_with_phone_is_copied_into_the_had_event()
    {
        var planner = new PlacementPlanner(_s);
        var radio = new HadRef("09.11_15.11", HadKind.Radio, "Рация_10.11_20-15", "01 Аня", "Ответ");
        var r = planner.Plan(new PlacementRequest(new FrameAnalysis(new[] { "Вы вылечили #1" }, true, true), Place.City, T("20:20"), 7, ActiveHad: radio));
        Assert.Equal(2, r.Directories.Count);
    }

    [Fact]
    public void Meta_reader_recognises_had_folders()
    {
        var path = Path.Combine(_root, "09.11_15.11", "Рация", "Рация_10.11_20-15", "01 Аня", "2026-11-10_20-20-00_Рация-Вызов_Город.png");
        var m = ShotMetaReader.Read(_root, path, _s);
        Assert.Equal(ShotKind.Had, m.Kind);
        Assert.Equal("Рация_10.11_20-15", m.SubFolder);
        Assert.Equal("Рация-Вызов", ShotMetaReader.ParseName(Path.GetFileName(path), _s).Label);
    }

    [Fact]
    public void Events_feed_the_had_counters_and_the_checklist()
    {
        var st = Store();
        var e = st.StartHad(HadKind.Radio, T("20:00"));
        st.AddHadPerson(e, "Аня", T("20:00")); st.AddHadPerson(e, "Боря", T("20:04")); st.AddHadPerson(e, "Вера", T("20:08"));
        st.EndHad(e, T("20:30"));
        st.EndHad(st.StartHad(HadKind.Absence, T("21:45"), HadRoute.Paleto), T("22:30"));
        var b = st.AddBriefing(T("14:00"), 30); b.Role = BriefingRole.Organizer;
        var b2 = st.AddBriefing(T("17:00"), 30); b2.Role = BriefingRole.Participant;
        st.Save();

        var profile = PointTable.HadDefaults().First(p => p.Name == PointTable.HadMedium);
        var state = new AppState();
        state.SetManual("09.11_15.11", PointTable.Had.Absence, 1);                  // ручной ввод строк-событий не учитывается
        var report = WeekReportBuilder.Build(_s, profile, "09.11_15.11", st.Data, state, T("23:00"));
        int N(string id) => report.Lines.First(l => l.CounterId == id).Count;
        Assert.Equal(3, N(PointTable.Had.Radio));
        Assert.Equal(1, N(PointTable.Had.Absence));
        Assert.Equal(1, N(PointTable.Had.BriefOrg));
        Assert.Equal(1, N(PointTable.Had.BriefCo));
        Assert.Equal(30 + 50 + 80 + 15, report.Lines.Where(l => l.CounterId is "had-radio" or "had-absence" or "had-brief-org" or "had-brief-co").Sum(l => l.Sum));
        Assert.True(report.Checklist.First(c => c.Title.StartsWith("Рация")).Done);
        Assert.False(report.Checklist.First(c => c.Title.StartsWith("Проверки на прогулы")).Done);   // нужно 3
    }

    [Fact]
    public void Had_events_survive_reload_and_old_ones_are_purged()
    {
        var st = Store();
        var e = st.StartHad(HadKind.Items, T("13:00"));
        st.AddHadPerson(e, "Аня", T("13:00"));
        st.SetHadReport(e, true, " https://discord.com/x ");
        st.EndHad(e, T("13:10"));
        var again = Store();
        Assert.Single(again.Data.HadEvents);
        Assert.True(again.Data.HadEvents[0].ReportPosted);
        Assert.Equal("https://discord.com/x", again.Data.HadEvents[0].ReportLink);
        Assert.Equal(0, again.PurgeOld(T("23:00"), 7));
        Assert.Equal(1, again.PurgeOld(T("23:00").AddDays(10), 7));
    }

    [Fact]
    public void Step_keys_move_the_step_and_stop_at_the_edges()
    {
        var st = Store();
        Assert.Null(st.StepActiveHad(T("20:00"), 1));               // события нет
        st.StartHad(HadKind.Radio, T("20:00"));
        Assert.Null(st.StepActiveHad(T("20:01"), -1));              // первый шаг, назад нельзя
        Assert.Equal("Вызов", st.StepActiveHad(T("20:01"), 1));
        for (int i = 0; i < 5; i++) st.StepActiveHad(T("20:02"), 1);
        Assert.Equal("Запрос отчёта", HadSteps.Label(HadKind.Radio, st.ActiveHad(T("20:02"))!.Step));
        Assert.Equal("Круг завершён", st.StepActiveHad(T("20:03"), 1));   // дальше последнего шага: круг пройден
        Assert.Equal("10-4", st.StepActiveHad(T("20:03"), -1));
    }

    [Fact]
    public void Briefing_role_is_saved_and_changed()
    {
        var st = Store();
        var b = st.AddBriefing(T("17:30"), 60, null, BriefingRole.Participant);
        Assert.Equal(BriefingRole.Participant, Store().Data.Briefings.Single().Role);
        st.UpdateBriefing(b, T("17:30"), 60, null, BriefingRole.Organizer);
        Assert.Equal(BriefingRole.Organizer, Store().Data.Briefings.Single().Role);
        st.UpdateBriefing(b, T("18:00"), 60);                       // роль не передана: прежняя
        Assert.Equal(BriefingRole.Organizer, Store().Data.Briefings.Single().Role);
        Assert.Equal(BriefingRole.None, Store().AddBriefing(T("19:30"), 30).Role);
    }

    [Fact]
    public void Tile_norms_follow_department_profile_and_active_radio_shows_people_limit()
    {
        var st = Store();
        var now = T("20:00");
        var vm = new ShotDesk.ViewModels.HadWorkVM(_s, st, new AppState(), () => now);          // средний состав: рация 3, прогулы 3
        Assert.Contains("из 3 человек", vm.Tiles[0].Progress);
        Assert.Contains("из 3", vm.Tiles[1].Progress);
        var senior = new ShotDesk.ViewModels.HadWorkVM(new Settings { RootFolder = _root, Rank = 10, Department = Department.HAD }, st, new AppState(), () => now);
        Assert.Contains("из 6 человек", senior.Tiles[0].Progress);                               // старший состав: 2 отчёта по 3 человека
        Assert.Contains("из 6", senior.Tiles[1].Progress);                                       // прогулы 6
        Assert.Contains("0/2", senior.Tiles[1].Note);                                            // по 2 раза на маршрут
        Assert.Contains("Лос-Сантос —", vm.Tiles[1].Note);                                       // средний: по одному разу

        vm.Tiles[0].StartCommand.Execute(null);
        Assert.Contains("из 5", vm.PeopleCounterText);
        Assert.Contains("не меньше 3", vm.PeopleCounterText);
        foreach (var n in new[] { "Аня", "Боря", "Вера" }) { vm.NewName = n; now = now.AddMinutes(5); vm.AddPersonCommand.Execute(null); }
        Assert.Contains("минимум набран", vm.PeopleCounterText);
        foreach (var n in new[] { "Глеб", "Дима" }) { vm.NewName = n; now = now.AddMinutes(5); vm.AddPersonCommand.Execute(null); }
        Assert.Contains("лимит достигнут", vm.PeopleCounterText);
    }

    [Fact]
    public void Work_page_runs_a_radio_event_from_start_to_report()
    {
        var st = Store();
        var now = T("20:00");
        var vm = new ShotDesk.ViewModels.HadWorkVM(_s, st, new AppState(), () => now);
        Assert.True(vm.NoActive);
        Assert.True(vm.Tiles.All(t => t.CanStart));

        vm.Tiles[0].StartCommand.Execute(null);                      // рация
        Assert.True(vm.HasActive);
        Assert.False(vm.Tiles[0].CanStart);                          // рация уже идёт
        Assert.True(vm.Tiles.Skip(1).All(t => t.CanStart));          // другие виды можно вести параллельно
        Assert.Equal(7, vm.Steps.Count);

        vm.NewName = "Аня Орлова";
        vm.AddPersonCommand.Execute(null);
        Assert.Single(vm.People);
        Assert.Equal("01 Аня Орлова", vm.People[0].Title);

        vm.NewName = "Аня орлова";
        now = T("20:01");
        vm.AddPersonCommand.Execute(null);                           // того же сотрудника повторно через час
        Assert.True(vm.HasMessage);
        Assert.Single(vm.People);

        vm.NextStepCommand.Execute(null);
        Assert.StartsWith("Шаг 2 из 7", vm.StepText);
        vm.People[0].Outcomes[0].Command.Execute(null);
        Assert.Equal(HadOutcome.Answered, st.ActiveHad(now)!.People[0].Outcome);
        Assert.True(vm.People[0].Outcomes[0].IsCurrent);

        now = T("20:20");
        Shot(st.ActiveHad(now)!, 1);
        vm.EndCommand.Execute(null);                                 // в отчёте меньше 3 человек: сначала предупреждение
        Assert.True(vm.HasActive);
        Assert.True(vm.HasMessage);
        vm.EndCommand.Execute(null);                                 // второе нажатие завершает как есть
        Assert.True(vm.NoActive);
        Assert.Single(vm.Recent);
        Assert.Contains("1 чел.", vm.Recent[0].Summary);
        Assert.Contains("1 из 3", vm.Tiles[0].Progress);
        Assert.True(vm.Tiles[0].CanStart);                           // отчёт меньше трёх человек откат не включает: рация продолжится в той же папке
        Assert.False(vm.Tiles[0].HasWait);
        Assert.Contains("продолжит", vm.Tiles[0].Note);              // подсказка: рация продолжится в той же папке

        vm.Recent[0].ReportPosted = true;
        Assert.True(Store().Data.HadEvents.Single().ReportPosted);
    }

    [Fact]
    public void Schedule_lists_had_events_and_can_end_and_remove_them()
    {
        var st = Store();
        var now = T("20:00");
        var e = st.StartHad(HadKind.Radio, now);
        st.AddHadPerson(e, "Аня", now);
        var vm = new ShotDesk.ViewModels.ScheduleVM(_s, st, new AppState(), () => now);
        Assert.True(vm.ShowHad);
        Assert.Single(vm.HadEvents);
        Assert.False(vm.HadEvents[0].CanEdit);
        Assert.Equal("идёт", vm.HadEvents[0].StatusText);

        now = T("20:10");
        Shot(e, 1);
        vm.HadEvents[0].EndCommand.Execute(null);                    // завершить
        Assert.Equal("завершено", vm.HadEvents[0].StatusText);
        vm.HadEvents[0].DeleteCommand.Execute(null);                 // убрать
        Assert.Empty(vm.HadEvents);
        Assert.Empty(Store().Data.HadEvents);
    }

    [Fact]
    public void Briefing_role_switch_maps_to_roles()
    {
        var st = Store();
        var vm = new ShotDesk.ViewModels.NewBriefingVM(_s, st, new AppState(), () => T("17:00"));
        Assert.True(vm.ShowRole);
        Assert.True(vm.IsOrganizer);                                 // по умолчанию организатор
        vm.IsOrganizer = false;
        Assert.Contains("Баллов: " + (_s.Rank >= _s.SeniorRank ? 20 : 15), vm.RoleText);
        Assert.True(vm.CanCreate);
        vm.CreateCommand.Execute(null);
        Assert.Equal(BriefingRole.Participant, st.Data.Briefings.Single().Role);
    }

    [Fact]
    public void Repeat_call_timer_counts_three_minutes_after_no_answer()
    {
        var st = Store();
        var e = st.StartHad(HadKind.Radio, T("20:00"));
        var p = st.AddHadPerson(e, "Аня", T("20:00"));
        Assert.Null(HadRules.RepeatWait(p, T("20:01")));              // результата нет
        st.SetHadOutcome(e, p, HadOutcome.NoAnswer, T("20:02"));
        var person = st.ActiveHad(T("20:02"))!.People[0];
        Assert.Equal(TimeSpan.FromMinutes(2), HadRules.RepeatWait(person, T("20:03")));
        Assert.Equal(TimeSpan.Zero, HadRules.RepeatWait(person, T("20:06")));
        st.SetHadOutcome(e, p, HadOutcome.Answered, T("20:07"));
        Assert.Null(HadRules.RepeatWait(st.ActiveHad(T("20:07"))!.People[0], T("20:08")));
    }

    [Fact]
    public void Work_page_shows_repeat_timer_and_cancels_empty_absence()
    {
        var st = Store();
        var now = T("20:00");
        var vm = new ShotDesk.ViewModels.HadWorkVM(_s, st, new AppState(), () => now);
        vm.Tiles[0].StartCommand.Execute(null);
        Assert.Contains("Сначала добавьте", vm.StepHint);
        vm.NewName = "Аня";
        vm.AddPersonCommand.Execute(null);
        vm.People[0].Outcomes[1].Command.Execute(null);               // «Не ответил»
        now = T("20:01");
        vm.Refresh(now);
        Assert.StartsWith("Повторный вызов через 2:", vm.People[0].RepeatText);
        now = T("20:04");
        vm.Refresh(now);
        Assert.Contains("Можно звать", vm.People[0].RepeatText);
        vm.EndCommand.Execute(null);                                  // меньше трёх человек: предупреждение
        vm.EndCommand.Execute(null);                                  // повторное нажатие завершает
        Assert.True(vm.NoActive);

        now = T("21:30");
        vm.Tiles[1].StartCommand.Execute(null);                       // прогулы
        Assert.True(vm.HasActive);
        now = T("21:40");
        vm.EndCommand.Execute(null);                                  // кадров нет: событие не засчитывается
        Assert.True(vm.NoActive);
        Assert.DoesNotContain(st.Data.HadEvents, x => x.Kind == HadKind.Absence);
    }

    [Fact]
    public void Briefing_rules_check_time_and_two_hour_gap()
    {
        var other = new Briefing { Name = "Б", Role = BriefingRole.Organizer, StartMsk = T("13:00"), EndMsk = T("14:00") };
        var none = new List<Briefing>();
        Assert.Single(HadRules.BriefingProblems(T("12:00"), T("13:00"), none));            // раньше 12:30
        Assert.Empty(HadRules.BriefingProblems(T("12:30"), T("13:30"), none));
        Assert.Single(HadRules.BriefingProblems(T("15:00"), T("16:00"), new[] { other }));  // после предыдущего нет 2 часов
        Assert.Empty(HadRules.BriefingProblems(T("16:00"), T("17:00"), new[] { other }));
        Assert.Single(HadRules.BriefingProblems(T("12:30"), T("13:30"), new[] { other }));  // перед следующим тоже нужна пауза
        var coOnly = new Briefing { Name = "С", Role = BriefingRole.Participant, StartMsk = T("13:00"), EndMsk = T("14:00") };
        Assert.Empty(HadRules.BriefingProblems(T("14:30"), T("15:30"), new[] { coOnly }));  // участие паузу не занимает
    }

    [Fact]
    public void Briefing_form_warns_only_for_organizers()
    {
        var st = Store();
        st.AddBriefing(T("13:00"), 60, null, BriefingRole.Organizer);
        var vm = new ShotDesk.ViewModels.NewBriefingVM(_s, st, new AppState(), () => T("14:30"));
        Assert.True(vm.HasWarning);                                    // организатор: не прошло 2 часа
        vm.IsOrganizer = false;
        Assert.False(vm.HasWarning);                                   // соучастник: правила не применяются
    }

    [Fact]
    public void Work_page_posts_briefing_report_only_after_it_ends_and_saves_weekly_flag()
    {
        var st = Store();
        var b = st.AddBriefing(T("13:00"), 60, null, BriefingRole.Organizer);
        var now = T("13:30");
        int saved = 0;
        var state = new AppState();
        var vm = new ShotDesk.ViewModels.HadWorkVM(_s, st, state, () => now, null, () => saved++);
        Assert.True(vm.HasBriefings);
        Assert.False(vm.Briefings[0].CanPost);
        vm.Briefings[0].ReportPosted = true;                            // брифинг ещё идёт: отметка не ставится
        Assert.False(st.Data.Briefings[0].ReportPosted);
        now = T("14:05");
        vm.Refresh(now);
        Assert.True(vm.Briefings[0].CanPost);
        vm.Briefings[0].ReportPosted = true;
        Assert.True(Store().Data.Briefings[0].ReportPosted);

        Assert.Contains("срок", vm.WeeklyText);
        vm.WeeklySent = true;
        Assert.True(state.IsWeeklySent("09.11_15.11"));
        Assert.Equal(1, saved);
        Assert.Equal("Недельный отчёт сдан", vm.WeeklyText);
        vm.WeeklySent = false;
        Assert.False(state.IsWeeklySent("09.11_15.11"));
    }

    [Fact]
    public void Radio_person_can_be_renamed_with_folder_and_removed_when_no_shots()
    {
        var st = Store();
        var e = st.StartHad(HadKind.Radio, T("20:00"));
        var a = st.AddHadPerson(e, "Аня", T("20:00"));
        var b = st.AddHadPerson(e, "Боря", T("20:04"));
        var dir = HadFinish.EventDir(_s, e);
        Directory.CreateDirectory(Path.Combine(dir, "01 Аня"));
        File.WriteAllBytes(Path.Combine(dir, "01 Аня", "x.png"), new byte[] { 1 });

        Assert.Null(HadFinish.RenamePerson(st, _s, e, a, "Анна"));
        Assert.True(File.Exists(Path.Combine(dir, "01 Анна", "x.png")));
        Assert.False(Directory.Exists(Path.Combine(dir, "01 Аня")));
        Assert.Equal("Анна", Store().Data.HadEvents.Single().People[0].Name);

        Assert.NotNull(HadFinish.RemovePerson(st, _s, e, a));          // есть кадры
        Assert.Null(HadFinish.RemovePerson(st, _s, e, b));             // кадров нет
        Assert.Single(Store().Data.HadEvents.Single().People);
    }

    [Fact]
    public void Removing_radio_person_renumbers_following_folders()
    {
        var st = Store();
        var e = st.StartHad(HadKind.Radio, T("20:00"));
        var a = st.AddHadPerson(e, "Аня", T("20:00"));
        st.AddHadPerson(e, "Боря", T("20:04"));
        st.AddHadPerson(e, "Вика", T("20:08"));
        var dir = HadFinish.EventDir(_s, e);
        Directory.CreateDirectory(Path.Combine(dir, "01 Аня"));
        foreach (var n in new[] { "02 Боря", "03 Вика" })
        { Directory.CreateDirectory(Path.Combine(dir, n)); File.WriteAllBytes(Path.Combine(dir, n, "x.png"), new byte[] { 1 }); }

        Assert.Null(HadFinish.RemovePerson(st, _s, e, a));
        Assert.True(File.Exists(Path.Combine(dir, "01 Боря", "x.png")));
        Assert.True(File.Exists(Path.Combine(dir, "02 Вика", "x.png")));
        Assert.False(Directory.Exists(Path.Combine(dir, "03 Вика")));
        Assert.Equal(new[] { "Боря", "Вика" }, Store().Data.HadEvents.Single().People.Select(x => x.Name).ToArray());
    }

    [Fact]
    public void Finishing_radio_drops_people_without_shots_and_empty_events()
    {
        var st = Store();
        var e = st.StartHad(HadKind.Radio, T("20:00"));
        st.AddHadPerson(e, "Аня", T("20:00"));
        st.AddHadPerson(e, "Боря", T("20:04"));
        Shot(st.ActiveHad(T("20:05"))!, 1);                           // кадры только у первого
        var note = HadFinish.Run(st, _s, e, T("20:10"));
        Assert.Contains("Боря", note);
        var done = Store().Data.HadEvents.Single();
        Assert.Equal(1, HadRules.Units(done));                        // в счёт идёт один человек
        Assert.True(done.EndedAtMsk != null);

        var e2 = st.StartHad(HadKind.Radio, T("22:00").AddDays(10));   // другая неделя: не продолжение
        st.AddHadPerson(e2, "Вика", T("22:00").AddDays(10));                      // кадров нет совсем
        Directory.CreateDirectory(HadFinish.EventDir(_s, e2));
        HadFinish.Run(st, _s, e2, T("22:10").AddDays(10));
        Assert.Single(Store().Data.HadEvents);                        // событие убрано
        Assert.False(Directory.Exists(HadFinish.EventDir(_s, e2)));   // и пустая папка тоже
    }

    [Fact]
    public void Finishing_items_without_shots_is_still_counted_and_absence_needs_shots()
    {
        var st = Store();
        var e = st.StartHad(HadKind.Items, T("13:00"));
        st.AddHadPerson(e, "Аня", T("13:00"));
        Assert.Equal("", HadFinish.Run(st, _s, e, T("13:10")));       // предметы: кадров может не быть
        Assert.Equal(1, HadRules.Units(Store().Data.HadEvents.Single()));

        var a = st.StartHad(HadKind.Absence, T("15:00"));
        HadFinish.Run(st, _s, a, T("15:20"));
        Assert.DoesNotContain(Store().Data.HadEvents, x => x.Kind == HadKind.Absence);

        var a2 = st.StartHad(HadKind.Absence, T("17:00"));
        Shot(a2, 0);
        HadFinish.Run(st, _s, a2, T("17:30"));
        Assert.Contains(Store().Data.HadEvents, x => x.Kind == HadKind.Absence);
    }
}
