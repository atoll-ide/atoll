namespace Atoll.Core.Commands;

/// <summary>Where the page with the shortcuts shows a command, in the order of the page.</summary>
public enum CommandGroup
{
    Files,
    Editing,
    Navigation,
    Running,
    Window,
}

public static class CommandGroups
{
    /// <summary>The group of one of the IDE's own commands, by the first part of its id ("editor.fold").</summary>
    public static CommandGroup Of(string id) => id.Split('.')[0] switch
    {
        "file" or "tabs" or "tree" => CommandGroup.Files,
        "editor" or "find" => CommandGroup.Editing,
        "nav" or "palette" or "search" => CommandGroup.Navigation,
        "run" or "debug" or "terminal" => CommandGroup.Running,
        _ => CommandGroup.Window,
    };
}
