using System.Collections.Frozen;
using System.Collections.Immutable;

namespace JobRadar.Rating;

/// <summary>A compiled value function: pure, and always returns a value from 0 to 1.</summary>
public abstract class ValueEvaluator;

/// <summary>A value function of a number: salary, hours since posting, or a weighted match count.</summary>
public abstract class NumberEvaluator : ValueEvaluator
{
    public abstract double Evaluate(double x);
}

/// <summary>Straight lines between points, flat before the first point and after the last.</summary>
public sealed class PiecewiseLinearEvaluator(ImmutableArray<(double X, double Y)> points) : NumberEvaluator
{
    public override double Evaluate(double x)
    {
        if (x <= points[0].X)
        {
            return points[0].Y;
        }

        for (var i = 1; i < points.Length; i++)
        {
            if (x <= points[i].X)
            {
                var (x0, y0) = points[i - 1];
                var (x1, y1) = points[i];
                return y0 + ((y1 - y0) * (x - x0) / (x1 - x0));
            }
        }

        return points[^1].Y;
    }
}

/// <summary>
/// With d = max(0, |x - origin| - offset): exp is decay^(d / scale), gauss decay^((d / scale)²) and linear
/// max(0, 1 - d (1 - decay) / scale). Each is 1 within the offset and exactly decay at d = scale.
/// </summary>
public sealed class DecayEvaluator(DecayShape shape, double origin, double offset, double scale, double decay) : NumberEvaluator
{
    public override double Evaluate(double x)
    {
        var d = Math.Max(0, Math.Abs(x - origin) - offset);
        return shape switch
        {
            DecayShape.Exp => Math.Pow(decay, d / scale),
            DecayShape.Gauss => Math.Pow(decay, d / scale * (d / scale)),
            _ => Math.Max(0, 1 - (d * (1 - decay) / scale)),
        };
    }
}

/// <summary>x / (x + k): 0 at 0 and below, 0.5 at k, approaching 1.</summary>
public sealed class SaturationEvaluator(double k) : NumberEvaluator
{
    public override double Evaluate(double x) => x <= 0 ? 0 : double.IsPositiveInfinity(x) ? 1 : x / (x + k);
}

/// <summary>The key's value, or the default for a key the table doesn't list.</summary>
public sealed class TableEvaluator(FrozenDictionary<string, double> values, double fallback) : ValueEvaluator
{
    public double Evaluate(string key) => values.TryGetValue(key, out var value) ? value : fallback;
}

/// <summary>1 for true, 0 for false.</summary>
public sealed class BooleanEvaluator : ValueEvaluator
{
    public static double Evaluate(bool value) => value ? 1 : 0;
}
