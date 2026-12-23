using Vela.Grpc.Protobuf;
using Vela.Runtime;

namespace Vela.Grpc.Runtime.Tests;

/// <summary>The message of <c>shop.proto</c>, as the compiler writes a record.</summary>
public sealed record Item(
    int Id, uint Count, long Total, bool Active, float Ratio, double Price, string Name, ReadOnlyMemory<byte> Data,
    VelaVector<int> Numbers, VelaVector<string> Tags, VelaHashMap<string, int> Stock, Option<int> Rating, Option<Item> Parent,
    VelaVector<Item> Children, VelaVector<double> Weights, VelaHashMap<int, Item> Related)
{
    public static Item Named(string name, int id = 0) =>
        new(id, 0, 0, false, 0, 0, name, default, new(), new(), new(), default, default, new(), new(), new());
}

public readonly struct ItemFields : IProtoMessage<Item>
{
    public static void Write(ref ProtoWriter writer, Item value)
    {
        ArgumentNullException.ThrowIfNull(value);
        writer.Map<ProtoInt, int, ProtoMessage<ItemFields, Item>, Item>(16, value.Related);
        writer.Repeated<ProtoDouble, double>(15, value.Weights);
        writer.Repeated<ProtoMessage<ItemFields, Item>, Item>(14, value.Children);
        writer.Optional<ProtoMessage<ItemFields, Item>, Item>(13, value.Parent);
        writer.Optional<ProtoInt, int>(12, value.Rating);
        writer.Map<ProtoText, string, ProtoInt, int>(11, value.Stock);
        writer.Repeated<ProtoText, string>(10, value.Tags);
        writer.Repeated<ProtoInt, int>(9, value.Numbers);
        writer.Field<ProtoBytes, ReadOnlyMemory<byte>>(8, value.Data);
        writer.Field<ProtoText, string>(7, value.Name);
        writer.Field<ProtoDouble, double>(6, value.Price);
        writer.Field<ProtoFloat, float>(5, value.Ratio);
        writer.Field<ProtoBool, bool>(4, value.Active);
        writer.Field<ProtoLong, long>(3, value.Total);
        writer.Field<ProtoUInt, uint>(2, value.Count);
        writer.Field<ProtoInt, int>(1, value.Id);
    }

    public static Item Read(ref ProtoReader reader)
    {
        var (id, count, total, active, ratio, price, name, data) = (0, 0U, 0L, false, 0F, 0D, "", default(ReadOnlyMemory<byte>));
        var numbers = new VelaVector<int>();
        var tags = new VelaVector<string>();
        var stock = VelaHashMap.ForInput<string, int>();
        var rating = default(Option<int>);
        var parent = default(Option<Item>);
        var children = new VelaVector<Item>();
        var weights = new VelaVector<double>();
        var related = VelaHashMap.ForInput<int, Item>();
        while (reader.Next(out var number))
        {
            switch (number)
            {
                case 1: id = reader.Value<ProtoInt, int>(); break;
                case 2: count = reader.Value<ProtoUInt, uint>(); break;
                case 3: total = reader.Value<ProtoLong, long>(); break;
                case 4: active = reader.Value<ProtoBool, bool>(); break;
                case 5: ratio = reader.Value<ProtoFloat, float>(); break;
                case 6: price = reader.Value<ProtoDouble, double>(); break;
                case 7: name = reader.Value<ProtoText, string>(); break;
                case 8: data = reader.Value<ProtoBytes, ReadOnlyMemory<byte>>(); break;
                case 9: reader.Repeated<ProtoInt, int>(numbers); break;
                case 10: reader.Repeated<ProtoText, string>(tags); break;
                case 11: reader.Map<ProtoText, string, ProtoInt, int>(stock); break;
                case 12: rating = Option.Some(reader.Value<ProtoInt, int>()); break;
                case 13: parent = Option.Some(reader.Value<ProtoMessage<ItemFields, Item>, Item>()); break;
                case 14: reader.Repeated<ProtoMessage<ItemFields, Item>, Item>(children); break;
                case 15: reader.Repeated<ProtoDouble, double>(weights); break;
                case 16: reader.Map<ProtoInt, int, ProtoMessage<ItemFields, Item>, Item>(related); break;
                default: reader.Skip(); break;
            }
        }

        return new Item(id, count, total, active, ratio, price, name, data, numbers, tags, stock, rating, parent, children, weights, related);
    }
}

internal static class Shop
{
    public static readonly GrpcDefinition ItemDefinition = new("message Item {\n  int32 id = 1;\n}\n", static () => [ItemDefinition!]);
    public static readonly GrpcCodec<Item> Item = GrpcCodec.Create<ItemFields, Item>("Item", ItemDefinition);
    public static readonly GrpcEndpoint<Item, Item> Get = new("shop.Orders/Get", GrpcKind.Unary, Item, Item);
    public static readonly GrpcEndpoint<Item, Item> List = new("shop.Orders/List", GrpcKind.ServerStream, Item, Item);
    public static readonly GrpcEndpoint<Item, Item> Add = new("shop.Orders/Add", GrpcKind.ClientStream, Item, Item);
    public static readonly GrpcEndpoint<Item, Item> Chat = new("shop.Orders/Chat", GrpcKind.Duplex, Item, Item);
}
