using Google.Protobuf;
using Vela.Grpc.Protobuf;
using Vela.Runtime;
using Xunit;
using Expected = Vela.Grpc.Runtime.Tests.Reference.Item;

namespace Vela.Grpc.Runtime.Tests;

/// <summary>Compares the codec with the classes that <c>protoc</c> generates for the same message.</summary>
public sealed class ProtobufTests
{
    [Fact]
    public void RandomMessagesAreTheSameForTheReferenceImplementation()
    {
        var random = new Random(20261222);
        for (var round = 0; round < 3000; round++)
        {
            var expected = Create(random, 3);
            var bytes = expected.ToByteArray();
            var item = Read(bytes);
            Assert.Equal(expected, Expected.Parser.ParseFrom(Write(item)));
            if (HasNoMaps(expected))
            {
                Assert.Equal(bytes, Write(item));
            }
        }
    }

    [Fact]
    public void ASmallMessageCannotTakeMuchMemory()
    {
        // Each child takes two bytes here and hundreds in memory.
        var bytes = new byte[4 * 1024 * 1024];
        for (var index = 0; index < bytes.Length; index += 2)
        {
            bytes[index] = (14 << 3) | 2;
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Contains("small parts", Assert.Throws<ProtoException>(() => Read(bytes)).Message, StringComparison.Ordinal);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 140L * 1024 * 1024);

        var list = Item.Named("list");
        for (var index = 0; index < 60_000; index++)
        {
            list.Children.Append(Item.Named($"The product {index} of a long list that a warehouse sends once a day", index));
        }

        Assert.Equal(60_000, Read(Write(list)).Children.Count);
    }

