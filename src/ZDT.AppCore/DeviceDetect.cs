using System.IO;
using System.Text;

namespace L12.App;

public enum DeviceKind { Unknown, L12, R24 }

/// <summary>Identify which ZOOM device a project folder belongs to by peeking at its PRJDATA.ZDT header.</summary>
public static class DeviceDetect
{
    public const string ZdtName = "PRJDATA.ZDT";

    public static DeviceKind FromFolder(string folder)
    {
        string zdt = Path.Combine(folder, ZdtName);
        return File.Exists(zdt) ? FromZdtFile(zdt) : DeviceKind.Unknown;
    }

    public static DeviceKind FromZdtFile(string zdtPath)
    {
        try
        {
            var head = new byte[48];
            using (var fs = File.OpenRead(zdtPath))
            {
                int read = fs.Read(head, 0, head.Length);
                if (read < 32) return DeviceKind.Unknown;
            }
            string s = Encoding.ASCII.GetString(head);
            if (s.StartsWith(L12.Core.ZdtFile.HeaderText, StringComparison.Ordinal)) return DeviceKind.L12;
            if (s.StartsWith(R24.Core.R24ZdtFile.HeaderText, StringComparison.Ordinal)) return DeviceKind.R24;
            // Fall back on size (L-12 = 4824, R24 = 15644) if the header text is unexpected.
            long len = new FileInfo(zdtPath).Length;
            if (len == L12.Core.ZdtFile.FileSize) return DeviceKind.L12;
            if (len == R24.Core.R24ZdtFile.FileSize) return DeviceKind.R24;
            return DeviceKind.Unknown;
        }
        catch
        {
            return DeviceKind.Unknown;
        }
    }
}
