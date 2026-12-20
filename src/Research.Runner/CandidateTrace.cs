using System.Globalization;
using System.Text.Json;
using Agents.Algorithmic;
using Agents.Llm;
using Simulation.Core;
using Simulation.Hosting;

internal sealed class CandidateTrace : IDisposable
{
    private const int MaximumRows = 50_000;
    private const long MaximumBytes = 16 * 1024 * 1024;
    private readonly GameSession _session;
    private readonly StreamWriter _writer;
    private readonly string _output;
    private readonly long? _actor;
    private readonly long _first, _last;
    private int _written, _omitted;
    private long _bytes;

    public static CandidateTrace? Configure(Dictionary<string,string> options, GameSession session, string output, long? target)
    {
        bool scope = options.ContainsKey("--trace-actor") || options.ContainsKey("--trace-from") || options.ContainsKey("--trace-to");
        if (options.GetValueOrDefault("--candidate-trace") != "true")
        {
            if (scope) throw new ArgumentException("Trace scope requires --candidate-trace true");
            return null;
        }
        if (target is null || options.GetValueOrDefault("--profile") == "true")
            throw new ArgumentException("Candidate trace requires --ticks and no --profile");
        long? actor = Parse("--trace-actor");
        long first = Parse("--trace-from") ?? session.Engine.Tick, last = Parse("--trace-to") ?? target.Value;
        if (first > last || last > target ||
            actor is { } id && !session.Engine.Configuration().Participants.Any(p=>p.Id==id))
            throw new ArgumentException("Invalid candidate trace scope");
        if (last < session.Engine.Tick) return null;
        return new(session,output,actor,Math.Max(first, session.Engine.Tick),last);

        long? Parse(string name) => options.TryGetValue(name,out var value) ? long.Parse(value,NumberStyles.None,CultureInfo.InvariantCulture) : null;
    }

    private CandidateTrace(GameSession session,string output,long? actor,long first,long last)
    {
        _session=session;_output=output;_actor=actor;_first=first;_last=last;
        Directory.CreateDirectory(output);
        _writer = new(Path.Combine(output,"candidate-trace.jsonl"),false);
        Connect(Observe);
        session.ControllerDecided += Turn;
    }

    private void Connect(Action<AlgorithmicController.ResearchDecision>? observer) =>
        _session.VisitControllers(controller =>
        {
            if (_actor is not null && controller.Actor.Value != _actor) return;
            if (controller is EntrepreneurController v2) v2.ResearchObserver=observer;
            else if (controller is AlgorithmicController algorithm) algorithm.ResearchObserver=observer;
            if (controller is HybridController hybrid) hybrid.ResearchObserver=observer;
        });

    private bool InScope(long tick,long actor) => tick>=_first && tick<=_last && (_actor is null || actor==_actor);

    private void Observe(AlgorithmicController.ResearchDecision trace)
    {
        if (InScope(trace.Tick,trace.Actor)) Write(trace);
    }

    private void Turn(ControllerTurn turn)
    {
        if (!InScope(turn.Tick,turn.Actor.Value)) return;
        Write(new
        {
            turn.Tick, Actor=turn.Actor.Value, Stage="ControllerTurn", turn.Decision.Goal, turn.Decision.Reason,
            Actions=turn.Decision.Actions.Select(a=>a.Kind), turn.CommandIds, turn.Feedback, turn.Decision.ModelTrace
        });
    }

    private void Write<T>(T row)
    {
        if (_written>=MaximumRows || _bytes>=MaximumBytes) { _omitted++; return; }
        var line=JsonSerializer.Serialize(row,SimulationJson.Options);
        int size=System.Text.Encoding.UTF8.GetByteCount(line)+Environment.NewLine.Length;
        if (_bytes+size>MaximumBytes) { _omitted++; return; }
        _writer.WriteLine(line);
        _bytes+=size;
        _written++;
    }

    public void Dispose()
    {
        _session.ControllerDecided -= Turn;
        Connect(null);
        _writer.Dispose();
        File.WriteAllText(Path.Combine(_output,"candidate-trace-index.json"),JsonSerializer.Serialize(new
        {
            Version=1, Actor=_actor, From=_first, To=_last, Rows=_written, OmittedRows=_omitted, MaximumRows, MaximumBytes
        },SimulationJson.Options));
    }
}
