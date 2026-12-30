using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace AssetHubAgent;

/// <summary>Secret key of this laptop. Made on the first run, JTKMS only keeps its hash.</summary>
public class KeyStore
{
    private readonly string file;
    public KeyStore(string dataDir) => file = Path.Combine(dataDir, "agent.key");

    public string GetOrCreate(string biosNumber)
    {
        // File = serial + key. A copied disk (cloned laptop) has another serial, so it gets its own key.
        if (File.Exists(file))
        {
            string[] lines = File.ReadAllLines(file);
            if (lines.Length >= 2 && lines[0] == biosNumber && lines[1].Length == 64) return lines[1];
        }
        string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllLines(file, new[] { biosNumber, key });
        return key;
    }
}

/// <summary>Small text log, keeps the current and one older file.</summary>
public class AgentLog
{
    private const long MaxBytes = 512 * 1024;
    private readonly string file;
    public AgentLog(string dataDir) => file = Path.Combine(dataDir, "agent.log");

    public void Write(string text)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {text.ReplaceLineEndings(" ")}";
        Console.WriteLine(line);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if (File.Exists(file) && new FileInfo(file).Length > MaxBytes) File.Move(file, file + ".old", true);
            File.AppendAllText(file, line + Environment.NewLine, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>
/// BIOS serial, the same value as Win32_BIOS.SerialNumber in update_laptop_inventory.bat.
/// Read directly from the SMBIOS table (System Information, type 1), so PowerShell is not started every 5 minutes.
/// </summary>
public static class BiosSerial
{
    private const uint RSMB = 0x52534D42;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetSystemFirmwareTable(uint provider, uint table, byte[]? buffer, uint size);

    public static string Read()
    {
        uint size = GetSystemFirmwareTable(RSMB, 0, null, 0);
        if (size == 0) return "";
        var buf = new byte[size];
        uint got = GetSystemFirmwareTable(RSMB, 0, buf, size);
        return got == 0 || got > size ? "" : Parse(buf);
    }

    public static string Parse(byte[] raw)
    {
        int pos = 8;                                          // skip the 8-byte Windows header
        while (pos + 4 <= raw.Length)
        {
            int type = raw[pos], len = raw[pos + 1];
            if (len < 4 || pos + len > raw.Length) return "";
            int s = pos + len;                                // text strings follow the structure

            if (type == 1 && len > 7)
            {
                int wanted = raw[pos + 7];                    // which string is the serial number
                if (wanted == 0) return "";
                for (int n = 1; s < raw.Length && raw[s] != 0; n++)
                {
                    int e = s;
                    while (e < raw.Length && raw[e] != 0) e++;
                    if (n == wanted) return Encoding.Latin1.GetString(raw, s, e - s).Trim();
                    s = e + 1;
                }
                return "";
            }
            while (s + 1 < raw.Length && (raw[s] != 0 || raw[s + 1] != 0)) s++;
            pos = s + 2;                                      // next structure
        }
        return "";
    }
}
