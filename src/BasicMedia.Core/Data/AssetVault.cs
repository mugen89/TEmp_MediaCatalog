using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using BasicMedia.Core.Models;
using Dapper;

namespace BasicMedia.Core.Data;

/// <summary>What <see cref="AssetVault.Count"/> found: pictures (sealed, plain, under another key) and sealed comic chapters.</summary>
public sealed record VaultCounts(int Sealed, int Plain, int Foreign, long PlainBytes, int Chapters = 0, long ChapterBytes = 0)
{
    /// <summary>Pictures only (chapters are counted apart).</summary>
    public int Total => Sealed + Plain + Foreign;
}

/// <summary>What <see cref="AssetVault.SealAll"/> did.</summary>
public sealed record SealReport(int Sealed, int Already, int Foreign, int Failed, IReadOnlyList<string> Errors);

/// <summary>A picture that can't be opened: sealed under a key this library doesn't have, or damaged.</summary>
public sealed class VaultException(string message) : IOException(message);

/// <summary>
/// Keeps the app's own pictures unreadable outside the app: gallery images, covers, backdrops and screenshots
/// (<c>Data\assets</c>), link thumbnails (<c>Data\cache\web</c>) and the comics kept in the library. Each file is
/// sealed with AES-256-GCM.
/// <para>
/// The key lives with the library: in the settings table of library.db (so every copy of the database carries it) and
/// in <c>Data\picture-key.txt</c> (so restoring a database from before the key existed loses nothing). Keys from both
/// places are merged into one ring; a file names the key it was sealed with. This keeps pictures out of Explorer, photo
/// viewers, thumbnails and search, the way a profile PIN keeps a profile out of casual view. It is not protection from
/// someone who has the whole Data folder and this app.
/// </para>
/// <para>File format: magic (8) | version (1) | key id (4) | nonce (12) | tag (16) | ciphertext. Readers take plain
/// files too, so pictures from before sealing keep working until <see cref="SealAll"/> seals them.</para>
/// <para>Big files (comic chapters) use version 2, sealed in 64 KiB chunks so any part can be read on its own (a page
/// of a chapter without the rest): magic (8) | 2 (1) | key id (4) | chunk size as a power of two (1) | salt (16), then
/// each chunk's ciphertext and its tag. The file's key is HKDF-SHA256 of the library key and the salt; chunk i's nonce
/// is seven zero bytes, i (4, big-endian) and 1 for the last chunk (else 0), so chunks can't be swapped, dropped or
/// cut off unnoticed. The header is every chunk's associated data.</para>
/// </summary>
public sealed class AssetVault(Db db, AppPaths paths)
{
    private static readonly byte[] MagicBytes = [0x89, (byte)'B', (byte)'M', (byte)'X', 0x0D, 0x0A, 0x1A, 0x0A];
    private const byte Version = 1;
    private const byte StreamVersion = 2;
    private const int KeyIdSize = 4, NonceSize = 12, TagSize = 16, SaltSize = 16;
    private const int AadSize = 8 + 1 + KeyIdSize;
    /// <summary>Bytes before the ciphertext.</summary>
    public const int HeaderSize = AadSize + NonceSize + TagSize;
    /// <summary>A version 2 file's header: magic, version, key id, chunk size, salt.</summary>
    private const int StreamHeaderSize = AadSize + 1 + SaltSize;
    private const int ChunkShift = 16; // 64 KiB
    private static readonly byte[] StreamInfo = "BasicMedia sealed stream"u8.ToArray();
    /// <summary>The ending of a file being written or sealed; never a picture.</summary>
    public const string TempSuffix = ".sealing";
    public const string SettingKey = "pictures.keys";

    private readonly object _sync = new();
    private List<(byte[] Id, byte[] Key)>? _ring;

    public string KeyFile => Path.Combine(paths.DataDir, "picture-key.txt");

    // ---- format ---------------------------------------------------------------------------------------

    public static bool IsSealed(ReadOnlySpan<byte> data) => data.Length >= HeaderSize && HasMagic(data);

    private static bool HasMagic(ReadOnlySpan<byte> head) => head.Length >= MagicBytes.Length && head[..MagicBytes.Length].SequenceEqual(MagicBytes);

    /// <summary>Whether the file is a sealed picture (reads only its first bytes).</summary>
    public static bool IsSealedFile(string file) => Head(file, out var head, out var length) && length >= HeaderSize && HasMagic(head);

