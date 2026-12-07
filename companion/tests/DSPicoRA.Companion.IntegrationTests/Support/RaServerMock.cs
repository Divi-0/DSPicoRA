using System.Collections.Specialized;
using System.Web;
using System.Text.RegularExpressions;
using WireMock.Logging;
using WireMock.Matchers;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace DSPicoRA.Companion.IntegrationTests.Support;

/// <summary>
/// The RetroAchievements server, on a local port (WireMock). rc_client posts every call to <c>/dorequest.php</c> with
/// the call's name in the form field <c>r</c>; each <c>Given…</c> stubs one call. Anything not stubbed gets WireMock's
/// 404, badge downloads included (so the companion's badge cache on disk is never written by a test).
/// </summary>
public sealed class RaServerMock : IDisposable
{
    public const string DoRequest = "/dorequest.php";

    // started and stopped on the thread pool: the tests run on Avalonia's headless UI thread, and WireMock's host
    // blocks on async work that would wait for that thread (stopping it there never returns)
    private readonly WireMockServer _server = Task.Run(() => WireMockServer.Start()).GetAwaiter().GetResult();

    /// <summary>The value for CompanionSettings.Host: <c>http://localhost:port</c>.</summary>
    public string Url => _server.Url!;

    public void Dispose() => Task.Run(_server.Dispose).GetAwaiter().GetResult();

    // ---------------- stubs

    /// <summary>
    /// A post to dorequest.php whose form has all of <paramref name="fields"/> (<c>"r=login2"</c>, <c>"a=101"</c>), among
    /// whatever else it carries; <c>"!u"</c> means the form has no field <c>u</c>. (WireMock's FormUrlEncodedMatcher wants
    /// the whole form, so: one lookahead per field.)
    /// </summary>
    private static IRequestBuilder Call(params string[] fields) => Request.Create()
        .WithPath(DoRequest)
        .UsingPost()
        .WithBody(new RegexMatcher("^" + string.Concat(fields.Select(f => f.StartsWith('!')
            ? $"(?!(?:.*&)?{Regex.Escape(f[1..])}=)"
            : $"(?=(?:.*&)?{Regex.Escape(f)}(?:&|$))"))));

    private static IResponseBuilder Json(string body, int status = 200) => Response.Create()
        .WithStatusCode(status)
        .WithHeader("Content-Type", "application/json")
        .WithBody(body);

    public RaServerMock GivenLogin(string user, string password, string token = "tok123", uint score = 0, uint softcoreScore = 7)
    {
        _server.Given(Call("r=login2", $"u={user}", $"p={password}")).RespondWith(Json($$"""
            {"Success":true,"User":"{{user}}","Token":"{{token}}","Score":{{score}},"SoftcoreScore":{{softcoreScore}},
             "Messages":0,"Permissions":1,"AccountType":"Registered"}
            """));
        return this;
    }

    /// <summary>A login with a saved token (login2 with <c>t=</c>, no password), answered after <paramref name="delay"/>.</summary>
    public RaServerMock GivenTokenLogin(string user, string token, uint score = 0, uint softcoreScore = 7, TimeSpan? delay = null)
    {
        var answer = Json($$"""
            {"Success":true,"User":"{{user}}","Token":"{{token}}","Score":{{score}},"SoftcoreScore":{{softcoreScore}},
             "Messages":0,"Permissions":1,"AccountType":"Registered"}
            """);
        // WireMock refuses a delay of zero
        _server.Given(Call("r=login2", $"u={user}", $"t={token}")).RespondWith(delay is { } d ? answer.WithDelay(d) : answer);
        return this;
    }

    /// <summary>The server refuses a saved token: 401 with <paramref name="code"/> ("expired_token" when it ran out,
    /// "invalid_credentials" after a password change).</summary>
    public RaServerMock GivenTokenLoginRejected(string code)
    {
        _server.Given(Call("r=login2", "!p")).RespondWith(Json($$"""
            {"Success":false,"Status":401,"Code":"{{code}}","Error":"The access token is no longer valid."}
            """, 401));
        return this;
    }

    /// <summary>Every login meets an outage (503): the server can't be reached.</summary>
    public RaServerMock GivenLoginServerDown()
    {
        _server.Given(Call("r=login2"))
            .RespondWith(Response.Create().WithStatusCode(503).WithBody("Service Unavailable"));
        return this;
    }

    /// <summary>Logins with a saved token meet an outage (503) after <paramref name="delay"/>; password logins are
    /// answered as set up elsewhere.</summary>
    public RaServerMock GivenTokenLoginServerDown(TimeSpan delay)
    {
        _server.Given(Call("r=login2", "!p"))
            .RespondWith(Response.Create().WithStatusCode(503).WithBody("Service Unavailable").WithDelay(delay));
        return this;
    }

