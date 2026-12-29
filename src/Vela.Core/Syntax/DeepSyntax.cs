using System.Runtime.ExceptionServices;

namespace Vela.Core.Syntax;

/// <summary>Gives the walks of a program a stack with room for its deepest level.</summary>
/// <remarks>
/// The walks are recursive, and a stack overflow ends the process. The parser limits the levels, but a thread of the pool
/// has 1.5 MB, and 500 levels can need more.
/// </remarks>
public static class DeepSyntax
{
    /// <summary>The levels that fit in the stack of any thread. A level needs less than 6 KB.</summary>
    private const int SafeDepth = 80;

    private const int StackSize = 16 * 1024 * 1024;

    [ThreadStatic]
    private static bool s_isOwnThread;

    /// <summary>
    /// Runs <paramref name="walk"/>, on its own thread when <paramref name="root"/> is very deep. A program without deep code
    /// and with few default values that need an operation or a call stays on the current thread.
    /// </summary>
    public static T Run<T>(CompilationUnitSyntax root, Func<T> walk)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(walk);
        return root.Depth + root.DefaultLevels <= SafeDepth ? walk() : RunOnOwnThread(walk);
    }

    /// <summary>
    /// Runs <paramref name="walk"/> on its own thread. A walk that goes through the types of a program needs it, because a
    /// type can have many more levels than the code: each statement can add some to the type of another one. A walk that starts
    /// inside another one stays on its thread, so a caller can also measure the memory of a compilation there.
    /// </summary>
    public static T RunOnOwnThread<T>(Func<T> walk)
    {
        ArgumentNullException.ThrowIfNull(walk);
        if (s_isOwnThread)
        {
            return walk();
        }

        T result = default!;
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(
            () =>
            {
                s_isOwnThread = true;
                try
                {
                    result = walk();
                }
                catch (Exception exception)
                {
                    failure = ExceptionDispatchInfo.Capture(exception);
                }
            },
            StackSize)
        {
            IsBackground = true,
            Name = "Vela deep syntax"
        };
        thread.Start();
        thread.Join();
        failure?.Throw();
        return result;
    }
}
