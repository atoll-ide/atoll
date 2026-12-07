using System;
using System.Diagnostics;
using Atoll.Core.Rpc;
using Xunit;

namespace Atoll.Core.Tests;

public class ChildProcessJobTests
{
    [Fact]
    public void A_started_server_joins_the_job_that_ends_with_the_IDE()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var info = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
        info.ArgumentList.Add("/c");
        info.ArgumentList.Add("ping -n 3 127.0.0.1 >nul");
        using var process = Process.Start(info)!;
        try
        {
            // True only if Windows accepted the kill-on-close limit and the process went into the job.
            Assert.True(ChildProcessJob.Add(process));
        }
        finally
        {
            process.Kill(entireProcessTree: true);
        }
    }
}
