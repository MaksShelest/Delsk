using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Simulation.Core;

namespace Simulation.Hosting;

public static partial class CheckpointStore
{
    public const int MaximumPortableBytes = 128 * 1024 * 1024;
    internal const int PagedFormat = 4;
    private const int PageBytes = 1024 * 1024;
    private const int MaxPages = 1056;
    private const int MaxCompressed = 128 * PageBytes;
    private const int MaxPlain = 1024 * PageBytes;
    private sealed record Page(string Sha256, int Bytes, int Plain);
    private sealed record Package(byte[] Envelope, Dictionary<string,byte[]> Files);
    private static readonly ConditionalWeakTable<GameSession,Dictionary<string,byte[]>> PreviousPages = new();
    private static string Fingerprint(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    // Сохраняем единый поток JSON. Выравнивание на начале крупных массивов
    // позволяет переиспользовать их префиксы при росте предыдущей коллекции.
    // Это только подсказки для разреза байтов. Читатель не зависит от имён полей.
    private abstract class PageStream : Stream
    {
        protected byte[] _buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(PageBytes);
        protected override void Dispose(bool disposing)
        {
            if (disposing && _buffer.Length != 0)
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(_buffer, clearArray: true);
                _buffer = [];
            }
            base.Dispose(disposing);
        }
    }

    private sealed class PageWriter(Dictionary<string,byte[]> previous, SessionMeasurements? profile) : PageStream
    {
        private readonly List<byte[]> _anchors = new[] { "samples", "turns", "nodes", "sampleTicks",
            "groups", "world", "commands", "ledger", "events", "capitalDemand" }
            .Select(name => System.Text.Encoding.UTF8.GetBytes(",\"" + name + "\":")).ToList();
        private int _used, _packed;
        internal readonly List<Page> Index = [];
        internal readonly Dictionary<string,byte[]> Cache = [];
        internal readonly Dictionary<string,byte[]> Files = [];
        public override void Write(byte[] buffer,int offset,int count) => Write(buffer.AsSpan(offset,count));
        public override void Write(ReadOnlySpan<byte> source)
        {
            while (!source.IsEmpty)
            {
                int n = Math.Min(source.Length, PageBytes - _used);
                source[..n].CopyTo(_buffer.AsSpan(_used));
                _used += n;
                source = source[n..];
                if (_used == PageBytes) Cut();
            }
        }
        internal void Finish() { while (_used != 0) Cut(); }
        private void Cut()
        {
            int length = _used, anchor = -1;
            for (int i = 0; i < _anchors.Count; i++)
            {
                int pos = _buffer.AsSpan(0,_used).IndexOf(_anchors[i]);
                if (pos >= 0 && pos < length) (length,anchor) = (pos,i);
            }
            if (anchor >= 0) _anchors.RemoveAt(anchor);
            if (length == 0) return;
            var raw = _buffer.AsSpan(0,length);
            string key = Fingerprint(raw);
            if (!previous.TryGetValue(key, out var bytes))
            {
                var mark = profile?.Start() ?? default;
                using var buffer = new MemoryStream();
                using (var zip = new GZipStream(buffer, CompressionLevel.Optimal, true)) zip.Write(raw);
                bytes = buffer.ToArray();
                profile?.End("save-compression",mark);
            }
            else profile?.Count("save-reused-raw",length);
            string sha = Fingerprint(bytes);
            Cache[key] = Files[sha] = bytes;
            Index.Add(new(sha,bytes.Length,length));
            _packed += bytes.Length;
            if (_packed > MaxCompressed) throw TooLarge(_packed,MaxCompressed);
            _buffer.AsSpan(length,_used-length).CopyTo(_buffer);
            _used -= length;
        }
        public override bool CanRead => false;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer,int offset,int count) => throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private static Package PreparePages(GameSession session,bool portable)
    {
        var profile = session.Measurements;
        var mark = profile?.Start() ?? default;
        var snapshot = session.CaptureSession(structured:true);
        if (snapshot.Controllers?.ObservationArchive?.Version==2 && snapshot.World!.Tick>=1000)
            snapshot=PackHistory(session,snapshot);
        profile?.End("save-encode",mark);
        mark = profile?.Start() ?? default;
        using var writer = new PageWriter(PreviousPages.GetOrCreateValue(session),profile);
        using var bounded = new BoundedPayload(writer,MaxPlain);
        JsonSerializer.Serialize(bounded,snapshot,Structured);
        writer.Finish();
        profile?.Count("save-raw-bytes", bounded.Bytes);
        profile?.End("save-gzip",mark);
        mark = profile?.Start() ?? default;
        string index = JsonSerializer.Serialize(writer.Index,SimulationJson.Options);
        var envelope = new CheckpointEnvelope(PagedFormat,index,Digest(index))
        {
            Pages = portable ? writer.Index.Select(p => writer.Files[p.Sha256]).ToArray() : null
        };
        if (portable && writer.Index.Sum(p => (long)p.Bytes) > MaximumPortableBytes * 3 / 4)
            throw TooLarge(writer.Index.Sum(p => (long)p.Bytes),MaximumPortableBytes * 3 / 4);
        byte[] manifest = JsonSerializer.SerializeToUtf8Bytes(envelope,SimulationJson.Options);
        if (manifest.Length > MaximumPortableBytes) throw TooLarge(manifest.Length,MaximumPortableBytes);
        PreviousPages.AddOrUpdate(session,writer.Cache);
        profile?.End("save-envelope",mark);
        return new(manifest,portable ? [] : writer.Files);
    }

