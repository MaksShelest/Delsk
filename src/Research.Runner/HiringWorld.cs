using Simulation.Core;
using Simulation.Hosting;

internal sealed record HiringWorkplace(string Name, long WageMinor, long PostedWageMinor, int Workers, int Vacancies);
internal sealed record HiringMove(long Tick, string Company, long WorkersChanged);
internal sealed record HiringSnapshot(long Tick, long Population, long Unemployed, HiringWorkplace[] Companies);
internal sealed record HiringObservation(HiringSnapshot[] Samples, HiringMove[] History);
internal sealed record HiringProbe(string Id, int Company, int WageMinor);
internal sealed record HiringOutcome(HiringProbe Probe, HiringObservation Control, HiringObservation Experiment);

internal sealed class HiringWorld
{
    internal const int FirstSample = 230, SecondSample = 290;
    private static readonly ParticipantId Researcher = new(1);
    private readonly ScenarioDefinition scenario;
    private readonly string checkpoint;

    internal HiringWorld(EconomyProfile control, string mapPath, ulong seed)
    {
        if (control.Id != VNextI6C8DBalanceProfile.ProfileId)
            throw new ArgumentException("Hiring study requires the ordinary control economy");
        var map = control.Apply(RunArtifacts.LoadScenario(mapPath, control));
        var wood = map.ResourceNodes.Where(n => n.ItemId == "wood").ToArray();
        var lots = map.Layout!.IndustrialLots.Select(lot => (lot.Cells, Frame: IndustrialParcels.TryFrame(lot)!.Value))
            .OrderBy(lot => wood.Min(node => Distance(node.Position, lot.Frame.Anchor))).Take(2).ToArray();
        var sources = lots.Select(lot => wood.OrderBy(node => Distance(node.Position, lot.Frame.Anchor)).First().Position).ToArray();
        var buildings = lots.Select((lot, index) => new BuildingDefinition(900 + index, index + 1,
            lot.Frame.Anchor, "woodworking")).ToArray();
        var cells = lots.Select((lot, index) => (lot, actor: (long)index + 1)).ToArray();
        scenario = map with
        {
            Id = "hidden-hiring", Seed = seed, Population = 6, MaxTicks = 400,
            Labor = map.Labor! with { GrowthPeriodTicks = 240, MaximumPopulation = 7 },
            Buildings = buildings, StartingSpecializationRoster = null,
            Plots = map.Plots!.Select(p =>
            {
                var owner = cells.FirstOrDefault(row => row.lot.Cells.Contains(p.Position)).actor;
                return owner == 0 ? p : p with { OwnerId = owner };
            }).ToArray()
        };

        // Commands stock the two comparable, already built, idle workshops before the fork.
        var session = new GameSession(new SimulationEngine(scenario));
        var views = buildings.Select(b => session.Engine.Observe(new(b.OwnerId))).ToArray();
        int quantity = (int)(control.World.PersonalInventoryCapacity / control.World.Items.Single(x => x.Id == "wood").UnitVolume);
        for (int load = 0; load < 2; load++)
        {
            SubmitAndFinish(i => new(ActionKind.MoveTo, Target: sources[i]));
            SubmitAndFinish(i => new(ActionKind.Harvest, Target: sources[i], ItemId: "wood", Quantity: quantity));
            SubmitAndFinish(i => new(ActionKind.MoveTo, Target: buildings[i].Position));
            SubmitAndFinish(i => new(ActionKind.Transfer, ItemId: "wood", Quantity: quantity,
                Source: views[i].Participant.InventoryId, Destination: views[i].OwnEnterprises.Single().InputId));
        }
        if (session.Engine.Tick > 140) throw new InvalidOperationException($"Hiring world preparation reached t{session.Engine.Tick}");
        session.AdvanceTo(140);
        foreach (var b in buildings)
            session.Send(new(b.OwnerId), new(ActionKind.SetProductionEnabled, Enterprise: new(b.Id), Enabled: true));
        session.AdvanceTo(160);
        checkpoint = session.CreateSessionJson();

        void SubmitAndFinish(Func<int, GameAction> create)
        {
            var commands = buildings.Select((b, i) => (Owner: new ParticipantId(b.OwnerId),
                Id: session.Send(new(b.OwnerId), create(i)))).ToArray();
            do { session.Step(); }
            while (commands.Any(c => session.Engine.Result(c.Id) is null || session.Engine.Observe(c.Owner).Participant.Busy));
            foreach (var command in commands)
                if (session.Engine.Result(command.Id) is not { Status: ResultStatus.Accepted })
                    throw new InvalidOperationException($"Hiring world preparation: {session.Engine.Result(command.Id)!.ReasonCode}");
        }
    }

