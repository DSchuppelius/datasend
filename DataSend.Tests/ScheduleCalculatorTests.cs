using DataSend.Models;
using DataSend.Services;

namespace DataSend.Tests {
    [TestClass]
    public class ScheduleCalculatorTests {
        // Sonntag, 29.11.2026, 12:00
        private static readonly DateTime Now = new DateTime(2026, 11, 29, 12, 0, 0);

        [TestMethod]
        public void Daily_BeforeTime_RunsToday() {
            var schedule = new SendSchedule { Kind = ScheduleKind.Daily, Hour = 18, Minute = 30 };
            Assert.AreEqual(new DateTime(2026, 11, 29, 18, 30, 0), ScheduleCalculator.NextRun(schedule, Now));
        }

        [TestMethod]
        public void Daily_AfterTime_RunsTomorrow() {
            var schedule = new SendSchedule { Kind = ScheduleKind.Daily, Hour = 8, Minute = 0 };
            Assert.AreEqual(new DateTime(2026, 11, 30, 8, 0, 0), ScheduleCalculator.NextRun(schedule, Now));
        }

        [TestMethod]
        public void Weekly_PicksNextSelectedDay() {
            var schedule = new SendSchedule {
                Kind = ScheduleKind.Weekly, Hour = 8,
                DaysOfWeek = new List<DayOfWeek> { DayOfWeek.Wednesday, DayOfWeek.Friday }
            };
            Assert.AreEqual(new DateTime(2026, 12, 2, 8, 0, 0), ScheduleCalculator.NextRun(schedule, Now));
        }

        [TestMethod]
        public void Weekly_SameDayAlreadyPassed_RunsNextWeek() {
            var schedule = new SendSchedule { Kind = ScheduleKind.Weekly, Hour = 8, DaysOfWeek = new List<DayOfWeek> { DayOfWeek.Sunday } };
            Assert.AreEqual(new DateTime(2026, 12, 6, 8, 0, 0), ScheduleCalculator.NextRun(schedule, Now));
        }

        [TestMethod]
        public void Weekly_WithoutDays_HasNoNextRun() {
            var schedule = new SendSchedule { Kind = ScheduleKind.Weekly, DaysOfWeek = new List<DayOfWeek>() };
            Assert.IsNull(ScheduleCalculator.NextRun(schedule, Now));
        }

        [TestMethod]
        public void Monthly_FirstOfMonth() {
            var schedule = new SendSchedule { Kind = ScheduleKind.Monthly, Hour = 7, Minute = 30, DaysOfMonth = new List<int> { 1 } };
            Assert.AreEqual(new DateTime(2026, 12, 1, 7, 30, 0), ScheduleCalculator.NextRun(schedule, Now));
        }

        [TestMethod]
        public void Monthly_SeveralDays_PicksNearest() {
            var schedule = new SendSchedule { Kind = ScheduleKind.Monthly, Hour = 7, DaysOfMonth = new List<int> { 15, 30, 1 } };
            Assert.AreEqual(new DateTime(2026, 11, 30, 7, 0, 0), ScheduleCalculator.NextRun(schedule, Now));
        }

        [TestMethod]
        public void Monthly_Day31_SkipsShortMonths() {
            var schedule = new SendSchedule { Kind = ScheduleKind.Monthly, Hour = 7, DaysOfMonth = new List<int> { 31 } };
            DateTime from = new DateTime(2027, 1, 31, 8, 0, 0);
            Assert.AreEqual(new DateTime(2027, 3, 31, 7, 0, 0), ScheduleCalculator.NextRun(schedule, from));
        }

        [TestMethod]
        public void Monthly_LastDay_FollowsMonthLength() {
            var schedule = new SendSchedule { Kind = ScheduleKind.Monthly, Hour = 7, DaysOfMonth = new List<int>(), LastDayOfMonth = true };
            Assert.AreEqual(new DateTime(2026, 11, 30, 7, 0, 0), ScheduleCalculator.NextRun(schedule, Now));
            Assert.AreEqual(new DateTime(2027, 2, 28, 7, 0, 0), ScheduleCalculator.NextRun(schedule, new DateTime(2027, 2, 1)));
        }

        [TestMethod]
        public void MonthlyWeekday_ThirdFriday() {
            var schedule = new SendSchedule { Kind = ScheduleKind.MonthlyWeekday, Hour = 16, WeekOfMonth = 3, Weekday = DayOfWeek.Friday };
            // Der dritte Freitag im November 2026 (20.11.) ist vorbei.
            Assert.AreEqual(new DateTime(2026, 12, 18, 16, 0, 0), ScheduleCalculator.NextRun(schedule, Now));
        }

