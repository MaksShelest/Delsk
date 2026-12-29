using Simulation.Core;

// Замер на границе тика. Рейс владельца — от выезда с производства до
// следующего прибытия на своё производство. Незавершённые рейсы отдельно.
internal sealed class OwnerHaul
{
    public long Trips { get; set; }
    public long Combined { get; set; }
    public long Stops { get; set; }
    public long Tasks { get; set; }
    public long Backhauls { get; set; }
    public long EmptyReturns { get; set; }
    public long Legs { get; set; }
    public long InterruptedLegs { get; set; }
    public long InterruptedTrips { get; set; }
    public long Volume { get; set; }
    public long Capacity { get; set; }
    public long Small { get; set; }
    public long LoadedLegs { get; set; }
    public long Units { get; set; }
    public long Distance { get; set; }
    public long Empty { get; set; }
    public long Work { get; set; }
    public long Potential { get; set; }
    public long LoadTicks { get; set; }
    public long UnloadTicks { get; set; }
    public long ContractTicks { get; set; }
    public long PaidWaitTicks { get; set; }
    public long RepeatedStops { get; set; }
    public long NoPath { get; set; }
    public long Opens { get; set; }
    public long Moves { get; set; }
    public long TripsWithoutTask { get; set; }
    public long Mixed { get; set; }
    public long Replans { get; set; }
    public long Refused { get; set; }
    public long Buying { get; set; }
    public long Selling { get; set; }
    public long Packed { get; set; }
    public long Parcels { get; set; }
    public long EmptyShelfSamples { get; set; }
    public long ShelfSamples { get; set; }
    public Dictionary<long, Journey> Current { get; init; } = [];
    public Dictionary<string,long> Failures { get; init; } = [];
    public List<Example> Examples { get; init; } = [];
    public sealed record Example(long Actor,long From,long To,int Tasks,string Items,long Load,long Incoming);
    public sealed class Journey
    {
        public Cell? First { get; set; }
        public Cell? LastFirst { get; set; }
        public long From { get; set; }
        public int Tasks { get; set; }
        public int Stops { get; set; }
        public string Items { get; set; } = "";
        public long Loaded { get; set; }
        public bool Dropped { get; set; }
        public bool Collected { get; set; }
        public long Departure { get; set; }
        public Cell? At { get; set; }
        public long Prior { get; set; }
        public long Limit { get; set; }
        public bool Sale { get; set; }
        public bool Loading { get; set; }
        public bool Unloading { get; set; }
        public bool Moving { get; set; }
        public int Contracts { get; set; }
        public long LastReplans { get; set; }
    }

    public object Summary() => new
    {
        Trips, Combined, Stops, Tasks, Backhauls, EmptyReturns, Legs, InterruptedLegs, InterruptedTrips, Volume, Capacity, Small,
        LoadedLegs, Units, Distance, Empty, Work, Potential, LoadTicks, UnloadTicks, ContractTicks,
        PaidWaitTicks, RepeatedStops, NoPath, Opens, Moves, TripsWithoutTask, Mixed, Replans,
        Refused, Buying, Selling, Packed, Parcels, EmptyShelfSamples, ShelfSamples, Failures
    };

