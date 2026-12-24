using System.Collections.Immutable;

namespace Simulation.Core;

public enum ContractAccess { Disabled, Recovery, Always }

public sealed record DurableLimit(string Item, int Quantity);

// Квоты на крупные покупки заданы на ReferencePopulation жителей.
// Вектор долей использует индексы LivingCityRules, включая пустую медицинскую группу.
public sealed record CityPolicy(
    ImmutableArray<int> Shares, ImmutableArray<DurableLimit> Durables,
    ImmutableArray<int> Weights, ImmutableArray<int> Thresholds, ImmutableArray<int> MigrationPerMille,
    int Version = 1, bool DynamicEmployment = false, bool Migration = false,
    ContractAccess Contracts = ContractAccess.Disabled, int ShiftTicks = 180, long ShiftNetMinor = 3000,
    long RecoveryMinor = 3000, int RemoteRefillTicks = 100, int ReferencePopulation = 200,
    int DurablePeriod = 1000, long DurableBudgetMinor = 85000, int SmoothingTicks = 1500,
    int CrisisTicks = 1500, int MinimumEmployment = 65, int MinimumSupply = 67)
{
    internal void Validate(ConsumerRules? market, CityDemandRules? demand)
    {
        if (Version != 1 || market?.Windows is null || demand?.PeriodTicks != 100 ||
            Shares.Length != LivingCityRules.Groups || Shares.Any(x => x is < 0 or > 100) || Shares.Sum() != 100 ||
            Durables.IsDefaultOrEmpty || Durables.DistinctBy(x => x.Item).Count() != Durables.Length ||
            Durables.Any(x => x.Quantity is < 1 or > 1000 || !market.Basket.Any(g => g.Item == x.Item)) ||
            Weights.Length != 6 || Weights.Any(x => x is < 0 or > 100) || Weights.Sum() != 100 ||
            Thresholds.Length != 6 || Thresholds[^1] != 0 || !Thresholds.SequenceEqual(Thresholds.Distinct().OrderDescending()) ||
            MigrationPerMille.Length != 6 || MigrationPerMille.Any(x => x is < -100 or > 100) ||
            !Enum.IsDefined(Contracts) || ShiftTicks <= 0 || ShiftNetMinor <= 0 || RecoveryMinor < 0 ||
            RemoteRefillTicks <= 0 || ReferencePopulation <= 0 || DurableBudgetMinor <= 0 ||
            DurablePeriod <= 0 || DurablePeriod % demand.PeriodTicks != 0 || SmoothingTicks is < 100 or > 100000 ||
            SmoothingTicks % demand.PeriodTicks != 0 || CrisisTicks < 0 ||
            MinimumEmployment is < 0 or > 100 || MinimumSupply is < 0 or > 100)
            throw new ArgumentException("Некорректные параметры города 1.15");
    }
}
