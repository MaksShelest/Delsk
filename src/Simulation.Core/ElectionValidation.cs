using System.Globalization;

namespace Simulation.Core;

public static partial class ScenarioValidation
{
    private static void ValidateElectionSettings(ScenarioDefinition s)
    {
        var e = s.Elections ?? new();
        if (e.PeriodTicks is < 1 or > 1000000 || e.BaseVote <= 0)
            throw new ArgumentException("Invalid election settings");
        var labor = s.Labor ?? new();
        Int128 maxPopulation = (Int128)s.Population + (Int128)(s.MaxTicks / labor.GrowthPeriodTicks) * labor.GrowthPerPeriod;
        if (maxPopulation + (Int128)s.Participants.Length * e.BaseVote > long.MaxValue)
            throw new ArgumentException("Election weight overflow");
    }
}

public sealed partial class SimulationEngine
{
    // Меняется только при пополнении затрагиваемых журналов, замене итогов,
    // обязательств, владельцев, ролей или привязки сервисной бригады.
    private static readonly string[] EmploymentEventTypes =
        ["RoadCrewCreated", "LoadingPlatformCreated", "EquipmentPurchased", "LogisticsPurchased",
         "BuildingConstructed", "WorkshopOutfitCompleted", "VehicleAssigned", "ServiceCrewConfigured",
         "EmploymentChanged", "PopulationGrew", "PopulationDeclined", "VoteChoiceChanged"];
    private sealed record BallotProof(long Tick, int JournalCount, long[] Actors, ElectionResult[] Results,
        PoliticalCommitment[] Commitments, EmploymentGroup[] Groups, (long, long)[] Crews);
    private BallotProof? _ballotsChecked;

