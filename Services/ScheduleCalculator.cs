using System.Globalization;
using DataSend.Models;

namespace DataSend.Services {
    /// <summary>Berechnet den nächsten Lauf eines Zeitplans und beschreibt ihn in Worten.</summary>
    public static class ScheduleCalculator {
        // Montag zuerst, wie in der Oberfläche.
        public static readonly DayOfWeek[] WeekOrder = {
            DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday,
            DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday
        };

        /// <summary>
        /// Der nächste Lauf nach <paramref name="from"/>; <c>null</c>, wenn sich keiner vorhersagen
        /// lässt (von Hand, bei Anmeldung, einmaliger Termin vorbei).
        /// </summary>
        public static DateTime? NextRun(SendSchedule schedule, DateTime from) {
            TimeSpan time = new TimeSpan(Clamp(schedule.Hour, 0, 23), Clamp(schedule.Minute, 0, 59), 0);

            switch (schedule.Kind) {
                case ScheduleKind.Once: {
                    DateTime at = schedule.OnceDate.Date + time;
                    return at > from ? at : null;
                }
                case ScheduleKind.Interval: {
                    int interval = Math.Max(1, schedule.IntervalMinutes);
                    // Die Reihe beginnt jeden Tag neu zur Startzeit.
                    DateTime start = from.Date + time;
                    if (start > from) {
                        start = start.AddDays(-1);
                    }
                    long steps = (long)Math.Floor((from - start).TotalMinutes / interval) + 1;
                    DateTime next = start.AddMinutes(steps * interval);
                    DateTime nextStart = start.AddDays(1);
                    return next < nextStart ? next : nextStart;
                }
                case ScheduleKind.Daily: {
                    DateTime at = from.Date + time;
                    return at > from ? at : at.AddDays(1);
                }
                case ScheduleKind.Weekly: {
                    if (schedule.DaysOfWeek.Count == 0) {
                        return null;
                    }
                    for (int offset = 0; offset <= 7; offset++) {
                        DateTime at = from.Date.AddDays(offset) + time;
                        if (at > from && schedule.DaysOfWeek.Contains(at.DayOfWeek)) {
                            return at;
                        }
                    }
                    return null;
                }
                case ScheduleKind.Monthly: {
                    var month = new DateTime(from.Year, from.Month, 1);
                    for (int i = 0; i < 48; i++, month = month.AddMonths(1)) {
                        int daysInMonth = DateTime.DaysInMonth(month.Year, month.Month);
                        var days = new SortedSet<int>(schedule.DaysOfMonth.Where(d => d >= 1 && d <= daysInMonth));
                        if (schedule.LastDayOfMonth) {
                            days.Add(daysInMonth);
                        }
                        foreach (int day in days) {
                            DateTime at = new DateTime(month.Year, month.Month, day) + time;
                            if (at > from) {
                                return at;
                            }
                        }
                    }
                    return null;
                }
                case ScheduleKind.MonthlyWeekday: {
                    var month = new DateTime(from.Year, from.Month, 1);
                    for (int i = 0; i < 48; i++, month = month.AddMonths(1)) {
                        DateTime at = NthWeekday(month.Year, month.Month, schedule.Weekday, schedule.WeekOfMonth) + time;
                        if (at > from) {
                            return at;
                        }
                    }
                    return null;
                }
                default:
                    return null;
            }
        }

        /// <summary>
        /// Der n-te angegebene Wochentag eines Monats; <paramref name="week"/> ab 5 meint den letzten.
        /// </summary>
        public static DateTime NthWeekday(int year, int month, DayOfWeek weekday, int week) {
            var first = new DateTime(year, month, 1);
            int offset = ((int)weekday - (int)first.DayOfWeek + 7) % 7;
            DateTime firstMatch = first.AddDays(offset);
            if (week >= 5) {
                DateTime last = firstMatch.AddDays(28);
                return last.Month == month ? last : firstMatch.AddDays(21);
            }
            return firstMatch.AddDays(7 * (Clamp(week, 1, 4) - 1));
        }

        /// <summary>Tage des Monats als sortierte, bereinigte Liste (1 bis 31, ohne Doppelte).</summary>
        public static List<int> NormalizeDays(IEnumerable<int> days) {
            return days.Where(d => d >= 1 && d <= 31).Distinct().OrderBy(d => d).ToList();
        }

        /// <summary>Liest eine Eingabe wie "1, 15; 28" als Tage des Monats.</summary>
        public static List<int> ParseDays(string? text) {
            var days = new List<int>();
            foreach (string part in (text ?? string.Empty).Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)) {
                if (int.TryParse(part.TrimEnd('.'), NumberStyles.None, CultureInfo.InvariantCulture, out int day)) {
                    days.Add(day);
                }
            }
            return NormalizeDays(days);
        }

