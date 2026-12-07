using Atoll.Core.Settings;

namespace Atoll.Core.Tests;

public sealed class ErrorLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ide-errors-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static Exception Thrown()
    {
        try
        {
            throw new InvalidOperationException("boom");
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    [Fact]
    public void Same_error_is_written_once_a_minute()
    {
        var log = new ErrorLog(Path.Combine(_dir, "errors.log"));
        var error = Thrown();
        var now = new DateTime(2026, 11, 15, 12, 0, 0);

        Assert.True(log.Record(error, "a.ts", now));
        Assert.True(log.Record(error, "a.ts", now.AddSeconds(10)));
        Assert.True(log.Record(error, "a.ts", now.AddMinutes(2)));

        var text = File.ReadAllText(log.FilePath);
        Assert.Equal(2, text.Split("boom").Length - 1);
        Assert.Contains("a.ts", text);
    }

    [Fact]
    public void A_storm_of_errors_is_reported()
    {
        var log = new ErrorLog(Path.Combine(_dir, "errors.log"));
        var error = Thrown();
        var now = new DateTime(2026, 11, 15, 12, 0, 0);

        for (var i = 0; i < 5; i++)
        {
            Assert.True(log.Record(error, "x", now.AddMilliseconds(i), stormLimit: 5));
        }

        Assert.False(log.Record(error, "x", now.AddMilliseconds(6), stormLimit: 5));
        Assert.True(log.Record(error, "x", now.AddSeconds(30), stormLimit: 5)); // the window has passed
    }
}