    private void ValidateElectionInvariants()
    {
        if (!Enum.IsDefined(_electionMode)) throw new InvalidOperationException("Invalid election mode");
        var actors = _actors.Keys.Order().ToArray();
        long period = Elections.PeriodTicks;
        var victoryResult = _electionResults.SingleOrDefault(r => r.Winner.HasValue);
        if (_firstVictory is null)
        {
            if (_electionMode != ElectionMode.Competitive || _sandboxStartedAtTick.HasValue || victoryResult is not null ||
                _electionResults.Count != Tick / period - (WaitingForBallots ? 1 : 0) || _nextElection != new ElectionId(_electionResults.Count + 1L) ||
                _nextVotingTick != checked((_electionResults.Count + 1L) * period))
                throw new InvalidOperationException("Invalid election schedule");
        }
        else if (_electionMode == ElectionMode.Competitive || _nextElection.HasValue || _nextVotingTick.HasValue ||
            _voteChoices.Count != 0 || victoryResult is null || victoryResult != _electionResults.LastOrDefault() ||
            _firstVictory != new ElectionVictory(victoryResult.Id, victoryResult.Winner!.Value, victoryResult.VotingTick) ||
            (_electionMode == ElectionMode.Sandbox) != _sandboxStartedAtTick.HasValue ||
            _sandboxStartedAtTick < _firstVictory.Tick || _sandboxStartedAtTick == _firstVictory.Tick && !HasResearchContinuation || _sandboxStartedAtTick > Tick)
            throw new InvalidOperationException("Invalid first victory or sandbox state");

        if (_voteChoices.Any(c => !_actors.ContainsKey(c.Key) || !_actors.ContainsKey(c.Value)))
            throw new InvalidOperationException("Invalid vote choice reference");
        int resultPhase = Elections.PauseForBallots ? 9 : 8;
        if (_voting is { } voting && (!Elections.PauseForBallots || voting.Election != _nextElection || voting.Tick != Tick ||
            voting.Tick != _nextVotingTick || voting.Population != _population || voting.Unemployed != _unemployed ||
            !voting.Employment.SequenceEqual(EmploymentGroups().OrderBy(g=>g.Id).Select(g=>new ElectionEmployment(new(g.Id),new(g.Owner),g.Role,g.Headcount))) ||
            voting.Submitted.IsDefault || voting.Submitted.Length >= _actors.Count ||
            voting.Submitted.Select(v=>v.Voter).Distinct().Count()!=voting.Submitted.Length ||
            voting.Submitted.Any(v=>!_actors.ContainsKey(v.Voter.Value) || !_actors.ContainsKey(v.Candidate.Value) || _voteChoices.GetValueOrDefault(v.Voter.Value)!=v.Candidate.Value) ||
            !voting.Submitted.Select(v=>v.Voter.Value).Order().SequenceEqual(EventsOfType("BallotSubmitted",voting.Election.Value).Select(e=>e.ActorId!.Value.Value).Order())))
            throw new InvalidOperationException("Invalid frozen voting snapshot");
        if (EventsOfType("VotingOpened").Count != (Elections.PauseForBallots ? _electionResults.Count + (WaitingForBallots?1:0) : 0))
            throw new InvalidOperationException("Invalid voting stage journal");
        var groups = EmploymentGroups().ToArray();
        var crews = _serviceCrews.Select(kv => (kv.Key, kv.Value.Group.Id)).ToArray();
        int journal = EmploymentEventTypes.Sum(t => EventsOfType(t).Count)
            + EventsOfType("ElectionBallot").Count + EventsOfType("BallotSubmitted").Count
            + EventsOfType("ElectionCompleted").Count;
        // События и принятые входные команды только добавляются. При восстановлении
        // и явной проверке всегда заново проигрываем журнал, включая старые бюллетени.
        if (!_stepping || _ballotsChecked is not { } proof || Tick < proof.Tick ||
            journal != proof.JournalCount || !actors.AsSpan().SequenceEqual(proof.Actors) ||
            !groups.AsSpan().SequenceEqual(proof.Groups) || !crews.AsSpan().SequenceEqual(proof.Crews) ||
            !_electionResults.SequenceEqual(proof.Results, ReferenceEqualityComparer.Instance) ||
            !_politicalCommitments.Values.SequenceEqual(proof.Commitments, ReferenceEqualityComparer.Instance))
        {
            ValidateCompletedBallots(groups, actors, period, resultPhase);
            _ballotsChecked = new(Tick, journal, actors, [.. _electionResults],
                [.. _politicalCommitments.Values], groups, crews);
        }
        // No hidden carry of a previous election's choice; declared choices remain private until voting.
        long lastVote = _electionResults.LastOrDefault()?.VotingTick ?? 0;
        var pendingChoices = EventsOfType("VoteChoiceChanged").Where(e=> e.Tick > lastVote)
            .GroupBy(e => e.ActorId!.Value.Value).ToDictionary(g => g.Key, g => long.Parse(g.Last().ReasonCode, CultureInfo.InvariantCulture));
        if (!_voteChoices.OrderBy(c => c.Key).SequenceEqual(pendingChoices.OrderBy(c => c.Key)) ||
            EventsOfType("ElectionCompleted").Count != _electionResults.Count ||
            EventsOfType("FirstVictory").Count != (_firstVictory is null ? 0 : 1) ||
            EventsOfType("SandboxStarted").Count != (_sandboxStartedAtTick.HasValue ? 1 : 0))
            throw new InvalidOperationException("Election state differs from journal");
        if (_firstVictory is { } first)
        {
            var won = EventsOfType("FirstVictory").Single();
            if (won.ActorId != first.Winner || won.EntityId != first.Election.Value || won.Tick != first.Tick || won.Phase != resultPhase)
                throw new InvalidOperationException("First victory journal mismatch");
        }
        if (_sandboxStartedAtTick is { } started)
        {
            var sandbox = EventsOfType("SandboxStarted").Single();
            if (sandbox.Tick != started || (!IsResearchSandboxEvent(sandbox) &&
                (sandbox.Phase != 1 || sandbox.EntityId != _firstVictory!.Election.Value || sandbox.ActorId != _firstVictory.Winner)))
                throw new InvalidOperationException("Sandbox journal mismatch");
        }
    }

