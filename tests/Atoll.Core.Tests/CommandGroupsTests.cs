using Atoll.Core.Commands;
using Xunit;

namespace Atoll.Core.Tests;

public class CommandGroupsTests
{
    [Theory]
    [InlineData("file.save", CommandGroup.Files)]
    [InlineData("tabs.next", CommandGroup.Files)]
    [InlineData("editor.fold", CommandGroup.Editing)]
    [InlineData("find.replace", CommandGroup.Editing)]
    [InlineData("palette.files", CommandGroup.Navigation)]
    [InlineData("debug.stepInto", CommandGroup.Running)]
    [InlineData("settings.open", CommandGroup.Window)]
    [InlineData("something.new", CommandGroup.Window)]
    [InlineData("", CommandGroup.Window)]
    public void A_command_is_in_the_group_of_the_first_part_of_its_id(string id, CommandGroup expected) =>
        Assert.Equal(expected, CommandGroups.Of(id));
}
