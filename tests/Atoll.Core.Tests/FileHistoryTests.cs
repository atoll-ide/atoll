using System.Text;
using Atoll.Core.Files;

namespace Atoll.Core.Tests;

/// <summary>Earlier versions of files: what is kept, what is joined, what is dropped, and that nothing breaks it.</summary>
public sealed class FileHistoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "atoll-history-" + Guid.NewGuid().ToString("N"));
    private readonly Clock _clock = new();
    private FileHistory _history;

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;

        public void Pass(double minutes) => Now = Now.AddMinutes(minutes);
    }

    public FileHistoryTests()
    {
        Directory.CreateDirectory(Project);
        _history = Open();
    }

    public void Dispose()
    {
        _history.Flush(TimeSpan.FromSeconds(10));
        Directory.Delete(_root, recursive: true);
    }

    private string Project => Path.Combine(_root, "project");

    private FileHistory Open() => new(Path.Combine(_root, "history"), _clock);

    private string File_(string name) => Path.Combine(Project, name);

    /// <summary>Records a version; the file on the disk has it too unless it never got there.</summary>
    private void Add(string name, string text, VersionKind kind = VersionKind.Saved, double after = 0)
    {
        _clock.Pass(after);
        if (kind != VersionKind.Unsaved)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File_(name))!);
            File.WriteAllText(File_(name), text);
        }

        _history.Add(File_(name), kind, () => Encoding.UTF8.GetBytes(text));
        Wait();
    }

    private void Wait() => Assert.True(_history.Flush(TimeSpan.FromSeconds(20)));

    /// <summary>The kept texts, the newest first.</summary>
    private string Texts(string name) => string.Join(" ", _history.Versions(File_(name)).Select(v => Encoding.UTF8.GetString(_history.Read(v)!)));

    private int Objects => Directory.GetFiles(Path.Combine(_history.Folder, "objects"), "*", SearchOption.AllDirectories).Length;

    [Fact]
    public void Versions_come_back_after_a_restart()
    {
        Add("a.txt", "one", VersionKind.Opened);
        Add("a.txt", "two", after: 10);
        Add("a.txt", "three", VersionKind.External, after: 10);

        _history = Open();

        Assert.Equal("three two one", Texts("a.txt"));
        Assert.Equal([VersionKind.External, VersionKind.Saved, VersionKind.Opened], _history.Versions(File_("a.txt")).Select(v => v.Kind));
        Assert.Equal("three two one", Texts("A.TXT")); // Windows does not tell them apart
    }

    [Fact]
    public void The_same_text_is_not_a_new_version_and_is_kept_once()
    {
        Add("a.txt", "one", VersionKind.Opened);
        Add("a.txt", "one", after: 10);
        Add("a.txt", "two", after: 10);
        Add("a.txt", "one", after: 10);
        Add("b.txt", "one", VersionKind.Opened);

        Assert.Equal("one two one", Texts("a.txt"));
        Assert.Equal(2, Objects);
    }

    [Fact]
    public void Auto_saves_while_typing_become_one_and_what_was_before_them_stays()
    {
        Add("a.txt", "start", VersionKind.Opened);
        for (var i = 0; i < 60; i++)
        {
            Add("a.txt", "typing" + i, VersionKind.AutoSaved, after: 0.05);
        }

        Assert.Equal("typing59 start", Texts("a.txt"));
        Assert.Equal(2, Objects); // the texts in between are not left behind
    }

    [Fact]
    public void Auto_saves_for_an_hour_leave_a_version_every_so_often()
    {
        Add("a.txt", "start", VersionKind.Opened);
        for (var i = 0; i < 120; i++)
        {
            Add("a.txt", "t" + i, VersionKind.AutoSaved, after: 0.5);
        }

        Assert.InRange(_history.Versions(File_("a.txt")).Count, 6, 14);
    }

    [Fact]
    public void A_good_version_saved_two_minutes_before_a_bad_one_stays()
    {
        Add("a.txt", "start", VersionKind.Opened);
        Add("a.txt", "good", after: 5);
        Add("a.txt", "bad", after: 2);
        Add("a.txt", "worse", after: 0.2);

        Assert.EndsWith("bad good start", Texts("a.txt"));
    }

    [Fact]
    public void An_agent_does_not_push_out_what_the_user_saved()
    {
        Add("a.txt", "start", VersionKind.Opened);
        Add("a.txt", "mine", after: 5);
        for (var i = 0; i < 10; i++)
        {
            Add("a.txt", "agent" + i, VersionKind.External, after: 0.05);
        }

        Assert.StartsWith("agent9 ", Texts("a.txt"));
        Assert.Contains(" mine start", Texts("a.txt"));
    }

    [Fact]
    public void Edits_thrown_away_are_kept_and_reopening_adds_nothing()
    {
        Add("a.txt", "disk", VersionKind.Opened);
        Add("a.txt", "lost edits", VersionKind.Unsaved, after: 5);
        Add("a.txt", "disk", VersionKind.Opened, after: 5);

        Assert.Equal("lost edits disk", Texts("a.txt"));
        Assert.Equal(VersionKind.Unsaved, _history.Versions(File_("a.txt"))[0].Kind);
    }

    [Fact]
    public void The_bytes_come_back_exactly()
    {
        var bytes = Encoding.UTF8.GetPreamble().Concat("привет\r\nмир\n"u8.ToArray()).ToArray();
        _history.Add(File_("bom.txt"), VersionKind.Saved, () => bytes);
        var utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("abc")).ToArray();
        _history.Add(File_("utf16.txt"), VersionKind.Saved, () => utf16);
        Wait();

        Assert.Equal(bytes, _history.Read(_history.Versions(File_("bom.txt")).Single()));
        Assert.Equal(utf16, _history.Read(_history.Versions(File_("utf16.txt")).Single()));
    }

    [Theory]
    [InlineData("src/app.ts", true)]
    [InlineData("bin/console", true)]
    [InlineData(".env.example", true)]
    [InlineData("id_card.html", true)]
    [InlineData(".env", false)]
    [InlineData(".env.local", false)]
    [InlineData("certs/server.key", false)]
    [InlineData("keys/id_ed25519", false)]
    [InlineData("node_modules/x/index.js", false)]
    [InlineData(".git/COMMIT_EDITMSG", false)]
    public void Secrets_and_foreign_folders_are_left_out(string name, bool kept)
    {
        Add(name, "text");

        Assert.Equal(kept ? 1 : 0, _history.Versions(File_(name)).Count);
    }

    [Fact]
    public void Binary_and_huge_files_are_left_out_and_so_is_everything_when_off()
    {
        _history.Add(File_("a.bin"), VersionKind.Opened, () => [1, 0, 2, 3]);
        _history.Add(File_("big.txt"), VersionKind.Opened, () => Enumerable.Repeat((byte)'a', (int)FileHistory.MaxFileSize + 1).ToArray());
        _history.Enabled = false;
        _history.Add(File_("off.txt"), VersionKind.Saved, () => [65]);
        Wait();

        Assert.All(new[] { "a.bin", "big.txt", "off.txt" }, n => Assert.Empty(_history.Versions(File_(n))));
    }

    [Fact]
    public void A_renamed_file_keeps_its_history_and_a_copy_starts_its_own()
    {
        Add("old.txt", "one", VersionKind.Opened);
        Add("old.txt", "two", after: 10);
        File.Copy(File_("old.txt"), File_("copy.txt"));
        Add("copy.txt", "two", VersionKind.Opened);
        Assert.Equal("two", Texts("copy.txt"));

        File.Move(File_("old.txt"), File_("new.txt"));
        Add("new.txt", "two", VersionKind.Opened, after: 10);

        _history = Open();
        Assert.Equal("two one", Texts("new.txt"));
        Assert.Empty(_history.Versions(File_("old.txt")));
        Assert.Empty(_history.Deleted(Project));
    }

    [Fact]
    public void Deleted_files_of_the_folder_are_found()
    {
        Add("src/gone.txt", "text");
        Add("here.txt", "here", after: 1);
        Add("empty.txt", "");
        File.Delete(File_("src/gone.txt"));
        File.Delete(File_("empty.txt"));

        var deleted = Assert.Single(_history.Deleted(Project));

        Assert.Equal(File_(Path.Combine("src", "gone.txt")), deleted.Path);
        Assert.Equal("text", Encoding.UTF8.GetString(_history.Read(deleted.Last)!));
        Assert.Empty(_history.Deleted(Path.Combine(_root, "proj"))); // no such folder, and only the start of a name
        Assert.Empty(_history.Deleted(Path.Combine(_root, "history")));
    }

    [Fact]
    public void Old_versions_go_but_not_an_old_text_replaced_yesterday()
    {
        Add("a.txt", "ancient", VersionKind.Opened);
        Add("a.txt", "older", after: 60 * 24 * 5);
        Add("a.txt", "newest", after: 60 * 24 * 40);
        _clock.Pass(60 * 24);

        _history.Prune(TimeSpan.FromDays(30), long.MaxValue);
        Wait();

        Assert.Equal("newest older", Texts("a.txt")); // "older" was the text until yesterday
        Assert.Equal(2, Objects);
    }

    [Fact]
    public void Over_the_size_the_oldest_go_first()
    {
        var random = new Random(1);
        string Noise() => string.Concat(Enumerable.Range(0, 20_000).Select(_ => (char)random.Next('a', 'z')));
        for (var i = 0; i < 6; i++)
        {
            Add("a.txt", i + Noise(), VersionKind.Saved, after: 10);
        }

        _history.Prune(TimeSpan.FromDays(30), 40_000);
        Wait();

        var left = _history.Versions(File_("a.txt"));
        Assert.InRange(left.Count, 1, 4);
        Assert.StartsWith("5", Encoding.UTF8.GetString(_history.Read(left[0])!));
        Assert.True(_history.SizeOnDisk() < 45_000);
    }

    [Fact]
    public void Damage_costs_one_version_or_one_file_not_the_rest()
    {
        Add("a.txt", "one", VersionKind.Opened);
        Add("a.txt", "two", after: 10);
        Add("b.txt", "other");
        var (two, one) = (_history.Versions(File_("a.txt"))[0], _history.Versions(File_("a.txt"))[1]);
        File.WriteAllText(Path.Combine(_history.Folder, "objects", two.Hash[..2], two.Hash + ".gz"), "not gzip");
        File.WriteAllText(Path.Combine(_history.Folder, "files", "torn.json"), "{ \"Path\": \"c:/x");
        File.WriteAllText(Path.Combine(_history.Folder, "files", "evil.json"), """{ "Path": "c:/x.txt", "Versions": [ { "TimeUtc": "2026-01-01T00:00:00Z", "Kind": "Saved", "Hash": "../../../secret", "Size": 1 } ] }""");
        File.WriteAllText(Path.Combine(_history.Folder, "objects", "left.tmp"), "half");

        _history = Open();

        Assert.Null(_history.Read(two));
        Assert.Equal("one", Encoding.UTF8.GetString(_history.Read(one)!));
        Assert.Equal("other", Texts("b.txt"));
        Assert.Empty(_history.Versions("c:/x.txt"));
        _history.Prune(TimeSpan.FromDays(30), long.MaxValue);
        Wait();
        Assert.Equal(3, Objects); // the half-written one is gone
    }

    [Fact]
    public void A_failure_does_not_stop_the_next_one()
    {
        _history.Add(File_("a.txt"), VersionKind.Saved, () => throw new IOException("in use"));
        Add("a.txt", "after");

        Assert.Equal("after", Texts("a.txt"));
    }

    [Fact]
    public void Clearing_forgets_everything_and_recording_goes_on()
    {
        Add("a.txt", "one");
        _history.Clear();
        Wait();
        Assert.Empty(_history.Versions(File_("a.txt")));
        Assert.Equal(0, _history.SizeOnDisk());

        Add("a.txt", "two");
        Assert.Equal("two", Texts("a.txt"));
    }

    [Fact]
    public void The_time_of_an_opened_file_is_when_it_was_written()
    {
        var written = _clock.Now.UtcDateTime.AddDays(-3);
        _history.Add(File_("a.txt"), VersionKind.Opened, () => [65], written);
        Wait();

        Assert.Equal(written, _history.Versions(File_("a.txt")).Single().TimeUtc);
    }
}