    private void ValidateCompletedBallots(EmploymentGroup[] groups, long[] actors, long period, int resultPhase)
    {
        // Reconstruct numeric employment from the committed journal, not from another copy of Staff.
        // This also validates old ballots after later hiring, construction and new purchases.
        var known = groups.ToDictionary(g => g.Id);
        var counts = _config.Enterprises.ToDictionary(e => e.Id, e => e.Staff);
        foreach (var b in _config.Buildings ?? [])
            if (_buildingTypes[b.TypeId].Kind == BuildingKind.Production) counts.Add(b.Id, b.Staff);
        if(_startingLine is {} line)counts.Add(line.Id,0);
        if(_startingFleet!=null)
            foreach(long id in _startingFleet.Keys.Where(_equipment.ContainsKey))counts.Add(id,0);
        long population = _config.Population;
        var employmentEvents = EmploymentEventTypes
            .SelectMany(type => EventsOfType(type)).OrderBy(e => e.Sequence).ToArray();
        int cursor = 0;
        var choices = new Dictionary<long, long>();
        for (int i = 0; i < _electionResults.Count; i++)
        {
            var r = _electionResults[i];
            if (r.Id.Value != i + 1 || r.VotingTick != checked((i + 1L) * period) || r.VotingTick > Tick ||
                r.Employment.IsDefault || r.Ballots.IsDefault || r.Tally.IsDefault)
                throw new InvalidOperationException("Invalid election result identity");
            while (cursor < employmentEvents.Length && employmentEvents[cursor].Tick <= r.VotingTick)
            {
                var e = employmentEvents[cursor++];
                if ((e.Type is "RoadCrewCreated" or "LoadingPlatformCreated" or "EquipmentPurchased" or "LogisticsPurchased" or "BuildingConstructed") && known.ContainsKey(e.EntityId))
                    counts.Add(e.EntityId, 0);
                else if(e.Type=="WorkshopOutfitCompleted"&&known.ContainsKey(e.Quantity))counts.Add(e.Quantity,0);
                else if(e.Type=="VehicleAssigned"&&known.ContainsKey(e.Quantity))counts.TryAdd(e.Quantity,0);
                // Событие ссылается на машину. Только первая настройка создаёт
                // отдельную группу водителя, в том числе пока у неё ноль работников.
                else if (e.Type == "ServiceCrewConfigured" && _serviceCrews.TryGetValue(e.EntityId, out var crew))
                    counts.TryAdd(crew.Group.Id, 0);
                else if (e.Type == "EmploymentChanged") counts[e.EntityId] = checked(counts[e.EntityId] + (int)e.Quantity);
                else if (e.Type == "PopulationGrew") population = checked(population + e.Quantity);
                else if (e.Type == "PopulationDeclined") population = checked(population - e.Quantity);
                else if (e.Type == "VoteChoiceChanged") choices[e.ActorId!.Value.Value] = long.Parse(e.ReasonCode, CultureInfo.InvariantCulture);
            }
            var expected = counts.OrderBy(c => c.Key).Select(c => new ElectionEmployment(new(c.Key),
                new(known[c.Key].Owner), known[c.Key].Role, c.Value)).ToArray();
            if (!r.Employment.SequenceEqual(expected) || r.Employment.Any(g => g.Headcount < 0) ||
                r.Population != population || r.Unemployed < 0 || r.Population != checked(r.Unemployed + counts.Values.Sum(n => (long)n)) ||
                !r.Ballots.Select(b => b.Voter.Value).SequenceEqual(actors))
                throw new InvalidOperationException("Election employment counted more than once or differs from current voting workforce");
            foreach (var b in r.Ballots)
                if (!_actors.ContainsKey(b.Candidate.Value) || b.BaseWeight != Elections.BaseVote ||
                    b.WorkerWeight != r.Employment.Where(g => g.Owner == b.Voter).Sum(g => (long)g.Headcount) ||
                    b.Candidate.Value != (_politicalCommitments.Values.SingleOrDefault(c => c.Seller == b.Voter && c.Election == r.Id)?.Candidate.Value ?? choices.GetValueOrDefault(b.Voter.Value, b.Voter.Value)))
                    throw new InvalidOperationException("Invalid election ballot weight or choice");
            choices.Clear();
            if (!r.Tally.SequenceEqual(TallyBallots(r.Ballots)) || r.TotalWeight != r.Ballots.Sum(b => b.Weight) ||
                r.TotalWeight != checked(Elections.BaseVote * actors.Length + r.Population - r.Unemployed) ||
                r.Winner != r.Tally.Where(t => (Int128)2 * t.Weight > r.TotalWeight).Select(t => (ParticipantId?)t.Candidate).SingleOrDefault())
                throw new InvalidOperationException("Invalid strict majority or total election weight");
            var ballotEvents = EventsOfType("ElectionBallot",r.Id.Value).ToArray();
            if(Elections.PauseForBallots)
            {
                var submitted=EventsOfType("BallotSubmitted",r.Id.Value).ToArray();
                if(!submitted.Select(e=>e.ActorId!.Value.Value).Order().SequenceEqual(actors) || submitted.Any(e=>e.Tick!=r.VotingTick || e.Phase!=9 ||
                    e.CommandId is not { } command || !_seenCommands.TryGetValue(command,out var input) || !IsImmediateBallot(input) || input.Action.Election!=r.Id ||
                    input.Action.Candidate!=r.Ballots.Single(b=>b.Voter==e.ActorId).Candidate))throw new InvalidOperationException("Invalid submitted ballot journal");
            }
            if (ballotEvents.Length != actors.Length || ballotEvents.Where((e, index) => e.Phase != resultPhase || e.Tick != r.VotingTick ||
                e.ActorId != r.Ballots[index].Voter || e.Quantity != r.Ballots[index].Weight ||
                e.ReasonCode != r.Ballots[index].Candidate.Value.ToString(CultureInfo.InvariantCulture)).Any())
                throw new InvalidOperationException("Election journal ballot mismatch");
            var completed = EventsOfType("ElectionCompleted",r.Id.Value).SingleOrDefault();
            if (completed is null || completed.Tick != r.VotingTick || completed.Phase != resultPhase || completed.Quantity != r.TotalWeight ||
                completed.ReasonCode != (r.Winner?.Value.ToString(CultureInfo.InvariantCulture) ?? "NoMajority"))
                throw new InvalidOperationException("Election journal result mismatch");
        }
    }
}
