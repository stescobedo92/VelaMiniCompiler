using Vela.Core.Lexing;
using Vela.Core.Syntax;

namespace Vela.Backend;

internal sealed partial class CSharpEmitter
{
    private ExpressionResult EmitDataCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments, string module) =>
        (module, operation.Text) switch
        {
            ("vela.core.uuid", "generate") => EmitCoreFunction(call, operation, arguments,
                VelaType.Uuid, [], static v => "global::System.Guid.NewGuid()"),
            ("vela.core.uuid", "parse") => EmitCoreFunction(call, operation, arguments,
                new VelaType("Option", [VelaType.Uuid]), [VelaType.Text], static v => $"VelaData.ParseUuid({v[0]})"),
            ("vela.core.uuid", "to_text") => EmitCoreFunction(call, operation, arguments,
                VelaType.Text, [VelaType.Uuid], static v => $"{v[0]}.ToString(\"D\")"),
            ("vela.core.date", "parse") => EmitCoreFunction(call, operation, arguments,
                new VelaType("Option", [VelaType.Date]), [VelaType.Text], static v => $"VelaData.ParseDate({v[0]})"),
            ("vela.core.date", "add_days") => EmitCoreFunction(call, operation, arguments,
                VelaType.Date, [VelaType.Date, VelaType.Int], static v => $"{v[0]}.AddDays({v[1]})"),
            ("vela.core.date", "to_text") => EmitCoreFunction(call, operation, arguments,
                VelaType.Text, [VelaType.Date], static v => $"VelaData.DateText({v[0]})"),
            ("vela.core.bytes", "encode") => EmitCoreFunction(call, operation, arguments,
                VelaType.Bytes, [VelaType.Text], static v => $"VelaData.Encode({v[0]})"),
            ("vela.core.bytes", "decode") => EmitCoreFunction(call, operation, arguments,
                new VelaType("Option", [VelaType.Text]), [VelaType.Bytes], static v => $"VelaData.Decode({v[0]})"),
            ("vela.core.bytes", "slice") => EmitCoreFunction(call, operation, arguments,
                VelaType.Bytes, [VelaType.Bytes, VelaType.Int, VelaType.Int], static v => $"{v[0]}.Slice({v[1]}, {v[2]})"),
            ("vela.core.bytes", "length") => EmitCoreFunction(call, operation, arguments,
                VelaType.Int, [VelaType.Bytes], static v => $"{v[0]}.Length"),
            ("vela.core.bytes", "get") => EmitCoreFunction(call, operation, arguments,
                VelaType.Int, [VelaType.Bytes, VelaType.Int], static v => $"(int){v[0]}.Span[{v[1]}]"),
            ("vela.core.stream", "memory") => EmitCoreFunction(call, operation, arguments,
                VelaType.ByteStream, [], static v => "(global::System.IO.Stream)new global::System.IO.MemoryStream()"),
            ("vela.core.stream", "open_read") => EmitCoreFunction(call, operation, arguments,
                VelaType.ByteStream, [VelaType.Text], static v => $"global::System.IO.File.OpenRead({v[0]})"),
            ("vela.core.stream", "create") => EmitCoreFunction(call, operation, arguments,
                VelaType.ByteStream, [VelaType.Text], static v => $"global::System.IO.File.Open({v[0]}, global::System.IO.FileMode.CreateNew)"),
            ("vela.core.stream", "read") => EmitCoreFunction(call, operation, arguments,
                VelaType.Bytes, [VelaType.ByteStream, VelaType.Int], static v => $"VelaData.Read({v[0]}, {v[1]})"),
            ("vela.core.stream", "write") => EmitCoreFunction(call, operation, arguments,
                VelaType.Unit, [VelaType.ByteStream, VelaType.Bytes], static v => $"VelaData.Write({v[0]}, {v[1]})"),
            ("vela.core.stream", "rewind") => EmitCoreFunction(call, operation, arguments,
                VelaType.Unit, [VelaType.ByteStream], static v => $"{v[0]}.Seek(0, global::System.IO.SeekOrigin.Begin)"),
            ("vela.core.stream", "close") => EmitCoreFunction(call, operation, arguments,
                VelaType.Unit, [VelaType.ByteStream], static v => $"{v[0]}.Dispose()"),
            ("vela.core.simd", "sum_bytes") => EmitCoreFunction(call, operation, arguments,
                VelaType.Long, [VelaType.Bytes], static v => $"VelaData.Sum({v[0]})"),
            ("vela.core.regex", "matches") => EmitCoreFunction(call, operation, arguments,
                new VelaType("Option", [VelaType.Bool]), [VelaType.Text, VelaType.Text], static v => $"VelaData.Matches({v[0]}, {v[1]})"),
            ("vela.core.xml", "element") => EmitCoreFunction(call, operation, arguments,
                new VelaType("Option", [VelaType.Text]), [VelaType.Text, VelaType.Text], static v => $"VelaData.XmlText({v[0]}, {v[1]})"),
            ("vela.core.yaml", "get") => EmitCoreFunction(call, operation, arguments,
                new VelaType("Option", [VelaType.Text]), [VelaType.Text, VelaType.Text], static v => $"global::Vela.Yaml.VelaYaml.Get({v[0]}, {v[1]})"),
            ("vela.core.duckdb", "open") => EmitCoreFunction(call, operation, arguments,
                VelaType.DuckDatabase, [VelaType.Text], static v => $"new global::Vela.DuckDb.VelaDuckDatabase({v[0]})"),
            ("vela.core.duckdb", "close") => EmitCoreFunction(call, operation, arguments,
                VelaType.Unit, [VelaType.DuckDatabase], static v => $"{v[0]}.Dispose()"),
            ("vela.core.duckdb", "execute") => EmitCoreFunction(call, operation, arguments,
                VelaType.Int, [VelaType.DuckDatabase, VelaType.Text], static v => $"{v[0]}.ExecuteTyped({v[1]}, global::System.Array.Empty<object>())"),
            ("vela.core.duckdb", "begin") => EmitCoreFunction(call, operation, arguments,
                VelaType.Unit, [VelaType.DuckDatabase], static v => $"{v[0]}.Begin()"),
            ("vela.core.duckdb", "commit") => EmitCoreFunction(call, operation, arguments,
                VelaType.Unit, [VelaType.DuckDatabase], static v => $"{v[0]}.Commit()"),
            ("vela.core.duckdb", "rollback") => EmitCoreFunction(call, operation, arguments,
                VelaType.Unit, [VelaType.DuckDatabase], static v => $"{v[0]}.Rollback()"),
            ("vela.core.duckdb", "query_one" or "query_many" or "select_where" or "execute_typed") =>
                EmitTypedQuery(call, operation, arguments, VelaType.DuckDatabase),
            _ => ReportUnknownCoreOperation(operation, module)
        };
}