    public void Observe(SimulationEngine engine, WorldView world, SimulationEvent[] events,
        IEnumerable<Simulation.Hosting.MovementStatus> traffic)
    {
        foreach (var actor in world.Participants)
        {
            long id=actor.Id.Value;
            if (!Current.TryGetValue(id,out var j)) Current[id]=j=new();
            if (j.Loading) LoadTicks++;
            if (j.Unloading) UnloadTicks++;
            if (j.Contracts>0) ContractTicks++;
            if (j.Sale) PaidWaitTicks++;
            // Срез после шага совпадает с IndustrialMeasurements, включая
            // первый тик и ещё незавершённое плечо на границе отчёта.
            if (actor.Busy && actor.Destination!=null) Moves++;
            var bag=world.Inventories.First(x=>x.Id==actor.InventoryId);
            long distance=j.At is {} p ? Math.Abs(p.X-actor.Position.X)+Math.Abs(p.Z-actor.Position.Z) : 0;
            Distance+=distance;
            if (j.Prior==0) Empty+=distance;
            Work+=distance*j.Prior;
            Potential+=distance*j.Limit;
            j.At=actor.Position;
            j.Limit=bag.Capacity;
            j.Prior=bag.OccupiedVolume;
        }
        if (world.Tick%50==0 && world.Participants.Length>0 && engine.RetailOf(world.Participants[0].Id) is {} market)
            foreach (var listing in market.Offers)
                if (listing.Shelf.Open) { ShelfSamples++; if (listing.Units==0) EmptyShelfSamples++; }
        foreach (var m in traffic)
            if (m.Kind=="Pedestrian" && Current.TryGetValue(m.Id,out var prior))
            {
                Replans+=Math.Max(0,m.Replans-prior.LastReplans);
                prior.LastReplans=m.Replans;
            }
        foreach (var e in events)
        {
            if (e.ActorId is not {} id || !Current.TryGetValue(id.Value,out var j)) continue;
            var actor=world.Participants.First(x=>x.Id==id);
            bool Home() => world.Buildings.Any(x=>x.OwnerId==id && x.Kind==BuildingKind.Production && x.Position==actor.Position);
            void TaskDone(bool pickup)
            {
                if (j.From==0 || e.Quantity<=0) return;
                j.Tasks++;
                if (j.Items.Length<120) j.Items+=(j.Items==""?"":",")+e.ItemId;
                if (pickup) { j.Loaded+=e.Quantity; if (j.Dropped) j.Collected=true; }
                else j.Dropped=true;
            }
            switch (e.Type)
            {
                case "MovementStarted":
                    j.Moving=true;
                    Legs++;
                    Volume+=j.Prior;
                    Capacity+=j.Limit;
                    if (j.Prior>0)
                    {
                        LoadedLegs++;
                        if (j.Prior*2<j.Limit) Small++;
                        var cargo=world.Inventories.First(x=>x.Id==actor.InventoryId);
                        Units+=cargo.Stock.Sum(x=>x.Quantity);
                        if (cargo.Stock.Count(x=>x.Quantity>0)>1) Mixed++;
                    }
                    if (j.From==0 && Home())
                    {
                        Opens++;
                        j.From=e.Tick; j.Departure=j.Prior;
                        j.First=null; j.Tasks=0; j.Stops=0; j.Loaded=0;
                        j.Items=""; j.Dropped=false; j.Collected=false;
                    }
                    break;
                case "MovementBlocked":
                case "MovementInterrupted":
                case "MovementCancelled":
                    InterruptedLegs++;
                    if (j.From!=0) InterruptedTrips++;
                    j.Moving=false;
                    j.From=0;
                    j.LastFirst=null;
                    break;
                case "MovementArrived":
                    j.Moving=false;
                    if (j.From==0) break;
                    if (!Home()) { j.First??=actor.Position; j.Stops++; break; }
                    Trips++;
                    Stops+=j.Stops;
                    Tasks+=j.Tasks;
                    if (j.Tasks>1) Combined++;
                    if (j.Tasks==0) TripsWithoutTask++;
                    if (j.First!=null && j.First==j.LastFirst) RepeatedStops++;
                    j.LastFirst=j.First;
                    if (j.Prior==0) EmptyReturns++;
                    if (j.Prior>0 && j.Collected)
                    {
                        Backhauls++;
                        if (Examples.Count<12) Examples.Add(new(id.Value,j.From,e.Tick,j.Tasks,j.Items,j.Departure,j.Prior));
                    }
                    j.From=0;
                    break;
                case "TransferStarted":
                    var t=engine.TransfersOf(id).FirstOrDefault(t=>t.Id==e.EntityId);
                    j.Loading=t?.Destination==actor.InventoryId.Value;
                    j.Unloading=t?.Source==actor.InventoryId.Value;
                    break;
                case "TransferCompleted":
                    if (j.Loading || j.Unloading) TaskDone(j.Loading);
                    j.Loading=j.Unloading=false;
                    break;
                case "TransferCancelled": j.Loading=j.Unloading=false; break;
                case "HarvestCompleted": TaskDone(true); break;
                case "ShopPurchase":
                case "ImportPurchased": Buying++; break;
                case "GoodsCollected" when !j.Loading: TaskDone(true); break;
                case "CapitalSaleRequested" when e.CommandId?.StartsWith("route-sale-",StringComparison.Ordinal)!=true:
                    j.Sale=true; break;
                case "CapitalSaleCancelled": j.Sale=false; break;
                case "CapitalSaleSettled":
                    if (j.Sale) { TaskDone(false); Selling++; }
                    j.Sale=false; break;
                case "TradeNegotiationChanged" when e.Negotiation is {Status:NegotiationStatus.Accepted} n &&
                    n.Current.Terms.Kind==TradeKind.Purchase:
                    if (Current.TryGetValue(n.Current.Terms.Seller.Value,out var seller)) seller.Contracts++;
                    break;
                case "DeliveryReceived" when e.ReasonCode=="Fulfilled":
                case "DeliveryExpired": j.Contracts=Math.Max(0,j.Contracts-1); break;
                case "DeliveryPacked": Packed+=e.Quantity; Parcels++; break;
                case "CommandRejected":
                    if (e.ReasonCode=="NoPath") NoPath++;
                    Refused++;
                    Failures[e.ReasonCode]=Failures.GetValueOrDefault(e.ReasonCode)+1;
                    break;
            }
        }
    }
}
