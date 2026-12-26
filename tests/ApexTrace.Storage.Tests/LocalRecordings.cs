using System.Text.Json;

namespace ApexTrace.Storage.Tests;

// These regression cases require specific private replays. Aliases let the
// developer keep their native file names and timestamps out of the repository.
internal static class LocalRecordings
{
    private static readonly Dictionary<string, string> Files = Load();

    private static Dictionary<string, string> Load()
    {
        var path = Environment.GetEnvironmentVariable("APEXTRACE_TEST_RECORDINGS")
            ?? Path.Combine(AppContext.BaseDirectory, "local-recordings.json");
        return File.Exists(path)
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? []
            : [];
    }

    public static string Resolve(string directory, string alias) =>
        Path.Combine(directory, Files.GetValueOrDefault(alias, alias));
}