    /// <summary>The server's answer to a wrong password: 401 with its reason.</summary>
    public RaServerMock GivenLoginRejected(string error)
    {
        _server.Given(Call("r=login2")).RespondWith(Json($$"""
            {"Success":false,"Status":401,"Code":"invalid_credentials","Error":"{{error}}"}
            """, 401));
        return this;
    }

    /// <summary>
    /// The set for a hash, the session start, and the calls a running session makes on the side. The session start
    /// reports the user's earlier unlocks: <paramref name="casualUnlocks"/> in Casual only, <paramref name="hardcoreUnlocks"/>
    /// in hardcore (rc_client counts those in both modes).
    /// </summary>
    public RaServerMock GivenGame(string hash, string setJson, uint[]? casualUnlocks = null, uint[]? hardcoreUnlocks = null)
    {
        static string Unlocks(uint[]? ids) => string.Join(",", (ids ?? []).Select(id => $$"""{"ID":{{id}},"When":1764000000}"""));
        _server.Given(Call("r=achievementsets", $"m={hash}")).RespondWith(Json(setJson));
        _server.Given(Call("r=startsession")).RespondWith(Json(
            $$"""{"Success":true,"Unlocks":[{{Unlocks(casualUnlocks)}}],"HardcoreUnlocks":[{{Unlocks(hardcoreUnlocks)}}]}"""));
        _server.Given(Call("r=ping")).RespondWith(Json("""{"Success":true}"""));
        // the "x of y players unlocked it" column (UnlockCounts)
        _server.Given(Call("r=achievementwondata")).RespondWith(Json(
            """{"Success":true,"Response":{"NumEarned":1,"NumEarnedHardcore":0,"TotalPlayers":42,"RecentWinner":[]}}"""));
        return this;
    }

    /// <summary>Every request for the set meets an outage (503).</summary>
    public RaServerMock GivenSetServerDown(string hash)
    {
        _server.Given(Call("r=achievementsets", $"m={hash}"))
            .RespondWith(Response.Create().WithStatusCode(503).WithBody("Service Unavailable"));
        return this;
    }

    /// <summary>The first <paramref name="outages"/> requests for the set meet an outage (503); the ones after them get
    /// the set, with the rest of <see cref="GivenGame"/>.</summary>
    public RaServerMock GivenGameAfterOutages(string hash, string setJson, int outages)
    {
        GivenGame(hash, setJson);
        const string scenario = "set-outage";
        for (int i = 0; i < outages; i++)
        {
            // ahead of GivenGame's stub (lower runs first) while the scenario is in this mapping's state
            var outage = _server.Given(Call("r=achievementsets", $"m={hash}")).AtPriority(-1).InScenario(scenario);
            if (i > 0)
                outage = outage.WhenStateIs($"outage{i}");
            outage.WillSetStateTo($"outage{i + 1}")
                .RespondWith(Response.Create().WithStatusCode(503).WithBody("Service Unavailable"));
        }
        return this;
    }

    /// <param name="achievementsRemaining">What the server says is left of the achievement's set: 0 makes rc_client
    /// raise the set's completion (the game's for the core set, the subset's for a subset).</param>
    public RaServerMock GivenUnlockAccepted(uint achievementId, uint softcoreScore = 12, uint achievementsRemaining = 1)
    {
        _server.Given(Call("r=awardachievement", $"a={achievementId}"))
            .RespondWith(AwardOk(achievementId, softcoreScore, achievementsRemaining));
        return this;
    }

    /// <summary>The server takes the request and says no (an achievement it no longer has active, say).</summary>
    public RaServerMock GivenUnlockRejected(uint achievementId, string error)
    {
        _server.Given(Call("r=awardachievement", $"a={achievementId}"))
            .RespondWith(Json($$"""{"Success":false,"Error":"{{error}}"}"""));
        return this;
    }

    /// <summary>The first try of an unlock meets an outage (503); every try after it goes through.</summary>
    public RaServerMock GivenUnlockAfterOneOutage(uint achievementId)
    {
        string scenario = $"award-{achievementId}";
        _server.Given(Call("r=awardachievement", $"a={achievementId}"))
            .InScenario(scenario).WillSetStateTo("back")
            .RespondWith(Response.Create().WithStatusCode(503).WithBody("Service Unavailable"));
        _server.Given(Call("r=awardachievement", $"a={achievementId}"))
            .InScenario(scenario).WhenStateIs("back")
            .RespondWith(AwardOk(achievementId, 12));
        return this;
    }

