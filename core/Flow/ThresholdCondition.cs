namespace Wol.Engine.Flow;

public enum ThresholdComparison : byte { Less, LessOrEqual, Greater, GreaterOrEqual }
public readonly record struct ThresholdCondition(float Threshold, ThresholdComparison Comparison)
{
    public bool Matches(float value) => Comparison switch
    {
        ThresholdComparison.Less => value < Threshold,
        ThresholdComparison.LessOrEqual => value <= Threshold,
        ThresholdComparison.Greater => value > Threshold,
        _ => value >= Threshold,
    };
}
