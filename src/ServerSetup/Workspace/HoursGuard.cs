using System.Globalization;
using SIRemote.Monitor;

namespace SIRemote.Workspace;

/// <summary>
/// Working hours (§5.6) and allowed PCs (§5.7) for every non-administrator with a rule. It computes everything in memory from
/// <see cref="DateTime.Now"/> and never does disk or registry work; it only shows a notice or signs a session off when something is
/// actually wrong. Administrators and accounts with no rule are left alone. See docs/CONTRACT-1.6-windows.md §5.6 and §5.7.
/// </summary>
internal static class HoursGuard
{
    // Per-session memory (key = session id + logon time), pruned to live sessions every tick.
    static readonly Dictionary<string, DateTime> warnedOn = new();   // date the "hours end soon" warning was shown (once per session per day)
    static readonly HashSet<string> outHandled = new();              // the end-of-day sign-out is already under way
    static readonly HashSet<string> hoursEventLogged = new();        // the "Signed out / Working hours" rule event was written
    static readonly HashSet<string> pcHandled = new();               // the "PC not allowed" sign-out is already under way

    public static void Tick(Policy p, List<Native.WtsSession> sessions, Enforcer rules)
    {
        var now = DateTime.Now;
        var live = new HashSet<string>();

        foreach (var s in sessions)
        {
            var rule = p.RuleFor(s.User);
            if (rule is null) continue;             // no rule → untouched
            if (IsAdministrator(s)) continue;       // administrators are exempt from hours and allowed PCs

            var key = KeyOf(s);
            live.Add(key);

            // Allowed PCs is the stronger limit: if the PC is not allowed, sign out and do not also apply hours.
            if (rule.Pcs.Mode == "only" && BadPc(rule, s))
            {
                if (pcHandled.Add(key))
                {
                    var pc = (s.Client ?? "").Trim();
                    rules.Event(s.User, "Sign-in", "Signed out", $"PC not allowed: {pc}");
                    if (s.State == Native.ConnectState.Active) Notices.PcNotAllowed(s.Id, pc);
                    else SessionLauncher.LogOff(s.Id);
                }
                continue;
            }

            if (rule.Hours.On) HandleHours(s, rule, rules, now, key);
        }

        Prune(live);
    }

    static void HandleHours(Native.WtsSession s, UserRule rule, Enforcer rules, DateTime now, string key)
    {
        var h = rule.Hours;
        if (!TryParseHm(h.From, out var from) || !TryParseHm(h.To, out var to) || to <= from) return; // invalid hours: do nothing

        var dayIndex = ((int)now.DayOfWeek + 6) % 7;      // Monday = 0 … Sunday = 6
        var allowedToday = dayIndex < h.Days.Length && h.Days[dayIndex];
        var tod = now.TimeOfDay;
        var allowedNow = allowedToday && tod >= from && tod < to;
        var endToday = now.Date + to;

        if (allowedNow)
        {
            var warnAt = to - TimeSpan.FromMinutes(h.WarnMinutes);
            if (tod < warnAt)
            {
                outHandled.Remove(key);                   // comfortably inside hours: reset so the end-of-day crossing re-triggers
            }
            else if (!WarnedToday(key, now) && s.State == Native.ConnectState.Active)
            {
                // "Working hours end at …" — shown once per session per day; its countdown carries the sign-out at the end.
                if (Notices.HoursWarning(s.Id, endToday))
                {
                    warnedOn[key] = now.Date;
                    outHandled.Add(key);                  // do not also show "hours over" at the boundary
                }
            }
        }
        else // outside the person's hours
        {
            if (hoursEventLogged.Add(key)) rules.Event(s.User, "Sign-in", "Signed out", "Working hours");
            if (outHandled.Add(key))                      // not already covered by a warning
            {
                if (s.State == Native.ConnectState.Active) Notices.HoursOver(s.Id, h.From, h.To, h.Days);
                else SessionLauncher.LogOff(s.Id);        // disconnected sessions are signed off at once
            }
        }
    }

    static bool WarnedToday(string key, DateTime now) => warnedOn.TryGetValue(key, out var d) && d == now.Date;

    /// <summary>
    /// 2.1: PCs by hardware identity when the rule lists some (rule.Pcs.Ids) and the session's PC is known; otherwise by the client name as before.
    /// An unknown identity (hosted link, no sign-in event, PC without hardware information) never locks anyone out.
    /// </summary>
    static bool BadPc(UserRule rule, Native.WtsSession s)
    {
        var ids = rule.Pcs.Ids;
        if (ids == null || ids.Count == 0) return BadPc(rule, s.Client);

        PcIdentity.Poke();
        var known = PcIdentity.ForSession(s.User, s.LogonTime);
        if (known != null)
        {
            foreach (var entry in ids)
                if (entry != null && string.Equals(entry.Id, known.Id, StringComparison.OrdinalIgnoreCase)) return false;
            // entries made before 2.1 are by name: a matching client name still counts
            if (rule.Pcs.Names.Count > 0 && !BadPc(rule, s.Client)) return false;
            return true;
        }

        // Identity unknown: with no names to fall back on there is nothing to judge; with names, judge by name once the sign-in event had time to arrive.
        if (rule.Pcs.Names.Count == 0) return false;
        if (s.LogonTime is { } started && (DateTime.Now - started).TotalSeconds < 45) return false;
        return BadPc(rule, s.Client);
    }

    static bool BadPc(UserRule rule, string? client)
    {
        var c = (client ?? "").Trim();
        if (c.Length == 0) return false;                  // empty client name: cannot judge → allowed
        var head = Head15(c);
        foreach (var name in rule.Pcs.Names)
            if (!string.IsNullOrWhiteSpace(name) && Head15(name.Trim()).Equals(head, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    static string Head15(string s) => s.Length <= 15 ? s : s[..15];

    static bool TryParseHm(string hm, out TimeSpan t)
    {
        if (DateTime.TryParseExact(hm, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            t = dt.TimeOfDay;
            return true;
        }
        t = default;
        return false;
    }

    static bool IsAdministrator(Native.WtsSession s)
    {
        var domain = string.IsNullOrEmpty(s.Domain) ? Environment.MachineName : s.Domain;
        return Identity.IsAdministrator(domain, s.User);
    }

    static string KeyOf(Native.WtsSession s) => $"{s.Id}:{s.LogonTime?.Ticks ?? 0}";

    static void Prune(HashSet<string> live)
    {
        foreach (var k in warnedOn.Keys.Where(k => !live.Contains(k)).ToList()) warnedOn.Remove(k);
        outHandled.RemoveWhere(k => !live.Contains(k));
        hoursEventLogged.RemoveWhere(k => !live.Contains(k));
        pcHandled.RemoveWhere(k => !live.Contains(k));
    }
}
