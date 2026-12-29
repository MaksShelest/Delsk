using Simulation.Core;

namespace Simulation.Hosting;

// Фиксированные проекции с собственными идентификаторами. Все параметры
// становятся правилами сценария до старта, при загрузке не вычисляются заново.
public static class CapacityEconomy
{
    public const string ProfileId = "real-economy-v1-23";
    private sealed record Trial(int Cycle=0, int Budget=65, int Staff=100, int Service=500, int Adaptive=0, bool Variable=false, bool KeepMinimum=false, bool ServicePricing=false);
    private static readonly Dictionary<string,Trial> Cases = new(StringComparer.Ordinal)
    {
        ["23"] = new(Cycle:1, Service:750),
        ["23-adaptive"] = new(Adaptive:1),
        ["23-adaptive2"] = new(Adaptive:2),
        ["23-trade-supply"] = new(Budget:70, Adaptive:2),
        ["23-service"] = new(ServicePricing:true),
        ["23-buffer"] = new(Variable:true),
        ["23-light"] = new(Cycle:125, Staff:85, Service:625, KeepMinimum:true),
        ["23-city"] = new(Cycle:125, Budget:70, Staff:85, Service:625, KeepMinimum:true),
        ["23-even"] = new(Cycle:150, Service:650),
        ["23-shift"] = new(Cycle:1, Staff:80, Service:750),
        ["23-income70"] = new(Budget:70),
        ["23-income75"] = new(Budget:75),
        ["23-consumption"] = new(Cycle:1, Budget:70, Staff:80, Service:750)
    };

    public static bool Contains(string? id) => id!=null && id.StartsWith("real-economy-v1-",StringComparison.Ordinal)
        && Cases.ContainsKey(id["real-economy-v1-".Length..]);

    private static int Factor(string id,int cycle)
    {
        if (cycle==0 || id is "draw_wire" or "roll_beams" or "roll_sheet" or "assemble_conveyor" or "make_electronics")
            return 100;
        if (cycle!=1) return cycle;
        return id switch
        {
            "assemble_drive" or "make_prochip" => 300,
            "make_cheese" or "make_curd" or "make_cream" or "make_chip" or "make_board" => 250,
            "crush_stone" or "make_glass" or "mix_concrete" or "mix_asphalt" or "mill_flour" or "make_sugar" or
                "bake_bread" or "bake_milk" or "bake_curd" or "bake_cream" or "make_spare" => 200,
            "make_coke" or "make_lubricant" or "make_bitumen" or "make_plastic" or "plastic_box" => 175,
            _ => 150
        };
    }

    public static EconomyProfile Create(EconomyProfile control,string code="23")
    {
        if (!Cases.TryGetValue(code,out var trial)) throw new ArgumentException("Unknown capacity trial",nameof(code));
        var basis=DevelopmentEconomy.Create(control);
        var world=basis.World;
        var rules=world.Rules;
        var industry=rules.Industry!;
        var shops=rules.Workshops!;
        var city=industry.City!;
        // Сумма базовых полей должна совпадать с WagePercent. Фактическое
        // деление текущего бюджета в 1.21+ определяют исходные Policy.Shares.
        int step=(trial.Budget-65)/5;
        var variant=VNextLabEconomyProfile.ResolveCustom(basis with
        {
            Id="real-economy-v1-"+code, VNext=null, World=world with
            {
                Recipes=[..world.Recipes.Select(r=>
                {
                    if(trial.Staff==100 || r.RequiredStaff<=2) return r;
                    int staff=Math.Max(2,(r.RequiredStaff*trial.Staff+50)/100);
                    return r with {RequiredStaff=staff,MinimumStaff=trial.KeepMinimum ? r.MinimumStaff : (staff+4)/5};
                })],
                Rules=rules with
                {
                    EnterpriseSupply=rules.EnterpriseSupply! with
                    {
                        Continuous=rules.EnterpriseSupply!.Continuous! with
                        {
                            AdaptiveMaintenance=trial.Adaptive>0,
                            AdaptiveMaintenanceV2=trial.Adaptive==2,
                            ServicePricing=trial.ServicePricing
                        }
                    },
                    Workshops=shops with {Schedule=[..shops.Schedule.Select(x=>x with
                        {Ticks=(x.Ticks*Factor(x.Id,trial.Cycle)+50)/100})]},
                    Industry=industry with
                    {
                        Supply=industry.Supply! with {ServiceTicks=trial.Service},
                        City=city with
                        {
                            Food=city.Food+3*step, Household=city.Household+step,Other=city.Other+step,
                            Policy=city.Policy! with {VariableSpending=trial.Variable}
                        }
                    },
                    CityDemand=rules.CityDemand! with {WagePercent=trial.Budget}
                }
            }
        });
        return variant with {VNext=basis.VNext! with
        {
            ProjectionPayloadSha256=VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(variant)),
            ActiveCapabilities=[..basis.VNext.ActiveCapabilities,variant.Id]
        }};
    }
}