    private static int Distance(Cell a, Cell b) => Math.Abs(a.X - b.X) + Math.Abs(a.Z - b.Z);

    internal GameSession InitialWorld(int exponent)
    {
        var copy = Restore(checkpoint);
        if (copy.Engine.EconomyRules.WageAttractionExponent != exponent)
            copy.ChangeResearchHiringRule(Researcher, exponent);
        return copy;
    }

    internal static GameSession Restore(string saved) => GameSession.FromSessionJson(saved);

    internal static void Wage(GameSession session, int company, int wage)
    {
        var group = session.Engine.Inspect().EmploymentGroups.Single(x => x.OwnerId.Value == company);
        session.Send(group.OwnerId, new(ActionKind.SetWage, Group: group.Id, WageMinor: wage));
    }

    internal static HiringSnapshot Observe(GameSession session)
    {
        var state = session.Engine.Inspect();
        return new(state.Tick, state.Population, state.Unemployed,
            state.EmploymentGroups.OrderBy(g => g.OwnerId.Value).Select(g =>
                new HiringWorkplace(Name(g.OwnerId.Value), g.WageMinor, g.PendingWageMinor ?? g.WageMinor, g.Headcount, g.Capacity - g.Headcount)).ToArray());
    }

    private static string Name(long actor) => actor == 1 ? "A" : "B";

    internal HiringObservation RunBranch(string saved, HiringProbe? probe, Action<GameSession>? verify = null)
    {
        var branch = Restore(saved);
        long boundary = branch.Engine.Tick;
        if (probe is not null) Wage(branch, probe.Company, probe.WageMinor);
        var samples = new List<HiringSnapshot>();
        foreach (long at in new long[] { boundary + 10, boundary + 30, FirstSample, SecondSample }.Distinct().Order())
        {
            if (at <= boundary) continue;
            branch.AdvanceTo(at);
            samples.Add(Observe(branch));
        }
        branch.Engine.ValidateInvariants();
        var state = branch.Engine.Inspect();
        if (state.Accounts.Sum(a => a.BalanceMinor) != state.InitialMoneyMinor + state.ExternalMoneyInMinor - state.ExternalMoneyOutMinor ||
            state.EmploymentGroups.Sum(x => x.Headcount) + state.Unemployed != state.Population ||
            state.EmploymentGroups.Length != 2 || state.EmploymentGroups.Any(x => !x.Ready || x.Headcount > x.Capacity))
            throw new InvalidOperationException("Hiring branch money, availability or workforce mismatch at " +
                state.Tick + ": " + string.Join(", ", state.EmploymentGroups.Select(g => g.ReadinessReason)));
        verify?.Invoke(branch);
        return new([..samples], HiringHistory(branch, boundary));
    }

    internal static HiringMove[] HiringHistory(GameSession session, long boundary) =>
        session.Engine.EventsSince(0).Where(e => e.Tick > boundary && e.Type == "EmploymentChanged")
            .Select(e => new HiringMove(e.Tick, Name(e.ActorId!.Value.Value), e.Quantity)).ToArray();

    internal HiringOutcome Pair(string saved, HiringProbe probe, Action<GameSession>? verify = null) =>
        new(probe, RunBranch(saved, null, verify), RunBranch(saved, probe, verify));

    internal void VerifyReplay(GameSession session)
    {
        var replay = GameSession.Replay(scenario, session.CommandTape, session.Engine.Tick,
            session.Engine.ResearchModifications.ToArray());
        if (replay.Engine.ComputeStateHash() != session.Engine.ComputeStateHash())
            throw new InvalidOperationException("Hiring command replay hash mismatch");
    }

    internal static void Change(GameSession session, int exponent) => session.ChangeResearchHiringRule(Researcher, exponent);
}
