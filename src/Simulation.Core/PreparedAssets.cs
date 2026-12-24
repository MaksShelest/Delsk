namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    // Начальные активы выводятся из неизменяемой конфигурации при создании и загрузке.
    // Это не оплаченные сделки. Идентификаторы и собственники проверяются отдельно от чеков.
    private Dictionary<long,(long Owner,string Model,long Cargo)>? _startingFleet;
    private (long Parent,long Id)? _startingLine;

    private long StartingExperience(long owner,string industry) =>
        _config.NewGame?.PreparedSupply==true && _config.Buildings!.Any(b=>b.OwnerId==owner && b.TypeId==industry)
            ? DevelopmentRules.Threshold(3) : 0;

    private void InitializePreparedAssets()
    {
        if(_config.NewGame?.PreparedSupply!=true)return;
        if(SupplyProfile==null || _actors.Count!=10 || _enterprises.Count!=10 || !ParallelWorkshops || !UsesEquipmentClasses)
            throw new ArgumentException("Invalid prepared city");
        _startingFleet=[];
        void Vehicle(long owner,string name,Cell place,string? item=null)
        {
            var model=Model(name);
            long cargo=_nextId++, id=_nextId++;
            var tx=_economy.Begin(Tick);
            tx.CreateInventory(cargo,owner,place,model.CapacityVolume);
            tx.Commit();
            _vehicles.Add(id,new(id,new(owner),name,new(cargo)));
            _startingFleet.Add(id,(owner,name,cargo));
            if(model.EquipmentTypeId is not {} typeId)return;
            var type=_config.EquipmentTypes!.Single(t=>t.Id==typeId);
            if(item==null || !type.Accepts(item))throw new ArgumentException("Invalid starting machine");
            _equipment.Add(id,new(id,owner,place,cargo,type,model.EquipmentLevel)
                {Deployed=true,ResourceItemId=item==type.ItemId?null:item,Mode=EquipmentMode.Off,Reason="UserPaused"});
        }
        foreach(var plant in _enterprises.Values.OrderBy(e=>e.Definition.Id))
        {
            var def=plant.Definition;
            Vehicle(def.OwnerId,"sputnik20",def.Position);
            if(_startingLine==null && def.BuildingTypeId=="food")
            {
                long id=_nextId++;
                var recipe=_config.Recipes.Single(r=>r.Id=="mill_flour");
                _additionalWorkshops.Add(id,new(def with {Id=id,Staff=0,Enabled=false,RecipeId=recipe.Id},plant.Input,plant.Output,recipe));
                _workshopParents.Add(id,def.Id);
                _startingLine=(def.Id,id);
            }
        }
        foreach(var node in _config.ResourceNodes.Where(n=>n.Rules?.InitialOwner!=null))
            Vehicle(node.Rules!.InitialOwner!.Value,node.ItemId=="grain"?"extractor_field_1":"extractor_dairy_1",node.Position,node.ItemId);
        if(_startingFleet.Count!=12 || _startingLine==null)throw new ArgumentException("Incomplete prepared city");
    }
}
