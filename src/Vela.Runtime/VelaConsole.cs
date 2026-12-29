using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Vela.Runtime;

/// <summary>Provides policy-free console primitives used by source-linked Vela packages.</summary>
public static class VelaConsole
{
    /// <summary>The writer of standard output when it goes to a file or to another program.</summary>
    internal static VelaOutputWriter? Output { get; set; }

    /// <summary>What <see cref="Console.Out"/> returns for that writer.</summary>
    internal static TextWriter? SharedOutput { get; set; }

    /// <summary>
    /// Prepares the output that goes to a file or to another program: it is UTF-8 and the lines that come together share a
    /// write. On Windows, .NET uses the code page of the terminal there too, which loses characters. Changing the encoding of
    /// the console would also change it for the other programs of that terminal, which keeps its own writer.
    /// </summary>
    internal static void PrepareOutput()
    {
        // The page and the log of the phone receive each line, and have no signals.
        if (Output is not null || OperatingSystem.IsBrowser() || OperatingSystem.IsAndroid())
        {
            return;
        }

        // The other systems can choose an encoding with the variable LANG.
        var encoding = OperatingSystem.IsWindows() ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false) : Console.OutputEncoding;
        if (Console.IsOutputRedirected && Open(1) is { } output)
        {
            Output = new VelaOutputWriter(output, encoding);
            AppDomain.CurrentDomain.ProcessExit += static (_, _) => FinishOutput();
            AppDomain.CurrentDomain.UnhandledException += static (_, _) => Output?.Finish();
            Console.SetOut(Output);
            SharedOutput = Console.Out;
        }

        // Also in a terminal, what the program printed before goes out first.
        if ((Console.IsErrorRedirected || Output is not null) && Open(2) is { } error)
        {
            Console.SetError(new VelaOutputWriter(error, Console.IsErrorRedirected ? encoding : Console.OutputEncoding, Output, isTerminal: !Console.IsErrorRedirected));
        }

