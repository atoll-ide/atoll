using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace Atoll.Sdk.UI;

/// <summary>
/// The IDE's icons: SVG path data in a 24×24 box, drawn as a round-capped line in a theme color (so they
/// follow the theme). Our own drawings — no icon set and no license to carry. Plugins may use them too.
/// </summary>
public static class Icons
{
    public const string Files =
        "M 3 7 A 2 2 0 0 1 5 5 L 9.5 5 L 11.5 7.5 L 19 7.5 A 2 2 0 0 1 21 9.5 L 21 17 A 2 2 0 0 1 19 19 L 5 19 A 2 2 0 0 1 3 17 Z";

    public const string Search =
        "M 17 10.5 A 6.5 6.5 0 1 1 4 10.5 A 6.5 6.5 0 1 1 17 10.5 Z M 15.5 15.5 L 20.5 20.5";

    public const string Git =
        "M 8.2 5.5 A 2.2 2.2 0 1 1 3.8 5.5 A 2.2 2.2 0 1 1 8.2 5.5 Z " +
        "M 8.2 18.5 A 2.2 2.2 0 1 1 3.8 18.5 A 2.2 2.2 0 1 1 8.2 18.5 Z " +
        "M 20.2 7 A 2.2 2.2 0 1 1 15.8 7 A 2.2 2.2 0 1 1 20.2 7 Z " +
        "M 6 7.7 L 6 16.3 M 18 9.2 C 18 13 6 12.5 6 16.3";

    public const string Server =
        "M 5 4 L 19 4 A 1.5 1.5 0 0 1 20.5 5.5 L 20.5 9 A 1.5 1.5 0 0 1 19 10.5 L 5 10.5 A 1.5 1.5 0 0 1 3.5 9 L 3.5 5.5 A 1.5 1.5 0 0 1 5 4 Z " +
        "M 5 13.5 L 19 13.5 A 1.5 1.5 0 0 1 20.5 15 L 20.5 18.5 A 1.5 1.5 0 0 1 19 20 L 5 20 A 1.5 1.5 0 0 1 3.5 18.5 L 3.5 15 A 1.5 1.5 0 0 1 5 13.5 Z " +
        "M 7 7.25 L 7.01 7.25 M 7 16.75 L 7.01 16.75";

    /// <summary>A warning triangle: the Problems panel.</summary>
    public const string Problems =
        "M 12 4 L 21 19.5 L 3 19.5 Z M 12 10 L 12 14 M 12 16.8 L 12.01 16.8";

    /// <summary>"i" in a circle: About.</summary>
    public const string Info =
        "M 21 12 A 9 9 0 1 1 3 12 A 9 9 0 1 1 21 12 Z M 12 11 L 12 16.5 M 12 7.5 L 12.01 7.5";

    public const string Checklist =
        "M 4 6.5 L 5.5 8 L 8.5 5 M 11.5 6.5 L 20 6.5 " +
        "M 4 12.5 L 5.5 14 L 8.5 11 M 11.5 12.5 L 20 12.5 " +
        "M 4.5 18.5 L 7.5 18.5 M 11.5 18.5 L 20 18.5";

    public const string Settings =
        "M 15 12 A 3 3 0 1 1 9 12 A 3 3 0 1 1 15 12 Z " +
        "M 18.5 12 A 6.5 6.5 0 1 1 5.5 12 A 6.5 6.5 0 1 1 18.5 12 Z " +
        "M 18.5 12 L 21 12 M 16.6 16.6 L 18.4 18.4 M 12 18.5 L 12 21 M 7.4 16.6 L 5.6 18.4 " +
        "M 5.5 12 L 3 12 M 7.4 7.4 L 5.6 5.6 M 12 5.5 L 12 3 M 16.6 7.4 L 18.4 5.6";

