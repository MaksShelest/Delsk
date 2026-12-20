using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.IO.Compression;
using Simulation.Core;

namespace Simulation.Hosting;

internal record CheckpointEnvelope(int FormatVersion, string PayloadJson, string Sha256);
public record CheckpointLoadResult(GameSession Session, bool UsedBackup, string LoadedPath);

/// <summary>Concrete, bounded single-writer file store. No file or wall-clock dependency enters Core.</summary>
public static class CheckpointStore
{
    public const int MaximumBytes = 64 * 1024 * 1024;
    public const int MaximumDecodedBytes = SimulationEngine.MaximumCheckpointBytes;
    public const int FormatVersion = 3;
    private static readonly JsonSerializerOptions Structured = new(SimulationJson.Options)
    {
        Converters = { new CheckpointEventConverter() }
    };
    private static string Digest(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static string Encode(GameSession session) => Encoding.UTF8.GetString(EncodeBytes(session));

    // Ограничиваем именно поток до сжатия и после распаковки, включая вложенные строки и архивы.
    private static CheckpointException TooLarge(long bytes,long limit)
    {
        var failure=new CheckpointException("CheckpointTooLarge");
        failure.Data["bytes"]=bytes;
        failure.Data["limitBytes"]=limit;
        return failure;
    }

    private sealed class BoundedPayload(Stream inner, int limit = MaximumDecodedBytes) : Stream
    {
        public long Bytes { get; private set; }
        private int Account(int count)
        {
            Bytes += count;
            if (Bytes > limit) throw TooLarge(Bytes,limit);
            return count;
        }
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public long WriteTicks { get; private set; }
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Account(buffer.Length);
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            inner.Write(buffer);
            WriteTicks += System.Diagnostics.Stopwatch.GetTimestamp()-start;
        }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer) => Account(inner.Read(buffer));
        public override bool CanRead => inner.CanRead;
        public override bool CanWrite => inner.CanWrite;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => Bytes; set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Flush() => inner.Flush();
    }

    private static byte[] EncodeBytes(GameSession session)
    {
        var profile = session.Measurements;
        var mark = profile?.Start() ?? default;
        var snapshot = session.CaptureSession(structured: true);
        profile?.End("save-encode", mark);
        mark = profile?.Start() ?? default;
        using var compressed = new MemoryStream();
        using (var output = new BoundedPayload(compressed, MaximumBytes*3/4))
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen:true))
        using (var bounded = new BoundedPayload(gzip))
        {
            try { JsonSerializer.Serialize(bounded, snapshot, Structured); }
            catch (ArgumentException ex) when (ex.TargetSite?.Name == "ThrowArgumentException_ValueTooLarge")
            {
                var failure=new CheckpointException("CheckpointValueTooLarge",ex);
                failure.Data["writtenBytes"]=bounded.Bytes;
                throw failure;
            }
            profile?.AddElapsed("save-compression",System.Diagnostics.Stopwatch.GetElapsedTime(0,bounded.WriteTicks));
            profile?.Count("save-raw-bytes", bounded.Bytes);
        }
        profile?.End("save-gzip", mark);
        mark = profile?.Start() ?? default;
        if (compressed.Length > MaximumBytes * 3 / 4) throw new CheckpointException("CheckpointTooLarge");
        string encoded = Convert.ToBase64String(compressed.GetBuffer(), 0, (int)compressed.Length);
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(new CheckpointEnvelope(FormatVersion, encoded, Digest(encoded)), SimulationJson.Options);
        if (json.Length > MaximumBytes) throw TooLarge(json.Length,MaximumBytes);
        profile?.End("save-envelope", mark);
        return json;
    }
    public static GameSession Decode(string json, Action? beforeStep = null)
    {
        if (json is null || Encoding.UTF8.GetByteCount(json) > MaximumBytes) throw new CheckpointException("CheckpointTooLarge");
        try
        {
            var envelope = JsonSerializer.Deserialize<CheckpointEnvelope>(json, SimulationJson.Options)
                ?? throw new CheckpointException("EmptyCheckpointEnvelope");
            if (envelope.FormatVersion <= 0) throw new CheckpointException("InvalidCheckpointEnvelope");
            if (envelope.FormatVersion is not (1 or 2 or FormatVersion)) throw new CheckpointException("UnknownCheckpointFormat");
            if (envelope.PayloadJson is null || envelope.Sha256 != Digest(envelope.PayloadJson))
                throw new CheckpointException("CheckpointChecksumMismatch");
            string payload = envelope.PayloadJson;
            if (envelope.FormatVersion >= 2)
            {
                var compressed = Convert.FromBase64String(payload);
                using var input = new MemoryStream(compressed);
                using var gzip = new GZipStream(input,CompressionMode.Decompress);
                using var bounded = new BoundedPayload(gzip);
                var result = GameSession.FromSessionStream(bounded, beforeStep,
                    envelope.FormatVersion == FormatVersion ? Structured : null);
                if (envelope.FormatVersion == FormatVersion && (input.Length < 18 ||
                    System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(compressed.AsSpan()[^4..]) != bounded.Bytes))
                    throw new CheckpointException("InvalidCompressedCheckpoint");
                return result;
            }
            return GameSession.FromSessionJson(payload, beforeStep);
        }
        catch (JsonException ex) { throw new CheckpointException("InvalidCheckpointJson", ex); }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or DecoderFallbackException)
        { throw new CheckpointException("InvalidCompressedCheckpoint",ex); }
    }
    public static void Save(GameSession session, string path, bool preserveDamagedMain = false)
        => Save(session, path, preserveDamagedMain, protectExistingWorld: false);

    public static bool IsIncompatible(CheckpointException e) => e.ReasonCode is
        "UnknownCheckpointFormat" or "UnknownSessionSchema" or "UnknownWorldSchema" or "UnknownRulesVersion"
        or "UnknownMovementSchema" or "UnknownEquipmentDealerSchema" or "UnknownVehicleControlSchema"
        or "DeveloperSessionUnsupported" or "UnknownControllerVersion" or "UnknownPolicyModuleVersion";

    // Запоминаем только отпечаток уже проверенного файла этой сессии. При смене байтов
    // или владельца полностью проверяем мир перед ротацией. Кэш не продлевает жизнь сессии.
    private sealed record VerifiedFile(string Path, byte[] Digest);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameSession, VerifiedFile> Verified = new();
    private static bool Unchanged(GameSession session, string file)
    {
        if (!Verified.TryGetValue(session, out var previous) || previous.Path != file) return false;
        using var input = File.OpenRead(file);
        return input.Length <= MaximumBytes && SHA256.HashData(input).AsSpan().SequenceEqual(previous.Digest);
    }

    internal static void Save(GameSession session, string path, bool preserveDamagedMain, bool protectExistingWorld)
    {
        Publish(session,path,preserveDamagedMain,protectExistingWorld,EncodeBytes(session),session.Measurements);
    }

    // В рабочий поток передаются закрытый массив и ключ кэша. Состояние мира и
    // контроллеры остаются у вызывающего потока. Метрики защищены блокировкой.
    public static Task<int> SaveRecoveryAsync(GameSession session,string path,bool preserveDamagedMain=false)
    {
        byte[] snapshot=EncodeBytes(session);
        string full=Path.GetFullPath(path);
        var profile=session.Measurements;
        return Task.Run(()=>
        {
            Publish(session,full,preserveDamagedMain,false,snapshot, profile);
            return snapshot.Length;
        });
    }

    // В фоне ключ сессии служит только для сверки отпечатка и не разыменовывается.
    private static void Publish(GameSession session,string path,bool preserveDamagedMain,bool protectExistingWorld,byte[] bytes,
        SessionMeasurements? profile = null, Action<FileStream,byte[]>? testWrite = null)
    {
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        string temporary = full + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {

            var mark = profile?.Start() ?? default;
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (testWrite is null) stream.Write(bytes);
                else testWrite(stream,bytes);
                stream.Flush(flushToDisk: true);
            }
            profile?.End("save-write-flush", mark);
            mark = profile?.Start() ?? default;
            _ = ReadFile(temporary); // Check checksum, schema, references, invariants and hash before installation.
            profile?.End("save-verify-new", mark);
            mark = profile?.Start() ?? default;
            if (File.Exists(full))
            {
                string previous = full + ".bak";
                try
                {
                    if (!Unchanged(session, full)) CheckWorldIdentity(ReadFile(full), session, protectExistingWorld);
                }
                catch (CheckpointException e) when (preserveDamagedMain && !(protectExistingWorld && IsIncompatible(e)))
                {
                    if (e.ReasonCode == "DifferentSavedWorld") throw;
                    if (protectExistingWorld) CheckBackupIdentity(full, session!);
                    // Keep the damaged bytes separately and leave the recovery copy available.
                    previous = full + ".corrupt-" + Guid.NewGuid().ToString("N");
                }
                profile?.End("save-verify-old", mark);
                mark = profile?.Start() ?? default;
                File.Replace(temporary, full, previous);
                profile?.End("save-replace", mark);
            }
            else
            {
                if (protectExistingWorld) CheckBackupIdentity(full, session!);
                File.Move(temporary, full);
                profile?.End("save-replace", mark); // Same-directory first installation; refuse competing writers.
            }
            Verified.AddOrUpdate(session, new(full, SHA256.HashData(bytes)));
        }
        finally
        {
            // Ошибка очистки не должна подменять первичную причину сбоя публикации.
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { System.Diagnostics.Trace.TraceWarning("Checkpoint cleanup: "+ex.GetType().Name); }
        }
    }
    internal static void TestPublication(GameSession session, string path, Action<FileStream,byte[]> write)
        => Publish(session, path, false, false, EncodeBytes(session), testWrite:write);

    private static void CheckBackupIdentity(string path, GameSession session)
    {
        if (!File.Exists(path + ".bak")) return;
        GameSession backup;
        try { backup = ReadFile(path + ".bak"); }
        catch (CheckpointException) { return; } // The backup stays in place.
        CheckWorldIdentity(backup, session, protectExistingWorld: true);
    }
    private static void CheckWorldIdentity(GameSession existing, GameSession session, bool protectExistingWorld)
    {
        if (protectExistingWorld && (existing.SessionId != session.SessionId || existing.Engine.ConfigHash != session.Engine.ConfigHash))
            throw new CheckpointException("DifferentSavedWorld");
    }
    private static GameSession ReadFile(string path, Action? beforeStep = null)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaximumBytes) throw TooLarge(stream.Length,MaximumBytes);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return Decode(reader.ReadToEnd(), beforeStep);
    }
    public static CheckpointLoadResult Load(string path, bool recoverBackup = false, Action? beforeStep = null)
        => Load(path, recoverBackup, beforeStep, protectExistingWorld: false);

    internal static CheckpointLoadResult Load(string path, bool recoverBackup, Action? beforeStep, bool protectExistingWorld)
    {
        string full = Path.GetFullPath(path);
        try { return new(ReadFile(full, beforeStep), false, full); }
        catch (Exception ex) when (recoverBackup && (ex is CheckpointException or IOException)
            && !(protectExistingWorld && ex is CheckpointException e && IsIncompatible(e)) && File.Exists(full + ".bak"))
        { return new(ReadFile(full + ".bak", beforeStep), true, full + ".bak"); }
    }
}