        // Windows gives no stream to a program without a console.
        static Stream? Open(int descriptor)
        {
            var stream = descriptor == 1 ? OperatingSystem.IsWindows() ? Console.OpenStandardOutput() : new VelaOutputStream(1)
                : OperatingSystem.IsWindows() || !Console.IsErrorRedirected ? Console.OpenStandardError() : new VelaOutputStream(2);
            return ReferenceEquals(stream, Stream.Null) ? null : stream;
        }
    }

    /// <summary>
    /// Writes the lines that wait, before something that others can see: a question, another process or native code that
    /// also prints. It does nothing when the output goes to a terminal.
    /// </summary>
    public static void Flush() => Output?.Flush();

    /// <summary>Writes the lines that wait, for a caller that cannot fail.</summary>
    internal static void Settle() => Output?.Settle();

    private static void FinishOutput()
    {
        if (Output?.Finish() is { } failure)
        {
            // The program believes that it printed everything, unless this is the failure that ended it.
            if (!VelaFailure.IsReported(failure))
            {
                VelaFailure.Report(failure);
            }

            Environment.ExitCode = 1;
        }
    }

    /// <summary>Writes text to the standard output stream without a line terminator.</summary>
    /// <param name="value">The text to write.</param>
    public static void Write(string value) => Console.Write(value);

    /// <summary>Writes text to the standard output stream followed by a line terminator.</summary>
    /// <param name="value">The text to write.</param>
    public static void WriteLine(string value) => Console.WriteLine(value);

    /// <summary>Writes the text of an interpolated string and a line terminator to the standard output stream.</summary>
    /// <param name="line">The text, which only this call uses.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void WriteLine(VelaLine line)
    {
        var output = Console.Out;
        if (output == SharedOutput)
        {
            output.WriteLine(line.Text);
        }
        else
        {
            // The terminal, or the writer of a package, which can expect a text.
            output.WriteLine(line.Text.ToString());
        }

        line.Free();
    }

    /// <summary>Writes text to the standard error stream without a line terminator.</summary>
    /// <param name="value">The text to write.</param>
    public static void WriteError(string value) => Console.Error.Write(value);

    /// <summary>Writes text to the standard error stream followed by a line terminator.</summary>
    /// <param name="value">The text to write.</param>
    public static void WriteErrorLine(string value) => Console.Error.WriteLine(value);

    /// <summary>Returns whether the standard output stream is redirected.</summary>
    /// <returns><see langword="true"/> if standard output is redirected; otherwise, <see langword="false"/>.</returns>
    public static bool IsOutputRedirected() => Console.IsOutputRedirected;

    /// <summary>Returns whether terminal color is appropriate for the current standard output stream.</summary>
    /// <returns><see langword="true"/> if color is supported and permitted; otherwise, <see langword="false"/>.</returns>
    public static bool SupportsColor()
    {
        if (Console.IsOutputRedirected || Environment.GetEnvironmentVariable("NO_COLOR") is not null)
        {
            return false;
        }

        return !string.Equals(Environment.GetEnvironmentVariable("TERM"), "dumb", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly Lock InputLock = new();
    private static bool _inputIsReady;

    /// <summary>Reads a line that a person or another program writes.</summary>
    /// <param name="prompt">The question. It goes to standard error, so that standard output has only the data of the program.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    /// <returns>The line without its line break, or None at the end of the input.</returns>
    public static Option<string> ReadLine(string prompt, string sourceLocation)
    {
        try
        {
            Ask(prompt);
            return NextLine(ReadInput()) is { } line ? Option.Some(line) : Option.None<string>();
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Reads the rest of the input.</summary>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    public static string ReadAll(string sourceLocation)
    {
        Flush();
        try
        {
            var input = ReadInput();
            if (!IsWindowsKeyboard)
            {
                return input.ReadToEnd();
            }

            var text = new StringBuilder();
            while (NextLine(input) is { } line)
            {
                text.AppendLine(line);
            }

            return text.ToString();
        }
        catch (Exception error) when (VelaIoFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>Reads a line without showing it. An input that is not a terminal shows nothing, so it is read as a normal line.</summary>
    /// <param name="prompt">The question. It goes to standard error.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    /// <returns>The line, or None at the end of the input.</returns>
    public static Option<string> ReadPassword(string prompt, string sourceLocation)
    {
        try
        {
            if (Console.IsInputRedirected)
            {
                return ReadLine(prompt, sourceLocation);
            }

            Ask(prompt);
            var password = ReadHidden();
            Console.Error.WriteLine();
            return password is null ? Option.None<string>() : Option.Some(password);
        }
        catch (Exception error) when (error is InvalidOperationException || VelaIoFailure.Translate(error, sourceLocation) is not null)
        {
            throw VelaIoFailure.Translate(error, sourceLocation) ?? new VelaIoException("This console cannot read a password.", sourceLocation, error);
        }
    }

    private static void Ask(string prompt)
    {
        Flush();
        Console.Error.Write(prompt);
    }

    private static string? ReadHidden()
    {
        // The end of the input is Ctrl+Z on Windows and Ctrl+D on the other systems, as for a normal line.
        var end = OperatingSystem.IsWindows() ? '\u001A' : '\u0004';
        var characters = new char[256];
        var count = 0;
        try
        {
            while (true)
            {
                var key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter || key.KeyChar is '\r' or '\n')
                {
                    return new string(characters, 0, count);
                }

                if (key.KeyChar == end && count == 0)
                {
                    return null;
                }

                if (key.Key == ConsoleKey.Backspace)
                {
                    // A character outside the basic plane, such as an emoji, takes two places.
                    count -= count > 1 && char.IsSurrogatePair(characters[count - 2], characters[count - 1]) ? 2 : Math.Min(count, 1);
                }
                else if (!char.IsControl(key.KeyChar))
                {
                    if (count == characters.Length)
                    {
                        var larger = new char[2 * count];
                        characters.CopyTo(larger, 0);
                        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(characters.AsSpan()));
                        characters = larger;
                    }

                    characters[count++] = key.KeyChar;
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(characters.AsSpan()));
        }
    }

    private static bool IsWindowsKeyboard => OperatingSystem.IsWindows() && !Console.IsInputRedirected;

    /// <summary>Reads a line. The keyboard of Windows gives the end of the input as a line that starts with Ctrl+Z.</summary>
    private static string? NextLine(TextReader input) => input.ReadLine() is { } line && !(line.StartsWith('\u001A') && IsWindowsKeyboard) ? line : null;

    /// <summary>
    /// Prepares the input when the program reads it for the first time. A file and a pipe are UTF-8. On Windows, .NET reads
    /// them, and also the keyboard, with the code page of the terminal, which does not have every character.
    /// </summary>
    private static TextReader ReadInput()
    {
        lock (InputLock)
        {
            if (!_inputIsReady && OperatingSystem.IsWindows())
            {
                if (Console.IsInputRedirected)
                {
                    Console.SetIn(new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)));
                }
                else
                {
                    // With this one, .NET reads the characters of the keyboard and does not change the terminal.
                    Console.InputEncoding = Encoding.Unicode;
                }
            }

            _inputIsReady = true;
            return Console.In;
        }
    }
}
