using System;

namespace BoardX.Core;

internal readonly record struct PrestigeSettings(bool ShowPrestige, bool ShowExperience, bool ShowDetails)
{
    internal bool ExperienceVisible => ShowPrestige && ShowExperience;
    internal bool DetailsVisible => ShowPrestige && ShowDetails;
}

internal readonly record struct PrestigeProgress(int Prestige, int Level, int Experience, int Required)
{
    internal const int MaxLevel = 100;
    internal const int MaxPrestige = 10;
    internal bool AtMaxLevel => Level == MaxLevel;
    internal int NextLevel => Math.Min(Level + 1, MaxLevel);
    internal float Fill => AtMaxLevel ? 1f : Math.Min(1f, (float)Experience / Required);
    internal int Remaining => Math.Max(0, Required - Experience);

    internal static int? ValidPrestige(int? prestige) => prestige is >= 0 and <= MaxPrestige ? prestige : null;

    internal static PrestigeProgress? From(ScoreProfile? profile)
    {
        if (ValidPrestige(profile?.Prestige) is not int prestige || profile?.Level is not (>= 0 and <= MaxLevel)
            || profile.Experience is not (>= 0)) return null;
        var level = profile.Level.Value;
        // Match BL's level-up threshold, including the float literal promoted to double by Math.Pow.
        var required = (int)Math.Round((500 + 50 * level) * Math.Pow(1.2f, prestige), MidpointRounding.ToEven);
        return new PrestigeProgress(prestige, level, profile.Experience.Value, required);
    }
}
