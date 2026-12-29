using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Execution;
using static Agents.Algorithmic.Flow;

namespace Agents.Algorithmic;

// Публичное намерение до начала выпуска, без доступа к запасам партнёра.
// Риск незавершения выше, пока второй производитель ещё не объявился.
internal static class JointOrder
{
    internal static bool Consider(Business b,Options options,PublicKit kit,Cell port)
    {
        var p=b.Plan!;
        bool joined=kit.Participants.Contains(b.Actor);
        if (!joined && kit.Participants.IsEmpty && b.Tick+1>=kit.AcceptUntil) return false;
        long left(string item)=>kit.Parts.First(x=>x.Item==item).Quantity-kit.Delivered.Where(x=>x.ItemId==item).Sum(x=>x.Quantity);
        bool assigned(string item)=>!kit.Intentions.IsDefault &&
            kit.Intentions.Any(x=>x.Item==item && x.Participant!=b.Actor);
        string? mine=kit.Intentions.IsDefault?null:kit.Intentions.FirstOrDefault(x=>x.Participant==b.Actor)?.Item;
        if (mine!=null && left(mine)==0) { p.Component=null; p.KitUnits=0; return true; }
        foreach (var part in kit.Parts.Where(x=>mine==null || x.Item==mine))
        {
            long quantity=left(part.Item);
            if (quantity<=0 || !joined && assigned(part.Item)) continue;
            bool partner=kit.Parts.All(x=>x.Item==part.Item || left(x.Item)==0 || assigned(x.Item));
            foreach (var l in b.Lines.Where(l=>!b.Preparing(l)))
            {
                var plant=b.O.Buildings.FirstOrDefault(x=>x.Id.Value==l.Id);
                if (plant==null) continue;
                var type=b.O.BuildingTypes.First(t=>t.Id==plant.TypeId);
                int version=b.O.ProductionContent!.Technologies.FirstOrDefault(x=>x.Workshop==l.Workshop.Id)?.Version??1;
                var recipe=type.Levels.Where(x=>x.Level<=plant.Level).SelectMany(x=>x.UnlockedRecipes)
                    .Select(id=>b.O.Map.Recipes.First(r=>r.Id==id)).FirstOrDefault(r=>r.OutputItem==part.Item &&
                        (b.O.ProductionContent.Rules.Versions.FirstOrDefault(v=>v.RecipeId==r.Id)?.Version??1)<=version);
                if (recipe==null) continue;
                long have=Free(l.Output,part.Item)+Free(b.Bag,part.Item);
                long batches=Ceil(quantity-have,recipe.OutputQuantity);
                long volume=quantity*b.Volume(part.Item);
                long perTrip=b.Bag.Capacity/b.Volume(part.Item);
                if (perTrip==0 || !b.Balanced && !b.Stable && volume>b.Bag.Capacity) { p.Note("KitCapacity"); continue; }
                if (b.Balanced || b.Stable) recipe=GrowthMemory.AtLevel(b,recipe,plant.Level);
                bool current=l.Recipe.Id==recipe.Id;
                long ready=current?Remaining(l):Remaining(l)+3*b.Settings.DecisionIntervalTicks;
                long travel=b.Travel(b.O.Participant.Position,l.Input.Position)+b.Travel(l.Output.Position,port)+Handling(b,volume)+3;
                if (b.Balanced || b.Stable)
                    travel+=(Ceil(quantity,perTrip)-1)*(2*b.Travel(l.Output.Position,port)+3);
                long unit=part.Price;
                long gross=unit*quantity;
                long cash=0,foregone=Math.Min(have,quantity)*LocalTrade.Cost(b,l);
                long fresh=Math.Max(0,batches-(current && l.InProcess?1:0));
                if (batches>0)
                {
                    if (b.Room(l.Output,part.Item)<fresh*recipe.OutputQuantity ||
                        l.Workshop.Staff<recipe.MinimumStaff && b.O.Unemployed<recipe.MinimumStaff-l.Workshop.Staff)
                    { p.Note("KitCapacity"); continue; }
                    bool supply=true;
                    foreach (var input in recipe.Ingredients)
                    {
                        long units=fresh*input.Quantity;
                        if (units==0) continue;
                        if (RecipeMarket.Source(b,l,input.ItemId,units) is not {} source)
                        { supply=false; break; }
                        cash+=source.Cash;
                        foregone+=source.Foregone;
                        travel+=source.Ticks;
                    }
                    if (!supply) { p.Note("KitInputs"); continue; }
                    int staff=l.Workshop.Staff<recipe.MinimumStaff?recipe.RequiredStaff:l.Workshop.Staff;
                    long cycle=Ceil(recipe.FullStaffTicks*10000,
                        b.O.Economics!.Workshops!.Productivity(staff,recipe)*(l.Service?.Efficiency??100));
                    ready+=fresh*cycle+(l.Workshop.Staff<recipe.MinimumStaff?b.O.Economics.Labor.StepTicks:0);
                    var quote=Economics.Quote(b,recipe,l.Group?.WageMinor??b.Settings.BaseWageMinor,l.Plant.Level,0,0,0,0);
                    cash+=batches*(quote.Cost-quote.Processing+recipe.EnergyPerBatchMinor+
                        Economics.Payroll(b,l.Group?.WageMinor??b.Settings.BaseWageMinor,Math.Min(staff,recipe.RequiredStaff),cycle));
                }
                if (b.Tick+ready+travel+b.Settings.DecisionIntervalTicks>=kit.Expires)
                { p.Note("KitDeadline"); continue; }
                if (cash+b.Reserve>b.Cash && batches>0) { p.Note("KitFunds"); continue; }
                long cost=cash+foregone+Economics.Tax(b,gross)+(b.Balanced ? b.TimeCost(travel) : LocalTrade.TimeCost(travel));
                long gain=(gross-cost)/(partner?1:2);
                if (gain<=0) { p.Note("KitLoss"); continue; }
                if (!joined)
                {
                    options.Add(l,"JoinProduction","FutureComponent",part.Item,quantity,have,gain,0,1,0,
                        [new(ActionKind.AcceptKit,ContractId:kit.Id,ItemId:part.Item)],key:"join:"+kit.Id);
                    return true;
                }
                p.Kit=kit.Id;
                p.Component=part.Item;
                p.KitUnits=quantity;
                // До объявления партнёра не блокируем основную линию и не покупаем дорогие материалы.
                if (!partner && (b.Development || batches>0)) { p.Component=null; p.KitUnits=0; p.Note("KitPartner"); return true; }
                if (batches==0 && partner)
                {
                    if (b.Balanced || b.Stable) quantity=Math.Min(quantity,Free(b.Bag,part.Item)+b.Room(b.Bag,part.Item));
                    if (quantity==0) return true;
                    long q=Math.Max(0,quantity-Free(b.Bag,part.Item));
                    if (q>b.Room(b.Bag,part.Item)) return true;
                    List<GameAction> actions=[];
                    var at=b.O.Participant.Position;
                    if (q>0)
                    {
                        actions.AddRange(At(at,l.Output.Position,Transfer(l.Output,b.Bag,part.Item,q)));
                        at=l.Output.Position;
                    }
                    actions.AddRange(At(at,port,new(ActionKind.DeliverKit,ContractId:kit.Id,ItemId:part.Item,Quantity:quantity)));
                    options.Add(l,"SupplyKit","JointProduction",part.Item,quantity,have,gain,0,travel,0,
                        [..actions],key:"kit:"+kit.Id,latest:kit.Expires-1);
                }
                else if (batches>0 && !l.InProcess && (!current || !l.Workshop.Enabled))
                {
                    List<GameAction> actions=[];
                    if (l.Workshop.Enabled) actions.Add(new(ActionKind.SetProductionEnabled,Enterprise:l.Plant.Id,
                        WorkshopId:l.Workshop.Id,Enabled:false));
                    if (!current) actions.Add(new(ActionKind.SetRecipe,Enterprise:l.Plant.Id,WorkshopId:l.Workshop.Id,RecipeId:recipe.Id));
                    actions.Add(new(ActionKind.SetProductionEnabled,Enterprise:l.Plant.Id,WorkshopId:l.Workshop.Id,Enabled:true));
                    options.Add(l,"ProduceKit","JointProduction",part.Item,quantity,have,gain,0,actions.Count,0,
                        [..actions],key:"produce:"+kit.Id,latest:kit.Expires-1);
                }
                return true;
            }
        }
        return joined;
    }
}