    /// <summary>An AI agent: a speech bubble with a four-pointed spark inside.</summary>
    public const string Agent =
        "M 5 4.5 L 19 4.5 A 2 2 0 0 1 21 6.5 L 21 15 A 2 2 0 0 1 19 17 L 11 17 L 6.5 20.5 L 6.5 17 L 5 17 A 2 2 0 0 1 3 15 L 3 6.5 A 2 2 0 0 1 5 4.5 Z " +
        "M 12 7.5 Q 12.5 10.25 15 10.75 Q 12.5 11.25 12 14 Q 11.5 11.25 9 10.75 Q 11.5 10.25 12 7.5 Z";

    /// <summary>A terminal window with a prompt: a command that runs.</summary>
    public const string Terminal =
        "M 4 5 L 20 5 A 1.5 1.5 0 0 1 21.5 6.5 L 21.5 17.5 A 1.5 1.5 0 0 1 20 19 L 4 19 A 1.5 1.5 0 0 1 2.5 17.5 L 2.5 6.5 A 1.5 1.5 0 0 1 4 5 Z " +
        "M 6.5 9.5 L 9.5 12 L 6.5 14.5 M 11.5 15 L 16 15";

    /// <summary>A page with a folded corner: a file that is read.</summary>
    public const string File = "M 6.5 3 L 14 3 L 18.5 7.5 L 18.5 21 L 6.5 21 Z M 14 3 L 14 7.5 L 18.5 7.5";

    /// <summary>A pencil: a change to a file.</summary>
    public const string Edit = "M 4.5 19.5 L 5.3 15.7 L 15.5 5.5 A 1.8 1.8 0 0 1 18.5 8.5 L 8.3 18.7 Z M 13.5 7.5 L 16.5 10.5";

    /// <summary>A globe: something fetched from the internet.</summary>
    public const string Globe =
        "M 21 12 A 9 9 0 1 1 3 12 A 9 9 0 1 1 21 12 Z M 3 12 L 21 12 " +
        "M 12 3 C 8.5 7 8.5 17 12 21 M 12 3 C 15.5 7 15.5 17 12 21";

    /// <summary>An arrow up: send.</summary>
    public const string Send = "M 12 19 L 12 5 M 6 11 L 12 5 L 18 11";

    /// <summary>A chevron pointing right: a folded section (turned down when open).</summary>
    public const string Chevron = "M 9.5 6 L 15.5 12 L 9.5 18";

    /// <summary>A plus: add, new.</summary>
    public const string Plus = "M 12 5 L 12 19 M 5 12 L 19 12";

    /// <summary>Three dots: more actions.</summary>
    public const string More = "M 6 12 L 6.01 12 M 12 12 L 12.01 12 M 18 12 L 18.01 12";

    public const string Play = "M 7 4.5 L 19 12 L 7 19.5 Z";

    /// <summary>Stop: a square (a running program).</summary>
    public const string Stop = "M 6.5 6.5 L 17.5 6.5 L 17.5 17.5 L 6.5 17.5 Z";

    /// <summary>Debugging: the Debug panel (a bug).</summary>
    public const string Debug =
        "M 9.5 7 A 2.5 2.5 0 0 1 14.5 7 M 7.5 9 L 16.5 9 L 16.5 14.5 A 4.5 4.5 0 0 1 7.5 14.5 Z M 12 9 L 12 19 M 3.5 12.5 L 7.5 12.5 M 16.5 12.5 L 20.5 12.5 M 4.5 18.5 L 8 16.5 M 19.5 18.5 L 16 16.5 M 5 6 L 8 9 M 19 6 L 16 9";

    /// <summary>Debugging: go on to the next breakpoint (a bar and ▶).</summary>
    public const string Continue = "M 5.5 5 L 5.5 19 M 10 5 L 19.5 12 L 10 19 Z";

    /// <summary>Debugging: pause the program.</summary>
    public const string Pause = "M 8.5 5.5 L 8.5 18.5 M 15.5 5.5 L 15.5 18.5";

    /// <summary>Debugging: the next line, over calls (an arc over a dot).</summary>
    public const string StepOver = "M 4.5 13 A 7.5 7.5 0 0 1 19 11 M 19.5 5.5 L 19.5 11 L 14 11 M 12 18.5 A 1.5 1.5 0 1 1 11.99 18.5 Z";