    /// <summary>Seal plain bytes under the library's key.</summary>
    public byte[] Seal(ReadOnlySpan<byte> plain)
    {
        var (id, key) = Ring()[0];
        var output = new byte[HeaderSize + plain.Length];
        var o = output.AsSpan();
        MagicBytes.CopyTo(o);
        o[8] = Version;
        id.CopyTo(o[9..]);
        var nonce = o.Slice(AadSize, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var gcm = new AesGcm(key, TagSize);
        gcm.Encrypt(nonce, plain, o[HeaderSize..], o.Slice(AadSize + NonceSize, TagSize), o[..AadSize]);
        return output;
    }

    /// <summary>The plain bytes: <paramref name="data"/> itself when it isn't sealed. Throws <see cref="VaultException"/>.</summary>
    public byte[] Unseal(byte[] data)
    {
        if (!IsSealed(data)) return data;
        var d = data.AsSpan();
        if (d[8] == StreamVersion)
        {
            using var reader = OpenChunks(new MemoryStream(data, writable: false));
            var all = new byte[reader.Length];
            reader.ReadExactly(all);
            return all;
        }
        if (d[8] != Version) throw new VaultException($"This picture was sealed by a newer version of the app (format {d[8]}).");
        var key = KeyFor(d.Slice(9, KeyIdSize))
                  ?? throw new VaultException("This picture was sealed with a key this library doesn't have.");
        var plain = new byte[d.Length - HeaderSize];
        try
        {
            using var gcm = new AesGcm(key, TagSize);
            gcm.Decrypt(d.Slice(AadSize, NonceSize), d[HeaderSize..], d.Slice(AadSize + NonceSize, TagSize), plain, d[..AadSize]);
        }
        catch (AuthenticationTagMismatchException) { throw new VaultException("This picture is damaged."); }
        return plain;
    }

    // ---- files ----------------------------------------------------------------------------------------

    /// <summary>The plain content of a picture, sealed or not. Throws <see cref="VaultException"/> or an IO error.</summary>
    public byte[] ReadAllBytes(string file) => Unseal(ReadRaw(file));

    /// <summary>
    /// The plain content as a seekable stream: the file itself when it isn't sealed (no copy in memory), a chapter's
    /// chunks read as they're needed, or a picture opened in memory.
    /// </summary>
    public Stream OpenRead(string file)
    {
        var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.None);
        try
        {
            Span<byte> head = stackalloc byte[StreamHeaderSize];
            var n = fs.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            if (n < MagicBytes.Length || !head[..MagicBytes.Length].SequenceEqual(MagicBytes))
            {
                fs.Position = 0;
                return fs;
            }
            if (n > 8 && head[8] == StreamVersion)
            {
                fs.Position = 0;
                return OpenChunks(fs);
            }
            if (fs.Length < HeaderSize)
            {
                fs.Position = 0;
                return fs;
            }
            if (fs.Length > MaxSize) throw new IOException("This picture is too big to open (over 1.5 GB).");
            fs.Position = 0;
            var data = new byte[fs.Length];
            fs.ReadExactly(data);
            fs.Dispose();
            return new MemoryStream(Unseal(data), writable: false);
        }
        catch
        {
            fs.Dispose();
            throw;
        }
    }

    /// <summary>Write a new picture, sealed. The file appears whole or not at all.</summary>
    public void WriteAllBytes(string file, ReadOnlySpan<byte> plain) => WriteRaw(file, Seal(plain), durable: false);

    /// <summary>
    /// Copy a picture into the store, sealed: a file the user picked, or another asset (an already sealed source is
    /// copied as it is).
    /// </summary>
    public void CopyIn(string source, string target)
    {
        var data = ReadRaw(source);
        WriteRaw(target, IsSealed(data) ? data : Seal(data), durable: false);
    }

