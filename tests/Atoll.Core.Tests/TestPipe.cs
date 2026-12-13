using System.IO.Pipes;

namespace Atoll.Core.Tests;

internal static class TestPipe
{
    public static (PipeStream Reader, PipeStream Writer) Create()
    {
        // On Windows, pending reads on anonymous pipes occupy thread-pool workers.
        const PipeOptions options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
        var name = "atoll-tests-" + Guid.NewGuid().ToString("N");
        var writer = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, options);
        var reader = new NamedPipeClientStream(".", name, PipeDirection.In, options);
        try
        {
            reader.Connect(30000);
            writer.WaitForConnection();
            return (reader, writer);
        }
        catch
        {
            reader.Dispose();
            writer.Dispose();
            throw;
        }
    }
}
