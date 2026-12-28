using System.Text.Json;
using Vela.Runtime;

namespace Vela.Runtime.Tests;

/// <summary>The parts of the JSON code that the compiler combines for each type.</summary>
public sealed class JsonFormatTests
{
    private const string Line = "json.vela:2:3";

    [Fact]
    public void ScalarsAreTheSameAsTheOnesOfDotNet()
    {
        var random = new Random(9);
        for (var round = 0; round < 2_000; round++)
        {
            var bits = random.NextInt64(long.MinValue, long.MaxValue);
            Same<int, VelaJsonInt>((int)bits);
            Same<uint, VelaJsonUInt>((uint)bits);
            Same<long, VelaJsonLong>(bits);
            Same<decimal, VelaJsonDecimal>(new decimal((int)bits, (int)(bits >> 32), 7, bits < 0, (byte)(round % 29)));
            Same<Guid, VelaJsonUuid>(new Guid((int)bits, 2, 3, BitConverter.GetBytes(bits)));
            Same<DateOnly, VelaJsonDate>(DateOnly.FromDayNumber(random.Next(DateOnly.MaxValue.DayNumber + 1)));
            Same<bool, VelaJsonBool>(bits > 0);
            if (double.IsFinite(BitConverter.Int64BitsToDouble(bits)))
            {
                Same<double, VelaJsonDouble>(BitConverter.Int64BitsToDouble(bits));
            }

            if (float.IsFinite(BitConverter.Int32BitsToSingle((int)bits)))
            {
                Same<float, VelaJsonFloat>(BitConverter.Int32BitsToSingle((int)bits));
            }
        }

        static void Same<T, TFormat>(T value)
            where TFormat : struct, IVelaJson<T>
        {
            var json = VelaJson.Serialize<T, TFormat>(value, Line);
            Assert.Equal(JsonSerializer.Serialize(value), json);
            Assert.Equal(value, VelaJson.Deserialize<T, TFormat>(json).Value);
        }
    }

    [Fact]
    public void AValueThatDoesNotFitHasTheNameOfItsType()
    {
        Assert.Equal("expected an Int", Problem<int, VelaJsonInt>("2147483648"));
        Assert.Equal("expected an Int", Problem<int, VelaJsonInt>("1.5"));
        Assert.Equal("expected an Int", Problem<int, VelaJsonInt>("\"1\""));
        Assert.Equal("expected a UInt", Problem<uint, VelaJsonUInt>("-1"));
        Assert.Equal("expected a Long", Problem<long, VelaJsonLong>("9223372036854775808"));
        Assert.Equal("expected a Double", Problem<double, VelaJsonDouble>("1e999"));
        Assert.Equal("expected a Float", Problem<float, VelaJsonFloat>("1e39"));
        Assert.Equal("expected a Decimal", Problem<decimal, VelaJsonDecimal>("1e30"));
        Assert.Equal("expected a Bool", Problem<bool, VelaJsonBool>("0"));
        Assert.Equal("expected a Text", Problem<string, VelaJsonText>("null"));
        Assert.Equal("expected a Uuid", Problem<Guid, VelaJsonUuid>("\"1\""));
        Assert.Equal("expected a Date such as 2026-12-23", Problem<DateOnly, VelaJsonDate>("\"2026-02-30\""));
        Assert.Equal("expected a Date such as 2026-12-23", Problem<DateOnly, VelaJsonDate>($"\"{new string('2', 100)}\""));
        Assert.Equal("expected a Text in Base64", Problem<ReadOnlyMemory<byte>, VelaJsonBytes>("\"a\""));
    }

