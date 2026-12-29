#:property PublishAot=false
#:property RestorePackagesWithLockFile=false
#:project ../../../src/Simulation.Hosting/Simulation.Hosting.csproj
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Simulation.Core;
using Simulation.Hosting;

// Фикстура E3 из теста InvoiceIsUnseenUntilViewedAndPaymentDoesNotMarkItViewedOrPayTwice.
// Ускоряем только выставление счетов. Никаких записей в книгу в обход игры.
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var original = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(args[0]), SimulationJson.Options)!;
var rules = original.Economy!;
var setup = original with { Economy = rules with { Billing = rules.Billing! with { InvoicePeriod = 1 } } };
var session = new GameSession(new SimulationEngine(setup), researchMode: ResearchMode.Fast);
ParticipantId owner = new(1);
void Execute(GameAction action)
{
    var command = session.Send(owner, action);
    session.Step();
    var result = session.Engine.Result(command)!;
    if (result.Status != ResultStatus.Accepted) throw new InvalidOperationException(result.ReasonCode);
    while (session.Engine.Observe(owner).Participant.Busy) session.Step();
}
void Move(Cell cell) => Execute(new(ActionKind.MoveTo, Target: cell));
var fleet = session.Engine.FleetOf(owner)!;
Move(fleet.Dealer);
long vehicle = fleet.Stock.First(x => x.ModelId == "sputnik20").Id;
Execute(new(ActionKind.BuyVehicle, VehicleId: vehicle));
session.AdvanceTo(session.Engine.Tick + 5);
Move(session.Engine.FleetOf(owner)!.Vehicles.Single(v => v.Vehicle.Id == vehicle).Position);
Execute(new(ActionKind.BoardVehicle, VehicleId: vehicle));
Move(new(6,1));

Console.WriteLine("run,legs,invoices,from,to,cpuMs,wallMs,bytes,billingMs,billingBytes,hash");
var process = Process.GetCurrentProcess();
long mark = 0, bytes = 0, validation = 0, billingBytes = 0;
session.Engine.InvariantBoundary += phase =>
{
    if (phase == "ValidateRoads")
    {
        bytes = GC.GetAllocatedBytesForCurrentThread();
        mark = Stopwatch.GetTimestamp();
    }
    else if (phase == "ValidateBilling")
    {
        validation += Stopwatch.GetTimestamp() - mark;
        billingBytes += GC.GetAllocatedBytesForCurrentThread() - bytes;
    }
};
for (int legs = 0; legs <= 60; legs++)
{
    if (legs > 0) Move(new(legs % 2 == 0 ? 6 : 16, 1));
    if (legs is not (0 or 20 or 60)) continue;
    session.AdvanceTo(session.Engine.Tick + 100);
    var account = session.Engine.AccountOf(owner);
    int count = account.InvoiceCount;
    if (account.DebtMinor != 0) throw new InvalidOperationException("Unpaid");
    long start = session.Engine.Tick;
    validation = billingBytes = 0;
    var cpu = process.TotalProcessorTime;
    long allocated = GC.GetAllocatedBytesForCurrentThread();
    var clock = Stopwatch.StartNew();
    for (int i = 0; i < 500; i++)
    {
        session.Step();
        if (session.Engine.AccountOf(owner).InvoiceCount != count)
            throw new InvalidOperationException($"History changed at tick {session.Engine.Tick}, expected {count} invoices");
    }
    clock.Stop();
    long delta = GC.GetAllocatedBytesForCurrentThread() - allocated;
    var spent = process.TotalProcessorTime - cpu;
    var hash = session.Engine.ComputeStateHash();
    Console.WriteLine($"{args[1]},{legs},{count},{start},{session.Engine.Tick},{spent.TotalMilliseconds:F3},{clock.Elapsed.TotalMilliseconds:F3},{delta},{1000.0 * validation / Stopwatch.Frequency:F3},{billingBytes},{hash}");
}