    /// <summary>Every try of an unlock meets an outage (503): rc_client keeps it and tries again, the unlock stays on its way.</summary>
    public RaServerMock GivenUnlockServerDown(uint achievementId)
    {
        _server.Given(Call("r=awardachievement", $"a={achievementId}"))
            .RespondWith(Response.Create().WithStatusCode(503).WithBody("Service Unavailable"));
        return this;
    }

    private static IResponseBuilder AwardOk(uint achievementId, uint softcoreScore, uint achievementsRemaining = 1) => Json($$"""
        {"Success":true,"Score":0,"SoftcoreScore":{{softcoreScore}},"AchievementID":{{achievementId}},"AchievementsRemaining":{{achievementsRemaining}}}
        """);

    /// <summary>One row of a leaderboard (the score in the board's own unit: frames for TIME).</summary>
    public sealed record LeaderboardEntry(string User, uint Rank, int Score, long Submitted);

    /// <summary>The board's entries from the top (<c>r=lbinfo</c> without a user, whatever offset and count).</summary>
    public RaServerMock GivenLeaderboardEntries(uint leaderboardId, uint totalEntries, params LeaderboardEntry[] entries)
    {
        _server.Given(Call("r=lbinfo", $"i={leaderboardId}", "!u")).RespondWith(Json(LbInfo(leaderboardId, totalEntries, entries)));
        return this;
    }

    /// <summary>The board's entries around a user (<c>r=lbinfo</c> with <c>u</c>).</summary>
    public RaServerMock GivenLeaderboardEntriesAroundUser(uint leaderboardId, string user, uint totalEntries,
        params LeaderboardEntry[] entries)
    {
        _server.Given(Call("r=lbinfo", $"i={leaderboardId}", $"u={user}")).RespondWith(Json(LbInfo(leaderboardId, totalEntries, entries)));
        return this;
    }

    private static string LbInfo(uint leaderboardId, uint totalEntries, LeaderboardEntry[] entries)
    {
        string rows = string.Join(",", entries.Select(e =>
            $$"""{"User":"{{e.User}}","Rank":{{e.Rank}},"Index":{{e.Rank}},"Score":{{e.Score}},"DateSubmitted":{{e.Submitted}}}"""));
        return $$$"""
            {"Success":true,"LeaderboardData":{"LBID":{{{leaderboardId}}},"GameID":18673,"LowerIsBetter":1,"LBTitle":"Best Time",
             "LBDesc":"fast","LBFormat":"TIME","LBMem":"","LBAuthor":"t","LBCreated":"2026-01-01 00:00:00",
             "LBUpdated":"2026-01-01 00:00:00","TotalEntries":{{{totalEntries}}},"Entries":[{{{rows}}}]}}
            """;
    }

    // ---------------- what the companion sent

    public sealed record ApiCall(string R, NameValueCollection Form, string UserAgent, int Status, DateTime At);

    /// <summary>Every dorequest.php call so far, oldest first.</summary>
    public IReadOnlyList<ApiCall> Calls() => _server.LogEntries
        .Where(e => e.RequestMessage?.Path == DoRequest)
        .OrderBy(e => e.RequestMessage!.DateTime)
        .Select(ToCall)
        .ToList();

    public IReadOnlyList<ApiCall> Calls(string r) => Calls().Where(c => c.R == r).ToList();

    /// <summary>The <c>h</c> of every unlock request for an achievement (1 hardcore, 0 Casual), oldest first.</summary>
    public IReadOnlyList<string> UnlockModes(uint achievementId) => Calls("awardachievement")
        .Where(c => c.Form["a"] == achievementId.ToString())
        .Select(c => c.Form["h"] ?? "")
        .ToList();

    /// <summary>All requests, whatever the path (badges included).</summary>
    public IReadOnlyList<ILogEntry> AllRequests => _server.LogEntries.ToList();

    private static ApiCall ToCall(ILogEntry e)
    {
        var request = e.RequestMessage!;
        var form = HttpUtility.ParseQueryString(request.Body ?? "");
        string ua = request.Headers?.TryGetValue("User-Agent", out var v) == true ? string.Join(" ", v) : "";
        int status = e.ResponseMessage?.StatusCode switch
        {
            int i => i,
            System.Net.HttpStatusCode c => (int)c,
            string s when int.TryParse(s, out var n) => n,
            _ => 0,
        };
        return new ApiCall(form["r"] ?? "", form, ua, status, request.DateTime);
    }
}