    private static Page[] Index(CheckpointEnvelope envelope)
    {
        if (envelope.PayloadJson.Length > 256 * 1024 || Digest(envelope.PayloadJson) != envelope.Sha256)
            throw new CheckpointException("CheckpointChecksumMismatch");
        var pages = JsonSerializer.Deserialize<Page[]>(envelope.PayloadJson,SimulationJson.Options);
        if (pages is not {Length: > 0 and <= MaxPages} ||
            envelope.Pages is { } data && data.Length != pages.Length ||
            pages.Any(p => p is null || p.Plain is <= 0 or > PageBytes || p.Bytes is < 18 or > 2 * PageBytes ||
                p.Sha256 is not {Length:64} || !p.Sha256.All(char.IsAsciiHexDigitLower)))
            throw new CheckpointException("InvalidCheckpointPages");
        if (pages.Sum(p => (long)p.Plain) > MaxPlain) throw TooLarge(pages.Sum(p => (long)p.Plain),MaxPlain);
        if (pages.Sum(p => (long)p.Bytes) > MaxCompressed) throw TooLarge(pages.Sum(p => (long)p.Bytes),MaxCompressed);
        return pages;
    }

    private static string Parts(string file) => (file.EndsWith(".bak",StringComparison.Ordinal) ? file[..^4] : file) + ".parts";
    private static byte[] ReadPage(string? directory,Page page)
    {
        if (directory is null) throw new CheckpointException("MissingCheckpointPages");
        string path = Path.Combine(directory,page.Sha256+".gz");
        if (!File.Exists(path)) throw new CheckpointException("MissingCheckpointPage");
        using var source = File.OpenRead(path);
        if (source.Length != page.Bytes) throw new CheckpointException("InvalidCheckpointPage");
        byte[] data = new byte[page.Bytes];
        source.ReadExactly(data);
        return data;
    }

