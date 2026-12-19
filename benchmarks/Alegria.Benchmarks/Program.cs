using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Toolchains.InProcess.Emit;

namespace Alegria.Benchmarks;

internal static class Program
{
    // In-process: only the .NET 9/10 runtimes are installed and the projects target net8.0
    // (RollForward=Major), so BenchmarkDotNet must not build and launch its own net8.0 host.
    private static void Main(string[] args)
    {
        if (args is ["--check"])
        {
            new LexerBenchmarks().Setup(); // throws when the lexers disagree
            return;
        }
        IConfig config = DefaultConfig.Instance
            .AddJob(Job.Default.WithToolchain(InProcessEmitToolchain.Instance).WithId("InProcess"));
        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args, config);
    }
}
