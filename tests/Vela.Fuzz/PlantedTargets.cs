namespace Vela.Fuzz;

/// <summary>Defects on purpose: <c>eng/tests/fuzz.sh self-test</c> fails unless the fuzzer finds every one.</summary>
/// <remarks>
/// Each defect needs four exact bytes, compared one at a time. Random bytes match once in 2^32 tries, so a quick find
/// also proves that the coverage instrumentation guides the fuzzer.
/// </remarks>
internal sealed class PlantedTarget(Action defect) : FuzzTarget
{
    private static readonly List<byte[]> Kept = [];

    public static PlantedTarget Crash => new(static () => throw new BrokenInvariantException("planted crash"));

    public static PlantedTarget Hang => new(static () =>
    {
        while (true)
        {
            Thread.Sleep(1000);
        }
    });

    public static PlantedTarget Memory => new(static () =>
    {
        while (true)
        {
            Kept.Add(GC.AllocateUninitializedArray<byte>(16 * 1024 * 1024));
        }
    });

    public static PlantedTarget Stack => new(static () => _ = Depth(1));

    public override void Run(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] != 'v')
        {
            return;
        }

        if (data[1] != 'e')
        {
            return;
        }

        if (data[2] != 'l')
        {
            return;
        }

        if (data[3] == 'a')
        {
            defect();
        }
    }

    // The addition after the call keeps the frame: without it the compiler could turn the recursion into a loop.
    private static int Depth(int level) => level == 0 ? 0 : Depth(level + 1) + 1;
}