    /// <summary>Debugging: into the call on this line (an arrow down to a dot).</summary>
    public const string StepInto = "M 12 3.5 L 12 13 M 7.5 8.5 L 12 13 L 16.5 8.5 M 12 18.5 A 1.5 1.5 0 1 1 11.99 18.5 Z";

    /// <summary>Debugging: out of this function (an arrow up from a dot).</summary>
    public const string StepOut = "M 12 13 L 12 3.5 M 7.5 8 L 12 3.5 L 16.5 8 M 12 18.5 A 1.5 1.5 0 1 1 11.99 18.5 Z";

    /// <summary>Appearance: a circle half filled with stripes (contrast).</summary>
    public const string Appearance =
        "M 20 12 A 8 8 0 1 1 4 12 A 8 8 0 1 1 20 12 Z M 12 4 L 12 20 M 12 8 L 15.5 4.8 M 12 12 L 19 6.5 M 12 16 L 19.8 10.2 M 12 20 L 18.6 15.2";

    /// <summary>Editor: lines of text with a caret.</summary>
    public const string Editor =
        "M 4 6 L 15 6 M 4 10 L 20 10 M 4 14 L 12 14 M 4 18 L 16 18 M 18 13 L 18 21";

    /// <summary>Keyboard shortcuts: a keyboard.</summary>
    public const string Keyboard =
        "M 4 6 L 20 6 A 1.5 1.5 0 0 1 21.5 7.5 L 21.5 16.5 A 1.5 1.5 0 0 1 20 18 L 4 18 A 1.5 1.5 0 0 1 2.5 16.5 L 2.5 7.5 A 1.5 1.5 0 0 1 4 6 Z " +
        "M 6 10 L 6.01 10 M 9.5 10 L 9.51 10 M 13 10 L 13.01 10 M 16.5 10 L 16.51 10 M 8 14.5 L 16 14.5";

    /// <summary>Plugins: four tiles, one of them set apart.</summary>
    public const string Plugins =
        "M 4 4 L 10 4 L 10 10 L 4 10 Z M 4 14 L 10 14 L 10 20 L 4 20 Z M 14 14 L 20 14 L 20 20 L 14 20 Z M 17 3 L 21 7 L 17 11 L 13 7 Z";

    /// <summary>A folder (the same drawing as <see cref="Files"/>).</summary>
    public const string Folder = Files;

    /// <summary>An arrow down onto a line: get (git pull).</summary>
    public const string Pull = "M 12 4 L 12 15 M 7 10 L 12 15 L 17 10 M 5 19.5 L 19 19.5";

    /// <summary>An arrow up from a line: send (git push).</summary>
    public const string Push = "M 12 15 L 12 4 M 7 9 L 12 4 L 17 9 M 5 19.5 L 19 19.5";

    /// <summary>A circular arrow, clockwise: refresh, fetch.</summary>
    public const string Refresh =
        "M 19.5 12 A 7.5 7.5 0 1 1 17.3 6.7 L 19.5 8.5 M 19.5 4 L 19.5 8.5 L 15 8.5";

    /// <summary>A clock with an arrow going back: history.</summary>
    public const string History =
        "M 4.5 12 A 7.5 7.5 0 1 0 6.7 6.7 L 4.5 8.5 M 4.5 4 L 4.5 8.5 L 9 8.5 M 12 8 L 12 12 L 15 14";

    /// <summary>A box with a lid: things put aside (git stash).</summary>
    public const string Archive =
        "M 3.5 5 L 20.5 5 L 20.5 9 L 3.5 9 Z M 5 9 L 5 19 L 19 19 L 19 9 M 10 13 L 14 13";

    /// <summary>A check mark: done, resolved.</summary>
    public const string Check = "M 5 12.5 L 10 17.5 L 19 7";

    /// <summary>A minus: remove, take back.</summary>
    public const string Minus = "M 5 12 L 19 12";

