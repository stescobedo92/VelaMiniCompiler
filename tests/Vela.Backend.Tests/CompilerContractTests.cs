using Vela.Backend.Abi;
using Vela.Backend.Portable;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class CompilerContractTests
{
    [Fact]
    public void NumericPromotionsReachBothBackendsWithoutAnEditorModel()
    {
        var result = VelaCompiler.Compile(new SourceText("""
            public fn mix(x: Int, scale: Double, apply: Bool) -> Double {
                return if apply { x * scale } else { x };
            }
            fn main() -> Int { return 0; }
            """), new VelaCompileOptions(CollectSemanticModel: false));
        Assert.False(result.HasErrors, string.Join(", ", result.Diagnostics));
        var mir = result.Intermediate!.Describe(mir: true);
        Assert.Contains("as Double : Double", mir, StringComparison.Ordinal);
        Assert.Contains(" = Select ", mir, StringComparison.Ordinal);
        Assert.Contains("sitofp i32", VelaPortable.Emit(result).Ir, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("let y = mem.move(x); print(x.units);")]
    [InlineData("let y = mem.borrow(x); y.units = 8;")]
    [InlineData("let y = mem.borrow(x); x.units = 8; print(y.units);")]
    [InlineData("let y = mem.borrow_mut(x); print(x.units); y.units = 8;")]
    [InlineData("let y = mem.borrow(x); let z = mem.borrow_mut(x); print(y.units);")]
    [InlineData("let y = mem.borrow(x); let z = mem.move(x); print(y.units);")]
    [InlineData("let y = mem.borrow(x); let escaped = [y];")]
    [InlineData("let y = mem.borrow(x); let leak = fn() -> Int { return y.units; };")]
    [InlineData("let y = mem.borrow(x); change(y);")]
    [InlineData("let y = mem.borrow_mut(x); let leak = escape(y);")]
    [InlineData("let y = mem.borrow_mut(x); pair(y, y);")]
    [InlineData("let alias = x;")]
    [InlineData("let old = Stock(4); let y = mem.own(old);")]
    [InlineData("let old = Stock(4); let y = mem.own([old]);")]
    [InlineData("if flag { let y = mem.move(x); } print(x.units);")]
    [InlineData("while flag { let y = mem.move(x); break; }")]
    [InlineData("try { let y = mem.move(x); } finally { print(x.units); }")]
    [InlineData("let y = mem.own([1, 2]); let z = mem.borrow(y); z[1] = 4;")]
    public void AffineAggregatesRejectLeaksAndConflictingAccess(string body)
    {
        var result = VelaCompiler.Compile(new SourceText($$"""
            include vela.core.ownership as mem;
            class Stock(start: Int) { var units: Int = start; }
            fn change(input: Stock) -> Void { mutate(input); }
            fn mutate(item: Stock) -> Void { item.units = 9; }
            fn pair(a: Stock, b: Stock) -> Void { a.units = b.units; }
            fn escape(s: Stock) -> Stock { return s; }
            fn sample(flag: Bool) -> Void { let x = mem.own(Stock(4)); {{body}} }
            fn main() -> Void {}
            """));
        Assert.Contains(result.Diagnostics, d => d.Code == "VEL3049");
        Assert.Null(result.GeneratedSource);
    }

    [Fact]
    public void LastUseEndsALoanAfterRecursiveCallsAndLoops()
    {
        var result = VelaCompiler.Compile(new SourceText("""
            include vela.core.ownership as mem;
            class Stock(start: Int) { var units: Int = start; }
            fn read(s: Stock, n: Int) -> Int {
                if n == 0 { return s.units; }
                return read(s, n - 1);
            }
            fn main() -> Int {
                let x = mem.own(Stock(9));
                let y = mem.borrow(x);
                for i in 0..4 { assert read(y, i) == 9; }
                let z = mem.borrow_mut(x);
                z.units = 0;
                let next = mem.move(x);
                return next.units;
            }
            """));
        Assert.False(result.HasErrors, string.Join(", ", result.Diagnostics));
    }

    [Theory]
    [InlineData("let y = io.move(x); io.close(x);")]
    [InlineData("let y = io.borrow(x); io.close(y);")]
    [InlineData("let y = io.borrow_mut(x); io.rewind(x);")]
    [InlineData("let y = io.borrow(x); let z = io.borrow_mut(x);")]
    [InlineData("let y = io.borrow_mut(x); let z = io.borrow(x);")]
    [InlineData("let y = io.borrow(x); io.read(y, 1);")]
    [InlineData("let y = io.borrow(x); let leaked = [y];")]
    [InlineData("let y = io.borrow(x); let escaped = fn() -> Long { return io.length(y); };")]
    [InlineData("defer io.close(x); let y = io.move(x);")]
    [InlineData("if flag { let y = io.move(x); } io.close(x);")]
    [InlineData("while flag { let y = io.move(x); break; }")]
    [InlineData("let y = io.borrow(x); let z = io.move(x);")]
    [InlineData("let y = io.borrow(x); let z = io.move(y);")]
    [InlineData("let y = io.move(x); io.close(y); io.close(y);")]
    [InlineData("try { let y = io.move(x); } finally { io.rewind(x); }")]
    [InlineData("if flag { defer io.close(x); } let y = io.move(x);")]
    [InlineData("io.close(io.move(x));")]
    public void RejectsConflictingAndEscapingLoans(string body)
    {
        var result = VelaCompiler.Compile(new SourceText(
            $"include vela.core.stream as io; fn sample(flag: Bool) -> Void {{ let x = io.memory(); {body} }} fn main() -> Void {{}}"));
        Assert.Contains(result.Diagnostics, d => d.Code == "VEL3048");
        Assert.Null(result.GeneratedSource);
    }

    [Fact]
    public void SharedLoansCanCrossRecursiveSynchronousCalls()
    {
        var result = VelaCompiler.Compile(new SourceText("""
            include vela.core.stream as io;
            fn length(s: ByteStream, n: Int) -> Long {
                if n > 0 { return length(s, n - 1); }
                return io.length(s);
            }
            fn main() -> Void {
                let x = io.memory();
                defer io.close(x);
                let y = io.borrow(x);
                assert length(y, 4) == 0L;
            }
            """));
        Assert.False(result.HasErrors, string.Join(", ", result.Diagnostics));
    }

    [Theory]
    [InlineData("fn helper(a: ByteStream) -> Void { io.rewind(a); }", "helper(y);", "borrow")]
    [InlineData("fn helper(a: ByteStream) -> Void { io.close(a); }", "helper(y);", "borrow_mut")]
    [InlineData("fn helper(a: ByteStream) -> ByteStream { return a; }", "let z = helper(y);", "borrow_mut")]
    [InlineData("fn helper(a: ByteStream, b: ByteStream) -> Void { io.rewind(a); }", "helper(y, y);", "borrow_mut")]
    [InlineData("async fn helper(a: ByteStream) -> Void { io.rewind(a); }", "let t = helper(y);", "borrow_mut")]
    [InlineData("fn helper(a: ByteStream) -> Void { indirect(a); } fn indirect(s: ByteStream) -> Void { io.rewind(s); }", "helper(y);", "borrow")]
    public void StreamLoansCannotEscapeOrGainPermissionsInCallees(string functions, string use, string borrow)
    {
        var result = VelaCompiler.Compile(new SourceText(
            $"include vela.core.stream as io; {functions} fn main() -> Void {{ let x = io.memory(); let y = io.{borrow}(x); {use} }}"));
        Assert.Contains(result.Diagnostics, d => d.Code == "VEL3048");
        Assert.Null(result.GeneratedSource);
    }

    [Fact]
    public void AFunctionCannotReturnABorrowedStream()
    {
        var result = VelaCompiler.Compile(new SourceText("""
            include vela.core.stream as io;
            fn escaped() -> ByteStream {
                let x = io.memory();
                let loan = io.borrow(x);
                return loan;
            }
            fn main() -> Void {}
            """));
        Assert.Contains(result.Diagnostics, d => d.Code == "VEL3048");
        Assert.Null(result.GeneratedSource);
    }

    [Fact]
    public void LoansEndOnLexicalExitAndOwnersCanTransfer()
    {
        var result = VelaCompiler.Compile(new SourceText("""
            include vela.core.stream as io;
            fn main() -> Void {
                let x = io.memory();
                if true {
                    let a = io.borrow(x);
                    let b = io.borrow(x);
                    assert io.length(a) == io.length(b);
                }
                let next = io.move(x);
                defer io.close(next);
                io.rewind(next);
            }
            """));
        Assert.False(result.HasErrors, string.Join(", ", result.Diagnostics));
        Assert.Contains("cleanup=True", result.Intermediate!.Describe(mir: true), StringComparison.Ordinal);
    }

    [Fact]
    public void ManagedAndPortableLoweringShareAStableBlockPlan()
    {
        var result = VelaCompiler.Compile(new SourceText("""
            public fn f(n: Int) -> Int {
                var x = 0;
                for i in 0..n {
                    if i == 2 { continue; }
                    x = x + i;
                }
                return x;
            }
            fn main() -> Int { return f(10); }
            """), new VelaCompileOptions(CollectSemanticModel: true));
        Assert.False(result.HasErrors);
        var ir = result.Intermediate!;
        Assert.Contains(" : Int", ir.Describe(mir: false), StringComparison.Ordinal);
        var blocks = ir.Describe(mir: true);
        Assert.Contains("Loop r", blocks, StringComparison.Ordinal);
        Assert.Contains("Continue", blocks, StringComparison.Ordinal);
        Assert.Contains("select i1", VelaPortable.Emit(result).Ir, StringComparison.Ordinal);
        Assert.Equal(blocks, ir.Describe(mir: true));
    }

    [Fact]
    public void CertifiedRecordTransfersLowerWithoutRuntimeCalls()
    {
        var result = VelaCompiler.Compile(new SourceText("""
            include vela.core.ownership as mem;
            record Stock { units: Int; }
            public fn amount(n: Int) -> Int {
                let owner = mem.own(Stock(n));
                let view = mem.borrow(owner);
                let count = view.units;
                let next = mem.move(owner);
                return count + next.units;
            }
            fn main() -> Int { return amount(0); }
            """));
        Assert.False(result.HasErrors, string.Join(", ", result.Diagnostics));
        var plan = result.Intermediate!.Describe(mir: true);
        Assert.Contains("Call Borrow(", plan, StringComparison.Ordinal);
        Assert.Contains("Call Move(", plan, StringComparison.Ordinal);
        var module = VelaPortable.Emit(result);
        Assert.Contains("define i32 @vela_amount", module.Ir, StringComparison.Ordinal);
        Assert.DoesNotContain("@borrow", module.Ir, StringComparison.Ordinal);
        Assert.Throws<NotSupportedException>(() => VelaPortable.Emit(result.ParseResult.Root));
    }

    [Fact]
    public void PortableRecordDepthIncludesPreviouslyCachedChildren()
    {
        var fields = new System.Text.StringBuilder("record R0 { tail: Int; }\n");
        for (var i = 1; i <= 32; i++)
        {
            fields.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"record R{i} {{ child: R{i - 1}; tail: Int; }}");
        }

        var result = VelaCompiler.Compile(new SourceText(fields + "fn main() -> Int { return 0; }"));
        Assert.False(result.HasErrors, string.Join(", ", result.Diagnostics));
        var error = Assert.Throws<NotSupportedException>(() => VelaPortable.Emit(result));
        Assert.Contains("32 levels", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PortableCallbacksCannotEscapeOrBeReinterpreted()
    {
        var result = VelaCompiler.Compile(new SourceText("""
            public fn bad(f: Fn<(Int), Int>) -> Int { let leak = f; return leak(2); }
            fn main() -> Int { return 0; }
            """));
        Assert.False(result.HasErrors);
        Assert.Throws<NotSupportedException>(() => VelaPortable.Emit(result));
    }

    [Fact]
    public void TypedYamlRejectsPrivateContracts()
    {
        var result = VelaCompiler.Compile(new SourceText("""
            include vela.core.yaml as y;
            record Hidden { private x: Int; }
            fn main() -> Void { let h = y.deserialize<Hidden>("x: 1"); }
            """));
        Assert.Contains(result.Diagnostics, d => d.Code == "VEL3045");
    }

    [Theory]
    [InlineData("let all: List<Int> = y.deserialize_all<Int>(\"1\").value;", null)]
    [InlineData("let one: Int = y.deserialize_all<Int>(\"1\").value;", "VEL3002")]
    [InlineData("let all = y.deserialize_all(\"1\");", "VEL3006")]
    [InlineData("let text = y.get<Int>(\"a: 1\", \"a\");", "VEL3006")]
    public void EveryYamlDocumentIsAValueOfAList(string statement, string? expected)
    {
        var result = VelaCompiler.Compile(new SourceText($"include vela.core.yaml as y; fn main() -> Void {{ {statement} }}"));
        Assert.Equal(expected, result.Diagnostics.Select(static item => item.Code).FirstOrDefault(static code => !code.StartsWith("VELW", StringComparison.Ordinal)));
    }

    [Fact]
    public void NoInputExportAndItsImporterAgreeOnBufferOwnership()
    {
        var library = VelaCompiler.CompileLibrary(new SourceText("public ffi fn label() -> Text { return \"ok\"; }"), "sample");
        Assert.False(library.Compilation.HasErrors);
        Assert.Contains("label(VelaAbiBuffer* result)", library.Compilation.GeneratedSource, StringComparison.Ordinal);
        var abi = VelaAbiManifest.Create("sample", "1.0.0", "win-x64", "sample.dll", library.Exports);
        var app = VelaCompiler.Compile(new SourceText("include sample as lib; fn main() -> Void { print(lib.label()); }"),
            [new VelaLibraryImport("sample", "sample.dll", abi)]);
        Assert.False(app.HasErrors);
        Assert.Contains("finally { Release_lib(__buf); }", app.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("__buf.Free()", app.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("vela_buffer_drop", VelaAbiHeaderWriter.Write(abi), StringComparison.Ordinal);
    }

    [Fact]
    public void NativeManifestChecksAllowAdditionsAndDetectBreakingChanges()
    {
        var add = new VelaFfiExport("add", "vela_add", ["Int", "Long"], "Long");
        var old = VelaAbiManifest.Create("math", "1.0.0", "win-x64", "math.dll", [add]);
        var next = VelaAbiManifest.Create("math", "1.1.0", "win-x64", "math.dll", [add, new("extra", "vela_extra", [], "Int")]);
        Assert.Empty(VelaAbiCompatibility.BreakingChanges(old, next));
        Assert.Single(VelaAbiCompatibility.BreakingChanges(next, old));
        Assert.Single(VelaAbiCompatibility.BreakingChanges(old, next with { RuntimeIdentifier = "linux-x64" }));
        Assert.Single(VelaAbiCompatibility.BreakingChanges(old, next with { AbiVersion = 3 }));
        Assert.Single(VelaAbiCompatibility.BreakingChanges(old, next with { Exports = [add with { Parameters = ["Long", "Int"] }] }));
        var path = Path.GetTempFileName();
        try
        {
            next.Write(path);
            Assert.Equal(next.ContractHash, VelaAbiCompatibility.Read(path).ContractHash);
            File.WriteAllText(path, File.ReadAllText(path).Insert(1, "\"AbiVersion\": 3,"));
            Assert.Throws<System.Text.Json.JsonException>(() => VelaAbiCompatibility.Read(path));
            (next with { Version = "2.0.0" }).Write(path);
            Assert.Throws<InvalidDataException>(() => VelaAbiCompatibility.Read(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
