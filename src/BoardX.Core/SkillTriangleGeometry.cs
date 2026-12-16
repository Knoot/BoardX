using System;

namespace BoardX.Core;

internal readonly record struct TrianglePoint(double X, double Y)
{
    internal TrianglePoint Scale(double value) => new(X * value, Y * value);
}

internal readonly record struct SkillTriangleGeometry(TrianglePoint Tech, TrianglePoint Acc, TrianglePoint Pass)
{
    internal static readonly SkillTriangleGeometry Outline =
        new(new(-Math.Sqrt(3) / 2, .5), new(Math.Sqrt(3) / 2, .5), new(0, -1));

    internal static SkillTriangleGeometry FromNormalized(double tech, double acc, double pass) =>
        new(Outline.Tech.Scale(tech), Outline.Acc.Scale(acc), Outline.Pass.Scale(pass));
}
