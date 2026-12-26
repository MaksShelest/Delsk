using Godot;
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
            foreach(string language in new[]{"ru","en"})
            {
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
                var hired=Press("HirePorter");
                if(hired.Logistics.Length!=before.Logistics.Length+1 || hired.CashMinor>=before.CashMinor)
                    throw new InvalidOperationException("HirePorter");
                var started=Press("ApplyPlan");
                var work=started.Enterprises.Single(e=>e.Id==plant).Delegation!;
                if(work.Policy.Paused || !work.Policy.Maintenance || work.Policy.BudgetMinor<=0)
                    throw new InvalidOperationException("ApplyPlan");
                var paused=Press("StopPlan");
                if(paused.Enterprises.Single(e=>e.Id==plant).Delegation?.Policy.Paused!=true)
                    throw new InvalidOperationException("StopPlan");
                GD.Print($"DELSK 1.16 · {language} · {plant.Value} · HirePorter, ApplyPlan, StopPlan OK");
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