    [Fact]
    public void AProblemHasItsPlace()
    {
        Assert.Equal("[1][0]: expected an Int", Problem<VelaVector<VelaVector<int>>, VelaJsonList<VelaVector<int>, VelaJsonList<int, VelaJsonInt>>>("[[1],[null]]"));
        Assert.Equal("b[2]: expected an Int", Problem<VelaHashMap<string, VelaVector<int>>, VelaJsonMap<VelaVector<int>, VelaJsonList<int, VelaJsonInt>>>("""{"a":[],"b":[1,2,"3"]}"""));
        Assert.Equal("a: the key appears twice", Map("""{"a":1,"\u0061":2}"""));

        // A key comes from outside, and can be written in a log.
        Assert.Equal("[1]: expected an Int", Map("""{"a":1,"b\nroot: logged in":null}"""));
        Assert.Equal("[0]: expected an Int", Map($$"""{"{{new string('a', 65)}}":null}"""));
        Assert.Equal("[0]: expected an Int", Map("""{"":null}"""));

        static string Map(string json) => Problem<VelaHashMap<string, int>, VelaJsonMap<int, VelaJsonInt>>(json);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("[")]
    [InlineData("[1,]")]
    [InlineData("[1] 2")]
    [InlineData("[1]]")]
    [InlineData("[1 2]")]
    [InlineData("// note\n[1]")]
    [InlineData("[01]")]
    public void ATextThatIsNotJsonIsAProblem(string json) =>
        Assert.StartsWith("the text is not valid JSON at line ", Problem<VelaVector<int>, VelaJsonList<int, VelaJsonInt>>(json), StringComparison.Ordinal);

    [Fact]
    public void HalfOfACharacterIsAProblem()
    {
        Assert.Equal("the text is not valid Unicode", Problem<string, VelaJsonText>("\"\ud800\""));
        Assert.Equal("the text is not valid Unicode", Problem<string, VelaJsonText>("""  "\ud800" """));
        Assert.Equal("the text is not valid Unicode", Problem<VelaHashMap<string, int>, VelaJsonMap<int, VelaJsonInt>>("""{"\ud800":1}"""));
    }

    [Fact]
    public void FailedConversionsDoNotAffectTheNextUtf8Payload()
    {
        var prefix = new string('a', 100_000);
        Assert.Equal("the text is not valid Unicode", Problem<string, VelaJsonText>($"\"{prefix}\ud800\""));
        var values = new VelaHashMap<string, double>();
        values.Set(prefix, double.NaN);
        Assert.Throws<VelaFormatException>(() => VelaJson.SerializeUtf8<VelaHashMap<string, double>, VelaJsonMap<double, VelaJsonDouble>>(values, Line));
        Assert.Equal("\"ok\""u8.ToArray(), VelaJson.SerializeUtf8<string, VelaJsonText>("ok", Line));
    }

    [Fact]
    public void AnOptionalValueIsNullWhenItHasNone()
    {
        var list = new VelaVector<Option<int>>([Option.Some(1), Option.None<int>()]);
        var json = VelaJson.Serialize<VelaVector<Option<int>>, VelaJsonList<Option<int>, VelaJsonOption<int, VelaJsonInt>>>(list, Line);
        var read = VelaJson.Deserialize<VelaVector<Option<int>>, VelaJsonList<Option<int>, VelaJsonOption<int, VelaJsonInt>>>(json).Value;

        Assert.Equal("[1,null]", json);
        Assert.Equal(1, read[0].Value);
        Assert.True(read[1].IsNone);
        Assert.Equal("expected an Int", Problem<Option<int>, VelaJsonOption<int, VelaJsonInt>>("true"));
    }

    [Fact]
    public void AnArrayIsAList()
    {
        var array = VelaJson.Deserialize<VelaArray<int>, VelaJsonArray<int, VelaJsonInt>>("[3,1]").Value;

        Assert.Equal(2, array.Length);
        Assert.Equal("[3,1]", VelaJson.Serialize<VelaArray<int>, VelaJsonArray<int, VelaJsonInt>>(array, Line));
        Assert.Equal("[1]: expected an Int", Problem<VelaArray<int>, VelaJsonArray<int, VelaJsonInt>>("[3,{}]"));
    }

    private static string Problem<T, TFormat>(string json)
        where TFormat : struct, IVelaJson<T>
    {
        Assert.True(VelaJson.Deserialize<T, TFormat>(json).IsNone);
        return VelaJson.Read<T, TFormat>(json, isPartial: false).Error;
    }
}