    /// <summary>Write the plain file to <paramref name="target"/> (outside the store). Throws <see cref="VaultException"/>.</summary>
    public void Export(string file, string target)
    {
        var tmp = target + TempSuffix;
        try
        {
            using (var source = OpenRead(file))
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                source.CopyTo(fs, 1 << 16);
            MoveOver(tmp, target);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }

    // ---- big files, sealed in chunks (version 2) --------------------------------------------------------

    /// <summary>
    /// A new sealed file at <paramref name="target"/>, written through <see cref="SealedWriter.Stream"/> (in order; it
    /// can't seek). It is written under a temporary name and appears only on <see cref="SealedWriter.Complete"/>,
    /// flushed to the disk; disposed without it, nothing is left.
    /// </summary>
    public SealedWriter CreateSealed(string target)
    {
        var (id, key) = Ring()[0];
        var header = new byte[StreamHeaderSize];
        MagicBytes.CopyTo(header, 0);
        header[8] = StreamVersion;
        id.CopyTo(header, 9);
        header[AadSize] = ChunkShift;
        RandomNumberGenerator.Fill(header.AsSpan(AadSize + 1, SaltSize));
        var fileKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, key, 32, header.AsSpan(AadSize + 1, SaltSize).ToArray(), StreamInfo);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);
        var tmp = target + TempSuffix;
        var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        try
        {
            fs.Write(header);
            return new SealedWriter(target, tmp, fs, new ChunkWriter(fs, new AesGcm(fileKey, TagSize), header, 1 << ChunkShift));
        }
        catch
        {
            fs.Dispose();
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }

    /// <summary>Seals what <paramref name="plain"/> holds into a new file at <paramref name="target"/> (see <see cref="CreateSealed"/>).</summary>
    public void SealStream(Stream plain, string target, CancellationToken ct = default)
    {
        using var w = CreateSealed(target);
        var buffer = new byte[1 << 16];
        int n;
        while ((n = plain.Read(buffer)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            w.Stream.Write(buffer, 0, n);
        }
        w.Complete();
    }

    /// <summary>Whether a sealed file is a chapter (chunked, version 2) rather than a picture.</summary>
    public static bool IsChunked(ReadOnlySpan<byte> head) => HasMagic(head) && head.Length > 8 && head[8] == StreamVersion;

    private ChunkReader OpenChunks(Stream s)
    {
        Span<byte> header = stackalloc byte[StreamHeaderSize];
        if (s.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length) throw new VaultException("This file is damaged.");
        var key = KeyFor(header.Slice(9, KeyIdSize)) ?? throw new VaultException("This file was sealed with a key this library doesn't have.");
        var shift = header[AadSize];
        if (shift is < 12 or > 24) throw new VaultException("This file is damaged.");
        var fileKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, key, 32, header.Slice(AadSize + 1, SaltSize).ToArray(), StreamInfo);
        return new ChunkReader(s, new AesGcm(fileKey, TagSize), header.ToArray(), 1 << shift);
    }

