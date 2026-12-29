using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Agents.Llm;
using Simulation.Core;

// Владелец очереди распределяет только слоты. HTTP, промпт и срок остаются у ModelRuntime.
internal sealed class ExecutorSlot(TcpClient client,string endpoint,int? threads,bool hold) : IDisposable
{
    internal string Endpoint => endpoint;
    internal int? Threads => threads;
    internal bool Hold => hold;

    internal static async Task<ExecutorSlot> Acquire(ModelRequest request, OllamaSettings? ollama,
        OpenAiSettings? open, CancellationToken token,int? strategySlots=null)
    {
        var client = new TcpClient();
        try
        {
            int port=int.Parse(Environment.GetEnvironmentVariable("DELSK_SLOTS")!);
            await client.ConnectAsync(IPAddress.Loopback,port,token);
            var row=new {
                Token=Environment.GetEnvironmentVariable("DELSK_ATTEMPT"), Id=Guid.NewGuid().ToString("N"),
                Actor=request.ActorId,request.DecisionId,request.RequestedTick,
                Endpoint=ollama?.Endpoint??open!.Endpoint, Model=ollama?.Model??open!.Model,
                StrategySlots=strategySlots, Context=ollama?.ContextTokens, Provider=ollama is null?"openai":"ollama",
                Output=ollama?.MaximumOutputTokens??open!.MaximumOutputTokens,
                Temperature=ollama?.Temperature??open!.Temperature, Seed=ollama?.Seed??open?.Seed
            };
            var stream=client.GetStream();
            await stream.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(row,SimulationJson.Options)+"\n"),token);
            using var reader=new StreamReader(stream,Encoding.UTF8,false,1024,leaveOpen:true);
            string json=await reader.ReadLineAsync(token)??"{}";
            using var ack=JsonDocument.Parse(json);
            if(!ack.RootElement.TryGetProperty("url",out var url))throw new IOException("ExecutorUnavailable");
            int? threads=ack.RootElement.TryGetProperty("threads",out var n)&&n.ValueKind==JsonValueKind.Number?n.GetInt32():null;
            return new(client,url.GetString()!,threads,ack.RootElement.GetProperty("hold").GetBoolean());
        }
        catch {client.Dispose();throw;}
    }

    internal async Task Complete(string outcome,CancellationToken token)
    {
        var stream=client.GetStream();
        await stream.WriteAsync(Encoding.UTF8.GetBytes(outcome+"\n"),token);
        // Отмена попытки на стороне владельца делает поздний ответ непригодным.
        var ack=new byte[1];
        if(await stream.ReadAsync(ack,token)!=1 || ack[0]!=1)throw new IOException("AttemptExpired");
    }

    public void Dispose()=>client.Dispose();
}
