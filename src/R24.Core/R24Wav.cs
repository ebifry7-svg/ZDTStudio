using System.Buffers.Binary;
using System.Text;

namespace R24.Core;

/// <summary>Parsed WAV format info plus where the PCM data lives.</summary>
public sealed record WavInfo(
    int Channels,
    int SampleRate,
    int BitsPerSample,
    long DataOffset,
    long DataLength)
{
    public int BytesPerFrame => Channels * (BitsPerSample / 8);

    /// <summary>Number of sample frames (per-channel samples).</summary>
    public long FrameCount => BytesPerFrame == 0 ? 0 : DataLength / BytesPerFrame;

    public double Seconds => SampleRate == 0 ? 0 : (double)FrameCount / SampleRate;
}

/// <summary>
/// Read/write ZOOM R24 track WAV files. WAVs live in the project's <c>AUDIO\</c> subfolder
/// with arbitrary (Shift-JIS) filenames.
///
/// The L-12 reserves a fixed header via a PAD chunk so audio always starts at 0x38E. The R24
/// has no such requirement: samples that play on real hardware include plain 44-byte headers,
/// DAW exports with JUNK/fact/bext/acid chunks, and the device's own recordings (which carry a
/// zero-filled LIST chunk pushing data out to 0x18000 or 0x60000 — purpose unknown, not
/// reproduced here). So we read chunk-wise and write the standard 44-byte header.
/// </summary>
public static class R24Wav
{
    /// <summary>Offset at which a standard 44-byte-header WAV places PCM audio data.</summary>
    public const int StandardDataOffset = 44;

    // ---- Reading -----------------------------------------------------------

    /// <summary>Parse the RIFF/WAVE chunks of any PCM WAV to locate the fmt and data chunks.</summary>
    public static WavInfo ReadInfo(string path)
    {
        using var fs = File.OpenRead(path);
        using var br = new BinaryReader(fs);

        if (ReadTag(br) != "RIFF") throw new InvalidDataException("Not a RIFF file.");
        br.ReadUInt32(); // riff size
        if (ReadTag(br) != "WAVE") throw new InvalidDataException("Not a WAVE file.");

        int channels = 0, sampleRate = 0, bits = 0;
        long dataOffset = -1, dataLength = 0;
        bool haveFmt = false;

        while (fs.Position + 8 <= fs.Length)
        {
            string id = ReadTag(br);
            uint size = br.ReadUInt32();
            long next = fs.Position + size + (size & 1); // chunks are word-aligned

            if (id == "fmt ")
            {
                ushort fmt = br.ReadUInt16();
                channels = br.ReadUInt16();
                sampleRate = (int)br.ReadUInt32();
                br.ReadUInt32();            // byte rate
                br.ReadUInt16();            // block align
                bits = br.ReadUInt16();
                haveFmt = true;
                if (fmt != 1 && fmt != 0xFFFE)
                    throw new InvalidDataException($"Unsupported WAV encoding (format {fmt}); PCM required.");
            }
            else if (id == "data")
            {
                dataOffset = fs.Position;
                // A WAV written to a pipe carries a placeholder size (0xFFFFFFFF from ffmpeg), so never
                // believe more than the file holds.
                dataLength = Math.Min(size, fs.Length - fs.Position);
                if (haveFmt) break;
            }

            fs.Position = next;
        }

        if (!haveFmt) throw new InvalidDataException("WAV has no fmt chunk.");
        if (dataOffset < 0) throw new InvalidDataException("WAV has no data chunk.");
        return new WavInfo(channels, sampleRate, bits, dataOffset, dataLength);
    }

    // ---- Writing -----------------------------------------------------------

    /// <summary>Build the standard 44-byte PCM WAV header for the given format and data length.</summary>
    public static byte[] BuildHeader(int channels, int sampleRate, int bitsPerSample, long dataLength)
    {
        int blockAlign = channels * (bitsPerSample / 8);
        int byteRate = sampleRate * blockAlign;
        long riffSize = StandardDataOffset + dataLength - 8;
        if (riffSize > uint.MaxValue) throw new InvalidDataException("Track too large for a 32-bit WAV.");

        var h = new byte[StandardDataOffset];
        var span = h.AsSpan();

        WriteTag(span, 0x00, "RIFF");
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(0x04), (uint)riffSize);
        WriteTag(span, 0x08, "WAVE");

