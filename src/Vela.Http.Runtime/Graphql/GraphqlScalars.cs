using System.Globalization;
using Vela.Runtime;

namespace Vela.Http.Graphql;

#pragma warning disable CA1720 // The members are named after the Vela types.

/// <summary>The scalar types of a response.</summary>
public static class GraphqlScalars
{
    private const NumberStyles Integer = NumberStyles.AllowLeadingSign;

    private static readonly GraphqlType IntType = Create("Int", null, static value => ReadInt(value).Item1);
    private static readonly GraphqlType FloatType = Create("Float", null, static value => ReadDouble(value).Item1);
    private static readonly GraphqlType StringType = Create("String", null, static value => ReadText(value).Item1);
    private static readonly GraphqlType BooleanType = Create("Boolean", null, static value => ReadBool(value).Item1);
    private static readonly GraphqlType IdType = Create("ID", null, static value => ReadUuid(value).Item1);
    private static readonly GraphqlType LongType = Create("Long", "A whole number of 64 bits.", static value => ReadLong(value).Item1);
    private static readonly GraphqlType UIntType = Create("UInt", "A whole number from 0 to 4294967295.", static value => ReadUInt(value).Item1);
    private static readonly GraphqlType DecimalType = Create("Decimal", "A decimal number with up to 28 exact digits.", static value => ReadDecimal(value).Item1);
    private static readonly GraphqlType DateType = Create("Date", "A calendar date such as 2026-01-31.", static value => ReadDate(value).Item1);
    private static readonly GraphqlType BytesType = Create("Bytes", "Binary data as Base64 text.", static value => ReadBytes(value).Item1);
    private static readonly GraphqlType JsonType = Create("JSON", "Any JSON value.", static _ => true);

    /// <summary><c>Int</c>.</summary>
    public static GraphqlScalar<int> Int { get; } = new(IntType.NonNull, static (response, value) => response.Number(value));
    /// <summary><c>UInt</c>.</summary>
    public static GraphqlScalar<uint> UInt { get; } = new(UIntType.NonNull, static (response, value) => response.Number(value));
    /// <summary><c>Long</c>.</summary>
    public static GraphqlScalar<long> Long { get; } = new(LongType.NonNull, static (response, value) => response.Number(value));
    /// <summary><c>Decimal</c>.</summary>
    public static GraphqlScalar<decimal> Decimal { get; } = new(DecimalType.NonNull, static (response, value) => response.Number(value));
    /// <summary><c>Float</c>.</summary>
    public static GraphqlScalar<float> Float { get; } = new(FloatType.NonNull,
        static (response, value) => float.IsFinite(value) ? response.Number(value) : NotFinite(response));
    /// <summary><c>Double</c>.</summary>
    public static GraphqlScalar<double> Double { get; } = new(FloatType.NonNull,
        static (response, value) => double.IsFinite(value) ? response.Number(value) : NotFinite(response));
    /// <summary><c>Bool</c>.</summary>
    public static GraphqlScalar<bool> Bool { get; } = new(BooleanType.NonNull, static (response, value) =>
    {
        response.Raw(value ? "true"u8 : "false"u8);
        return true;
    });
    /// <summary><c>Text</c>.</summary>
    public static GraphqlScalar<string> Text { get; } = new(StringType.NonNull, static (response, value) => response.String(value));
    /// <summary><c>Uuid</c>.</summary>
    public static GraphqlScalar<Guid> Uuid { get; } = new(IdType.NonNull, static (response, value) => response.Quoted(value));
    /// <summary><c>Date</c>.</summary>
    public static GraphqlScalar<DateOnly> Date { get; } = new(DateType.NonNull, static (response, value) => response.Quoted(value, "O"));
    /// <summary><c>Bytes</c>.</summary>
    public static GraphqlScalar<ReadOnlyMemory<byte>> Bytes { get; } = new(BytesType.NonNull, static (response, value) => response.Base64(value.Span));

    /// <summary>JSON text that a handler returns. Text that is not JSON becomes a string.</summary>
    internal static GraphqlScalar<string?> Json { get; } = new(JsonType, static (response, value) => GraphqlJson.Write(response, value));

