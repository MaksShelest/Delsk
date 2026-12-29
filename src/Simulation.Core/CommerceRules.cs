using System.Collections.Immutable;

namespace Simulation.Core;

public enum Institution { School, Hospital, TownHall, Utilities }
public enum SupplyUse { Consumable, Maintenance, Replacement }
public sealed record PublicNeed(Institution Buyer, string Item, int Quantity, SupplyUse Use,
    bool Essential, int Every = 1, int Phase = 0);
public sealed record ProcurementRules(ImmutableArray<PublicNeed> Basket, int Period = 1000, int LocalTicks = 400,
    int SocialShare = 70, int TechnicalShare = 50, int LocalPercent = 100, int ImportLimit = 175,
    int InfrastructureWeight = 20, int WelfareWeight = 25)
{
    internal void Validate()
    {
        if (Period is < 2 or > 100000 || LocalTicks < 1 || LocalTicks >= Period ||
            SocialShare is < 0 or > 100 || TechnicalShare is < 0 or > 100 ||
            LocalPercent is < 1 or > 150 || ImportLimit < LocalPercent || ImportLimit > 300 ||
            InfrastructureWeight is < 0 or > 100 || WelfareWeight is < 0 or > 100 ||
            Basket.IsDefaultOrEmpty || Basket.Any(b => !Enum.IsDefined(b.Buyer) || !Enum.IsDefined(b.Use) ||
                b.Quantity is < 1 or > 10000 || b.Every is < 1 or > 100 || b.Phase < 0 || b.Phase >= b.Every))
            throw new ArgumentException("Invalid institutional procurement");
    }
}
public sealed record ExportLine(string Item, int Limit, int Bid, int Ask, int Special = 0);
public sealed record KitPart(string Item, int Quantity, long Price);
public sealed record ExchangeRules(ImmutableArray<ExportLine> Lines, ImmutableArray<KitPart> Parts,
    int Period = 1000, long BudgetMinor = 440000, int PopulationWeight = 50, int ReferenceOwners = 10,
    bool Kits = true, int AcceptanceTicks = 200)
{
    // Альтернативный спрос после закрытия окна совмещения.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool SeparateComponents {get;init;}

    public long KitPrice() => Parts.Sum(p => checked(p.Price*p.Quantity));
    // Множитель один и для денег, и для глубины рынка. Развитием города объём не подгоняется.
    public long Scale(long amount, long residents, int owners, int reference) =>
        checked((long)((Int128)amount * ((Int128)PopulationWeight*residents*ReferenceOwners +
            (Int128)(100-PopulationWeight)*owners*reference) / (100L*reference*ReferenceOwners)));
    internal void Validate()
    {
        if (Period is < 2 or > 100000 || BudgetMinor is < 1 or > 1000000000 ||
            PopulationWeight is < 0 or > 100 || ReferenceOwners is < 1 or > 1000 ||
            AcceptanceTicks <= 0 || AcceptanceTicks >= Period || Lines.IsDefaultOrEmpty ||
            Lines.DistinctBy(x=>x.Item).Count()!=Lines.Length ||
            Lines.Any(x=>x.Limit is < 0 or > 100000 || x.Bid is < 1 or > 100 ||
                x.Ask is < 101 or > 300 || x.Special is < 0 or > 110) ||
            Parts.IsDefaultOrEmpty || Parts.DistinctBy(p=>p.Item).Count()!=Parts.Length ||
            Parts.Any(p=>p.Quantity is < 1 or > 1000 || p.Price is < 1 or > 1000000000 ||
                !Lines.Any(l=>l.Item==p.Item && l.Limit==0)))
            throw new ArgumentException("Invalid industrial exchange");
    }
}
