using System;
using System.Collections.Generic;
using System.Globalization;

namespace CalDavService;

/// <summary>
/// RRULE 展开（2026-11-28 从 C++ 日历壳项目 calendar.cpp:ExpandRRule 移植）。
///
/// 为什么不用 Ical.Net 的 GetOccurrences：v5 的 (CalDateTime, EvaluationOptions) 流式枚举在
/// 群晖返回的事件上实测只出首日（14 个资源仍回 14 条），而日历壳那套 C++ 实现在真机上跑了几个月，
/// 语义已验证。所以照抄它的规则：
///   FREQ=DAILY/WEEKLY/MONTHLY/YEARLY + INTERVAL + BYMONTH(,list) +
///   BYMONTHDAY(,list, 支持负数=月末倒数) + BYDAY(,list, 支持 ±n 前缀) + UNTIL + COUNT
/// 窗口固定 [今天-730, 今天+730]（日历壳口径，回复发实例、滤掉 UNTIL=1991 这类远古历史）。
/// 上限 5000 个周期，防异常 RRULE 死循环。
/// </summary>
public static class RruleExpander
{
    /// <summary>把 (起始日, RRULE) 展开成 yyyyMMdd 整数列表（升序、去重、含起始日本身，若在窗口内）。</summary>
    public static List<int> Expand(int startYmd, string rrule)
    {
        return Expand(startYmd, rrule, DateTime.Today);
    }

    public static List<int> Expand(int startYmd, string rrule, DateTime today)
    {
        var result = new List<int>();
        if (string.IsNullOrWhiteSpace(rrule))
        {
            result.Add(startYmd);
            return result;
        }

        int lowerYmd = ToYmd(today.AddDays(-730));
        int upperYmd = ToYmd(today.AddDays(730));
        if (startYmd >= lowerYmd) result.Add(startYmd);

        // ---- 解析 RRULE ----
        string freq = "DAILY";
        int interval = 1, until = 0, count = 0;
        var byMonth = new List<int>();
        var byMonthDay = new List<int>();          // 允许负数（月末倒数）
        var byDay = new List<KeyValuePair<int, int>>();  // (0=周日..6=周六, nth)

        foreach (string kv in rrule.Split(';'))
        {
            int eq = kv.IndexOf('=');
            if (eq <= 0) continue;
            string k = kv.Substring(0, eq).Trim().ToUpperInvariant();
            string v = kv.Substring(eq + 1).Trim();
            switch (k)
            {
                case "FREQ": freq = v.ToUpperInvariant(); break;
                case "INTERVAL": int.TryParse(v, out interval); if (interval < 1) interval = 1; break;
                case "UNTIL":
                    {
                        var digits = new string(Array.FindAll(v.ToCharArray(), char.IsDigit));
                        if (digits.Length >= 8) int.TryParse(digits.Substring(0, 8), out until);
                        break;
                    }
                case "COUNT": int.TryParse(v, out count); break;
                case "BYMONTH":
                case "BYMONTHDAY":
                    {
                        var dst = k == "BYMONTH" ? byMonth : byMonthDay;
                        foreach (string part in v.Split(','))
                        {
                            int n;
                            if (int.TryParse(part.Trim(), out n)) dst.Add(n);
                        }
                        break;
                    }
                case "BYDAY":
                    {
                        foreach (string token in v.Split(','))
                        {
                            string tok = token.Trim();
                            int nth = 0, di = 0;
                            while (di < tok.Length && (tok[di] == '+' || tok[di] == '-' || char.IsDigit(tok[di]))) di++;
                            if (di > 0) int.TryParse(tok.Substring(0, di), out nth);
                            if (di < tok.Length) tok = tok.Substring(di);
                            int wd = WeekdayOf(tok);
                            if (wd >= 0) byDay.Add(new KeyValuePair<int, int>(wd, nth));
                        }
                        break;
                    }
            }
        }

        // ---- 展开 ----
        int y0 = startYmd / 10000, m0 = (startYmd / 100) % 100, d0 = startYmd % 100;
        int cy = y0, cm = m0, cd = d0;
        int generated = (startYmd >= lowerYmd) ? 1 : 0;   // COUNT 语义含首日

        for (int guard = 0; guard < 5000; guard++)
        {
            var cands = new List<int>();
            if (freq == "DAILY")
            {
                cands.Add(cy * 10000 + cm * 100 + cd);
                AddDays(ref cy, ref cm, ref cd, interval);
            }
            else if (freq == "WEEKLY")
            {
                int dow = (int)new DateTime(cy, cm, cd).DayOfWeek;
                int back = (dow == 0) ? 6 : dow - 1;      // 该周周一
                int wy = cy, wm = cm, wd0 = cd;
                AddDays(ref wy, ref wm, ref wd0, -back);
                if (byDay.Count > 0)
                {
                    foreach (var bd in byDay)
                    {
                        int baseDow = (int)new DateTime(wy, wm, wd0).DayOfWeek;
                        int adv = ((bd.Key - baseDow) + 7) % 7;
                        int ay = wy, am = wm, ad = wd0;
                        AddDays(ref ay, ref am, ref ad, adv);
                        cands.Add(ay * 10000 + am * 100 + ad);
                    }
                }
                else
                {
                    cands.Add(cy * 10000 + cm * 100 + cd);
                }
                AddDays(ref cy, ref cm, ref cd, 7 * interval);
            }
            else if (freq == "MONTHLY")
            {
                int dim = DaysInMonth(cy, cm);
                if (byMonthDay.Count > 0)
                {
                    foreach (int bd in byMonthDay)
                    {
                        int day = (bd > 0) ? bd : dim + bd + 1;
                        if (day >= 1 && day <= dim) cands.Add(cy * 10000 + cm * 100 + day);
                    }
                }
                else if (byDay.Count > 0)
                {
                    foreach (var bd in byDay) AddByDayInMonth(cands, cy, cm, dim, bd.Key, bd.Value);
                }
                else
                {
                    cands.Add(cy * 10000 + cm * 100 + Math.Min(d0, dim));
                }
                cm += interval;
                while (cm > 12) { cm -= 12; cy++; }
            }
            else if (freq == "YEARLY")
            {
                var months = byMonth.Count == 0 ? new List<int> { m0 } : byMonth;
                foreach (int mo in months)
                {
                    int dim = DaysInMonth(cy, mo);
                    if (byMonthDay.Count > 0)
                    {
                        foreach (int bd in byMonthDay)
                        {
                            int day = (bd > 0) ? bd : dim + bd + 1;
                            if (day >= 1 && day <= dim) cands.Add(cy * 10000 + mo * 100 + day);
                        }
                    }
                    else if (byDay.Count > 0)
                    {
                        foreach (var bd in byDay) AddByDayInMonth(cands, cy, mo, dim, bd.Key, bd.Value);
                    }
                    else
                    {
                        cands.Add(cy * 10000 + mo * 100 + Math.Min(d0, dim));
                    }
                }
                cy += interval;
            }
            else
            {
                break;   // 未知 FREQ：只保留首日
            }

            cands.Sort();
            int last = -1;
            foreach (int cand in cands)
            {
                if (cand == last) continue;
                last = cand;
                if (cand <= startYmd) continue;       // 首日已加
                if (cand < lowerYmd) continue;        // 远古历史实例
                if (until != 0 && cand > until) return result;
                if (cand > upperYmd) return result;
                result.Add(cand);
            }
            generated++;
            if (count > 0 && generated >= count) break;
        }
        return result;
    }

