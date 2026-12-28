using System.Diagnostics;
using System.Globalization;
using System.Reflection;

namespace Vela.Runtime;

/// <summary>Ends a program whose failure nobody caught: one line on standard error and exit code 1.</summary>
public static class VelaFailure
{
    /// <summary>The environment variable that adds the .NET stack trace when its value is <c>1</c>.</summary>
    public const string BacktraceVariable = "VELA_BACKTRACE";

    private static Exception? _reported;

    /// <summary>
    /// Tells whether <see cref="Report(Exception)"/> can show a failure here. A debugger must stop where the failure
    /// happens, and Windows records the failure of a program without standard error.
    /// </summary>
    /// <param name="isApp">Whether the program uses <c>vela.core.app</c>. Android and the browser show its failure on the screen.</param>
    public static bool CanReport(bool isApp) =>
        !Debugger.IsAttached && !(isApp && (OperatingSystem.IsAndroid() || OperatingSystem.IsBrowser()))
        && !ReferenceEquals(Console.OpenStandardError(), Stream.Null);

    /// <summary>Writes <paramref name="failure"/> to standard error.</summary>
    /// <returns>The exit code of the program, which is 1.</returns>
    public static int Report(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        _reported = failure;
        try
        {
            return Report(failure, Console.Error, Environment.GetEnvironmentVariable(BacktraceVariable) == "1");
        }
        catch (IOException)
        {
            // The reader of standard error left. The exit code still tells that the program failed.
            return 1;
        }
    }

    /// <summary>Returns whether the last failure that <see cref="Report(Exception)"/> wrote is or contains <paramref name="failure"/>.</summary>
    internal static bool IsReported(Exception failure)
    {
        for (var error = _reported; error is not null; error = error.InnerException)
        {
            if (error == failure)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Writes <paramref name="failure"/> to <paramref name="output"/>, with its stack trace on request.</summary>
    /// <returns>The exit code of the program, which is 1.</returns>
    public static int Report(Exception failure, TextWriter output, bool backtrace)
    {
        ArgumentNullException.ThrowIfNull(failure);
        ArgumentNullException.ThrowIfNull(output);
        output.WriteLine($"error: {Describe(failure).ReplaceLineEndings(" ")}");
        if (backtrace)
        {
            output.WriteLine(failure);
        }

        return 1;
    }

    /// <summary>Gives the exception that a wrapper of .NET contains. A wrapper says nothing about the failure.</summary>
    internal static Exception Unwrap(Exception failure)
    {
        while (true)
        {
            switch (failure)
            {
                case TargetInvocationException { InnerException: { } inner }:
                    failure = inner;
                    break;
                case AggregateException { InnerExceptions: [var only] }:
                    failure = only;
                    break;
                default:
                    return failure;
            }
        }
    }

    /// <summary>
    /// Gives the text of a .NET exception for somebody who writes Vela: without the names of the parameters of C#, and with
    /// the reason when the exception only points to its inner one.
    /// </summary>
    public static string Explain(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        const string Pointer = ", see inner exception.";
        var text = error.Message;
        if (error is ArgumentException { ParamName: { Length: > 0 } name })
        {
            text = text.Split('\n', 2)[0].Replace($" (Parameter '{name}')", "", StringComparison.Ordinal).TrimEnd();
            if (name == "path" && text == "The value cannot be an empty string.")
            {
                // Some functions of .NET say this and others say the next text, and that depends on the system.
                return "The path is empty.";
            }

            return text.Contains(name, StringComparison.OrdinalIgnoreCase) ? text : $"{name}: {text}";
        }

        return error.InnerException is { } inner && text.EndsWith(Pointer, StringComparison.Ordinal)
            ? $"{text[..^Pointer.Length]}: {Explain(inner)}"
            : text;
    }

    /// <summary>Gets the reason of a failure and its place in the program, for a log or for standard error.</summary>
    public static string Describe(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        failure = Unwrap(failure);
        return failure switch
        {
            VelaCleanupException cleanup => string.Join(" The cleanup failed too: ", cleanup.CleanupExceptions.Prepend(cleanup.PrimaryException).Select(Describe)),
            VelaRuntimeException { SourceLocation: not null } => failure.Message,
            VelaRuntimeException => failure.Message + FindLocation(failure),
            _ => $"{failure.GetType().Name}: {failure.Message}{FindLocation(failure)}"
        };
    }

    /// <summary>Finds the Vela line in the stack trace. A native program does not have this information.</summary>
    private static string FindLocation(Exception failure)
    {
        foreach (var frame in new StackTrace(failure, fNeedFileInfo: true).GetFrames())
        {
            if (frame.GetFileName() is { } file && file.EndsWith(".vela", StringComparison.OrdinalIgnoreCase))
            {
                return string.Create(CultureInfo.InvariantCulture, $" ({file}:{frame.GetFileLineNumber()})");
            }
        }

        return "";
    }
}