    private static byte[] ChunkNonce(long index, bool last)
    {
        var nonce = new byte[NonceSize];
        BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(7, 4), checked((uint)index));
        nonce[11] = last ? (byte)1 : (byte)0;
        return nonce;
    }

    /// <summary>A sealed file being written; see <see cref="CreateSealed"/>.</summary>
    public sealed class SealedWriter : IDisposable
    {
        private readonly string _target, _temp;
        private readonly FileStream _fs;
        private readonly ChunkWriter _writer;
        private bool _done;

        internal SealedWriter(string target, string temp, FileStream fs, ChunkWriter writer)
        {
            _target = target;
            _temp = temp;
            _fs = fs;
            _writer = writer;
        }

        /// <summary>Where the plain bytes go, in order.</summary>
        public Stream Stream => _writer;
        /// <summary>Plain bytes written so far.</summary>
        public long Length => _writer.Written;

        /// <summary>Seals the last chunk, flushes the file to the disk and puts it in place.</summary>
        public void Complete()
        {
            if (_done) return;
            _writer.Finish();
            _fs.Flush(flushToDisk: true);
            _fs.Dispose();
            _writer.Dispose();
            MoveOver(_temp, _target);
            _done = true;
        }

        public void Dispose()
        {
            if (_done) return;
            _done = true;
            _writer.Dispose();
            _fs.Dispose();
            try { File.Delete(_temp); } catch { }
        }
    }

    /// <summary>Seals what is written in 64 KiB chunks; the last one is sealed as last by <see cref="Finish"/>.</summary>
    internal sealed class ChunkWriter(Stream output, AesGcm gcm, byte[] header, int chunkSize) : Stream
    {
        private readonly byte[] _buffer = new byte[chunkSize];
        private readonly byte[] _cipher = new byte[chunkSize];
        private readonly byte[] _tag = new byte[TagSize];
        private int _length;
        private long _index;
        private bool _finished;

        public long Written { get; private set; }

        public override void Write(ReadOnlySpan<byte> data)
        {
            if (_finished) throw new InvalidOperationException("The sealed file is complete.");
            while (data.Length > 0)
            {
                if (_length == _buffer.Length) Emit(last: false);
                var n = Math.Min(data.Length, _buffer.Length - _length);
                data[..n].CopyTo(_buffer.AsSpan(_length));
                _length += n;
                Written += n;
                data = data[n..];
            }
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void WriteByte(byte value) => Write([value]);

        private void Emit(bool last)
        {
            gcm.Encrypt(ChunkNonce(_index, last), _buffer.AsSpan(0, _length), _cipher.AsSpan(0, _length), _tag, header);
            output.Write(_cipher, 0, _length);
            output.Write(_tag);
            _index++;
            _length = 0;
        }

        public void Finish()
        {
            if (_finished) return;
            Emit(last: true);
            _finished = true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) gcm.Dispose();
            base.Dispose(disposing);
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => !_finished;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => Written; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>Reads a chunked file as its plain bytes, seeking anywhere; a chunk is opened (and checked) when it is reached.</summary>
    private sealed class ChunkReader : Stream
    {
        private readonly Stream _source;
        private readonly AesGcm _gcm;
        private readonly byte[] _header;
        private readonly int _chunk;
        private readonly long _chunks, _length;
        private readonly byte[] _plain, _cipher;
        private long _loaded = -1, _position;
        private int _loadedLength;

        public ChunkReader(Stream source, AesGcm gcm, byte[] header, int chunk)
        {
            _source = source;
            _gcm = gcm;
            _header = header;
            _chunk = chunk;
            var sealedBytes = source.Length - StreamHeaderSize;
            var unit = (long)chunk + TagSize;
            if (sealedBytes < TagSize) throw new VaultException("This file is damaged.");
            _chunks = (sealedBytes + unit - 1) / unit;
            var last = sealedBytes - (_chunks - 1) * unit - TagSize;
            if (last < 0 || last > chunk || (last == 0 && _chunks > 1)) throw new VaultException("This file is damaged.");
            _length = sealedBytes - _chunks * TagSize;
            _plain = new byte[chunk];
            _cipher = new byte[chunk + TagSize];
        }

        public override int Read(Span<byte> buffer)
        {
            var total = 0;
            while (buffer.Length > 0 && _position < _length)
            {
                var index = _position / _chunk;
                var offset = (int)(_position % _chunk);
                Load(index);
                var n = Math.Min(buffer.Length, _loadedLength - offset);
                _plain.AsSpan(offset, n).CopyTo(buffer);
                buffer = buffer[n..];
                _position += n;
                total += n;
            }
            return total;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int ReadByte()
        {
            Span<byte> one = stackalloc byte[1];
            return Read(one) == 1 ? one[0] : -1;
        }

        private void Load(long index)
        {
            if (index == _loaded) return;
            var last = index == _chunks - 1;
            var length = last ? (int)(_length - index * _chunk) : _chunk;
            _source.Position = StreamHeaderSize + index * ((long)_chunk + TagSize);
            _source.ReadExactly(_cipher.AsSpan(0, length + TagSize));
            _loaded = -1;
            try { _gcm.Decrypt(ChunkNonce(index, last), _cipher.AsSpan(0, length), _cipher.AsSpan(length, TagSize), _plain.AsSpan(0, length), _header); }
            catch (AuthenticationTagMismatchException) { throw new VaultException("This file is damaged."); }
            _loaded = index;
            _loadedLength = length;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            var to = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                _ => _length + offset,
            };
            if (to < 0) throw new IOException("Seek before the start of the file.");
            return _position = to;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _source.Dispose();
                _gcm.Dispose();
            }
            base.Dispose(disposing);
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position { get => _position; set => Seek(value, SeekOrigin.Begin); }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // ---- the store as a whole ---------------------------------------------------------------------------

    /// <summary>
    /// Every file of the store: Data\assets (all of it) and the link thumbnails in Data\cache\web. Files being written
    /// (<see cref="TempSuffix"/>) are left out.
    /// </summary>
    public IEnumerable<string> StoreFiles()
    {
        foreach (var dir in new[] { paths.AssetsDir, paths.WebThumbCacheDir })
        {
            if (!Directory.Exists(dir)) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories); }
            catch (IOException) { continue; }
            foreach (var f in files)
                if (!f.EndsWith(TempSuffix, StringComparison.OrdinalIgnoreCase) && !f.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                    yield return f;
        }
    }

    /// <summary>How many pictures are sealed, still plain, or sealed under a key this library doesn't have; and how many chapters are kept sealed.</summary>
    public VaultCounts Count(CancellationToken ct = default)
    {
        int sealedCount = 0, plain = 0, foreign = 0, chapters = 0;
        long plainBytes = 0, chapterBytes = 0;
        foreach (var f in StoreFiles())
        {
            ct.ThrowIfCancellationRequested();
            if (!Head(f, out var head, out var length)) continue;
            if (IsChunked(head)) { chapters++; chapterBytes += length; }
            else if (length < HeaderSize || !HasMagic(head)) { plain++; plainBytes += length; }
            else if (KeyFor(head.AsSpan(9, KeyIdSize)) is null) foreign++;
            else sealedCount++;
        }
        return new VaultCounts(sealedCount, plain, foreign, plainBytes, chapters, chapterBytes);
    }

    /// <summary>
    /// Seal every plain picture in place. Each one is sealed into a temporary file, read back and checked against the
    /// original before it replaces it, so a failure leaves the original as it was.
    /// </summary>
    public SealReport SealAll(IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default)
    {
        CleanTemp();
        var files = StoreFiles().ToList();
        int done = 0, sealedNow = 0, already = 0, foreign = 0, failed = 0;
        var errors = new List<string>();
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                switch (SealFile(f))
                {
                    case SealOutcome.Sealed: sealedNow++; break;
                    case SealOutcome.Already: already++; break;
                    case SealOutcome.Foreign: foreign++; break;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or VaultException or CryptographicException)
            {
                failed++;
                if (errors.Count < 20) errors.Add($"{paths.ToAssetRel(f)}: {e.Message}");
            }
            progress?.Report((++done, files.Count));
        }
        return new SealReport(sealedNow, already, foreign, failed, errors);
    }

    private enum SealOutcome { Sealed, Already, Foreign, Gone }

    private SealOutcome SealFile(string file)
    {
        // a sealed file (a chapter can be big) is told by its first bytes, without reading the rest
        if (Head(file, out var head, out var size) && size >= HeaderSize && HasMagic(head))
            return KeyFor(head.AsSpan(9, KeyIdSize)) is null ? SealOutcome.Foreign : SealOutcome.Already;
        byte[] plain;
        DateTime stamp;
        try
        {
            stamp = File.GetLastWriteTimeUtc(file);
            plain = ReadRaw(file);
        }
        catch (FileNotFoundException) { return SealOutcome.Gone; }
        catch (DirectoryNotFoundException) { return SealOutcome.Gone; }
        if (IsSealed(plain)) return KeyFor(plain.AsSpan(9, KeyIdSize)) is null ? SealOutcome.Foreign : SealOutcome.Already;
        var tmp = file + TempSuffix;
        try
        {
            WriteFile(tmp, Seal(plain), durable: true);
            if (!Unseal(ReadRaw(tmp)).AsSpan().SequenceEqual(plain))
                throw new VaultException("The sealed copy didn't read back the same; the picture was left as it was.");
            // Deleted or changed meanwhile: leave it (a deleted picture must not come back).
            if (!File.Exists(file) || File.GetLastWriteTimeUtc(file) != stamp) { File.Delete(tmp); return SealOutcome.Gone; }
            MoveOver(tmp, file);
            return SealOutcome.Sealed;
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }

    /// <summary>Temporary files left by a crash or a closed app.</summary>
    public void CleanTemp()
    {
        foreach (var dir in new[] { paths.AssetsDir, paths.WebThumbCacheDir })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.EnumerateFiles(dir, "*" + TempSuffix, SearchOption.AllDirectories))
                try { if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddMinutes(-10)) File.Delete(f); } catch { }
        }
    }

    private static byte[] ReadRaw(string file)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
        if (fs.Length > MaxSize) throw new IOException("This file is too big to keep as a picture (over 1.5 GB).");
        var data = new byte[fs.Length];
        fs.ReadExactly(data);
        return data;
    }

    private const long MaxSize = 1536L * 1024 * 1024;

    /// <summary>The first bytes of a file (up to the key id) and its length; false when it can't be opened.</summary>
    private static bool Head(string file, out byte[] head, out long length)
    {
        head = new byte[AadSize];
        length = 0;
        try
        {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64);
            length = fs.Length;
            var n = fs.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            if (n < head.Length) Array.Resize(ref head, n);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static void WriteRaw(string file, byte[] data, bool durable)
    {
        var tmp = file + TempSuffix;
        try
        {
            WriteFile(tmp, data, durable);
            MoveOver(tmp, file);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }

    private static void WriteFile(string file, byte[] data, bool durable)
    {
        using var fs = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, durable ? FileOptions.WriteThrough : FileOptions.None);
        fs.Write(data);
        fs.Flush(durable);
    }

    /// <summary>Replace a file, retrying briefly while something (a thumbnailer, a virus scanner) has it open.</summary>
    private static void MoveOver(string from, string to)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { File.Move(from, to, overwrite: true); return; }
            catch (IOException) when (attempt < 5) { Thread.Sleep(100 * (attempt + 1)); }
            catch (UnauthorizedAccessException) when (attempt < 5) { Thread.Sleep(100 * (attempt + 1)); }
        }
    }

    // ---- keys -----------------------------------------------------------------------------------------

    /// <summary>
    /// Load the key ring now (making a key if the library has none). <see cref="Library"/> calls this when it opens:
    /// it writes in its own transaction, so it must not first happen inside another one (an import, a copy), which
    /// would hold the database's write lock and make it wait for itself.
    /// </summary>
    public void LoadKeys() => Ring();

    private byte[]? KeyFor(ReadOnlySpan<byte> id)
    {
        foreach (var (kid, key) in Ring())
            if (id.SequenceEqual(kid)) return key;
        return null;
    }

    private static byte[] IdOf(byte[] key) => SHA256.HashData(key)[..KeyIdSize];

    /// <summary>The key ring, loaded once: the database's keys, then any only the key file has; a new key if neither has one.</summary>
    private List<(byte[] Id, byte[] Key)> Ring()
    {
        if (_ring is { } r) return r;
        lock (_sync)
        {
            if (_ring is not null) return _ring;
            var fromFile = ReadKeyFile();
            List<string> keys;
            using (var c = db.Open())
            using (var t = c.BeginTransaction(deferred: false)) // IMMEDIATE: another process opening the library waits instead of making a second key
            {
                var stored = c.ExecuteScalar<string?>("SELECT value FROM settings WHERE key=@SettingKey", new { SettingKey }, t);
                keys = Json.Read<List<string>>(stored) ?? [];
                var merged = keys.Concat(fromFile).Where(Valid).Distinct().ToList();
                if (merged.Count == 0) merged.Add(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
                if (!merged.SequenceEqual(keys))
                    c.Execute("INSERT INTO settings(key, value) VALUES(@SettingKey, @value) ON CONFLICT(key) DO UPDATE SET value=excluded.value",
                        new { SettingKey, value = Json.Write(merged) }, t);
                t.Commit();
                keys = merged;
            }
            if (!keys.SequenceEqual(fromFile)) WriteKeyFile(keys);
            return _ring = keys.Select(k => Convert.FromBase64String(k)).Select(k => (IdOf(k), k)).ToList();
        }

        static bool Valid(string k)
        {
            try { return Convert.FromBase64String(k).Length == 32; }
            catch (FormatException) { return false; }
        }
    }

    private List<string> ReadKeyFile()
    {
        try
        {
            if (!File.Exists(KeyFile)) return [];
            return File.ReadAllLines(KeyFile).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private void WriteKeyFile(List<string> keys)
    {
        var text = new StringBuilder()
            .AppendLine("# BasicMedia picture key. The pictures in assets\\ can only be opened with it: keep this file with the library.")
            .AppendLine("# library.db holds a copy. Don't share it: anyone with this key and the Data folder can open the pictures.");
        foreach (var k in keys) text.AppendLine(k);
        try { WriteRaw(KeyFile, Encoding.UTF8.GetBytes(text.ToString()), durable: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the database copy is enough to go on
    }
}