    /// <summary><c>Int</c> as an argument.</summary>
    public static GraphqlScalarInput<int> IntInput { get; } = new(IntType.NonNull, ReadInt);
    /// <summary><c>UInt</c> as an argument.</summary>
    public static GraphqlScalarInput<uint> UIntInput { get; } = new(UIntType.NonNull, ReadUInt);
    /// <summary><c>Long</c> as an argument.</summary>
    public static GraphqlScalarInput<long> LongInput { get; } = new(LongType.NonNull, ReadLong);
    /// <summary><c>Decimal</c> as an argument.</summary>
    public static GraphqlScalarInput<decimal> DecimalInput { get; } = new(DecimalType.NonNull, ReadDecimal);
    /// <summary><c>Float</c> as an argument.</summary>
    public static GraphqlScalarInput<float> FloatInput { get; } = new(FloatType.NonNull, static value =>
        ReadDouble(value) is (true, var number) && float.IsFinite((float)number) ? (true, (float)number) : default);
    /// <summary><c>Double</c> as an argument.</summary>
    public static GraphqlScalarInput<double> DoubleInput { get; } = new(FloatType.NonNull, ReadDouble);
    /// <summary><c>Bool</c> as an argument.</summary>
    public static GraphqlScalarInput<bool> BoolInput { get; } = new(BooleanType.NonNull, ReadBool);
    /// <summary><c>Text</c> as an argument.</summary>
    public static GraphqlScalarInput<string> TextInput { get; } = new(StringType.NonNull, ReadText);
    /// <summary><c>Uuid</c> as an argument.</summary>
    public static GraphqlScalarInput<Guid> UuidInput { get; } = new(IdType.NonNull, ReadUuid);
    /// <summary><c>Date</c> as an argument.</summary>
    public static GraphqlScalarInput<DateOnly> DateInput { get; } = new(DateType.NonNull, ReadDate);
    /// <summary><c>Bytes</c> as an argument.</summary>
    public static GraphqlScalarInput<ReadOnlyMemory<byte>> BytesInput { get; } = new(BytesType.NonNull, ReadBytes);

    /// <summary>The types that every schema has, even if nothing uses them.</summary>
    internal static readonly GraphqlType[] BuiltIn = [StringType, BooleanType];

    internal static bool IsStandard(GraphqlType type) => type.Name is "Int" or "Float" or "String" or "Boolean" or "ID";

    private static GraphqlType Create(string name, string? description, Func<GraphqlValue, bool> accepts) =>
        new(GraphqlKind.Scalar, name, description) { Accepts = accepts };

    private static bool NotFinite(GraphqlResponse response)
    {
        response.AddError("The number is not finite.");
        response.Raw("null"u8);
        return false;
    }

    private static (bool, int) ReadInt(GraphqlValue value) =>
        (value.Kind == GraphqlValueKind.Int & int.TryParse(value.Text, Integer, CultureInfo.InvariantCulture, out var number), number);

    private static (bool, uint) ReadUInt(GraphqlValue value) =>
        (value.Kind == GraphqlValueKind.Int & uint.TryParse(value.Text, Integer, CultureInfo.InvariantCulture, out var number), number);

    private static (bool, long) ReadLong(GraphqlValue value) =>
        (value.Kind == GraphqlValueKind.Int & long.TryParse(value.Text, Integer, CultureInfo.InvariantCulture, out var number), number);

    private static (bool, decimal) ReadDecimal(GraphqlValue value) => (value.Kind is GraphqlValueKind.Int or GraphqlValueKind.Float
        & decimal.TryParse(value.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number), number);

    private static (bool, double) ReadDouble(GraphqlValue value) => (value.Kind is GraphqlValueKind.Int or GraphqlValueKind.Float
        & double.TryParse(value.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) & double.IsFinite(number), number);

    private static (bool, bool) ReadBool(GraphqlValue value) => (value.Kind == GraphqlValueKind.Boolean, value.Text == "true");

    private static (bool, string) ReadText(GraphqlValue value) => (value.Kind == GraphqlValueKind.String, value.Text);

    private static (bool, Guid) ReadUuid(GraphqlValue value) =>
        (value.Kind == GraphqlValueKind.String & Guid.TryParseExact(value.Text, "D", out var id), id);

    private static (bool, DateOnly) ReadDate(GraphqlValue value) => (value.Kind == GraphqlValueKind.String
        & DateOnly.TryParseExact(value.Text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date), date);

    private static (bool, ReadOnlyMemory<byte>) ReadBytes(GraphqlValue value)
    {
        if (value.Kind != GraphqlValueKind.String)
        {
            return default;
        }

        var bytes = new byte[value.Text.Length / 4 * 3 + 3];
        return Convert.TryFromBase64String(value.Text, bytes, out var length) ? (true, bytes.AsMemory(0, length)) : default;
    }
}
