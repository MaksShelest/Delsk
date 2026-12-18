using Simulation.Core;

namespace Simulation.Hosting;

public static class RealEconomyV17
{
    public const string ProfileId="real-economy-v1-7";
    public static EconomyProfile Create(EconomyProfile control)
    {
        var basis=RealEconomyV16.Create(control);
        var w=basis.World;
        var rules=w.Rules;
        var settings=new IndustrialRules();
        var content=rules.ProductionContent!;
        var development=rules.Development!;
        Dictionary<string,long> price=new()
        {
            ["plank"]=185,["gravel"]=90,["glass"]=200,["concrete"]=180,["asphalt"]=215,
            ["steel"]=420,["copper"]=900,["wire"]=1250,["flour"]=140,["sugar"]=60,["bread"]=50,
            ["pastry"]=65,["curd"]=450,["cream"]=400,["furniture"]=3100,["window"]=2600,["cheese"]=750,
            ["motor"]=8000,["conveyor"]=23200,["coke"]=120,["bitumen"]=220,["beam"]=700,["steel_sheet"]=690
        };
        ItemDefinition[] extra=[new("oil",2,80),new("coal",2,45),new("quartz",2,75),new("bauxite",3,65),
            new("box",1,65),new("lubricant",1,200),new("plastic",1,220),new("aluminum",2,450),
            new("spare",1,800),new("chip",1,600),new("board",1,1500),new("controller",2,7200),new("electronics",3,4500)];
        var items=w.Items.Select(i=>i with {BasePriceMinor=price.GetValueOrDefault(i.Id,i.BasePriceMinor)}).Concat(extra).ToArray();
        var recipes=w.Recipes.Select(r=>r.Id switch {
            "smelt_copper"=>r with {Inputs=[new("copper_ore",32)]},
            "mix_asphalt"=>r with {OutputQuantity=12,Inputs=[new("bitumen",2),new("gravel",7),new("sand",5)]},
            "assemble_conveyor"=>r with {Inputs=[new("motor",1),new("plank",8),new("steel",10)]},
            _=>r
        }).ToList();
        var versions=content.Versions.ToList();
        var industries=development.Industries.ToDictionary(i=>i.Id,i=>i.Products.ToList());
        void Add(string industry,int tech,string item,int qty,int ticks,int staff,params MaterialCost[] inputs)
        {
            if(!industries.TryGetValue(industry,out var products))industries.Add(industry,products=[]);
            string id="make_"+item;
            for(int version=1;version<=3;version++)
            {
                string key=version==1?id:id+"_v"+version;
                int level=version==1?tech:version+2;
                recipes.Add(new(key,OutputItem:item,OutputQuantity:qty,FullStaffTicks:ticks,RequiredStaff:staff,
                    MinimumStaff:Math.Max(2,staff/4),Inputs:[..inputs.OrderBy(m=>m.ItemId,StringComparer.Ordinal)]){BaseFullStaffTicks=ticks});
                versions.Add(new(id,key,version,level));
                products.Add(new(key,item,qty,Math.Max(1,100/qty),level));
            }
        }
        Add("woodworking",2,"box",20,7,5,new MaterialCost("plank",4));
        Add("metallurgy",2,"aluminum",8,12,10,new("bauxite",18),new("coke",4));
        Add("machinery",1,"spare",4,10,9,new MaterialCost("steel",4));
        Add("chemical",1,"coke",9,6,6,new MaterialCost("coal",12));
        Add("chemical",1,"lubricant",8,8,7,new MaterialCost("oil",10));
        Add("chemical",2,"bitumen",8,7,7,new MaterialCost("oil",12));
        Add("chemical",3,"plastic",10,10,9,new MaterialCost("oil",12));
        Add("electronics",1,"chip",8,12,10,new("quartz",10),new("copper",2));
        Add("electronics",2,"board",5,15,12,new("chip",4),new("plastic",2),new("copper",2));
        Add("electronics",3,"controller",1,13,10,new("board",2),new("wire",1),new("aluminum",1));
        Add("electronics",4,"electronics",1,16,12,new("board",1),new("plastic",2));
        var imports=items.Select(i=>new ImportSupply(i.Id,
            content.Imports.FirstOrDefault(x=>x.ItemId==i.Id)?.Package??Math.Clamp(50000/i.BasePriceMinor,6,100),
            240,(i.BasePriceMinor*settings.Terms(i.Id).Ask+99)/100));
        var template=w.BuildingTypes.Single(b=>b.Id=="woodworking");
        BuildingLevelDefinition Level(BuildingTypeDefinition b,BuildingLevelDefinition l)
        {
            if(b.Kind==BuildingKind.Warehouse)return l;
            if(b.Kind==BuildingKind.Shop)return l.Level switch
            {
                2=>l with {PriceMinor=10000,Materials=[new("wood",10)]},
                3=>l with {PriceMinor=30000,Materials=[new("plank",15),new("gravel",8),new("steel",4)]},
                4=>l with {PriceMinor=75000,Materials=[new("plank",25),new("concrete",12),new("steel",8),new("glass",4)]},
                _=>l
            };
            var costs=l.Level switch
            {
                2=>l with {PriceMinor=12000,Materials=[new("plank",8),new("gravel",6)]},
                3=>l with {PriceMinor=25000,Materials=[new("plank",12),new("gravel",10),new("steel",4)]},
                4=>l with {PriceMinor=50000,Materials=[new("plank",16),new("steel",8),new("concrete",8),new("glass",2)]},
                5=>l with {PriceMinor=90000,Materials=[new("plank",20),new("steel",12),new("concrete",16),new("controller",1)]},
                _=>l with {PriceMinor=b.Id switch{"materials"=>22000,"chemical"=>40000,"electronics"=>55000,_=>l.PriceMinor}}
            };
            var primary=b.Id is "chemical" or "electronics"?industries[b.Id][0].RecipeId:l.RecipeId;
            return costs with {RecipeId=primary,AdditionalRecipeIds=[..industries[b.Id]
                .Where(x=>x.TechnologyLevel<=l.Level&&x.RecipeId!=primary).Select(x=>x.RecipeId)]};
        }
        var buildings=w.BuildingTypes.Append(template with {Id="chemical"}).Append(template with {Id="electronics"})
            .Select(b=>b with {Levels=[..b.Levels.Select(l=>Level(b,l))]}).ToArray();
        string[] minerals=["oil","coal","quartz","bauxite"];
        var mine=w.Resources!.Single(x=>x.ItemId=="iron_ore");
        var profile=VNextLabEconomyProfile.ResolveCustom(basis with {Id=ProfileId,VNext=null,World=w with {
            Items=items,Recipes=[..recipes],BuildingTypes=buildings,PlotPriceMinor=1000,
            Resources=[..w.Resources!,..minerals.Select(x=>mine with {ItemId=x})],
            EquipmentTypes=[..w.EquipmentTypes.Select(t=>t.Id!="extract_mine"?t:t with {
                Items=[..t.Items,..minerals],Levels=[..t.Levels.Select(l=>l with {
                    OutputByResource=[..l.OutputByResource,..minerals.Select(m=>new MaterialCost(m,3*l.Level))]})]})],
            Rules=rules with {Industry=settings,CityDemand=rules.CityDemand! with {PeriodTicks=100,WagePercent=20,AidPercent=0},
                Development=development with {Industries=[..industries.Select(p=>new DevelopmentIndustry(p.Key,[..p.Value]))]},
                ProductionContent=content with {Versions=[..versions],Imports=[..imports]}}
        }});
        return profile with {VNext=basis.VNext! with {
            ProjectionPayloadSha256=VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(profile)),
            ActiveCapabilities=[..basis.VNext.ActiveCapabilities,ProfileId]}};
    }

    // Только явный опыт лаборатории. Вложенный капитал входит в начальную оценку.
    internal static ScenarioDefinition Pilot(ScenarioDefinition s)
    {
        if(s.Layout?.SourceId!=PlayMaps.LongTractV3ScenarioId||s.EconomyProfileId!=VNextLabEconomyProfile.CustomId)
            throw new ArgumentException("Для подготовленных заводов нужен эксперимент на Длинном тракте v3");
        var buildings=(s.Buildings??[]).ToList();
        var plots=s.Plots!.ToDictionary(p=>p.Position);
        long id=buildings.Max(b=>b.Id);
        string[] types=["chemical","metallurgy","electronics"];
        for(int i=0;i<types.Length;i++)
        {
            long owner=s.Participants[i+1].Id;
            var lot=s.Layout.IndustrialLots.First(l=>l.Cells.All(c=>plots[c].OwnerId==null)&&IndustrialParcels.TryFrame(l)!=null);
            foreach(var cell in lot.Cells)plots[cell]=plots[cell] with {OwnerId=owner};
            buildings.Add(new(++id,owner,IndustrialParcels.TryFrame(lot)!.Value.Anchor,types[i],Enabled:true));
        }
        return s with {Plots=[..s.Plots!.Select(p=>plots[p.Position])],Buildings=[..buildings]};
    }

    // Наложение на свободные клетки вдоль существующих подъездов. Исходная карта неизменна.
    internal static ScenarioDefinition Minerals(ScenarioDefinition map,ResourceTypeBalance[] resources)
    {
        if(map.Layout is not {SourceId:PlayMaps.LongTractV3ScenarioId} layout ||
            layout.ResourceDistricts.Any(x=>x.Item=="oil"))return map;
        var districts=layout.ResourceDistricts.ToList();
        var nodes=map.ResourceNodes.ToList();
        void Add(string item,int x,int z,int dz)
        {
            Cell[] cells=[new(x,z),new(x+1,z),new(x,z+dz),new(x+1,z+dz)];
            var rule=resources.Single(r=>r.ItemId==item);
            districts.Add(new($"{item}-{x}",item,item,cells,cells[..2]));
            nodes.AddRange(cells.Select((p,i)=>new ResourceNodeDefinition(item,p,i<2?rule.Public:rule.Private)));
        }
        Add("coal",51,12,-1);
        Add("coal",24,12,-1);
        Add("bauxite",52,15,1);
        Add("bauxite",28,15,1);
        Add("oil",13,12,-1);
        Add("quartz",30,12,-1);
        return map with {ResourceNodes=[..nodes],Layout=layout with {ResourceDistricts=[..districts],Assignment=layout.Assignment+", industry-17"}};
    }
}
