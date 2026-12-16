using Godot;
using Simulation.Core;
using Simulation.Hosting;

/// <summary>Только публичные котировки и рецепты. Статистика не зависит от того, открыт ли планшет.</summary>
public partial class ProductDirectory : VBoxContainer
{
    private readonly ScenarioDefinition _scenario;
    private readonly string _language;
    private readonly OptionButton _picker = new() { Name="DirectoryItem", FitToLongestItem=false };
    private readonly Label _price=GameUi.Text("",19), _summary=GameUi.Text(), _market=GameUi.Text(), _uses=GameUi.Text();
    private readonly TextureRect _icon;
    private PlayerView? _view;
    private LocalPrice[] _prices=[];
    private string L(string ru,string en) => PlayerText.Local(_language,ru,en);
    private string Item(string item) => PlayerText.Item(_language,item);
    private string Money(decimal? value) => value.HasValue ? PlayerText.Money(value.Value,_language) : "—";

    public ProductDirectory(ScenarioDefinition scenario, string language)
    {
        Name="ProductDirectory";
        _scenario=scenario;
        _language=language;
        var header=new HBoxContainer();
        _icon=TabletDesign.Art(scenario.Items[0].Id,new(56,56));
        header.AddChild(_icon);
        _picker.SizeFlagsHorizontal=SizeFlags.ExpandFill;
        foreach (var item in scenario.Items) _picker.AddItem(Item(item.Id));
        _picker.ItemSelected+=_=>Refresh();
        header.AddChild(_picker);
        AddChild(header);
        var body=new VBoxContainer();
        GameUi.Price(_price);
        body.AddChild(_price);
        body.AddChild(_summary);
        AddChild(GameUi.Card(body));
        AddChild(GameUi.Card(_market));
        AddChild(new UiDisclosure(L("Производство и применение","Production and uses"),_uses,true));
    }

    public void UpdatePrices(PlayerView view, LocalPrice[] prices)
    {
        _view=view;
        _prices=prices;
        if (Visible) Refresh();
    }

    public void Refresh()
    {
        if (_view?.Market is not { } book || _prices.Length==0) return;
        var item=_scenario.Items[_picker.Selected];
        var price=_prices.Single(p=>p.ItemId==item.Id);
        _icon.Texture=TabletDesign.Texture(item.Id);
        string source = price.Source switch
        {
            "local"=>L("Местная средняя","Local mean"),
            "history"=>L("Средняя за партию","Lifetime mean"),
            "ask"=>L("Ориентир по продаже","Current ask"),
            "bid"=>L("Ориентир по закупке","Current bid"),
            "import"=>L("Ориентир по импорту","Import reference"),
            "export"=>L("Ориентир по экспорту","Export reference"),
            _=>L("Справочная цена профиля","Profile base price")
        };
        _price.Text=source+" · "+Money(price.Guide)+L(" за шт. · объём "," per unit · volume ")+item.UnitVolume;
        string Turnover(LocalTurnover t)=>Money(t.MeanMinor)+" · "+t.Units+L(" шт. · сделок "," units · sales ")+t.Sales;
        _summary.Text=(price.Recent.Sales<3?L("Мало данных о местных сделках","Limited local sales data")+"\n":"")+
            L("За ","Last ")+price.Window+L(" тиков · "," ticks · ")+Turnover(price.Recent)+"\n"+
            L("Вся партия · ","Lifetime · ")+Turnover(price.Lifetime);
        if (price.PreviousMeanMinor is > 0 && price.Recent.MeanMinor is { } recent)
        {
            decimal change=100*(recent/price.PreviousMeanMinor.Value-1);
            _summary.Text+=L("\nК предыдущему периоду · ","\nSince previous period · ")+change.ToString("+0.0;-0.0;0.0")+"%";
        }
        string Person(ParticipantId id)=>WorldSkins.ActorName(id.Value,_language);
        string People(IEnumerable<string> names)=>string.Join(", ",names.Distinct().DefaultIfEmpty("—"));
        string sellers=People(book.Offers.Where(o=>o.ItemId==item.Id && o.Status!=MarketOfferStatus.Closed).Select(o=>Person(o.Seller)));
        string buyers=People((_view.BuyOffers??[]).Where(o=>o.ItemId==item.Id && o.Status=="Open" && o.RemainingQuantity>0).Select(o=>Person(o.Buyer)));
        _market.Text=L("Лавки от ","Stalls from ")+Money(price.Ask)+" · "+sellers+"\n"+
            L("Закупки до ","Buy orders up to ")+Money(price.Bid)+" · "+buyers+"\n"+
            L("Столица покупает · ","Capital buys · ")+Money(price.CapitalBuys)+L("   продаёт · ","   sells · ")+
            Money(price.CapitalSells)+L("   в наличии ","   available ")+price.AvailableImports;
        var recipes=_scenario.Recipes.Where(r=>r.OutputItem==item.Id).ToArray();
        var producers=(_scenario.BuildingTypes??[]).Where(t=>t.Levels.Any(l=>recipes.Any(r=>l.UnlockedRecipes.Contains(r.Id))))
            .Select(t=>PlayerText.Building(_language,t.Id)).ToList();
        if (_scenario.ResourceNodes.Any(n=>n.ItemId==item.Id)) producers.Add(L("добыча","harvesting"));
        var uses=_scenario.Recipes.Where(r=>r.Uses(item.Id)).Select(r=>Item(r.OutputItem)).ToList();
        if (_scenario.BuildingTypes!.Any(t=>t.Levels.Any(l=>l.Materials.Any(m=>m.ItemId==item.Id))))
            uses.Add(L("строительство","construction"));
        _uses.Text=L("Источники · ","Sources · ")+People(producers)+"\n"+
            string.Join("\n",recipes.Select(r=>string.Join(" + ",r.Ingredients.Select(i=>Item(i.ItemId)+" ×"+i.Quantity))+
                " → "+Item(item.Id)+" ×"+r.OutputQuantity))+"\n"+L("Применение · ","Used for · ")+People(uses);
    }
}