        [TestMethod]
        public void NthWeekday_FirstAndLast() {
            Assert.AreEqual(new DateTime(2026, 11, 2), ScheduleCalculator.NthWeekday(2026, 11, DayOfWeek.Monday, 1));
            Assert.AreEqual(new DateTime(2026, 11, 30), ScheduleCalculator.NthWeekday(2026, 11, DayOfWeek.Monday, 5));
            // Der November 2026 hat nur vier Freitage; der letzte ist der vierte.
            Assert.AreEqual(new DateTime(2026, 11, 27), ScheduleCalculator.NthWeekday(2026, 11, DayOfWeek.Friday, 5));
        }

        [TestMethod]
        public void Interval_ContinuesSeriesFromStartTime() {
            var schedule = new SendSchedule { Kind = ScheduleKind.Interval, Hour = 8, Minute = 0, IntervalMinutes = 45 };
            // 08:00, 08:45, … 11:45, 12:30
            Assert.AreEqual(new DateTime(2026, 11, 29, 12, 30, 0), ScheduleCalculator.NextRun(schedule, Now));
        }

        [TestMethod]
        public void Interval_BeforeStartTime_ContinuesYesterdaysSeries() {
            var schedule = new SendSchedule { Kind = ScheduleKind.Interval, Hour = 18, Minute = 0, IntervalMinutes = 600 };
            // Gestern 18:00 + 10 h = heute 04:00, + 10 h = heute 14:00.
            Assert.AreEqual(new DateTime(2026, 11, 29, 14, 0, 0), ScheduleCalculator.NextRun(schedule, Now));
        }

        [TestMethod]
        public void Once_InPast_HasNoNextRun() {
            var schedule = new SendSchedule { Kind = ScheduleKind.Once, OnceDate = new DateTime(2026, 11, 29), Hour = 11 };
            Assert.IsNull(ScheduleCalculator.NextRun(schedule, Now));
            schedule.Hour = 13;
            Assert.AreEqual(new DateTime(2026, 11, 29, 13, 0, 0), ScheduleCalculator.NextRun(schedule, Now));
        }

        [TestMethod]
        public void ManualLogonAndWatch_HaveNoPredictableRun() {
            foreach (ScheduleKind kind in new[] { ScheduleKind.Manual, ScheduleKind.AtLogon, ScheduleKind.Watch }) {
                Assert.IsNull(ScheduleCalculator.NextRun(new SendSchedule { Kind = kind }, Now), kind.ToString());
            }
        }

        [TestMethod]
        public void ParseDays_AcceptsCommonSeparatorsAndDropsInvalid() {
            CollectionAssert.AreEqual(new[] { 1, 15, 28 }, ScheduleCalculator.ParseDays("15, 1; 28. 0 32 abc 15"));
            Assert.AreEqual(0, ScheduleCalculator.ParseDays(null).Count);
        }

        [TestMethod]
        public void Describe_ReadsNaturally() {
            Assert.AreEqual("Täglich um 08:05", ScheduleCalculator.Describe(new SendSchedule { Kind = ScheduleKind.Daily, Hour = 8, Minute = 5 }));
            Assert.AreEqual("Monatlich am 1. und 15. um 07:30", ScheduleCalculator.Describe(
                new SendSchedule { Kind = ScheduleKind.Monthly, Hour = 7, Minute = 30, DaysOfMonth = new List<int> { 15, 1 } }));
            Assert.AreEqual("Monatlich am 3. Freitag um 16:00", ScheduleCalculator.Describe(
                new SendSchedule { Kind = ScheduleKind.MonthlyWeekday, Hour = 16, WeekOfMonth = 3, Weekday = DayOfWeek.Friday }));
            Assert.AreEqual("Mo, Fr um 09:00", ScheduleCalculator.Describe(
                new SendSchedule { Kind = ScheduleKind.Weekly, Hour = 9, DaysOfWeek = new List<DayOfWeek> { DayOfWeek.Friday, DayOfWeek.Monday } }));
            Assert.AreEqual("Alle 2 Stunden, täglich ab 06:00", ScheduleCalculator.Describe(
                new SendSchedule { Kind = ScheduleKind.Interval, Hour = 6, IntervalMinutes = 120 }));
        }
    }
}