    private sealed class PageReader(Page[] index,byte[][]? data,string? directory) : PageStream
    {
        private int _cursor, _offset, _length;
        public override int Read(byte[] buffer,int offset,int count) => Read(buffer.AsSpan(offset,count));
        public override int Read(Span<byte> target)
        {
            if (_offset == _length)
            {
                if (_cursor == index.Length) return 0;
                var page = index[_cursor];
                var bytes = data is null ? ReadPage(directory,page) : data[_cursor];
                if (bytes is null || bytes.Length != page.Bytes || Fingerprint(bytes) != page.Sha256)
                    throw new CheckpointException("CheckpointPageChecksumMismatch");
                using var input = new MemoryStream(bytes);
                using var zip = new GZipStream(input, CompressionMode.Decompress);
                if (zip.ReadAtLeast(_buffer.AsSpan(0,page.Plain),page.Plain,false) != page.Plain ||
                    zip.ReadByte() != -1 ||
                    System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan()[^4..]) != page.Plain)
                    throw new CheckpointException("InvalidCheckpointPageSize");
                _length = page.Plain;
                _offset = 0;
                _cursor++;
            }
            int n = Math.Min(_length - _offset,target.Length);
            _buffer.AsSpan(_offset,n).CopyTo(target);
            _offset += n;
            return n;
        }
        public override bool CanRead => true;
        public override bool CanWrite => false;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override void Write(byte[] buffer,int offset,int count) => throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    // Каталог принадлежит одному слоту восстановления и его .bak. Одинаковые
    // блоки не перезаписываем. Проверка нового мира перечитывает их с диска.
    private static void InstallPages(string full, Dictionary<string,byte[]> files, SessionMeasurements? profile)
    {
        var dir = Directory.CreateDirectory(Parts(full));
        if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Invalid checkpoint directory");
        foreach (var (sha,bytes) in files)
        {
            string path = Path.Combine(dir.FullName,sha+".gz");
            if (File.Exists(path)) continue;
            string temp = path+".tmp-"+Guid.NewGuid().ToString("N");
            try
            {
                using (var file = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    file.Write(bytes);
                    file.Flush(true);
                }
                File.Move(temp,path);
                profile?.Count("save-page-written-bytes",bytes.Length);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    private static Page[] ExternalPages(string full)
    {
        if (!File.Exists(full)) return [];
        using var input = File.OpenRead(full);
        // Допустимое форматирование манифеста не должно скрывать зависимости .bak
        // от очистки после ротации. При ошибке разбора удаление откладывается.
        if (input.Length > MaximumPortableBytes) throw TooLarge(input.Length,MaximumPortableBytes);
        var envelope = JsonSerializer.Deserialize<CheckpointEnvelope>(input,SimulationJson.Options);
        if (envelope is null || envelope.PayloadJson is null) throw new CheckpointException("InvalidCheckpointEnvelope");
        return envelope is {FormatVersion:PagedFormat,Pages:null} ? Index(envelope) : [];
    }

    internal static long CheckPages(string full)
    {
        long size = 0;
        foreach (var p in ExternalPages(full).Distinct())
        {
            if (Fingerprint(ReadPage(Parts(full),p)) != p.Sha256)
                throw new CheckpointException("CheckpointPageChecksumMismatch");
            size += p.Bytes;
        }
        return size;
    }

    private static void PrunePages(string full)
    {
        try
        {
            if (Directory.EnumerateFiles(Path.GetDirectoryName(full)!)
                .Any(p => p.StartsWith(full+".corrupt-",StringComparison.Ordinal))) return;
            var live = ExternalPages(full).Concat(ExternalPages(full+".bak")).Select(p=>p.Sha256).ToHashSet();
            foreach (string path in Directory.EnumerateFiles(Parts(full),"*.gz"))
            {
                string key = Path.GetFileNameWithoutExtension(path);
                if (key.Length != 64 || live.Contains(key) || !key.All(char.IsAsciiHexDigitLower)) continue;
                using (var source = File.OpenRead(path))
                    if (source.Length > 2 * PageBytes || Convert.ToHexStringLower(SHA256.HashData(source)) != key) continue;
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CheckpointException or JsonException)
        { System.Diagnostics.Trace.TraceWarning("Checkpoint cleanup: "+ex.GetType().Name); }
    }
}
