using System;
using System.Globalization;

namespace BoardX.Core;

// /mod/leaderboardContexts exposes v3 path keys. Personal and profile requests take the enum ID.
public sealed record RankingModes
{
    private static readonly (string Key, int Id, string Label)[] Contexts =
    {
        ("general", 2, "General"), ("standard", 4, "Classic"), ("fs", 8192, "Faster Song"),
        ("sf", 16384, "Super Fast"), ("nopause", 8, "No Pause"), ("golf", 16, "Golf"),
        ("scpm", 32, "SCPM"), ("ss", 4096, "Slower Song"), ("bfs", 32768, "Better Faster Song"),
        ("bsf", 65536, "Better Super Fast"), ("dnc", 2048, "Dance")
    };

    public static readonly RankingModes Default = new("general", 2);
    private readonly int _index;
    public string BeatLeader => Contexts[_index].Key;
    public int ScoreSaber { get; }
    internal int ContextId => Contexts[_index].Id;
    internal string ContextName => Contexts[_index].Label;
    internal string ContextParameter => _index == 0 ? "General" : ContextId.ToString(CultureInfo.InvariantCulture);
    internal string RealmName => ScoreSaber == 1 ? "Default" : "PPv3";
    internal string RealmKey => ScoreSaber == 1 ? "realm-1" : "realm-2";
    internal string RealmParameter => ScoreSaber == 1 ? "realmId=1" : "realmId=2";

    public RankingModes(string? beatLeader, int scoreSaber)
    {
        _index = Math.Max(0, Array.FindIndex(Contexts, item => item.Key == beatLeader));
        ScoreSaber = scoreSaber == 1 ? 1 : 2;
    }

    internal RankingModes[] ContextOptions() =>
        Array.ConvertAll(Contexts, context => new RankingModes(context.Key, ScoreSaber));

    internal RankingModes[] RealmOptions() =>
        new[] { new RankingModes(BeatLeader, 1), new RankingModes(BeatLeader, 2) };
}
