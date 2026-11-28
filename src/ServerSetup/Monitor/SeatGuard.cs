using System.Globalization;

namespace SIRemote.Monitor;

/// <summary>
/// 1.9: keeps the number of people signed in at one time within Policy.Seats.Max.
/// Called from Enforcer.Tick every 2 seconds. Only people with a session that is Active or Connected are counted (never a Disconnected one),
/// administrators are not counted and never signed out while ExemptAdmins is on (a person whose administrator answer is not known yet counts as an administrator),
/// and nothing happens at all while Max is 0. When too many people are signed in, only the ones who signed in last are over the limit; they get a notice,
/// and after 20 seconds, if they are still over the limit, they are signed out. See docs/CONTRACT-1.9.md section 1.2.
/// </summary>
internal static class SeatGuard
{
    /// <summary>The number of people counted at the last tick (0 when no limit is set). Read by GET /api/live.</summary>
    public static volatile int Used;

    const int WarnSeconds = 20;

    // Only the enforcement loop calls Tick, one call at a time; these need no lock.
    static readonly Dictionary<string, DateTime> FirstSeen = new(StringComparer.OrdinalIgnoreCase);   // person -> when the monitor first saw them (fallback order)
    static readonly Dictionary<string, DateTime> Deadlines = new(StringComparer.OrdinalIgnoreCase);   // person -> when they will be signed out

    sealed class Person
    {
        public string Key = "";
        public string Name = "";
        public DateTime Since;
        public readonly List<Native.WtsSession> Sessions = new();
    }

    public static void Tick(Policy p, List<Native.WtsSession> sessions, Enforcer rules)
    {
        var max = p.Seats.Max;
        if (max <= 0)
        {
            Used = 0;
            Deadlines.Clear();
            FirstSeen.Clear();
            return;
        }

        var now = DateTime.Now;
        var exempt = p.Seats.ExemptAdmins;
        var people = new Dictionary<string, Person>(StringComparer.OrdinalIgnoreCase);
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var s in sessions)
        {
            if (s.Id < 1) continue;
            if (s.State != Native.ConnectState.Active && s.State != Native.ConnectState.Connected) continue;
            if (string.IsNullOrEmpty(s.User)) continue;
            if (string.Equals(s.Station, "services", StringComparison.OrdinalIgnoreCase)) continue;

            var key = (string.IsNullOrEmpty(s.Domain) ? "" : s.Domain + "\\") + s.User;
            present.Add(key);
            if (!FirstSeen.ContainsKey(key)) FirstSeen[key] = now;
            if (exempt && Identity.AdminIfKnown(s.Domain, s.User) != false) continue;   // administrator, or not known yet: not counted, never signed out

            if (!people.TryGetValue(key, out var person))
            {
                person = new Person { Key = key, Name = s.User, Since = DateTime.MaxValue };
                people[key] = person;
            }
            person.Sessions.Add(s);
            var when = s.LogonTime ?? FirstSeen[key];
            if (when < person.Since) person.Since = when;
        }

        // forget people who are gone
        foreach (var k in FirstSeen.Keys.Where(k => !present.Contains(k)).ToList()) FirstSeen.Remove(k);

        Used = people.Count;
        var over = people.Count - max;
        if (over <= 0)
        {
            Deadlines.Clear();
            return;
        }

        // the people who signed in last are over the limit; no more of them than needed to get back to Max
        var overLimit = people.Values
            .OrderByDescending(x => x.Since)
            .ThenByDescending(x => x.Sessions.Max(y => y.Id))
            .Take(over)
            .ToList();
        var overKeys = new HashSet<string>(overLimit.Select(x => x.Key), StringComparer.OrdinalIgnoreCase);
        foreach (var k in Deadlines.Keys.Where(k => !overKeys.Contains(k)).ToList()) Deadlines.Remove(k);

        foreach (var person in overLimit)
        {
            if (!Deadlines.TryGetValue(person.Key, out var deadline))
            {
                Deadlines[person.Key] = now.AddSeconds(WarnSeconds);
                var text = (max == 1 ? "1 person is" : max.ToString(CultureInfo.InvariantCulture) + " people are")
                    + " already signed in. You will be signed out in " + WarnSeconds.ToString(CultureInfo.InvariantCulture)
                    + " seconds. Please try again in a few minutes.";
                foreach (var s in person.Sessions) Warn(s.Id, text);
                Log.Write($"seat limit {max} reached: {person.Name} will be signed out in {WarnSeconds} seconds");
                rules.Event(person.Name, "Seat limit", "Warned", $"This server is full ({max} at one time). The newest sign-in will be signed out.");
                continue;
            }
            if (now < deadline) continue;

            var done = false;
            foreach (var s in person.Sessions) if (SessionTools.LogOff(s.Id)) done = true;
            Deadlines.Remove(person.Key);
            if (done)
            {
                Log.Write($"seat limit {max}: {person.Name} was signed out");
                rules.Event(person.Name, "Seat limit", "Signed out", $"This server is full ({max} at one time).");
            }
        }
    }

    static void Warn(int sessionId, string text)
    {
        try
        {
            if (Workspace.Notices.Info(sessionId, "This server is full", text)) return;
        }
        catch (Exception e) { Log.Write($"seat notice failed: {e.Message}"); }
        SessionTools.ShowMessage(sessionId, "SI Remote: This server is full", text);
    }
}
