using System.Numerics;

internal sealed record HiringHoldoutCell(long Tick, int Actual, int PredictionBefore, int PredictionAfter, int[] Admissible)
{
    internal bool Ambiguous => Admissible.Length > 1;
    public bool ImpossibleBefore => !Admissible.Contains(PredictionBefore);
    public bool ImpossibleAfter => !Admissible.Contains(PredictionAfter);
}

internal sealed record HiringHoldoutAssessment(int InformativeCells, int TiedCells, int ImpossibleBefore, int ImpossibleAfter,
    double? UniqueMaeBefore, double? UniqueMaeAfter)
{
    public static HiringHoldoutAssessment From(HiringHoldoutCell[] cells)
    {
        if (cells.Any(cell => !cell.Admissible.Contains(cell.Actual)))
            throw new InvalidOperationException("Hiring holdout observation is outside settled allocation support");
        var unique = cells.Where(cell => !cell.Ambiguous).ToArray();
        return new(unique.Length, cells.Length - unique.Length, cells.Count(c => c.ImpossibleBefore), cells.Count(c => c.ImpossibleAfter),
            unique.Average(c => (double?)Math.Abs(c.Actual - c.PredictionBefore)),
            unique.Average(c => (double?)Math.Abs(c.Actual - c.PredictionAfter)));
    }
}

internal static class HiringHoldout
{
    // Допустимое число на первом из двух готовых предприятий. После насыщения
    // одного места остаток фиксирован. Иначе при равных остатках возможны оба исхода.
    public static int[] Admissible(long population, long wageA, long wageB, int capacityA, int capacityB, int exponent)
    {
        if (wageA <= 0 || capacityA == 0) return [0];
        if (wageB <= 0 || capacityB == 0) return [checked((int)Math.Min(population, capacityA))];
        long count = Math.Min(population, (long)capacityA + capacityB);
        int low = checked((int)Math.Max(0, count - capacityB));
        int high = checked((int)Math.Min(count, capacityA));
        var weight = BigInteger.Pow(wageA, exponent);
        var total = weight + BigInteger.Pow(wageB, exponent);
        var floor = BigInteger.DivRem(count * weight, total, out var remainder);
        int a = Math.Clamp((int)floor, low, high);
        int b = Math.Clamp(checked((int)floor + (remainder > 0 ? 1 : 0)), low, high);
        if (a == b) return [a];
        int order = (2 * remainder).CompareTo(total);
        return order == 0 ? [a, b] : order < 0 ? [a] : [b];
    }
}
