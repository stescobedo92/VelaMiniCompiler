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
        if (options.InputPath is not { } input || !File.Exists(input) || target is not ("llvm" or "native" or "object" or "shared" or "wasm32" or "wasi"))
        {
            return Fail(renderer, "Usage: vela portable <file.vela> --target llvm|native|object|shared|wasm32|wasi [--output directory]");
        }

        try
        {
            var source = new SourceText(await File.ReadAllTextAsync(input, cancellation), Path.GetFullPath(input));
            var compilation = VelaCompiler.Compile(source, new VelaCompileOptions(CollectSemanticModel: true));
            renderer.PrintDiagnostics(compilation);
            if (compilation.HasErrors)
            {
                return 1;
            }

            var module = VelaPortable.Emit(compilation, target == "native", target == "wasi");
            var output = Path.GetFullPath(options.OutputDirectory ?? Path.Combine("target", "portable", target));
            OutputFiles.RequireNoLinks(output);
            Directory.CreateDirectory(output);
            var stem = Path.Combine(output, Path.GetFileNameWithoutExtension(input));
            var ir = stem + ".ll";
            await OutputFiles.WriteTextAsync(ir, module.Ir, cancellation);
            await OutputFiles.WriteTextAsync(stem + ".h", module.Header, cancellation);
            if (target == "llvm")
            {
                renderer.Success("LLVM", ir);
                return 0;
            }

            var clang = PlatformBuild.ResolveClang();
            var processInfo = new ProcessStartInfo(clang) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            var args = processInfo.ArgumentList;
            args.Add("-O2");
            args.Add("-Wno-override-module");
            var binary = stem + (target switch
            {
                "wasm32" or "wasi" => ".wasm",
                "shared" => OperatingSystem.IsWindows() ? ".dll" : OperatingSystem.IsMacOS() ? ".dylib" : ".so",
                "object" => OperatingSystem.IsWindows() ? ".obj" : ".o",
                _ => OperatingSystem.IsWindows() ? ".exe" : ".out"
            });
            OutputFiles.RequireNoLinks(binary);
            if (target is "wasm32" or "wasi")
            {
                args.Add("--target=wasm32-unknown-unknown");
                args.Add("-nostdlib");
                args.Add("-Wl,--no-entry");
                if (target == "wasi")
                {
                    args.Add("-Wl,--import-undefined");
                }
                foreach (var export in module.Exports)
                {
                    args.Add("-Wl,--export=" + export);
                }
            }
            else if (target == "shared")
            {
                args.Add(OperatingSystem.IsMacOS() ? "-dynamiclib" : "-shared");
                if (OperatingSystem.IsWindows())
                {
                    foreach (var export in module.Exports)
                    {
                        args.Add("-Wl,/EXPORT:" + export);
                    }
                }
                else
                {
                    args.Add("-fPIC");
                }
            }
            else if (target == "object")
            {
                args.Add("-c");
            }

            args.Add(ir);
            args.Add("-o");
            args.Add(binary);
            return await RunClangAsync(processInfo, target, binary, renderer, cancellation);
        }
        catch (NotSupportedException ex)
        {
            return Fail(renderer, ex.Message);
        }
    }

    private static Task<int> DisassembleAsync(string module, VelaConsoleRenderer renderer, CancellationToken cancellation)
    {
        var output = Path.ChangeExtension(module, ".ll");
        var clang = PlatformBuild.ResolveClang();
        var info = new ProcessStartInfo(clang)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            ArgumentList = { "-S", "-emit-llvm", "-target", "wasm32-unknown-emscripten", module, "-o", output }
        };
        return RunClangAsync(info, "LLVM", output, renderer, cancellation);
    }

    private static async Task<int> RunClangAsync(ProcessStartInfo processInfo, string target, string binary,
        VelaConsoleRenderer renderer, CancellationToken cancellation)
    {
        try
        {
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
    }
}
