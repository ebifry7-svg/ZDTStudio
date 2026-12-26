using System.Buffers.Binary;
using System.Text;
using ZDT.Shared;

namespace L12.Core;

/// <summary>Parsed WAV format info plus where the PCM data lives.</summary>
/// <param name="Uncounted">
/// The file goes on after the audio its header tells of, and not just with other chunks: a recording whose length was
/// never written into the header (power cut), so that there may be more audio than we know of.
/// </param>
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
/// Read/write ZOOM LiveTrak L-12 track WAV files.
///
/// L-12 WAVs are standard PCM but reserve a fixed-size header by inserting a <c>PAD </c> chunk so
/// the <c>data</c> chunk's audio always begins at offset 0x38E (910). See docs/PROJECT_STRUCTURE.md.
/// We replicate that layout exactly when writing, to maximise the chance the hardware accepts imports.
/// </summary>
public static class L12Wav
{
    /// <summary>Fixed offset at which L-12 places PCM audio data.</summary>
    public const int ZoomDataOffset = 0x38E;

    /// <summary>Size of the PAD chunk's payload used by the L-12 to reach <see cref="ZoomDataOffset"/>.</summary>
    private const int PadPayload = 858;

    // ---- Reading -----------------------------------------------------------

    /// <summary>Parse the RIFF/WAVE chunks of any PCM WAV file to locate the fmt and data chunks.</summary>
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
                // Don't break: fmt usually precedes data, but keep scanning is unnecessary once both found.
                if (haveFmt) break;
            }

            fs.Position = next;
        }

        if (!haveFmt) throw new InvalidDataException("WAV has no fmt chunk.");
        if (dataOffset < 0) throw new InvalidDataException("WAV has no data chunk.");
        return new WavInfo(channels, sampleRate, bits, dataOffset, dataLength, !RiffTail.IsPlain(br, dataOffset + dataLength, dataLength % 2 != 0), cut);
    }

    // ---- Writing -----------------------------------------------------------

    /// <summary>Whether this much PCM data still fits a 32-bit RIFF file with the L-12 header.</summary>
    public static bool Fits(long dataLength) => ZoomDataOffset + dataLength - 8 <= uint.MaxValue;

    /// <summary>Build the 910-byte L-12 WAV header for the given format and PCM data length.</summary>
    public static byte[] BuildHeader(int channels, int sampleRate, int bitsPerSample, long dataLength)
    {
        int blockAlign = channels * (bitsPerSample / 8);
        int byteRate = sampleRate * blockAlign;
        long riffSize = ZoomDataOffset + dataLength - 8;
        if (!Fits(dataLength)) throw new InvalidDataException("Track too large for a 32-bit WAV.");

        var h = new byte[ZoomDataOffset];
        var span = h.AsSpan();

        WriteTag(span, 0x000, "RIFF");
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(0x004), (uint)riffSize);
        WriteTag(span, 0x008, "WAVE");

        WriteTag(span, 0x00C, "fmt ");
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(0x010), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(0x014), 1); // PCM
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(0x016), (ushort)channels);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(0x018), (uint)sampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(0x01C), (uint)byteRate);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(0x020), (ushort)blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(0x022), (ushort)bitsPerSample);

        WriteTag(span, 0x024, "PAD ");
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(0x028), PadPayload);
        // PAD payload (858 bytes) stays zero -> reaches 0x386

        WriteTag(span, 0x386, "data");
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(0x38A), (uint)dataLength);
        return h;
    }

    /// <summary>
    /// Copy an arbitrary PCM WAV's audio into a new L-12-format track file at <paramref name="destPath"/>.
    /// Optionally pad the tail with silence up to <paramref name="padToFrames"/> frames (to equalise track length).
    /// </summary>
    /// <param name="overwrite">Whether a file already at <paramref name="destPath"/> is to be replaced; else it is an error.</param>
    /// <param name="beforeMove">Gets the finished temporary file, before it takes its real name.</param>
    public static void WriteTrack(string srcPath, string destPath, WavInfo src, long padToFrames = 0,
        Action<long>? onBytesWritten = null, bool overwrite = false, Action<string>? beforeMove = null) =>
        WorkFile.Write(destPath, output => WriteTrackTo(srcPath, output, src, padToFrames, onBytesWritten), overwrite, beforeMove);

    private static void WriteTrackTo(string srcPath, FileStream output, WavInfo src, long padToFrames,
        Action<long>? onBytesWritten)
    {
        long srcFrames = src.FrameCount;
        long outFrames = Math.Max(srcFrames, padToFrames);
        long outDataLen = outFrames * src.BytesPerFrame;

        var header = BuildHeader(src.Channels, src.SampleRate, src.BitsPerSample, outDataLen);

        using var input = File.OpenRead(srcPath); // and nobody can write to it from here on
        if (ReadInfo(srcPath) != src) throw ChangedWhileSaving(srcPath);
        input.Position = src.DataOffset;
        // Pre-allocate the final size up front (reduces fragmentation / speeds up large SD writes).
        try { output.SetLength(ZoomDataOffset + outDataLen); output.Position = 0; } catch { /* best effort */ }
        output.Write(header, 0, header.Length);

        // stream the PCM payload
        long srcBytes = srcFrames * src.BytesPerFrame; // whole frames only
        long remaining = srcBytes;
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

        // silence padding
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

    /// <summary>
    /// The header of a track file laid out like the device's, with nothing after the audio; else null. Padding
    /// such a file changes nothing but the header and the length, so <see cref="TakeOffPadding"/> can undo it.
    /// </summary>
    internal static byte[]? PlainHeader(string path, WavInfo info)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (info.DataOffset != ZoomDataOffset || fs.Length != ZoomDataOffset + info.FrameCount * info.BytesPerFrame) return null;
        var header = new byte[ZoomDataOffset];
        fs.ReadExactly(header);
        return header;
    }

    /// <summary>Undo the padding of a file that had this header, length and time.</summary>
    internal static void TakeOffPadding(string path, byte[] header, long length, DateTime written)
    {
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
        {
            fs.Write(header); // first: with the old header the longer file is still a good WAV
            fs.Flush(flushToDisk: true);
            fs.SetLength(length);
        }
        File.SetLastWriteTimeUtc(path, written);
    }

    /// <summary>
    /// Fast whole-file copy (already-valid L-12 track WAV) with a large buffer and pre-allocation,
    /// reporting progress. Used by "Save As" to copy unchanged existing tracks to the new folder.
    /// </summary>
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

    internal static IOException ChangedWhileSaving(string path) =>
        new($"保存している間に、WAV がほかのソフトで書き換えられました。もう一度保存してください。\n{path}");

    private static string ReadTag(BinaryReader br) => Encoding.ASCII.GetString(br.ReadBytes(4));

    private static void WriteTag(Span<byte> dst, int offset, string tag)
    {
        for (int i = 0; i < 4; i++) dst[offset + i] = (byte)tag[i];
    }
}