    private static void AddByDayInMonth(List<int> cands, int y, int m, int dim, int wd, int nth)
    {
        int firstDow = (int)new DateTime(y, m, 1).DayOfWeek;
        int lastDow = (int)new DateTime(y, m, dim).DayOfWeek;
        if (nth > 0)
        {
            int adv = ((wd - firstDow) + 7) % 7;
            int day = 1 + adv + (nth - 1) * 7;
            if (day <= dim) cands.Add(y * 10000 + m * 100 + day);
        }
        else if (nth < 0)
        {
            int backd = ((lastDow - wd) + 7) % 7;
            int day = dim - backd - (-nth - 1) * 7;
            if (day >= 1) cands.Add(y * 10000 + m * 100 + day);
        }
        else
        {
            int adv = ((wd - firstDow) + 7) % 7;
            for (int day = 1 + adv; day <= dim; day += 7) cands.Add(y * 10000 + m * 100 + day);
        }
    }

    private static int WeekdayOf(string token)
    {
        switch (token)
        {
            case "SU": return 0;
            case "MO": return 1;
            case "TU": return 2;
            case "WE": return 3;
            case "TH": return 4;
            case "FR": return 5;
            case "SA": return 6;
        }
        return -1;
    }

    private static int DaysInMonth(int y, int m)
    {
        return DateTime.DaysInMonth(y, m);
    }

    private static void AddDays(ref int y, ref int m, ref int d, int days)
    {
        var dt = new DateTime(y, m, d).AddDays(days);
        y = dt.Year; m = dt.Month; d = dt.Day;
    }

    private static int ToYmd(DateTime dt)
    {
        return dt.Year * 10000 + dt.Month * 100 + dt.Day;
    }

    /// <summary>yyyyMMdd → DateTime。</summary>
    public static DateTime FromYmd(int ymd)
    {
        int y = ymd / 10000, m = (ymd / 100) % 100, d = ymd % 100;
        return new DateTime(y, m, Math.Min(d, DateTime.DaysInMonth(y, m)));
    }
}
