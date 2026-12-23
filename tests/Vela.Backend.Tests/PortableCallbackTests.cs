using Vela.Backend.Portable;
using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

public sealed class PortableCallbackTests
{
    private const string Records = """
        public record Line { product: Int; quantity: Int; }
        public record Price { amount: Double; }
        public record Offer { price: Price; available: Bool; }

        """;

    [Fact]
    public void ACallbackReceivesAndReturnsRecords()
    {
        var module = Emit("""
            public fn quote(line: Line, ask: Fn<(Line, Double), Offer>) -> Double {
                let offer = ask(line, 0.5);
                return if offer.available { offer.price.amount } else { 0.0 };
            }
            """);

        // The client writes a function with complete records, also with a record inside another.
        Assert.Contains("typedef Vela_Offer (*VelaHandler_quote_1)(void *, Vela_Line, double);", module.Header, StringComparison.Ordinal);
        Assert.Contains("typedef void (*VelaCallback_quote_1)(int32_t, int32_t, double, double *, bool *);", module.Header, StringComparison.Ordinal);
        Assert.Contains("p0.field_quantity = a1;", module.Header, StringComparison.Ordinal);
        Assert.Contains("*a3 = value.field_price.field_amount;", module.Header, StringComparison.Ordinal);
        Assert.Contains("*a4 = value.field_available;", module.Header, StringComparison.Ordinal);

        // The module never returns a structure: each compiler does that in its own way.
        Assert.Matches(@"call void %\S+\(ptr %context, i32 \S+, i32 \S+, double \S+, ptr %slot\d+, ptr %slot\d+\)", module.Ir);
    }

    [Fact]
    public void AFieldThatTheClientDoesNotWriteIsZero()
    {
        var ir = Emit("public fn ask(f: Fn<(), Offer>) -> Bool { let offer = f(); return offer.available; }").Ir;
        var call = ir.IndexOf("call void %", StringComparison.Ordinal);
        Assert.True(call > 0);
        Assert.Contains("store double zeroinitializer, ptr %slot", ir[..call], StringComparison.Ordinal);

        // C keeps a Bool in a byte, and any value other than zero is true.
        Assert.Contains("store i8 zeroinitializer, ptr %slot", ir[..call], StringComparison.Ordinal);
        Assert.Contains("icmp ne i8", ir[call..], StringComparison.Ordinal);
    }

    [Fact]
    public void CallbacksWithoutRecordsKeepTheirSignature()
    {
        var header = Emit("public fn total(value: Int, tax: Fn<(Double), Double>) -> Double { return tax(1.0) + value; }").Header;
        Assert.Contains("typedef double (*VelaCallback_total_1)(double);", header, StringComparison.Ordinal);
        Assert.Contains("typedef double (*VelaHandler_total_1)(void *, double);", header, StringComparison.Ordinal);
        Assert.DoesNotContain("VelaAdapt_", header, StringComparison.Ordinal);
    }

    [Fact]
    public void AllTheCallbacksOfAFunctionReceiveTheContextOfTheClient()
    {
        // One of them uses records, so the module passes the binding to both and the header finds the context in it.
        var header = Emit("""
            public fn pick(ask: Fn<(Line), Offer>, tax: Fn<(Double), Double>) -> Double {
                let offer = ask(Line(1, 2));
                return tax(offer.price.amount);
            }
            """).Header;
        Assert.Contains("self->callback0(self->context, p0)", header, StringComparison.Ordinal);
        Assert.Contains("return self->callback1(self->context, a0);", header, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyModulesWithCallbacksNeedAtomicOperations()
    {
        const string State = "static inline bool vela_state_enter(volatile int32_t *state)";
        Assert.DoesNotContain(State, Emit("public fn double_of(value: Int) -> Int { return value * 2; }").Header, StringComparison.Ordinal);

        var header = Emit("public fn apply(f: Fn<(Int), Int>) -> Int { return f(1); }").Header;
        Assert.Contains(State, header, StringComparison.Ordinal);

        // C++ does not accept these functions inside extern "C" when the system header declares templates.
        Assert.True(header.IndexOf(State, StringComparison.Ordinal) < header.IndexOf("extern \"C\"", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("public fn bad(f: Fn<(Line), Offer>, line: Line) -> Double { return f(line).price.amount; }", "with let")]
    [InlineData("public fn bad(f: Fn<(Line), Int>) -> Int { let leak = f; return leak(Line(1, 2)); }", "synchronously")]
    [InlineData("public fn bad(f: Fn<(Text), Int>) -> Int { return f(\"a\"); }", "Expected Int")]
    public void OtherUsesOfACallbackExplainWhatToChange(string source, string expected)
    {
        var error = Assert.Throws<NotSupportedException>(() => Emit(source));
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public fn bad(f: Fn<(Line), Int>) -> Int { return f(1); }", "VEL3002")]
    [InlineData("public fn bad(f: Fn<(Line), Int>) -> Int { return f(); }", "VEL3006")]
    public void TheCheckerFindsWrongArguments(string source, string code)
    {
        var result = Compile(source);
        Assert.Contains(result.Diagnostics, item => item.Code == code);
    }

    private static VelaCompilation Compile(string source) => VelaCompiler.Compile(new SourceText(Records + source + "\nfn main() -> Int { return 0; }"));

    private static PortableModule Emit(string source)
    {
        var result = Compile(source);
        Assert.False(result.HasErrors, string.Join(", ", result.Diagnostics));
        return VelaPortable.Emit(result);
    }
}
