using Atoll.Core.Languages;

namespace Atoll.Core.Tests;

public sealed class ServerAppliesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("atoll-applies-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void A_config_counts_in_the_folders_from_the_file_up_to_the_root_of_the_project()
    {
        var project = Directory.CreateDirectory(Path.Combine(_root, "project")).FullName;
        var deep = Directory.CreateDirectory(Path.Combine(project, "packages", "app", "src")).FullName;
        var file = Path.Combine(deep, "a.ts");
        var server = new ServerDefinition { WhenFiles = ["eslint.config.*", ".eslintrc"] };

        Assert.True(new ServerDefinition().AppliesTo(file, project)); // no condition
        Assert.False(server.AppliesTo(file, project));
        File.WriteAllText(Path.Combine(_root, "eslint.config.js"), ""); // above the project
        Assert.False(server.AppliesTo(file, project));
        File.WriteAllText(Path.Combine(project, "packages", ".eslintrc"), "");
        Assert.True(server.AppliesTo(file, project + Path.DirectorySeparatorChar));
        Assert.False(server.AppliesTo(Path.Combine(project, "b.ts"), project)); // the config is of another part

        Assert.True(server.IsConfigFile(Path.Combine(project, "eslint.config.mjs")));
        Assert.False(server.IsConfigFile(Path.Combine(project, "eslint.txt")));
        Assert.False(new ServerDefinition { WhenFiles = ["../eslint.config.js"] }.AppliesTo(Path.Combine(project, "b.ts"), project));
    }
}
