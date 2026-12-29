using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

internal sealed partial class DecisionJournal
{
    // Отдельный снимок наблюдателя не меняет формат сохранения Core и его хеш.
    private sealed record Index(int Version,long Tick,string State,bool Extended,long From,long Next,long Length,
        string Digest,Row[] Open,Dictionary<long,Row> Holds,Dictionary<long,Row> Batches,
        Dictionary<long,long> Latest,Dictionary<string,long> Commands,Dictionary<string,long> Products);

    private static string PathFor(string path,long tick)=>path+".decisions-t"+tick+".zip";
    private const int MaxIndex=32<<20;
    private const long MaxArchive=8L<<30;

    internal void Capture(string checkpoint)
    {
        Live();
        string path=PathFor(checkpoint,session.Engine.Tick);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        try
        {
            output.Position=0;
            string digest=Convert.ToHexString(SHA256.HashData(output));
            var index=new Index(1,session.Engine.Tick,session.Engine.ComputeStateHash(),extended,from,next,
                output.Length,digest,open.Values.ToArray(),holds,batches,latest,commandOrder.ToDictionary(k=>k,k=>commands[k]),products);
            byte[] metadata=JsonSerializer.SerializeToUtf8Bytes(index,Json);
            if(metadata.Length>MaxIndex||output.Length>MaxArchive) throw new InvalidDataException("JournalSize");
            using(var file=new FileStream(path+".tmp",FileMode.Create))
            using(var archive=new ZipArchive(file,ZipArchiveMode.Create))
            {
                using(var info=archive.CreateEntry("index.json",CompressionLevel.Fastest).Open())
                    info.Write(metadata);
                using var prefix=archive.CreateEntry("prefix.jsonl",CompressionLevel.Fastest).Open();
                output.Position=0;
                output.CopyTo(prefix);
            }
            File.Move(path+".tmp",path,true);
        }
        finally { output.Position=output.Length; }
    }

    private void Restore(string checkpoint)
    {
        string path=PathFor(checkpoint,from);
        if(!File.Exists(path)) return;
        using var archive=ZipFile.OpenRead(path);
        var entry=archive.GetEntry("index.json");
        if(entry==null||entry.Length>MaxIndex) throw new InvalidDataException("JournalIndex");
        using var info=entry.Open();
        var index=JsonSerializer.Deserialize<Index>(info,Json);
        if(index==null||index.Version!=1||index.Tick!=from||index.State!=session.Engine.ComputeStateHash()||
           index.Open.Length>Limit||index.Length is <0 or >MaxArchive) throw new InvalidDataException("JournalIdentity");
        if(index.Extended!=extended) return;
        var source=archive.GetEntry("prefix.jsonl");
        if(source==null||source.Length!=index.Length) throw new InvalidDataException("JournalLength");
        using var prefix=source.Open();
        byte[] buffer=new byte[65536];
        int n;
        while((n=prefix.Read(buffer))>0)
        {
            if(output.Position+n>index.Length) throw new InvalidDataException("JournalSize");
            output.Write(buffer,0,n);
        }
        output.Position=0;
        if(output.Length!=index.Length||Convert.ToHexString(SHA256.HashData(output))!=index.Digest)
            throw new InvalidDataException("JournalDigest");
        from=index.From;
        next=index.Next;
        foreach(var row in index.Open) open.Add(Key(row.Actor,row.Data),row);
        foreach(var p in index.Holds) holds.Add(p.Key,p.Value);
        foreach(var p in index.Batches) batches.Add(p.Key,p.Value);
        foreach(var p in index.Latest) latest.Add(p.Key,p.Value);
        if(index.Commands.Count>Limit) throw new InvalidDataException("JournalCommands");
        foreach(var p in index.Commands)
        {
            commands.Add(p.Key,p.Value);
            commandOrder.Enqueue(p.Key);
        }
        foreach(var p in index.Products) products.Add(p.Key,p.Value);
        changed=true;
    }

    internal static void Prune(string path,long tick,long? previous)
    {
        foreach(string file in Directory.EnumerateFiles(Path.GetDirectoryName(path)!,Path.GetFileName(path)+".decisions-t*.zip"))
            if(file!=PathFor(path,tick)&&(previous==null||file!=PathFor(path,previous.Value)))
                File.Delete(file);
    }
}