        WriteTag(span, 0x0C, "fmt ");
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(0x10), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(0x14), 1); // PCM
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(0x16), (ushort)channels);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(0x18), (uint)sampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(0x1C), (uint)byteRate);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(0x20), (ushort)blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(0x22), (ushort)bitsPerSample);

        WriteTag(span, 0x24, "data");
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(0x28), (uint)dataLength);
        return h;
    }

    /// <summary>
    /// Copy an arbitrary PCM WAV's audio into a new R24-format track file (standard 44-byte header).
    /// Optionally pad the tail with silence up to <paramref name="padToFrames"/> frames.
    ///
    /// Tail padding is NOT what the R24 does: PRJ010 (recorded on hardware in two passes) keeps
    /// 9.8s and 21.5s tracks side by side, aligned at frame 0, and pads only the *front* of a
    /// later-punched take. So callers should leave this at 0 — the parameter survives for the
    /// opt-in PadTracksToCommonLength path only.
    /// </summary>
    public static void WriteTrack(string srcPath, string destPath, WavInfo src, long padToFrames = 0,
        Action<long>? onBytesWritten = null) =>
        Atomically(destPath, tmp => WriteTrackTo(srcPath, tmp, src, padToFrames, onBytesWritten));

    /// <summary>
    /// Write through "dest.tmp" and rename when complete. A write that stops halfway then never leaves
    /// a broken WAV under the real name, and the source may be the destination itself.
    /// </summary>
    private static void Atomically(string destPath, Action<string> write)
    {
        string tmp = destPath + ".tmp";
        try
        {
            write(tmp);
            File.Move(tmp, destPath, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch { /* best effort */ }
            throw;
        }
    }

    private static void WriteTrackTo(string srcPath, string destPath, WavInfo src, long padToFrames,
        Action<long>? onBytesWritten)
    {
        long srcFrames = src.FrameCount;
        long outFrames = Math.Max(srcFrames, padToFrames);
        long outDataLen = outFrames * src.BytesPerFrame;

        var header = BuildHeader(src.Channels, src.SampleRate, src.BitsPerSample, outDataLen);

        using var input = File.OpenRead(srcPath);
        input.Position = src.DataOffset;
        using var output = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None,
            1 << 22, FileOptions.SequentialScan);
        try { output.SetLength(StandardDataOffset + outDataLen); output.Position = 0; } catch { /* best effort */ }
        output.Write(header, 0, header.Length);

        long srcBytes = srcFrames * src.BytesPerFrame; // whole frames only
        long remaining = srcBytes;
        var buf = new byte[4 << 20]; // 4 MB buffer
        while (remaining > 0)
        {
            int want = (int)Math.Min(buf.Length, remaining);
            int got = input.Read(buf, 0, want);
            if (got <= 0) break;
            output.Write(buf, 0, got);
            remaining -= got;
            onBytesWritten?.Invoke(got);
        }

        long padBytes = outDataLen - srcBytes;
        if (padBytes > 0)
        {
            Array.Clear(buf);
            while (padBytes > 0)
            {
                int chunk = (int)Math.Min(buf.Length, padBytes);
                output.Write(buf, 0, chunk);
                padBytes -= chunk;
                onBytesWritten?.Invoke(chunk);
            }
        }
    }

    /// <summary>Fast whole-file copy (already-valid R24 track WAV) with a large buffer and pre-allocation.</summary>
    public static void CopyFile(string srcPath, string destPath, Action<long>? onBytesWritten = null) =>
        Atomically(destPath, tmp => CopyFileTo(srcPath, tmp, onBytesWritten));

    private static void CopyFileTo(string srcPath, string destPath, Action<long>? onBytesWritten)
    {
        using var input = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            1 << 22, FileOptions.SequentialScan);
        using var output = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None,
            1 << 22, FileOptions.SequentialScan);
        try { output.SetLength(input.Length); output.Position = 0; } catch { /* best effort */ }

        var buf = new byte[4 << 20]; // 4 MB
        int got;
        while ((got = input.Read(buf, 0, buf.Length)) > 0)
        {
            output.Write(buf, 0, got);
            onBytesWritten?.Invoke(got);
        }
    }

    // ---- helpers -----------------------------------------------------------

    private static string ReadTag(BinaryReader br) => Encoding.ASCII.GetString(br.ReadBytes(4));

    private static void WriteTag(Span<byte> dst, int offset, string tag)
    {
        for (int i = 0; i < 4; i++) dst[offset + i] = (byte)tag[i];
    }
}
