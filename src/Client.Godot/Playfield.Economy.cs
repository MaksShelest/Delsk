using Godot;
using Simulation.Hosting;

public partial class Playfield
{
    private int _newRealEconomy;
    private EconomyProfile ReadEconomy(string? mapKey=null)
    {
        var args = OS.GetCmdlineUserArgs(); int option = System.Array.IndexOf(args, "--economy");
        if (option >= 0)
        {
            if (option + 1 >= args.Length) throw new System.ArgumentException("--economy requires a JSON path");
            return EconomyProfile.Load(args[option + 1]);
        }
        if(PlayMaps.IsDesigned(mapKey??_mapKey))
        {
            var mobile=EconomyProfile.Read(Text("Play.i4-mobile-equipment.json"));
            if (!PlayMaps.UserCatalog.Contains(mapKey??_mapKey)) return mobile;
            var control = VNextI6C8DBalanceProfile.ForOrdinaryMap(mobile);
            return _newRealEconomy switch
            {
                1 => RealEconomyV1.Create(control),
                2 => RealEconomyV11.Create(control),
                _ => control
            };
        }
        string project = ProjectSettings.GlobalizePath("res://");
        string path = System.IO.Path.GetFullPath(System.IO.Path.Combine(project, "../../config/economy.json"));
        return System.IO.File.Exists(System.IO.Path.Combine(project,"project.godot")) && System.IO.File.Exists(path)
            ? EconomyProfile.Load(path) : EconomyProfile.Read(Text("Play.economy.json"));
    }
}
