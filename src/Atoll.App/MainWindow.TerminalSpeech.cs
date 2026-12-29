using System;
using Avalonia.Threading;
using Atoll.App.Terminals;

namespace Atoll.App;

/// <summary>The output of the terminal on the screen for a screen reader; without one nothing here works.</summary>
public partial class MainWindow
{
    private readonly DispatcherTimer _speech = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private bool _fedSinceSpeech;

    private void InitTerminalSpeech()
    {
        TerminalSpeech.Heard += () => _activeTerminal?.Reader.SkipToEnd();
        _speech.Tick += (_, _) =>
        {
            // Finished lines are said at once, the line of the cursor when the output pauses.
            var quiet = !_fedSinceSpeech;
            _fedSinceSpeech = false;
            if (quiet)
            {
                _speech.Stop();
            }

            if (_activeTerminal is { } session)
            {
                TerminalSpeech.Say(session.Reader.Read(quiet));
            }
        };
    }

    private void AttachSpeech(TerminalSession session) => session.OutputFed += () =>
    {
        if (TerminalSpeech.IsHeard && session == _activeTerminal)
        {
            _fedSinceSpeech = true;
            _speech.Start();
        }
    };
}
