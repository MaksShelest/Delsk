using Simulation.Core;

sealed partial class Study
{
    // Земля и помещения в изолированных пробах заданы сценарием. Сырья, опыта,
    // товаров, персонала и техники на старте нет. Расстановка D в City не меняется.
    ScenarioDefinition Fixture(ScenarioDefinition control)
    {
        (int owner, string type, int level)[] plants = name[0] switch
        {
            'B' => [(1, "food", 1), (2, "food", 1)],
            'D' => [(1, "dairy", 1), (2, "dairy", 1)],
            'L' => [(1, "dairy", 3)],
            'P' => [(1, "food", 3), (2, "food", 2), (3, "dairy", 1), (4, "food", 1)],
            'F' => [(1, "woodworking", 2), (2, "metallurgy", 1), (3, "chemical", 1)],
            'M' => [(1, "machinery", 1), (2, "metallurgy", 2), (3, "chemical", 1)],
            'G' => [(1, "food", 1), (2, "food", 1)],
            'R' => [(1, "dairy", 1), (2, "dairy", 1)],
            _ => throw new ArgumentException(name)
        };
        var buildings = control.Buildings!.Select(b => plants.Any(p => p.owner == b.OwnerId) ? b with { Level = 3 } : b).ToList();
        var plots = control.Plots!.ToArray();
        foreach (var (owner, type, level) in plants)
        {
            var lot = control.Layout!.IndustrialLots[owner + 3];
            var home = IndustrialParcels.TryFrame(lot)!.Value.Anchor;
            plots = plots.Select(p => lot.Cells.Contains(p.Position) ? p with { OwnerId = owner } : p).ToArray();
            buildings.Add(new(100 + owner, owner, home, type, level));
        }
        return control with
        {
            Elections = control.Elections! with { PauseForBallots = false },
            Participants = [.. control.Participants.Select(p => plants.Any(x => x.owner == p.Id) ? p with { CashMinor = 150000 } : p)],
            Plots = plots,
            Buildings = [.. buildings]
        };
    }

    void Execute()
    {
        limit = 7000;
        switch (name[0])
        {
            case 'B': Bread(); break;
            case 'D': Dairy(); break;
            case 'F': Furniture(); break;
            case 'M': Motor(); break;
            case 'P': Pastry(); break;
            case 'L': LateDairy(); break;
            case 'R': case 'G': Route(); break;
            default: throw new ArgumentException(name);
        }
    }

    void Bread()
    {
        Cart(1);
        Gather("grain", 14, Plant.InputId);
        Produce("mill_flour", 1);
        Mark("flour");
        if (name == "B1") Export(Plant.OutputId, "flour", 14, 1400);
        else
        {
            if (name == "B3")
            {
                Display("flour", 14, 150);
                Cart(2);
                Buy(1, "flour", 14);
            }
            else Carry(Plant.OutputId, Plant.InputId, "flour", 14);
            Produce("bake_bread", 7);
            Mark("bread");
            var local = name switch { "B2export" => 0, "B2mix" => 96, _ => 168 };
            if (local > 0) Display("bread", local, 61);
            if (local < 168) Export(Plant.OutputId, "bread", 168 - local, 1450);
        }
        Until(1500);
    }
    void Dairy()
    {
        // Участник 1 стартует в молочной отрасли, 2 — в стройматериалах.
        Cart(name == "Dother" ? 2 : 1);
        if (name is "D1" or "Dother" or "D3")
        {
            List("milk", name == "D3" ? 210 : 182);
            Gather("milk", 12, Shop.InputId);
            if (name != "D3") { Until(1200); return; }
            Cart(2);
            Buy(1, "milk", 12);
        }
        else Gather("milk", 12, Plant.InputId);
        Produce("make_cheese", 2);
        int local = name switch { "D2local" => 8, "D2mix" => 2, _ => 0 };
        if (local > 0) Display("cheese", local, 632);
        if (local < 8) Export(Plant.OutputId, "cheese", 8 - local, 1150);
        Until(1200);
    }
}