        // Zusammengesetzte Sätze lassen sich nicht Wort für Wort übersetzen; Englisch hat deshalb eine eigene Fassung.
        private static string DescribeEnglish(SendSchedule schedule, string time) {
            CultureInfo english = CultureInfo.GetCultureInfo("en-US");
            switch (schedule.Kind) {
                case ScheduleKind.Manual:
                    return "Manual only";
                case ScheduleKind.Once:
                    return $"Once on {schedule.OnceDate:dd.MM.yyyy} at {time}";
                case ScheduleKind.Interval: {
                    int minutes = Math.Max(1, schedule.IntervalMinutes);
                    string every = minutes % 60 != 0 ? $"Every {minutes} minutes" : minutes == 60 ? "Hourly" : $"Every {minutes / 60} hours";
                    return $"{every}, daily from {time}";
                }
                case ScheduleKind.Daily:
                    return $"Daily at {time}";
                case ScheduleKind.Weekly: {
                    var names = WeekOrder.Where(schedule.DaysOfWeek.Contains).Select(ShortName).ToList();
                    return names.Count == 0 ? "Weekly (no day selected)" : $"{string.Join(", ", names)} at {time}";
                }
                case ScheduleKind.Monthly: {
                    var parts = NormalizeDays(schedule.DaysOfMonth).Select(d => "day " + d).ToList();
                    if (schedule.LastDayOfMonth) {
                        parts.Add("the last day");
                    }
                    string days = parts.Count <= 1 ? string.Concat(parts) : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[parts.Count - 1];
                    return parts.Count == 0 ? "Monthly (no day selected)" : $"Monthly on {days} at {time}";
                }
                case ScheduleKind.MonthlyWeekday: {
                    string[] ordinals = { "first", "second", "third", "fourth" };
                    string week = schedule.WeekOfMonth >= 5 ? "last" : ordinals[Clamp(schedule.WeekOfMonth, 1, 4) - 1];
                    return $"Monthly on the {week} {english.DateTimeFormat.GetDayName(schedule.Weekday)} at {time}";
                }
                case ScheduleKind.AtLogon:
                    return "At sign-in";
                case ScheduleKind.Watch:
                    return "Folder watch";
                default:
                    return string.Empty;
            }
        }

        public static string Describe(SendSchedule schedule) {
            string time = $"{Clamp(schedule.Hour, 0, 23):00}:{Clamp(schedule.Minute, 0, 59):00}";
            if (L.English) {
                return DescribeEnglish(schedule, time);
            }
            switch (schedule.Kind) {
                case ScheduleKind.Manual:
                    return "Nur von Hand";
                case ScheduleKind.Once:
                    return $"Einmalig am {schedule.OnceDate:dd.MM.yyyy} um {time}";
                case ScheduleKind.Interval:
                    return $"{DescribeInterval(schedule.IntervalMinutes)}, täglich ab {time}";
                case ScheduleKind.Daily:
                    return $"Täglich um {time}";
                case ScheduleKind.Weekly: {
                    var names = WeekOrder.Where(schedule.DaysOfWeek.Contains).Select(ShortName).ToList();
                    return names.Count == 0 ? "Wöchentlich (kein Tag gewählt)" : $"{string.Join(", ", names)} um {time}";
                }
                case ScheduleKind.Monthly: {
                    var parts = NormalizeDays(schedule.DaysOfMonth).Select(d => d + ".").ToList();
                    if (schedule.LastDayOfMonth) {
                        parts.Add("letzten Tag");
                    }
                    return parts.Count == 0 ? "Monatlich (kein Tag gewählt)" : $"Monatlich am {JoinWithAnd(parts)} um {time}";
                }
                case ScheduleKind.MonthlyWeekday: {
                    string week = schedule.WeekOfMonth >= 5 ? "letzten" : Clamp(schedule.WeekOfMonth, 1, 4) + ".";
                    string day = CultureInfo.GetCultureInfo("de-DE").DateTimeFormat.GetDayName(schedule.Weekday);
                    return $"Monatlich am {week} {day} um {time}";
                }
                case ScheduleKind.AtLogon:
                    return "Bei Anmeldung";
                case ScheduleKind.Watch:
                    return "Ordnerüberwachung";
                default:
                    return string.Empty;
            }
        }

        /// <summary>Zeitpunkt in Kurzform relativ zu heute, z. B. "heute 18:00" oder "Mo 03.11. 08:00".</summary>
        public static string FormatWhen(DateTime? when, DateTime now) {
            if (!when.HasValue) {
                return "–";
            }
            DateTime value = when.Value;
            if (value.Date == now.Date) {
                return $"{(L.English ? "today" : "heute")} {value:HH:mm}";
            }
            if (value.Date == now.Date.AddDays(1)) {
                return $"{(L.English ? "tomorrow" : "morgen")} {value:HH:mm}";
            }
            if (value.Date == now.Date.AddDays(-1)) {
                return $"{(L.English ? "yesterday" : "gestern")} {value:HH:mm}";
            }
            return $"{ShortName(value.DayOfWeek)} {value:dd.MM.yyyy HH:mm}";
        }

        public static string ShortName(DayOfWeek day) {
            string name = CultureInfo.GetCultureInfo(L.English ? "en-US" : "de-DE").DateTimeFormat.GetAbbreviatedDayName(day);
            return name.TrimEnd('.');
        }

        private static string JoinWithAnd(List<string> parts) {
            return parts.Count <= 1
                ? string.Concat(parts)
                : string.Join(", ", parts.Take(parts.Count - 1)) + " und " + parts[parts.Count - 1];
        }

        private static string DescribeInterval(int minutes) {
            minutes = Math.Max(1, minutes);
            if (minutes % 60 == 0) {
                int hours = minutes / 60;
                return hours == 1 ? "Stündlich" : $"Alle {hours} Stunden";
            }
            return $"Alle {minutes} Minuten";
        }

        private static int Clamp(int value, int min, int max) {
            return Math.Max(min, Math.Min(max, value));
        }
    }
}
