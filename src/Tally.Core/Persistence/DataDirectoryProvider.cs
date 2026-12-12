namespace Tally.Core.Persistence;

public sealed class DataDirectoryProvider
{
    private readonly string? _overrideDirectory;

    public DataDirectoryProvider(string? overrideDirectory = null)
    {
        _overrideDirectory = overrideDirectory;
    }

    public string GetDataDirectory()
    {
        string dir;
        if (!string.IsNullOrWhiteSpace(_overrideDirectory))
        {
            dir = _overrideDirectory;
        }
        else
        {
            var nearExe = Environment.GetEnvironmentVariable("TALLY_DATA_DIR_NEAR_EXE");
            if (string.Equals(nearExe, "1", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(nearExe, "true", StringComparison.OrdinalIgnoreCase))
            {
                dir = Path.Combine(AppContext.BaseDirectory, "data");
            }
            else
            {
                var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                dir = Path.Combine(localAppData, "Tally");
            }
        }

        Directory.CreateDirectory(dir);
        return dir;
    }

    public string GetDatabasePath() => Path.Combine(GetDataDirectory(), "tally.db");
}
