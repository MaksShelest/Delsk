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
            string profile=industrial?"1.17":"1.16";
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
                if (policy.ItemCount!=2 || menu.EntrepreneurV12 || menu.EntrepreneurV11) throw new InvalidOperationException("Original policy options");
                Pick(economy,economy.GetItemIndex(EconomyCatalog.Choices.Single(e=>e.Id==LivingEconomy.ProfileId).Choice!.Value));
                if (policy.ItemCount!=4 || policy.Selected!=0) throw new InvalidOperationException("Living options");
                Pick(policy,2);
                var controller=Playfield.NewEntrepreneur(new ControllerSettings(2,"grain"),definition,menu.EntrepreneurV11);
                if (controller.Capture().Kind!=EntrepreneurController.LivingKind ||
                    AlgorithmPolicies.Restore(controller.Capture()).Capture().Kind!=EntrepreneurController.LivingKind)
                    throw new InvalidOperationException("V11 checkpoint");
                Pick(economy,economy.GetItemIndex(EconomyCatalog.Choices.Single(e=>e.Id==IndustrialEconomy.ProfileId).Choice!.Value));
                Pick(policy,3);
                var growth=Playfield.NewEntrepreneur(new ControllerSettings(2,"grain"),definition,false,menu.EntrepreneurV12);
                if (AlgorithmPolicies.Restore(growth.Capture()).Capture().Kind!=EntrepreneurController.IndustrialKind)
                    throw new InvalidOperationException("V12 checkpoint");
                Pick(economy,economy.GetItemIndex(EconomyCatalog.CurrentChoice));
                if (policy.ItemCount!=2 || menu.EntrepreneurV12 || menu.EntrepreneurV11 || policy.Selected!=0)
                    throw new InvalidOperationException("Incompatible generation");
                menu.Free();
                GD.Print($"DELSK {profile} · {language} · V11/V12 menu and checkpoint OK");
                var session=new GameSession(new(definition));
                var actor=new ParticipantId(1);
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
