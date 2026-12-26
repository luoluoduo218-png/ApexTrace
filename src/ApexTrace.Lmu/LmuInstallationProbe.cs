using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ApexTrace.Core;

namespace ApexTrace.Lmu;

public sealed class LmuInstallationProbe
{
    public const string DefaultInstallationPath = @"D:\SteamLibrary\steamapps\common\Le Mans Ultimate";

    public LmuConnectionStatus Probe(string? installationPath = null)
    {
        installationPath ??= DefaultInstallationPath;
        var headerDirectory = Path.Combine(installationPath, "Support", "SharedMemoryInterface");
        var sharedHeader = Path.Combine(headerDirectory, "SharedMemoryInterface.hpp");
        var internalsHeader = Path.Combine(headerDirectory, "InternalsPlugin.hpp");
        var pluginHeader = Path.Combine(headerDirectory, "PluginObjects.hpp");

        var processId = FindGameProcessId();
        var mainHash = HashIfPresent(sharedHeader);
        var internalsHash = HashIfPresent(internalsHeader);
        var pluginHash = HashIfPresent(pluginHeader);
        var supported = RuntimeInformation.ProcessArchitecture == Architecture.X64
            && LmuHeaderLayoutV1.SupportsHeaders(mainHash, internalsHash, pluginHash);

        var memoryAvailable = false;
        if (processId is not null && supported)
        {
            memoryAvailable = LmuSharedMemoryReader.CanOpenReadOnly();
        }

        var diagnostic = !Directory.Exists(headerDirectory)
            ? "未找到官方 Support\\SharedMemoryInterface 目录。"
            : !supported
                ? "当前程序架构或官方头文件组合未通过验证，实时采集已停用。"
                : processId is null
                    ? "已验证官方头文件。LMU 当前未运行，可只读导入原生 DuckDB 遥测。"
                    : !memoryAvailable
                        ? "已检测到 LMU，但 LMU_Data 尚不可读。请在 Gameplay 中启用 Plugins 并进入赛道。"
                        : "已通过只读权限打开 LMU_Data，Header 与 V1 映射匹配。";

        return new LmuConnectionStatus(
            processId is not null,
            processId,
            memoryAvailable,
            supported,
            installationPath,
            mainHash,
            supported ? $"LMU V1 / x64 / {internalsHash[..8]}" : "Unknown",
            diagnostic);
    }

    public static IReadOnlyList<string> FindNativeTelemetryFiles(string installationPath)
    {
        var directory = Path.Combine(installationPath, "UserData", "Telemetry");
        if (!Directory.Exists(directory))
        {
            return [];
        }

        return Directory.EnumerateFiles(directory, "*.duckdb", SearchOption.TopDirectoryOnly)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .ToArray();
    }

    private static int? FindGameProcessId()
    {
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (process.ProcessName.Contains("LeMans", StringComparison.OrdinalIgnoreCase)
                    || process.ProcessName.Contains("Le Mans Ultimate", StringComparison.OrdinalIgnoreCase)
                    || process.MainWindowTitle.Contains("Le Mans Ultimate", StringComparison.OrdinalIgnoreCase))
                {
                    return process.Id;
                }
            }
            catch
            {
                // Processes can exit while the snapshot is being inspected.
            }
            finally
            {
                process.Dispose();
            }
        }

        return null;
    }

    private static string HashIfPresent(string path)
    {
        if (!File.Exists(path))
        {
            return string.Empty;
        }

        try
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Steam may be replacing a header. An unreadable version must not enable a reader.
            return string.Empty;
        }
    }
}
