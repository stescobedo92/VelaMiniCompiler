using System.ComponentModel;
using System.Diagnostics;
using Vela.Backend;
using Vela.Backend.Portable;
using Vela.Core.Source;

internal static partial class VelaCommandLine
{
    private static async Task<int> PortableAsync(CommandOptions options, VelaConsoleRenderer renderer, CancellationToken cancellation)
    {
        var target = options.Target ?? "llvm";
        if (options.InputPath is not { } input || !File.Exists(input) || target is not ("llvm" or "native" or "object" or "wasm32"))
        {
            return Fail(renderer, "Usage: vela portable <file.vela> --target llvm|native|object|wasm32 [--output directory]");
        }

        try
        {
            var source = new SourceText(await File.ReadAllTextAsync(input, cancellation), Path.GetFullPath(input));
            var compilation = VelaCompiler.Compile(source);
            renderer.PrintDiagnostics(compilation);
            if (compilation.HasErrors)
            {
                return 1;
            }

            var module = VelaPortable.Emit(compilation, target == "native");
            var output = Path.GetFullPath(options.OutputDirectory ?? Path.Combine("target", "portable", target));
            Directory.CreateDirectory(output);
            var stem = Path.Combine(output, Path.GetFileNameWithoutExtension(input));
            var ir = stem + ".ll";
            await File.WriteAllTextAsync(ir, module.Ir, cancellation);
            await File.WriteAllTextAsync(stem + ".h", module.Header, cancellation);
            if (target == "llvm")
            {
                renderer.Success("LLVM", ir);
                return 0;
            }

            var clang = Environment.GetEnvironmentVariable("VELA_CLANG") ?? "clang";
            var processInfo = new ProcessStartInfo(clang) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            var args = processInfo.ArgumentList;
            args.Add("-O2");
            args.Add("-Wno-override-module");
            var binary = stem + (target switch
            {
                "wasm32" => ".wasm",
                "object" => OperatingSystem.IsWindows() ? ".obj" : ".o",
                _ => OperatingSystem.IsWindows() ? ".exe" : ".out"
            });
            if (target == "wasm32")
            {
                args.Add("--target=wasm32-unknown-unknown");
                args.Add("-nostdlib");
                args.Add("-Wl,--no-entry");
                foreach (var export in module.Exports)
                {
                    args.Add("-Wl,--export=" + export);
                }
            }
            else if (target == "object")
            {
                args.Add("-c");
            }

            args.Add(ir);
            args.Add("-o");
            args.Add(binary);
            using var process = Process.Start(processInfo) ?? throw new InvalidOperationException("Unable to start Clang.");
            var errors = process.StandardError.ReadToEndAsync(cancellation);
            try
            {
                await process.WaitForExitAsync(cancellation);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }

                throw;
            }

            var diagnostics = (await errors).Trim();
            if (process.ExitCode != 0)
            {
                return Fail(renderer, $"Clang returned {process.ExitCode} for {target}. {diagnostics}");
            }

            renderer.Success(target, binary);
            return 0;
        }
        catch (Win32Exception)
        {
            return Fail(renderer, "Install Clang and the target linker, or set VELA_CLANG to the compiler executable.");
        }
        catch (NotSupportedException ex)
        {
            return Fail(renderer, ex.Message);
        }
    }
}