    /// <summary>A cross: close.</summary>
    public const string Close = "M 6 6 L 18 18 M 18 6 L 6 18";

    /// <summary>A small chevron pointing down: a list opens.</summary>
    public const string ChevronDown = "M 6 9.5 L 12 15.5 L 18 9.5";

    /// <summary>A light bulb: quick fixes.</summary>
    public const string Lightbulb =
        "M 9 18 L 15 18 M 10 21 L 14 21 M 12 3 A 6 6 0 0 1 15.5 13.9 C 14.8 14.5 14.5 15.2 14.5 16 L 9.5 16 C 9.5 15.2 9.2 14.5 8.5 13.9 A 6 6 0 0 1 12 3 Z";

    /// <summary>A cross in a circle: an error.</summary>
    public const string Error =
        "M 21 12 A 9 9 0 1 1 3 12 A 9 9 0 1 1 21 12 Z M 9 9 L 15 15 M 15 9 L 9 15";

    /// <summary>A warning triangle (the same drawing as <see cref="Problems"/>).</summary>
    public const string Warning = Problems;

    /// <summary>An empty circle: not started yet.</summary>
    public const string Circle = "M 19 12 A 7 7 0 1 1 5 12 A 7 7 0 1 1 19 12 Z";

    /// <summary>Two arrows, up and down: compare both sides.</summary>
    public const string Compare = "M 8 20 L 8 4 M 4 8 L 8 4 L 12 8 M 16 4 L 16 20 M 12 16 L 16 20 L 20 16";

    /// <summary>An arrow to the left: back to the list.</summary>
    public const string Back = "M 20 12 L 4.5 12 M 11 5.5 L 4.5 12 L 11 18.5";

    /// <summary>An arrow to the right: the next one.</summary>
    public const string Forward = "M 4 12 L 19.5 12 M 13 5.5 L 19.5 12 L 13 18.5";

    /// <summary>Two windows, one behind the other: open in a new window.</summary>
    public const string NewWindow = "M 8.5 8.5 L 20 8.5 L 20 20 L 8.5 20 Z M 4 15.5 L 4 4 L 15.5 4";

    /// <summary>
    /// An icon drawn as a theme-colored line (the "icon" class: muted, brighter when the pointer is over its
    /// button), <paramref name="size"/> pixels square.
    /// </summary>
    public static Control View(string data, double size = 16)
    {
        var path = new Path { Data = Geometry.Parse(data), Width = 24, Height = 24 };
        path.Classes.Add("icon");
        return new Viewbox { Width = size, Height = size, Child = path, VerticalAlignment = VerticalAlignment.Center };
    }

    /// <summary>The same in a fixed color (a status: green done, red failed).</summary>
    public static Control View(string data, double size, IBrush stroke)
    {
        var path = new Path
        {
            Data = Geometry.Parse(data),
            Width = 24,
            Height = 24,
            Stroke = stroke,
            StrokeThickness = 2,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
        };
        return new Viewbox { Width = size, Height = size, Child = path, VerticalAlignment = VerticalAlignment.Center };
    }

    /// <summary>A chevron for something that folds: right when closed, down when open.</summary>
    public static Control Folding(bool open, double size = 10)
    {
        var view = View(Chevron, size);
        view.RenderTransform = open ? new RotateTransform(90) : null;
        return view;
    }

    /// <summary>A button's content: an icon and its text.</summary>
    public static Control WithText(string data, string text, double size = 14)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(View(data, size));
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    /// <summary>Tools: a wrench.</summary>
    public const string Tools =
        "M 14.7 6.3 A 4 4 0 0 1 19.6 4.4 L 16.8 7.2 L 17.6 9.1 L 19.6 9.6 L 21.6 7.6 A 4 4 0 0 1 16.4 12.6 L 7.8 21.2 A 2.1 2.1 0 0 1 4.8 18.2 L 13.4 9.6 A 4 4 0 0 1 14.7 6.3 Z";
}
