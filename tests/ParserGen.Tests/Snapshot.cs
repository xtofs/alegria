using System;
using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace ParserGen.Tests;

/// <summary>
/// Minimal snapshot testing: compares text with a checked-in <c>Snapshots/&lt;name&gt;.verified.txt</c>
/// next to the calling test file. On a mismatch or a missing snapshot it writes
/// <c>&lt;name&gt;.received.txt</c> and fails; review it and rename it to accept. Snapshots are
/// never accepted automatically (section 16).
/// </summary>
internal static class Snapshot
{
    public static void Match(string actual, string name, [CallerFilePath] string callerFile = "")
    {
        string dir = Path.Combine(Path.GetDirectoryName(callerFile)!, "Snapshots");
        string verified = Path.Combine(dir, name + ".verified.txt");
        string received = Path.Combine(dir, name + ".received.txt");
        actual = actual.Replace("\r\n", "\n");

        if (File.Exists(verified) && File.ReadAllText(verified).Replace("\r\n", "\n") == actual)
        {
            if (File.Exists(received))
                File.Delete(received);
            return;
        }

        Directory.CreateDirectory(dir);
        File.WriteAllText(received, actual);
        Assert.Fail(File.Exists(verified)
            ? $"Snapshot '{name}' differs. Compare {received} with {verified}."
            : $"Snapshot '{name}' is new. Review {received} and rename it to .verified.txt to accept.");
    }
}
