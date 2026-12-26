using System.Buffers.Binary;
using System.Text;
using ZDT.Shared;

namespace R24.Core;

/// <summary>Parsed WAV format info plus where the PCM data lives.</summary>
/// <param name="Uncounted">There may be more audio than the header tells of (still being written, or cut short).</param>
/// <param name="Cut">The file ends before the audio its header tells of does. <see cref="DataLength"/> is what is there.</param>
public sealed record WavInfo(
    int Channels,
    int SampleRate,
    int BitsPerSample,
    long DataOffset,
    long DataLength,
    bool Uncounted = false,
    bool Cut = false)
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
        bool haveFmt = false, cut = false;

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
                int align = br.ReadUInt16();
                bits = br.ReadUInt16();
                haveFmt = true;
                if (fmt == 0xFFFE) // extensible: the format proper starts the GUID at the end; float comes this way too
                {
                    if (size < 40) throw new InvalidDataException("WAV has a broken fmt chunk.");
                    br.ReadBytes(8);        // extra size, valid bits, channel mask
                    fmt = br.ReadUInt16();
                }
                if (fmt != 1)
                    throw new InvalidDataException($"Unsupported WAV encoding (format {fmt}); PCM required.");
                // Such as 24 bit in 4 bytes: read by the bits alone, the samples would come out shifted.
                if (align != 0 && align != channels * (bits / 8))
                    throw new InvalidDataException($"Unsupported WAV layout ({channels} ch, {bits} bit, but {align} bytes per frame).");
            }
            else if (id == "data")
            {
                dataOffset = fs.Position;
                // A WAV written to a pipe carries a placeholder size (0xFFFFFFFF from ffmpeg), so never
                // believe more than the file holds.
                dataLength = Math.Min(size, fs.Length - fs.Position);
                cut = dataLength < size;
                if (haveFmt) break;
            }

            fs.Position = next;
        }

        if (!haveFmt) throw new InvalidDataException("WAV has no fmt chunk.");
        if (dataOffset < 0) throw new InvalidDataException("WAV has no data chunk.");
        return new WavInfo(channels, sampleRate, bits, dataOffset, dataLength, !RiffTail.IsPlain(br, dataOffset + dataLength, dataLength % 2 != 0), cut);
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
    /// Copy an arbitrary PCM WAV's audio into a new R24-format track file (standard 44-byte header), up to a
    /// temporary file next to <paramref name="destPath"/>, whose path is returned. The length stays as it is:
    /// PRJ010 (recorded on hardware in two passes) keeps 9.8s and 21.5s tracks side by side, aligned at frame
    /// 0, and pads only the *front* of a later-punched take.
    /// </summary>
    public static string StageTrack(string srcPath, string destPath, WavInfo src, Action<long>? onBytesWritten) =>
        WorkFile.Stage(destPath, output => WriteTrackTo(srcPath, output, src, onBytesWritten));

    private static void WriteTrackTo(string srcPath, FileStream output, WavInfo src, Action<long>? onBytesWritten)
    {
        long outDataLen = src.FrameCount * src.BytesPerFrame; // whole frames only

        var header = BuildHeader(src.Channels, src.SampleRate, src.BitsPerSample, outDataLen);

        using var input = File.OpenRead(srcPath); // and nobody can write to it from here on
        if (ReadInfo(srcPath) != src) throw ChangedWhileSaving(srcPath);
        input.Position = src.DataOffset;
        try { output.SetLength(StandardDataOffset + outDataLen); output.Position = 0; } catch { /* best effort */ }
        output.Write(header, 0, header.Length);

        long remaining = outDataLen;
        var buf = new byte[4 << 20]; // 4 MB buffer
        while (remaining > 0)
        {
            int want = (int)Math.Min(buf.Length, remaining);
            int got = input.Read(buf, 0, want);
            if (got <= 0) throw ChangedWhileSaving(srcPath);
            output.Write(buf, 0, got);
            remaining -= got;
            onBytesWritten?.Invoke(got);
        }
    }

    /// <summary>Fast whole-file copy (already-valid R24 track WAV) with a large buffer and pre-allocation.</summary>
    public static void CopyFile(string srcPath, string destPath, Action<long>? onBytesWritten = null, Action<string>? beforeMove = null) =>
        WorkFile.Write(destPath, output => CopyFileTo(srcPath, output, onBytesWritten), overwrite: false, beforeMove);

    private static void CopyFileTo(string srcPath, FileStream output, Action<long>? onBytesWritten)
    {
        using var input = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.Read,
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

    private static IOException ChangedWhileSaving(string path) =>
        new($"保存している間に、WAV がほかのソフトで書き換えられました。もう一度保存してください。\n{path}");

    private static string ReadTag(BinaryReader br) => Encoding.ASCII.GetString(br.ReadBytes(4));

    private static void WriteTag(Span<byte> dst, int offset, string tag)
    {
        for (int i = 0; i < 4; i++) dst[offset + i] = (byte)tag[i];
    }
}
