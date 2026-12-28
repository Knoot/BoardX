using System;
using Newtonsoft.Json.Linq;

namespace BoardX.Core;

// Descending accuracy, linear interpolation between the two enclosing points.
internal sealed class PointsCurve
{
    private readonly (double X, double Y)[] _points;
    private PointsCurve((double X, double Y)[] points) => _points = points;

    internal double Evaluate(double accuracy)
    {
        int hi = 0, lo = _points.Length - 1;
        while (lo - hi > 1)
        {
            int mid = (hi + lo) / 2;
            if (_points[mid].X > accuracy) hi = mid;
            else lo = mid;
        }
        var a = _points[lo];
        var b = _points[hi];
        return a.Y + (accuracy - a.X) / (b.X - a.X) * (b.Y - a.Y);
    }

    internal static PointsCurve? ParseScoreSaber(string json, long maxScore)
    {
        var root = ScoreJson.Read(json);
        if (maxScore <= 0 || root["maxScore"]?.Type != JTokenType.Integer || ScoreJson.FiniteNumber(root["maxScore"]) != maxScore
            || ScoreJson.FiniteNumber(root["maxPP"]) is not double scale || scale <= 0
            || root["curve"] is not JArray { Count: >= 2 and <= 16384 } curve) return null;
        var points = new (double X, double Y)[curve.Count];
        for (int i = 0; i < curve.Count; ++i)
        {
            if (curve[i] is not JArray { Count: 2 } pair
                || ScoreJson.FiniteNumber(pair[0]) is not double x || ScoreJson.FiniteNumber(pair[1]) is not double y
                || double.IsInfinity(y * scale) || i > 0 && (x >= points[i - 1].X || y * scale > points[i - 1].Y))
                return null;
            points[i] = (x, y * scale);
        }
        return points[0].X == 1 && points[0].Y > 0 && points[points.Length - 1].X == 0 ? new(points) : null;
    }

    // AccSaber Score Curve (api.accsaber.com/v1/curves, acc00000-0000-0000-0000-000000000001).
    internal static readonly PointsCurve AccSaber = new(new (double, double)[]
    {
        (1, 1),
        (0.999798868015323, 1),
        (0.998801667612258, 0.881036259003904),
        (0.997597817448282, 0.807864970846212),
        (0.99638391362715, 0.75398939205533),
        (0.995192826072399, 0.711631856844816),
        (0.993982635397878, 0.675758283217714),
        (0.992777934371917, 0.645271361873838),
        (0.991572321617314, 0.618720490847344),
        (0.990361642931305, 0.595172789623826),
        (0.989158767583543, 0.574249679995056),
        (0.987946216049906, 0.555191831755976),
        (0.986753843546214, 0.538101879298717),
        (0.985534556510679, 0.522047289016481),
        (0.984334431588307, 0.507436997518391),
        (0.983122724803697, 0.493713431180267),
        (0.981930401543003, 0.481080710912171),
        (0.980712192241952, 0.468949988213597),
        (0.979514528967426, 0.457693261261058),
        (0.978307874266188, 0.446942167537732),
        (0.977108280868104, 0.436772954869709),
        (0.975901793480846, 0.427008348566038),
        (0.974689649744553, 0.417614336191856),
        (0.973487723323, 0.408667608162045),
        (0.972282442566079, 0.400025710310081),
        (0.971075080678785, 0.39166641973516),
        (0.9698668993297, 0.383569905983769),
        (0.968659134866764, 0.37571839822792),
        (0.967452986936859, 0.368095908419736),
        (0.96624960935703, 0.360687999490072),
        (0.965050103040447, 0.353481590071579),
        (0.963842342827163, 0.346388277643642),
        (0.96262795728598, 0.339405506964074),
        (0.961433998563471, 0.33267290950433),
        (0.96022316288647, 0.325967205856964),
        (0.95902216724236, 0.319426258587104),
        (0.957807698698665, 0.312913179773458),
        (0.956605438149408, 0.306556377051107),
        (0.955404451612776, 0.300287818697188),
        (0.954194718585367, 0.29404782746237),
        (0.952989233017565, 0.287896269816159),
        (0.951778352488454, 0.281776901969062),
        (0.950574437220297, 0.275745429410847),
        (0.949368212787461, 0.269748820334489),
        (0.948161368969195, 0.263789713483043),
        (0.946965275751128, 0.257918189085454),
        (0.945752195005795, 0.251992953632337),
        (0.9445528451823, 0.246159054011439),
        (0.943340858876901, 0.240283202722378),
        (0.942136498435854, 0.234458953551446),
        (0.940932458185028, 0.228646177461935),
        (0.939722349385998, 0.222809528908169),
        (0.938524585132052, 0.217033357984317),
        (0.937316865437844, 0.211205733205298),
        (0.936109641452604, 0.205372691403391),
        (0.934905010658402, 0.199540078052735),
        (0, 0)
    });
}
