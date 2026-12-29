using Godot;
using Simulation.Core;
using Simulation.Hosting;

public partial class SupplyProbe : Node
{
    public override void _Ready()
    {
        try
        {
            var session=CheckpointStore.Decode(System.IO.File.ReadAllText(OS.GetEnvironment("DELSK_E6711_PROBE")));
            var scenario=session.Engine.Configuration();
            foreach(var language in new[]{"ru","en"})
            {
                var view=PlayerDesk.Read(session.Engine,new(1));
                var truck=view.Retail!.Routes.Single().Vehicle;
                GameAction? sent=null;
                void Submit(GameAction a)=>sent=a;
                ActionAccess Check(GameAction a)=>session.Engine.AccessFor(new(1),a);
                var panel=new PlayerTablet(scenario,language,Submit,Check);
                AddChild(panel);
                panel.ShowData(view,false,false);
                var control=(SupplyPanel)panel.FindChildren("*","SupplyPanel",true,false).FirstOrDefault()!;
                if(control==null)control=Walk(panel).OfType<SupplyPanel>().Single();
                control.ShowData(view,false);
                var order=Walk(control).OfType<Button>().Single(b=>b.Name.ToString().StartsWith("EndWholesale"));
                if(order.Disabled)throw new System.Exception("Active order is unavailable");
                order.EmitSignal(Button.SignalName.Pressed);
                if(sent?.ContractId!=view.Retail.Wholesale.Single().Order.Id)throw new System.Exception("Wrong bilateral order");
                var route=new TruckPlanner(scenario,language,truck,Submit);
                AddChild(route);
                route.ShowData(view,false);
                var end=Walk(route).OfType<Button>().Single(b=>b.Name=="FinishTrip");
                if(end.Disabled||!end.Visible)throw new System.Exception("Missing finish button");
                end.EmitSignal(Button.SignalName.Pressed);
                if(sent?.Kind!=ActionKind.FinishItinerary||sent.VehicleId!=truck)throw new System.Exception("Wrong truck");
                GD.Print($"SUPPLY_PROBE_OK {language} {truck} {view.Tick}");
                panel.QueueFree();
                route.QueueFree();
            }
            GetTree().Quit();
        }
        catch(System.Exception ex) {GD.PrintErr(ex);GetTree().Quit(1);}
    }
    private static IEnumerable<Node> Walk(Node node) => node.GetChildren().SelectMany(child=>Walk(child).Prepend(child));
}