    [Fact]
    public void DamagedMessagesFailWithoutAnotherException()
    {
        var random = new Random(7);
        var (accepted, rejected) = (0, 0);
        for (var round = 0; round < 20000; round++)
        {
            var bytes = Create(random, 2).ToByteArray();
            for (var change = random.Next(1, 4); change > 0 && bytes.Length > 0; change--)
            {
                bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
            }

            if (random.Next(3) == 0)
            {
                bytes = bytes[..random.Next(bytes.Length + 1)];
            }

            Expected? expected;
            try
            {
                expected = Expected.Parser.ParseFrom(bytes);
            }
            catch (InvalidProtocolBufferException)
            {
                expected = null;
            }

            try
            {
                var item = Read(bytes);
                accepted++;
                Assert.True(expected is not null, $"Only Vela accepts {Convert.ToHexString(bytes)}");
                Expected.Parser.ParseFrom(Write(item));
            }
            catch (ProtoException exception)
            {
                // The reference ignores a known field of another type, and formats that do not exist inside the entry of a map.
                Assert.True(expected is null || exception.Message.Contains("another type", StringComparison.Ordinal) || !HasNoMaps(expected),
                    $"Only Vela rejects, {exception.Message}: {Convert.ToHexString(bytes)}");
                rejected++;
            }
        }

        Assert.True(accepted > 1000 && rejected > 1000, $"{accepted} accepted, {rejected} rejected");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-1)]
    [InlineData(127)]
    [InlineData(128)]
    [InlineData(16383)]
    [InlineData(16384)]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    public void NumbersAtTheLimitsOfTheirSize(int value)
    {
        var expected = new Expected { Id = value, Count = unchecked((uint)value), Total = value * 4294967311L, Rating = value, Numbers = { value, 0, value } };
        Assert.Equal(expected.ToByteArray(), Write(Read(expected.ToByteArray())));
    }

    [Fact]
    public void NegativeZeroAndNotANumberAreKept()
    {
        var expected = new Expected { Ratio = -0F, Price = double.NaN, Weights = { -0D, double.NegativeInfinity } };
        Assert.Equal(expected.ToByteArray(), Write(Read(expected.ToByteArray())));
    }

    [Fact]
    public void AbsentAndDefaultOptionalsAreDifferent()
    {
        Assert.False(Read([]).Rating.HasValue);
        Assert.Equal(0, Read([0x60, 0]).Rating.Value);
        Assert.Equal([0x60, 0], Write(Item.Named("") with { Rating = Option.Some(0) }));
    }

    [Fact]
    public void NumbersOfAListCanArriveOneByOne()
    {
        // Field 9 as separate numbers and then as a packed list.
        var item = Read([0x48, 1, 0x48, 2, 0x4A, 2, 3, 4]);
        Assert.Equal([1, 2, 3, 4], item.Numbers);
    }

    [Fact]
    public void AnEntryOfAMapWithoutValueHasTheDefaultOne()
    {
        // Field 11 with only its key, and field 16 with only its key.
        var item = Read([0x5A, 3, 0x0A, 1, (byte)'a', 0x82, 1, 2, 0x08, 5]);
        Assert.Equal(0, item.Stock["a"]);
        Assert.Equal("", item.Related[5].Name);
    }

    [Fact]
    public void UnknownFieldsOfEveryFormatAreIgnored()
    {
        // Field 100: a number, 8 bytes, text, a group with a nested field, and 4 bytes. Then id = 9.
        byte[] bytes = [0xA0, 6, 1, 0xA1, 6, 1, 2, 3, 4, 5, 6, 7, 8, 0xA2, 6, 2, 1, 2, 0xA3, 6, 0x08, 1, 0xA4, 6, 0xA5, 6, 1, 2, 3, 4, 0x08, 9];
        Assert.Equal(9, Read(bytes).Id);
        Assert.Equal(9, Expected.Parser.ParseFrom(bytes).Id);
    }

    /// <summary>The compiler relies on it: the last case of a match takes every value that the other ones leave.</summary>
    [Theory]
    [InlineData(new byte[] { 0x08, 0 }, 0)]
    [InlineData(new byte[] { 0x08, 2 }, 2)]
    [InlineData(new byte[] { 0x08, 3 }, null)]
    [InlineData(new byte[] { 0x08, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F }, null)]
    [InlineData(new byte[] { 0x08, 0x80, 0x80, 0x80, 0x80, 0x10 }, null)]
    [InlineData(new byte[] { 0x08, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 1 }, null)]
    public void AnEnumOnlyReadsItsMembers(byte[] bytes, int? expected)
    {
        if (expected is { } member)
        {
            Assert.Equal(member, ReadMember(bytes));
            return;
        }

        Assert.Equal("The field 1 has a value that its enum does not contain.", Assert.Throws<ProtoException>(() => ReadMember(bytes)).Message);

        static int ReadMember(byte[] bytes)
        {
            var reader = new ProtoReader(bytes);
            Assert.True(reader.Next(out _));
            return reader.Enum(3);
        }
    }

    [Theory]
    [InlineData(new byte[] { 0x3A, 5, 1 }, "not valid Protobuf")]
    [InlineData(new byte[] { 0x3A, 1, 0xFF }, "not valid UTF-8")]
    [InlineData(new byte[] { 0x3A, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x7F }, "not valid Protobuf")]
    [InlineData(new byte[] { 0x08, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 1 }, "not valid Protobuf")]
    [InlineData(new byte[] { 0x0A, 0 }, "field 1 has another type")]
    [InlineData(new byte[] { 0x00, 0 }, "not valid Protobuf")]
    [InlineData(new byte[] { 0xA3, 6, 0xAC, 6 }, "not valid Protobuf")]
    public void MistakesHaveAClearMessage(byte[] bytes, string message)
    {
        Assert.Contains(message, Assert.Throws<ProtoException>(() => Read(bytes)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DeepMessagesDoNotExhaustTheStack()
    {
        // Each level is the field 13 (parent) around the previous one.
        byte[] bytes = [];
        for (var depth = 0; depth < 5000; depth++)
        {
            var length = new byte[5];
            var output = new CodedOutputStream(length);
            output.WriteLength(bytes.Length);
            bytes = [0x6A, .. length.AsSpan(0, (int)output.Position), .. bytes];
        }

        Assert.Contains("nested more than 100 levels", Assert.Throws<ProtoException>(() => Read(bytes)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, 100)]
    [InlineData(2, 100)]
    [InlineData(3, 50)]
    public void TheWriterAcceptsTheSameLevelsAsTheReader(int kind, int levels)
    {
        var item = Nested(levels);
        var read = Read(Write(item));
        for (var level = 0; level < levels; level++)
        {
            read = kind switch { 1 => read.Parent.Value, 2 => Assert.Single(read.Children), _ => Assert.Single(read.Related).Value };
        }

        Assert.Equal("last", read.Name);
        Assert.Contains("nested more than 100 levels", Assert.Throws<ProtoException>(() => Write(Nested(levels + 1))).Message, StringComparison.Ordinal);

        // Without a limit, this ends the process.
        Assert.Throws<ProtoException>(() => Write(Nested(100_000)));

        // An entry of a map is one level, and its value is another one.
        Item Nested(int levels)
        {
            var item = Item.Named("last");
            for (var level = 0; level < levels; level++)
            {
                var outer = Item.Named("");
                switch (kind)
                {
                    case 1:
                        outer = outer with { Parent = Option.Some(item) };
                        break;
                    case 2:
                        outer.Children.Append(item);
                        break;
                    default:
                        outer.Related.Set(level, item);
                        break;
                }

                item = outer;
            }

            return item;
        }
    }

    [Fact]
    public void KeysThatShareTheirHashAreNotSlow()
    {
        var bytes = new List<byte>();
        for (var index = 1L; index <= 80_000; index++)
        {
            var entry = new Reference.Item { Total = (index << 32) | index }.ToByteArray();
            entry[0] = 1 << 3;
            bytes.AddRange([1 << 3 | 2, (byte)entry.Length, .. entry]);
        }

        // .NET gives the same hash to all of these keys. Without a secret, this takes 5 seconds.
        var map = VelaHashMap.ForInput<long, int>();
        var reader = new ProtoReader(bytes.ToArray());
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (reader.Next(out _))
        {
            reader.Map<ProtoLong, long, ProtoInt, int>(map);
        }

        Assert.InRange(watch.ElapsedMilliseconds, 0, 1500);
        Assert.Equal(80_000, map.Count);
    }

    [Fact]
    public void LargeMessagesGrowTheBuffer()
    {
        var item = Item.Named(new string('ñ', 300_000));
        for (var index = 0; index < 5000; index++)
        {
            item.Tags.Append($"tag {index}");
        }

        var expected = Expected.Parser.ParseFrom(Write(item));
        Assert.Equal(item.Name, expected.Name);
        Assert.Equal(item.Tags, expected.Tags);
    }

    [Fact]
    public void TextWithAnIncompleteCharacterIsAnError() =>
        Assert.Contains("incomplete Unicode character", Assert.Throws<ProtoException>(() => Write(Item.Named("\uD800"))).Message, StringComparison.Ordinal);

    [Fact]
    public void SmallMessagesAllocateOnlyTheirValues()
    {
        var item = Item.Named("coffee", 7);
        var context = new Buffered();
        Shop.Item.Write(item, context);

        // Memory that a message needs shows in every batch. The runtime itself can allocate once in one of them.
        var least = long.MaxValue;
        for (var batch = 0; batch < 5; batch++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var round = 0; round < 1000; round++)
            {
                context.Clear();
                Shop.Item.Write(item, context);
            }

            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.Equal(0, least);
    }

    private static bool HasNoMaps(Expected item) =>
        item.Stock.Count == 0 && item.Related.Count == 0 && item.Children.All(HasNoMaps) && (item.Parent is null || HasNoMaps(item.Parent));

    private static Expected Create(Random random, int depth)
    {
        var item = new Expected();
        if (Maybe()) { item.Id = random.Next(int.MinValue, int.MaxValue) >> random.Next(32); }
        if (Maybe()) { item.Count = (uint)random.NextInt64(uint.MaxValue) >> random.Next(32); }
        if (Maybe()) { item.Total = random.NextInt64(long.MinValue, long.MaxValue) >> random.Next(64); }
        if (Maybe()) { item.Active = true; }
        if (Maybe()) { item.Ratio = random.NextSingle(); }
        if (Maybe()) { item.Price = random.NextDouble() * 1e300; }
        if (Maybe()) { item.Name = Text(); }
        if (Maybe()) { item.Data = ByteString.CopyFrom(Bytes()); }
        if (Maybe()) { item.Rating = random.Next(3); }
        for (var count = random.Next(5); count > 0; count--) { item.Numbers.Add(random.Next(-3, 100000)); }
        for (var count = random.Next(4); count > 0; count--) { item.Tags.Add(Text()); }
        for (var count = random.Next(3); count > 0; count--) { item.Weights.Add(random.NextDouble()); }
        for (var count = random.Next(3); count > 0; count--) { item.Stock[Text()] = random.Next(-2, 3); }
        if (depth > 0)
        {
            if (Maybe()) { item.Parent = Create(random, depth - 1); }
            for (var count = random.Next(3); count > 0; count--) { item.Children.Add(Create(random, depth - 1)); }
            for (var count = random.Next(3); count > 0; count--) { item.Related[random.Next(-5, 5)] = Create(random, depth - 1); }
        }

        return item;

        bool Maybe() => random.Next(2) == 0;
        string Text() => string.Concat(Enumerable.Range(0, random.Next(random.Next(20) == 0 ? 200 : 8)).Select(_ => random.Next(6) switch { 0 => "ñ", 1 => "漢", 2 => "😀", _ => ((char)random.Next(32, 127)).ToString() }));
        byte[] Bytes() { var bytes = new byte[random.Next(20)]; random.NextBytes(bytes); return bytes; }
    }

    private static byte[] Write(Item item)
    {
        var context = new Buffered();
        Shop.Item.Write(item, context);
        return context.Written;
    }

    private static Item Read(byte[] bytes) => Shop.Item.Read(new Payload(bytes));
}
