using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace ZhenDeDnsBench.Services;

internal static class NativeProcessHelper
{
    private const uint CP_OEMCP = 1;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int MultiByteToWideChar(
        uint codePage,
        uint dwFlags,
        byte[] lpMultiByteStr,
        int cbMultiByte,
        char[]? lpWideCharStr,
        int cchWideChar);

    public static (bool Ok, string Output) RunSystemCommand(string fileName, string arguments, int timeoutMs = 15000)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc == null) return (false, "无法启动系统命令进程");

            var outTask = ReadAllBytesAsync(proc.StandardOutput.BaseStream);
            var errTask = ReadAllBytesAsync(proc.StandardError.BaseStream);

            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(); } catch { }
                return (false, "系统命令执行超时");
            }

            Task.WaitAll(new Task[] { outTask, errTask }, 2000);
            string stdout = outTask.IsCompletedSuccessfully ? DecodeOemBytes(outTask.Result) : string.Empty;
            string stderr = errTask.IsCompletedSuccessfully ? DecodeOemBytes(errTask.Result) : string.Empty;

            string combined = string.Join(" ", new[] { stdout.Trim(), stderr.Trim() }.Where(s => !string.IsNullOrEmpty(s)));
            return (proc.ExitCode == 0, combined);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static async Task<byte[]> ReadAllBytesAsync(Stream stream)
    {
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms);
        return ms.ToArray();
    }

    public static string DecodeOemBytes(byte[] bytes)
    {
        if (bytes == null || bytes.Length == 0) return string.Empty;
        try
        {
            int charCount = MultiByteToWideChar(CP_OEMCP, 0, bytes, bytes.Length, null, 0);
            if (charCount <= 0) return System.Text.Encoding.UTF8.GetString(bytes);
            var chars = new char[charCount];
            MultiByteToWideChar(CP_OEMCP, 0, bytes, bytes.Length, chars, charCount);
            return new string(chars);
        }
        catch
        {
            return System.Text.Encoding.UTF8.GetString(bytes);
        }
    }
}
