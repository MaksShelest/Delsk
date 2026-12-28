using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Simulation.Core;

public sealed record IndustryProduct(string RecipeId,string ItemId,long Quantity,long XpPerUnit,int TechnologyLevel);
public sealed record DevelopmentIndustry(string Id,ImmutableArray<IndustryProduct> Products)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public int PracticeThroughLevel { get; init; }
}
public sealed record DevelopmentRules(ImmutableArray<DevelopmentIndustry> Industries,int QuestSlots=2,long QuestReviewTicks=1200,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<long> PublicProjectOffers=default,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] long StarterExpansionXp=0)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<long> ExpansionXp { get; init; }

    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public int PracticeLimit { get; init; }

    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public int PaidFactor { get; init; }

    public static int Technology(long xp)=>xp>=40000?5:xp>=12000?4:xp>=3000?3:xp>=600?2:1;
    public static long Threshold(int level)=>level switch{1=>0,2=>600,3=>3000,4=>12000,5=>40000,_=>throw new ArgumentOutOfRangeException(nameof(level))};
    public long ExpansionThreshold(string industry, int level) =>
        level == 2 && StarterExpansionXp > 0 && StartingSpecializations.Direction(industry) is not null
            ? StarterExpansionXp : ExpansionXp.IsDefault || level == 1 ? Threshold(level) : ExpansionXp[level - 2];

    public bool CanConstructLevel(string industry, int level, long xp) =>
        level is >= 1 and <= 5 && xp >= ExpansionThreshold(industry, level);

    // В отдельном опыте практика на освоенной ступени открывает только
    // следующую. Возврат к первому рецепту не даёт бесконечного опыта.
    public long PracticeCap(DevelopmentIndustry sector,IndustryProduct product)
    {
        if (sector.PracticeThroughLevel==0) return PracticeLimit;
        int next=Math.Min(sector.PracticeThroughLevel,product.TechnologyLevel+1);
        return Math.Max(PracticeLimit,Math.Max(Threshold(next),ExpansionThreshold(sector.Id,next)));
    }

    internal long Practice(DevelopmentIndustry sector,IndustryProduct product,long quantity,long before) =>
        Math.Min(Math.Max(0,PracticeCap(sector,product)-before),checked(product.XpPerUnit*quantity));

    public void Validate()
    {
        if (PracticeLimit is <0 or >10000 || PaidFactor is <0 or >10 || (PracticeLimit==0)!=(PaidFactor==0) ||
            Industries.Any(i=>i.PracticeThroughLevel!=0 && (PracticeLimit==0 || i.PracticeThroughLevel is <2 or >5)))
            throw new ArgumentException("Invalid industrial experience");
        if (!ExpansionXp.IsDefault && (ExpansionXp.Length != 4 || ExpansionXp[0] <= 0 || ExpansionXp[3] > 1000000000 ||
            !ExpansionXp.Distinct().Order().SequenceEqual(ExpansionXp) || StarterExpansionXp >= ExpansionXp[1]))
            throw new ArgumentException("XP II–V должны строго возрастать");
        if(StarterExpansionXp is < 0 or > 600 || QuestSlots!=2||QuestReviewTicks!=1200||Industries.IsDefaultOrEmpty||Industries.Select(i=>i.Id).Distinct(StringComparer.Ordinal).Count()!=Industries.Length||
            Industries.Any(i=>string.IsNullOrWhiteSpace(i.Id)||i.Products.IsDefaultOrEmpty||i.Products.Any(p=>p.Quantity<=0||p.XpPerUnit<=0||p.TechnologyLevel is <1 or >5)))throw new ArgumentException("Invalid development rules");
    }
}
public sealed record IndustryExperience(ParticipantId Owner,string Industry,long ProductionXp,long QuestXp,[property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] long ResearchXp=0,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] long StartingXp=0)
{public long Total=>checked(ProductionXp+QuestXp+ResearchXp+StartingXp);public int TechnologyLevel=>DevelopmentRules.Technology(Total);}
public sealed record ExperienceGrant(long Owner,string Industry,string Source,long SourceId,string ItemId,long Quantity,long Xp,long Tick);
public sealed record IndustryQuest(long Id,ParticipantId Owner,string Industry,string Kind,long ContractId,string RecipeId,string ItemId,long Quantity,long Reward,
    long AcceptedTick,long DeadlineTick,long BaselineDelivered,long Delivered,string Status,long? ClosedTick=null);
public sealed record IndustryQuestChoice(string Industry,string Kind,long ContractId,string RecipeId,string ItemId,long Quantity,long Reward,long DeadlineTick,int Batches,bool FirstDelivery,long ReviewTick,long OfferExpiresTick,int ReviewWindow);
public sealed record DevelopmentBuilding(long Id,long Owner,string Industry,ImmutableArray<Cell> Contour,ImmutableArray<DemolitionCell> Cells,bool Claimed=true);
public sealed record DevelopmentProject(ImmutableArray<Cell> Contour,ImmutableArray<DemolitionCell> Cells);
public sealed record DevelopmentState(ImmutableArray<ExperienceGrant> Grants,ImmutableArray<IndustryQuest> Quests,ImmutableArray<DevelopmentBuilding> Buildings,ImmutableArray<long> Preparing=default);
public sealed record DevelopmentProjectView(long Id,long BuildingId,Cell Position,string TypeId,int Level,long InventoryId,long StartedTick,long CompletesTick,long PaidMinor,ImmutableArray<MaterialCost> Materials,DevelopmentProject Plan);
public sealed record DevelopmentObservation(ImmutableArray<IndustryExperience> Experience,ImmutableArray<IndustryQuest> Quests,ImmutableArray<IndustryQuestChoice> Choices,
    ImmutableArray<DevelopmentBuilding> Buildings,ImmutableArray<DevelopmentProjectView> Projects,DevelopmentRules Rules,long ReviewTick,long NextReviewTick,ImmutableArray<long> Preparing,ImmutableArray<Cell> BuildAnchors,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<Cell> BuildFacing=default);
