using Godot;
using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;

// Внешняя сцена для проверки интерфейса без специальных прав в обычном клиенте.
public partial class DelegationProbe : Control
{
    private static IEnumerable<Node> Tree(Node root)
    {
        foreach(Node n in root.GetChildren())
        {
            yield return n;
            foreach(var child in Tree(n))yield return child;
        }
    }

    public override void _Ready()
    {
        try
        {
            var definition=RunArtifacts.LoadScenario(OS.GetCmdlineUserArgs().Single());
            bool industrial=definition.Economy?.Workshops is {IndustrialPace:>0};
            bool balanced=definition.EconomyProfileId==BalancedCityEconomy.ProfileId;
            bool stable=definition.EconomyProfileId==StableCityEconomy.ProfileId;
            bool development=definition.EconomyProfileId==DevelopmentEconomy.ProfileId;
            bool growing=development || stable || balanced || definition.EconomyProfileId==GrowingCityEconomy.ProfileId;
            string profile=development?"1.21":stable?"1.20":balanced?"1.19":growing?"1.18":industrial?"1.17":"1.16";
            foreach(string language in new[]{"ru","en"})
            {
                var menu=new MapSelectionScreen(language,false,_=>definition,
                    showHome:false,selectEconomy:_=>{},readSetup:(_,_)=>definition);
                AddChild(menu);
                var policy=Tree(menu).OfType<OptionButton>().Single(button=>button.Name=="NpcGeneration");
                var economy=Tree(menu).OfType<OptionButton>().Single(button=>button.Name=="NewGameEconomy");
                void Pick(OptionButton select,int index)
                {
                    select.Select(index);
                    select.EmitSignal(OptionButton.SignalName.ItemSelected,index);
                }
                if (policy.ItemCount!=2 || menu.NpcGeneration!="V1") throw new InvalidOperationException("Original policy options");
                Pick(economy,economy.GetItemIndex(EconomyCatalog.Choices.Single(e=>e.Id==LivingEconomy.ProfileId).Choice!.Value));
                if (policy.ItemCount!=4 || policy.Selected!=0) throw new InvalidOperationException("Living options");
                Pick(policy,2);
                var controller=Playfield.NewEntrepreneur(new ControllerSettings(2,"grain"),definition,menu.NpcGeneration);
                if (controller.Capture().Kind!=EntrepreneurController.LivingKind ||
                    AlgorithmPolicies.Restore(controller.Capture()).Capture().Kind!=EntrepreneurController.LivingKind)
                    throw new InvalidOperationException("V11 checkpoint");
                Pick(economy,economy.GetItemIndex(EconomyCatalog.Choices.Single(e=>e.Id==IndustrialEconomy.ProfileId).Choice!.Value));
                Pick(policy,3);
                var growth=Playfield.NewEntrepreneur(new ControllerSettings(2,"grain"),definition,menu.NpcGeneration);
                if (AlgorithmPolicies.Restore(growth.Capture()).Capture().Kind!=EntrepreneurController.IndustrialKind)
                    throw new InvalidOperationException("V12 checkpoint");
                Pick(policy,4);
                var portfolio=Playfield.NewEntrepreneur(new ControllerSettings(2,"grain"),definition,menu.NpcGeneration);
                if (AlgorithmPolicies.Restore(portfolio.Capture()).Capture().Kind!=EntrepreneurController.PortfolioKind)
                    throw new InvalidOperationException("V13 checkpoint");
                Pick(economy,economy.GetItemIndex(EconomyCatalog.Choices.Single(e=>e.Id==GrowingCityEconomy.ProfileId).Choice!.Value));
                if (policy.ItemCount!=8 || policy.Selected!=4) throw new InvalidOperationException("V13 on 1.18");
                Pick(policy,5);
                var city=Playfield.NewEntrepreneur(new ControllerSettings(2,"grain"),definition,menu.NpcGeneration);
                if (AlgorithmPolicies.Restore(city.Capture()).Capture().Kind!=EntrepreneurController.CityKind)
                    throw new InvalidOperationException("V14 checkpoint");
                Pick(policy,6);
                if (menu.NpcGeneration!="V15") throw new InvalidOperationException("V15 policy");
                if (growing)
                {
                    var efficiency=Playfield.NewEntrepreneur(new ControllerSettings(2,"grain"),definition,menu.NpcGeneration);
                    if (AlgorithmPolicies.Restore(efficiency.Capture()).Capture().Kind!=EntrepreneurController.EfficiencyKind)
                        throw new InvalidOperationException("V15 checkpoint");
                    Pick(policy,7);
                    var cooperative=Playfield.NewEntrepreneur(new ControllerSettings(2,"grain"),definition,menu.NpcGeneration);
                    if (menu.NpcGeneration!="V15.1" || AlgorithmPolicies.Restore(cooperative.Capture()).Capture().Kind!=EntrepreneurController.CooperativeKind)
                        throw new InvalidOperationException("V15.1 checkpoint");
                    GD.Print($"DELSK {profile} · {language} · V15 checkpoint OK");
                }
                Pick(economy,economy.GetItemIndex(EconomyCatalog.Choices.Single(e=>e.Id==BalancedCityEconomy.ProfileId).Choice!.Value));
                if (policy.ItemCount!=9) throw new InvalidOperationException("V16 menu");
                if (balanced)
                {
                    Pick(policy,8);
                    var economyAgent=Playfield.NewEntrepreneur(new ControllerSettings(2,"grain"),definition,menu.NpcGeneration);
                    if (menu.NpcGeneration!="V16" || AlgorithmPolicies.Restore(economyAgent.Capture()).Capture().Kind!=EntrepreneurController.BalancedKind)
                        throw new InvalidOperationException("V16 checkpoint");
                    GD.Print($"DELSK {profile} · {language} · V16 checkpoint OK");
                }
                Pick(policy,8);
                Pick(economy,economy.GetItemIndex(EconomyCatalog.Choices.Single(e=>e.Id==StableCityEconomy.ProfileId).Choice!.Value));
                if (policy.ItemCount!=9 || menu.NpcGeneration!="V1") throw new InvalidOperationException("V17 menu");
                Pick(policy,8);
                if (menu.NpcGeneration!="V17") throw new InvalidOperationException("V17 policy");
                if (stable)
                {
                    var agent=Playfield.NewEntrepreneur(new ControllerSettings(2,"grain"),definition,menu.NpcGeneration);
                    if (AlgorithmPolicies.Restore(agent.Capture()).Capture().Kind!=EntrepreneurController.StableKind)
                        throw new InvalidOperationException("V17 checkpoint");
                    GD.Print($"DELSK {profile} · {language} · V17 checkpoint OK");
                }
                Pick(economy,economy.GetItemIndex(EconomyCatalog.Choices.Single(e=>e.Id==DevelopmentEconomy.ProfileId).Choice!.Value));
                if (policy.ItemCount!=9 || menu.NpcGeneration!="V1") throw new InvalidOperationException("V18 menu");
                Pick(policy,8);
                if (menu.NpcGeneration!="V18") throw new InvalidOperationException("V18 policy");
                if (development)
                {
                    var agent=Playfield.NewEntrepreneur(new ControllerSettings(2,"grain"),definition,menu.NpcGeneration);
                    if (AlgorithmPolicies.Restore(agent.Capture()).Capture().Kind!=EntrepreneurController.DevelopmentKind)
                        throw new InvalidOperationException("V18 checkpoint");
                    GD.Print($"DELSK {profile} · {language} · V18 checkpoint OK");
                }
                Pick(economy,economy.GetItemIndex(EconomyCatalog.CurrentChoice));
                if (policy.ItemCount!=2 || menu.NpcGeneration!="V1" || policy.Selected!=0)
                    throw new InvalidOperationException("Incompatible generation");
                menu.Free();
                GD.Print($"DELSK {profile} · {language} · V11–V14 menu and checkpoint OK");
                var session=new GameSession(new(definition));
                var actor=new ParticipantId(1);
                if (growing)
                {
                    var shop=new ShopTablet(definition,language,a=>session.Send(actor,a));
                    AddChild(shop);
                    shop.Page(3);
                    shop.ShowData(PlayerDesk.Read(session.Engine,actor),[],false);
                    if (!Tree(shop).OfType<Label>().Any(l=>l.Text.Contains("0/2")) ||
                        Tree(shop).OfType<Button>().Any(b=>b.Name=="Pause"))
                        throw new InvalidOperationException("Shop positions");
                    foreach (var (name,used) in new[]{("List",1),("Remove",0)})
                    {
                        Tree(shop).OfType<Button>().Single(b=>b.Name==name).EmitSignal(BaseButton.SignalName.Pressed);
                        session.SetPaused(false);
                        session.Step();
                        var actual=PlayerDesk.Read(session.Engine,actor);
                        shop.ShowData(actual,[],false);
                        if (actual.Retail!.Offers.Count(x=>x.Seller==actor.Value)!=used ||
                            !Tree(shop).OfType<Label>().Any(l=>l.Text.Contains($"{used}/2")))
                            throw new InvalidOperationException(name);
                    }
                    shop.Page(6);
                    if (!Tree(shop).OfType<Label>().Any(l=>l.Text.Contains("‰")) ||
                        !Tree(shop).OfType<Label>().Any(l=>l.Text.Contains(definition.Labor!.MaximumPopulation.ToString()!)))
                        throw new InvalidOperationException("City forecast");
                    shop.Free();
                    GD.Print($"DELSK {profile} · {language} · shop and population OK");
                    continue;
                }
                var plant=PlayerDesk.Read(session.Engine,actor).Enterprises.First().Id;
                var panel=new WorkshopPanel(definition,language,plant.Value,
                    a=>session.Send(actor,a),a=>session.Engine.AccessFor(actor,a));
                AddChild(panel);
                PlayerView Refresh()
                {
                    var view=PlayerDesk.Read(session.Engine,actor);
                    panel.ShowData(view,false);
                    return view;
                }
                PlayerView Press(string name)
                {
                    var button=Tree(panel).OfType<Button>().Single(b=>b.Name==name);
                    if(button.Disabled)throw new InvalidOperationException(name);
                    button.EmitSignal(BaseButton.SignalName.Pressed);
                    session.SetPaused(false);
                    session.Step();
                    return Refresh();
                }
                var before=Refresh();
                if(industrial)
                {
                    var growthPanel=new DevelopmentPanel(definition,language,plant.Value,
                        a=>session.Send(actor,a),a=>session.Engine.AccessFor(actor,a));
                    AddChild(growthPanel);
                    growthPanel.ShowData(before,false);
                    string status=Tree(growthPanel).OfType<Label>().Single(x=>x.Name=="DevelopmentStatus").Text;
                    if(!status.Contains(" → ") || !status.Contains(language=="ru"?"осталось XP":"XP needed"))
                        throw new InvalidOperationException("Upgrade preview: "+status);
                    if(!Tree(panel).OfType<Label>().Any(x=>x.Text.Contains(language=="ru"?"при полном штате":"ticks with full crew")))
                        throw new InvalidOperationException("Recipe duration");
                    growthPanel.Free();
                }
                var hired=Press("HirePorter");
                if(hired.Logistics.Length!=before.Logistics.Length+1 || hired.CashMinor>=before.CashMinor)
                    throw new InvalidOperationException("HirePorter");
                if(industrial)Tree(panel).OfType<CheckButton>().Single(b=>b.Name=="CheckBeforePayment").ButtonPressed=true;
                var started=Press("ApplyPlan");
                var work=started.Enterprises.Single(e=>e.Id==plant).Delegation!;
                if(work.Policy.Planned!=industrial || work.Policy.Paused || !work.Policy.Maintenance || work.Policy.BudgetMinor<=0)
                    throw new InvalidOperationException("ApplyPlan");
                var paused=Press("StopPlan");
                if(paused.Enterprises.Single(e=>e.Id==plant).Delegation?.Policy.Paused!=true)
                    throw new InvalidOperationException("StopPlan");
                GD.Print($"DELSK {profile} · {language} · {plant.Value} · HirePorter, ApplyPlan, StopPlan OK");
                panel.Free();
            }
            GetTree().Quit();
        }
        catch(Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
