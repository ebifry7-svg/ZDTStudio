namespace ZDT.Shared;

/// <summary>What comes after the audio of a WAV.</summary>
internal static class RiffTail
{
    /// <summary>
    /// Whether only whole chunks other than audio follow, or nothing worth mentioning. If not, the file may hold
    /// more audio than its header tells of.
    /// </summary>
    /// <param name="end">Where the audio ends by the header.</param>
    /// <param name="odd">The audio has an odd number of bytes: a pad byte follows, though it is often left out.</param>
    public static bool IsPlain(BinaryReader br, long end, bool odd)
    {
        long length = br.BaseStream.Length;
        return Chunks(end) || (odd && Chunks(end + 1));

        bool Chunks(long at)
        {
            while (at + 8 <= length)
            {
                br.BaseStream.Position = at;
                var id = br.ReadBytes(4);
                if (id.Any(c => c is < 0x20 or > 0x7E) || id.AsSpan().SequenceEqual("data"u8)) return false;
                uint size = br.ReadUInt32();
                at += 8L + size; // (in 32 bits it could come to 0, and never move on)
                if (at > length) return false;
                at += size & 1;
            }
            return true;
        }
    }
}
