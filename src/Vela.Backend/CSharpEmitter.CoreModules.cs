using System.Globalization;
using System.Text;
using Vela.Backend.Emission;
using Vela.Backend.Optimization;
using Vela.Core.Diagnostics;
using Vela.Core.Lexing;
using Vela.Core.Source;
using Vela.Core.Syntax;

namespace Vela.Backend;

internal sealed partial class CSharpEmitter
{
    /// <summary>
    /// Emits the arguments of a call to a core function. The code of many functions continues with a member of its first
    /// argument, and <c>await x.Start()</c> would await the result of the member instead of the argument.
    /// </summary>
    private ExpressionResult[] EmitCoreArguments(CallExpressionSyntax call, string module, Scope scope) =>
        [.. call.Arguments.Select(argument =>
        {
            var value = EmitExpression(argument.Expression, scope);
            if (value.Type.Name == "Fn")
            {
                RecordValueCall(module, value.Type, isInLoop: false);
            }

            return argument.Expression is AwaitExpressionSyntax ? value with { Code = $"({value.Code})" } : value;
        })];

    private ExpressionResult EmitCoreModuleCall(CallExpressionSyntax call, MemberAccessExpressionSyntax member, string module, Scope scope)
    {
        if (module is "vela.core.di" or "vela.core.gui" or "vela.core.graphql")
        {
            // These modules keep functions, such as the factory of a service, and any later call to the module can run them.
            RecordCall(module);
        }

        if (module == "vela.core.nuget")
        {
            return EmitNuGetCall(call, member, scope);
        }

        if (module == "vela.core.di")
        {
            return EmitDependencyInjectionCall(call, member, scope);
        }

        if (call.TypeArguments.Count != 0 &&
            !(module is "vela.core.json" or "vela.core.yaml" && member.Member.Text == "deserialize") &&
            !(module == "vela.core.json" && member.Member.Text is "read" or "read_partial") &&
            !(module == "vela.core.yaml" && member.Member.Text == "deserialize_all") &&
            !(module == "vela.core.http" && member.Member.Text is "contract" or "describe_query") &&
            module is not ("vela.core.graphql" or "vela.core.grpc") &&
            !(module is "vela.core.sqlite" or "vela.core.postgres" or "vela.core.duckdb" && member.Member.Text is "query_one" or "query_many" or "select_where" or "create_table" or "matches_table" or "select_range" or "select_join" or "group_count" or "query_checked" or "query_many_async" or "query_checked_async"))
        {
            Report("VEL3006", call.Span, $"Core module function '{member.Member.Text}' does not accept type arguments.");
        }

        if (module == ParallelModule)
        {
            return EmitParallelCall(call, member.Member, scope);
        }

        if (module == "vela.core.json" && member.Member.Text is "deserialize" or "read" or "read_partial"
            && call.Arguments is [{ Expression: MemberAccessExpressionSyntax { Member.Text: "body", Receiver: NameExpressionSyntax receiver } }]
            && scope.TryLookup(receiver.Identifier.Text, out var variable) && variable.Type.Name is "HttpRequest" or "HttpResponse"
            && ResolveEnum(receiver, scope, out _) is null)
        {
            return EmitRecordJson(call, member.Member, [EmitExpression(receiver, scope)], httpBody: true);
        }

        if (module == "vela.core.http" && member.Member.Text is "response" or "created"
            && TryEmitJsonResponse(call, member.Member, scope) is { } response)
        {
            return response;
        }

        var arguments = EmitCoreArguments(call, module, scope);
        return module switch
        {
            "vela.core.uuid" or "vela.core.date" or "vela.core.bytes" or "vela.core.stream" or "vela.core.ownership"
                or "vela.core.regex" or "vela.core.xml" or "vela.core.yaml"
                => EmitDataCall(call, member.Member, arguments, module),
            "vela.core.simd" => EmitSimdCall(call, member.Member, arguments),
            "vela.core.duckdb" => WithSourceLocation(EmitDataCall(call, member.Member, arguments, module), call),
            "vela.core.json" => EmitJsonCall(call, member.Member, arguments),
            "vela.core.crypto" => EmitCryptoCall(call, member.Member, arguments),
            "vela.core.secret" => EmitSecretCall(call, member.Member, arguments),
            "vela.core.tcp" => EmitTcpCall(call, member.Member, arguments),
            "vela.core.text" => EmitTextCall(call, member.Member, arguments),
            "vela.core.math" => EmitMathCall(call, member.Member, arguments),
            "vela.core.time" => EmitTimeCall(call, member.Member, arguments),
            "vela.core.random" => EmitRandomCall(call, member.Member, arguments),
            "vela.core.io" => EmitIoCall(call, member.Member, arguments),
            "vela.core.encoding" => EmitEncodingCall(call, member.Member, arguments),
            "vela.core.env" => EmitEnvironmentCall(call, member.Member, arguments),
            "vela.core.system" => EmitSystemCall(call, member.Member, arguments),
            "vela.core.console" => EmitConsoleCall(call, member.Member, arguments),
            "vela.core.gui" => EmitGuiCall(call, member.Member, arguments),
            "vela.core.http" => EmitHttpCall(call, member.Member, arguments),
            "vela.core.graphql" => EmitGraphqlCall(call, member.Member, arguments),
            "vela.core.grpc" => EmitGrpcCall(call, member.Member, arguments),
            "vela.core.app" => EmitAppCall(call, member.Member, arguments),
            "vela.core.sqlite" => WithSourceLocation(EmitSqliteCall(call, member.Member, arguments), call),
            "vela.core.postgres" => WithSourceLocation(EmitPostgresCall(call, member.Member, arguments), call),
            "vela.concurrent" => EmitConcurrentCall(call, member.Member, arguments),
            _ => ReportUnknownCoreOperation(member.Member, module)
        };
    }

    private ExpressionResult EmitSqliteCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments) => operation.Text switch
    {
        "begin" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.SqliteDatabase], values => $"{values[0]}.Begin()"),
        "commit" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.SqliteDatabase], values => $"{values[0]}.Commit()"),
        "rollback" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.SqliteDatabase], values => $"{values[0]}.Rollback()"),
        "query_one" or "query_many" or "select_where" or "create_table" or "matches_table" or "select_range" or "select_join" or "group_count" or "query_checked" or "query_many_async" or "query_checked_async" or "execute_typed" or "execute_checked" or "execute_typed_async" or "execute_checked_async" => EmitTypedQuery(call, operation, arguments, VelaType.SqliteDatabase),
        "revert" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.SqliteDatabase, VelaType.Text], v => $"{v[0]}.Revert({v[1]})"),
        "open" => EmitCoreFunction(call, operation, arguments, VelaType.SqliteDatabase, [VelaType.Text], values => $"VelaSqlite.Open({values[0]})"),
        "execute" => EmitCoreFunction(call, operation, arguments, VelaType.Int, [VelaType.SqliteDatabase, VelaType.Text], values => $"VelaSqlite.Execute({values[0]}, {values[1]})"),
        "execute_params" => EmitCoreFunction(call, operation, arguments, VelaType.Int, [VelaType.SqliteDatabase, VelaType.Text, new VelaType("List", [VelaType.Text])], values => $"VelaSqlite.ExecuteParams({values[0]}, {values[1]}, {values[2]})"),
        "execute_batch" => EmitCoreFunction(call, operation, arguments, VelaType.Int,
            [VelaType.SqliteDatabase, VelaType.Text, new VelaType("List", [new VelaType("List", [VelaType.Text])])],
            v => $"{v[0]}.ExecuteBatch({v[1]}, {v[2]})"),
        "each_row" => EmitCoreFunction(call, operation, arguments, VelaType.Int,
            [VelaType.SqliteDatabase, VelaType.Text, new VelaType("List", [VelaType.Text]), CreateFunctionType([VelaType.Text], VelaType.Bool)],
            v => $"{v[0]}.EachRow({v[1]}, {v[2]}, {v[3]})"),
        "query" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.SqliteDatabase, VelaType.Text], values => $"VelaSqlite.Query({values[0]}, {values[1]})"),
        "query_params" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.SqliteDatabase, VelaType.Text, new VelaType("List", [VelaType.Text])], values => $"VelaSqlite.QueryParams({values[0]}, {values[1]}, {values[2]})"),
        "migrate" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.SqliteDatabase, VelaType.Text], values => $"VelaSqlite.Migrate({values[0]}, {values[1]})"),
        "close" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.SqliteDatabase], values => $"VelaSqlite.Close({values[0]})"),
        _ => ReportUnknownCoreOperation(operation, "vela.core.sqlite")
    };

    private ExpressionResult EmitPostgresCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments) => operation.Text switch
    {
        "begin" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.PostgresDatabase], values => $"{values[0]}.Begin()"),
        "commit" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.PostgresDatabase], values => $"{values[0]}.Commit()"),
        "rollback" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.PostgresDatabase], values => $"{values[0]}.Rollback()"),
        "query_one" or "query_many" or "select_where" or "create_table" or "matches_table" or "select_range" or "select_join" or "group_count" or "query_checked" or "query_many_async" or "query_checked_async" or "execute_typed" or "execute_checked" or "execute_typed_async" or "execute_checked_async" => EmitTypedQuery(call, operation, arguments, VelaType.PostgresDatabase),
        "revert" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.PostgresDatabase, VelaType.Text], v => $"{v[0]}.Revert({v[1]})"),
        "open" => EmitCoreFunction(call, operation, arguments, VelaType.PostgresDatabase, [VelaType.Text], values => $"VelaPostgres.Open({values[0]})"),
        "execute" => EmitCoreFunction(call, operation, arguments, VelaType.Int, [VelaType.PostgresDatabase, VelaType.Text], values => $"VelaPostgres.Execute({values[0]}, {values[1]})"),
        "execute_params" => EmitCoreFunction(call, operation, arguments, VelaType.Int, [VelaType.PostgresDatabase, VelaType.Text, new VelaType("List", [VelaType.Text])], values => $"VelaPostgres.ExecuteParams({values[0]}, {values[1]}, {values[2]})"),
        "query" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.PostgresDatabase, VelaType.Text], values => $"VelaPostgres.Query({values[0]}, {values[1]})"),
        "query_params" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.PostgresDatabase, VelaType.Text, new VelaType("List", [VelaType.Text])], values => $"VelaPostgres.QueryParams({values[0]}, {values[1]}, {values[2]})"),
        "migrate_once" or "revert_once" => EmitCoreFunction(call, operation, arguments, VelaType.Bool,
            [VelaType.Text, VelaType.Text, VelaType.Text],
            v => $"VelaPostgres.Recover({v[0]}, {v[1]}, {v[2]}, {(operation.Text == "revert_once" ? "true" : "false")})"),
        "migrate" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.PostgresDatabase, VelaType.Text], values => $"VelaPostgres.Migrate({values[0]}, {values[1]})"),
        "close" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.PostgresDatabase], values => $"VelaPostgres.Close({values[0]})"),
        _ => ReportUnknownCoreOperation(operation, "vela.core.postgres")
    };

    private ExpressionResult EmitJsonCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments) => operation.Text switch
    {
        "serialize" or "deserialize" or "read" or "read_partial" => EmitRecordJson(call, operation, arguments),
        "each" => EmitLocatedFunction(call, operation, arguments, VelaType.Int, [VelaType.Text, CreateFunctionType([VelaType.Text], VelaType.Bool)],
            v => $"VelaJson.Each({v[0]}, {v[1]})"),
        "is_valid" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.Text], values => $"VelaJson.IsValid({values[0]})"),
        "quote" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text], values => $"VelaJson.Quote({values[0]}, {SourceLocationCode(call)})"),
        "compact" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text], values => $"VelaJson.Compact({values[0]}, {SourceLocationCode(call)})"),
        "pretty" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text], values => $"VelaJson.Pretty({values[0]}, {SourceLocationCode(call)})"),
        "try_get_text" => EmitCoreFunction(call, operation, arguments, new VelaType("Option", [VelaType.Text]), [VelaType.Text, VelaType.Text], values => $"VelaJson.TryGetText({values[0]}, {values[1]}, {SourceLocationCode(call)})"),
        "try_get_int" => EmitCoreFunction(call, operation, arguments, new VelaType("Option", [VelaType.Int]), [VelaType.Text, VelaType.Text], values => $"VelaJson.TryGetInt({values[0]}, {values[1]}, {SourceLocationCode(call)})"),
        "try_get_bool" => EmitCoreFunction(call, operation, arguments, new VelaType("Option", [VelaType.Bool]), [VelaType.Text, VelaType.Text], values => $"VelaJson.TryGetBool({values[0]}, {values[1]}, {SourceLocationCode(call)})"),
        _ => ReportUnknownCoreOperation(operation, "vela.core.json")
    };

    private ExpressionResult EmitCryptoCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments) => operation.Text switch
    {
        "sha256" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text], values => $"VelaCrypto.Sha256({values[0]})"),
        "hmac_sha256" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text, VelaType.Text], values => $"VelaCrypto.HmacSha256({values[0]}, {values[1]})"),
        "constant_time_equals" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.Text, VelaType.Text], values => $"VelaCrypto.ConstantTimeEquals({values[0]}, {values[1]})"),
        "random_hex" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Int], values => $"VelaCrypto.RandomHex({values[0]}, {SourceLocationCode(call)})"),
        "random_bytes" => EmitLocatedFunction(call, operation, arguments, VelaType.Bytes, [VelaType.Int], values => $"VelaCrypto.RandomBytes({values[0]})"),
        "random_token" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [], _ => "VelaCrypto.RandomToken()"),
        "sha256_bytes" => EmitCoreFunction(call, operation, arguments, VelaType.Bytes, [VelaType.Bytes], values => $"VelaCrypto.Sha256Bytes({values[0]})"),
        "sha512_bytes" => EmitCoreFunction(call, operation, arguments, VelaType.Bytes, [VelaType.Bytes], values => $"VelaCrypto.Sha512Bytes({values[0]})"),
        "hmac_sha256_bytes" => EmitCoreFunction(call, operation, arguments, VelaType.Bytes, [VelaType.Bytes, VelaType.Bytes], values => $"VelaCrypto.HmacSha256Bytes({values[0]}, {values[1]})"),
        "verify_hmac_sha256" => EmitLocatedFunction(call, operation, arguments, VelaType.Bool, [VelaType.Bytes, VelaType.Bytes, VelaType.Text], values => $"VelaCrypto.VerifyHmacSha256({values[0]}, {values[1]}, {values[2]})"),
        "hash_password" => EmitLocatedFunction(call, operation, arguments, VelaType.Text, [VelaType.Text], values => $"VelaPasswords.Hash({values[0]})"),
        "verify_password" => EmitLocatedFunction(call, operation, arguments, VelaType.PasswordCheck, [VelaType.Text, VelaType.Text], values => $"VelaPasswords.Verify({values[0]}, {values[1]})"),
        "create_key" => EmitCoreFunction(call, operation, arguments, VelaType.CryptoKey, [], _ => "VelaCryptoKey.Create()"),
        "key_from_base64" => EmitLocatedFunction(call, operation, arguments, VelaType.CryptoKey, [VelaType.Text], values => $"VelaCryptoKey.FromBase64({values[0]})"),
        "key_to_base64" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.CryptoKey], values => $"{values[0]}.ToBase64()"),
        "encrypt" => EmitLocatedFunction(call, operation, arguments, VelaType.Text, [VelaType.CryptoKey, VelaType.Text, VelaType.Text], values => $"VelaCrypto.Encrypt({values[0]}, {values[1]}, {values[2]})"),
        "decrypt" => EmitLocatedFunction(call, operation, arguments, new VelaType("Option", [VelaType.Text]), [VelaType.CryptoKey, VelaType.Text, VelaType.Text], values => $"VelaCrypto.Decrypt({values[0]}, {values[1]}, {values[2]})"),
        "encrypt_bytes" => EmitLocatedFunction(call, operation, arguments, VelaType.Bytes, [VelaType.CryptoKey, VelaType.Bytes, VelaType.Text], values => $"VelaCrypto.EncryptBytes({values[0]}, {values[1]}, {values[2]})"),
        "decrypt_bytes" => EmitLocatedFunction(call, operation, arguments, new VelaType("Option", [VelaType.Bytes]), [VelaType.CryptoKey, VelaType.Bytes, VelaType.Text], values => $"VelaCrypto.DecryptBytes({values[0]}, {values[1]}, {values[2]})"),
        _ => ReportUnknownCoreOperation(operation, "vela.core.crypto")
    };

    private ExpressionResult EmitSecretCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments) => operation.Text switch
    {
        "of" => EmitCoreFunction(call, operation, arguments, VelaType.Secret, [VelaType.Text], values => $"new VelaSecret({values[0]})"),
        "from_env" => EmitLocatedFunction(call, operation, arguments, VelaType.Secret, [VelaType.Text], values => $"VelaSecret.FromEnvironment({values[0]})"),
        "from_file" => EmitLocatedFunction(call, operation, arguments, VelaType.Secret, [VelaType.Text], values => $"VelaSecret.FromFile({values[0]})"),
        "reveal" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Secret], values => $"{values[0]}.Reveal()"),
        "bytes" => EmitLocatedFunction(call, operation, arguments, VelaType.Bytes, [VelaType.Secret], values => $"{values[0]}.Bytes()"),
        _ => ReportUnknownCoreOperation(operation, "vela.core.secret")
    };

    private ExpressionResult EmitTcpCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments) => operation.Text switch
    {
        "connect" => EmitCoreFunction(call, operation, arguments, VelaType.TcpConnection, [VelaType.Text, VelaType.Int, VelaType.Int], values => $"TcpConnection.Connect({values[0]}, {values[1]}, {values[2]}, {SourceLocationCode(call)})"),
        "connect_async" => EmitCoreFunction(call, operation, arguments, new VelaType("Future", [VelaType.TcpConnection]), [VelaType.Text, VelaType.Int, VelaType.Int, VelaType.Cancellation], values => $"TcpConnection.ConnectAsync({values[0]}, {values[1]}, {values[2]}, {values[3]}, {SourceLocationCode(call)})"),
        "send_text" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.TcpConnection, VelaType.Text], values => $"{values[0]}.SendText({values[1]}, {SourceLocationCode(call)})"),
        "send_text_async" => EmitCoreFunction(call, operation, arguments, new VelaType("Future", [VelaType.Unit]), [VelaType.TcpConnection, VelaType.Text, VelaType.Cancellation], values => $"{values[0]}.SendTextAsync({values[1]}, {values[2]}, {SourceLocationCode(call)})"),
        "receive_text" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.TcpConnection, VelaType.Int], values => $"{values[0]}.ReceiveText({values[1]}, {SourceLocationCode(call)})"),
        "receive_text_async" => EmitCoreFunction(call, operation, arguments, new VelaType("Future", [VelaType.Text]), [VelaType.TcpConnection, VelaType.Int, VelaType.Cancellation], values => $"{values[0]}.ReceiveTextAsync({values[1]}, {values[2]}, {SourceLocationCode(call)})"),
        "close" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.TcpConnection], values => $"{values[0]}.Dispose()"),
        _ => ReportUnknownCoreOperation(operation, "vela.core.tcp")
    };

    private ExpressionResult EmitTextCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments) =>
        WithView(call, operation.Text, arguments, EmitTextOperation(call, operation, arguments));

    private ExpressionResult EmitTextOperation(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments) => operation.Text switch
    {
        "length" => EmitCoreFunction(call, operation, arguments, VelaType.Int, [VelaType.Text], values => $"VelaTextOperations.Length({values[0]})") with { Range = _optimize ? ValueRange.Count : null },
        "contains" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.Text, VelaType.Text], values => $"VelaTextOperations.Contains({values[0]}, {values[1]})"),
        "starts_with" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.Text, VelaType.Text], values => $"VelaTextOperations.StartsWith({values[0]}, {values[1]})"),
        "ends_with" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.Text, VelaType.Text], values => $"VelaTextOperations.EndsWith({values[0]}, {values[1]})"),
        "trim" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text], values => $"VelaTextOperations.Trim({values[0]})"),
        "to_upper_invariant" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text], values => $"VelaTextOperations.ToUpperInvariant({values[0]})"),
        "to_lower_invariant" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text], values => $"VelaTextOperations.ToLowerInvariant({values[0]})"),
        "from_int" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Int], values => $"VelaTextOperations.FromInt({values[0]})"),
        "from_long" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Long], values => $"VelaTextOperations.FromLong({values[0]})"),
        "from_double" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Double], values => $"VelaTextOperations.FromDouble({values[0]})"),
        "from_bool" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Bool], values => $"VelaTextOperations.FromBool({values[0]})"),
        "try_parse_int" => EmitCoreFunction(call, operation, arguments, new VelaType("Option", [VelaType.Int]), [VelaType.Text], values => $"VelaTextOperations.TryParseInt({values[0]})"),
        "try_parse_long" => EmitCoreFunction(call, operation, arguments, new VelaType("Option", [VelaType.Long]), [VelaType.Text], values => $"VelaTextOperations.TryParseLong({values[0]})"),
        "try_parse_double" => EmitCoreFunction(call, operation, arguments, new VelaType("Option", [VelaType.Double]), [VelaType.Text], values => $"VelaTextOperations.TryParseDouble({values[0]})"),
        "try_parse_bool" => EmitCoreFunction(call, operation, arguments, new VelaType("Option", [VelaType.Bool]), [VelaType.Text], values => $"VelaTextOperations.TryParseBool({values[0]})"),
        "from_code_point" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Int], values => $"VelaTextOperations.FromCodePoint({values[0]}, {SourceLocationCode(call)})"),
        "slice" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text, VelaType.Int, VelaType.Int], values => $"VelaTextOperations.Slice({values[0]}, {values[1]}, {values[2]}, {SourceLocationCode(call)})"),
        "code_at" => EmitLocatedFunction(call, operation, arguments, VelaType.Int, [VelaType.Text, VelaType.Int], v => $"VelaTextOperations.CodeAt({v[0]}, {v[1]})") with { Range = _optimize ? new ValueRange(0, char.MaxValue) : null },
        "index_of" => EmitCoreFunction(call, operation, arguments, new VelaType("Option", [VelaType.Int]), [VelaType.Text, VelaType.Text], v => $"VelaTextOperations.IndexOf({v[0]}, {v[1]})"),
        "last_index_of" => EmitCoreFunction(call, operation, arguments, new VelaType("Option", [VelaType.Int]), [VelaType.Text, VelaType.Text], v => $"VelaTextOperations.LastIndexOf({v[0]}, {v[1]})"),
        "split" => EmitLocatedFunction(call, operation, arguments, new VelaType("List", [VelaType.Text]), [VelaType.Text, VelaType.Text], v => $"VelaTextOperations.Split({v[0]}, {v[1]})"),
        "lines" => EmitCoreFunction(call, operation, arguments, new VelaType("List", [VelaType.Text]), [VelaType.Text], v => $"VelaTextOperations.Lines({v[0]})"),
        "join" => EmitLocatedFunction(call, operation, arguments, VelaType.Text, [new VelaType("List", [VelaType.Text]), VelaType.Text], v => $"VelaTextOperations.Join({v[0]}, {v[1]})"),
        "replace" => EmitLocatedFunction(call, operation, arguments, VelaType.Text, [VelaType.Text, VelaType.Text, VelaType.Text], v => $"VelaTextOperations.Replace({v[0]}, {v[1]}, {v[2]})"),
        "repeat" => EmitLocatedFunction(call, operation, arguments, VelaType.Text, [VelaType.Text, VelaType.Int], v => $"VelaTextOperations.Repeat({v[0]}, {v[1]})"),
        "pad_left" when arguments.Length == 3 => EmitLocatedFunction(call, operation, arguments, VelaType.Text, [VelaType.Text, VelaType.Int, VelaType.Text], v => $"VelaTextOperations.PadLeft({v[0]}, {v[1]}, {v[2]})"),
        "pad_left" => EmitLocatedFunction(call, operation, arguments, VelaType.Text, [VelaType.Text, VelaType.Int], v => $"VelaTextOperations.PadLeft({v[0]}, {v[1]}, \" \")"),
        "pad_right" when arguments.Length == 3 => EmitLocatedFunction(call, operation, arguments, VelaType.Text, [VelaType.Text, VelaType.Int, VelaType.Text], v => $"VelaTextOperations.PadRight({v[0]}, {v[1]}, {v[2]})"),
        "pad_right" => EmitLocatedFunction(call, operation, arguments, VelaType.Text, [VelaType.Text, VelaType.Int], v => $"VelaTextOperations.PadRight({v[0]}, {v[1]}, \" \")"),
        "trim_start" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text], v => $"VelaTextOperations.TrimStart({v[0]})"),
        "trim_end" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text], v => $"VelaTextOperations.TrimEnd({v[0]})"),
        "from_decimal" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Decimal], v => $"VelaTextOperations.FromDecimal({v[0]})"),
        "try_parse_decimal" => EmitCoreFunction(call, operation, arguments, new VelaType("Option", [VelaType.Decimal]), [VelaType.Text], v => $"VelaTextOperations.TryParseDecimal({v[0]})"),
        "format_decimal" => EmitLocatedFunction(call, operation, arguments, VelaType.Text, [VelaType.Decimal, VelaType.Int], v => $"VelaTextOperations.FormatDecimal({v[0]}, {v[1]})"),
        "format_double" => EmitLocatedFunction(call, operation, arguments, VelaType.Text, [VelaType.Double, VelaType.Int], v => $"VelaTextOperations.FormatDouble({v[0]}, {v[1]})"),
        "builder" => EmitCoreFunction(call, operation, arguments, VelaType.TextBuilder, [], _ => NewTextBuilder),
        _ => ReportUnknownCoreOperation(operation, "vela.core.text")
    };

    private ExpressionResult EmitMathCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments)
    {
        if (operation.Text is "round" or "round_even" or "floor" or "ceil" or "truncate")
        {
            return EmitRounding(call, operation, arguments);
        }

        if (operation.Text == "pi")
        {
            return EmitCoreFunction(call, operation, arguments, VelaType.Double, [], _ => "global::System.Math.PI") with { IsConstant = true, Known = Math.PI };
        }

        if (operation.Text is "sqrt" or "pow" or "sin" or "cos" or "tan" or "asin" or "acos" or "atan" or "atan2" or "exp" or "log" or "log2" or "log10")
        {
            var count = operation.Text is "pow" or "atan2" ? 2 : 1;
            if (arguments.Length != count)
            {
                Report("VEL3006", call.Span, $"Core function 'math.{operation.Text}' expects {count} argument(s), but received {arguments.Length}.");
            }

            var values = Enumerable.Range(0, count).Select(index => index < arguments.Length ? arguments[index] : new ExpressionResult(VelaType.Double, "0d")).ToArray();
            foreach (var value in values)
            {
                if (!value.Type.IsNumeric)
                {
                    Report("VEL3002", call.Span, $"Core function 'math.{operation.Text}' requires numeric arguments.");
                }
            }

            var operands = values.Select(value => ConvertNumeric(VelaType.Double, value, call)).ToArray();
            if (EmitRealFunction(operation.Text, VelaType.Double, operands, SourceLocationCode(call)) is { } root)
            {
                return root;
            }

            return new ExpressionResult(VelaType.Double, $"VelaMath.{MathMethod(operation.Text)}({string.Join(", ", operands.Select(static value => value.Code))}, {SourceLocationCode(call)})");
        }

        var expectedCount = operation.Text == "abs" ? 1 : operation.Text is "min" or "max" ? 2 : operation.Text == "clamp" ? 3 : 0;
        if (expectedCount == 0)
        {
            return ReportUnknownCoreOperation(operation, "vela.core.math");
        }

        if (arguments.Length != expectedCount)
        {
            Report("VEL3006", call.Span, $"Core function 'math.{operation.Text}' expects {expectedCount} argument(s), but received {arguments.Length}.");
        }

        var resultType = arguments.Length == 0 ? VelaType.Int : arguments[0].Type;
        if (!resultType.IsNumeric)
        {
            Report("VEL3002", call.Span, $"Core function 'math.{operation.Text}' requires numeric arguments.");
        }

        var numericValues = Enumerable.Range(0, expectedCount).Select(index => index < arguments.Length ? arguments[index] : new ExpressionResult(resultType, DefaultValue(resultType))).ToArray();
        foreach (var value in numericValues)
        {
            EnsureAssignable(resultType, value.Type, call.Span);
        }

        var converted = numericValues.Select(value => Coerce(resultType, value, call)).ToArray();
        if (EmitRealFunction(operation.Text, resultType, converted, SourceLocationCode(call)) is { } real)
        {
            return real;
        }

        var codes = converted.Select(static value => value.Code).ToArray();
        if (operation.Text is "min" or "max" && resultType.IsSameAs(VelaType.Int) && ChoosesWithoutJump)
        {
            return ChosenNumber(operation.Text == "min", converted[0], converted[1]);
        }

        var method = operation.Text switch
        {
            "abs" => "Abs",
            "min" => "Min",
            "max" => "Max",
            _ => "Clamp"
        };
        if (method != "Abs" && !IsReal(resultType) && !resultType.IsSameAs(VelaType.Decimal))
        {
            RecordOperation(call, LoopWork.Chooses);
        }

        var location = method == "Clamp" || method == "Abs" && resultType.Name is "Int" or "Long"
            ? ", " + SourceLocationCode(call)
            : string.Empty;
        return new ExpressionResult(resultType, $"VelaMath.{method}({string.Join(", ", codes)}{location})")
        {
            Range = _optimize && HasRange(resultType) ? FunctionRange(operation.Text, converted) : null
        };
    }

    /// <summary>Emits a rounding, whose result has the type of the number.</summary>
    private ExpressionResult EmitRounding(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments)
    {
        var hasDecimals = operation.Text is "round" or "round_even";
        if (arguments.Length == 0 || arguments.Length > (hasDecimals ? 2 : 1))
        {
            Report("VEL3006", call.Span, $"Core function 'math.{operation.Text}' expects {(hasDecimals ? "1 or 2" : "1")} argument(s), but received {arguments.Length}.");
            return new ExpressionResult(VelaType.Unknown, "default");
        }

        var value = arguments[0];
        if (!IsReal(value.Type) && !value.Type.IsSameAs(VelaType.Decimal) && !value.Type.IsUnknown)
        {
            Report("VEL3002", call.Arguments[0].Span, $"Core function 'math.{operation.Text}' expects a Double, a Float or a Decimal, but received {value.Type}.",
                value.Type.IsNumeric ? "A whole number has no decimals. Convert it before the division that gives them, as in 'Double(total) / 3'." : "Pass a number with decimals.");
        }

        var method = MathMethod(operation.Text);
        if (arguments.Length == 1)
        {
            return EmitRealFunction(operation.Text, value.Type, arguments, SourceLocationCode(call)) ?? new ExpressionResult(value.Type, $"VelaMath.{method}({value.Code})");
        }

        EnsureAssignable(VelaType.Int, arguments[1].Type, call.Arguments[1].Span);
        return new ExpressionResult(value.Type, $"VelaMath.{method}({value.Code}, {CoerceCode(VelaType.Int, arguments[1], call.Arguments[1])}, {SourceLocationCode(call)})");
    }

    /// <summary>Returns the name in the runtime of a function such as <c>round_even</c>.</summary>
    private static string MathMethod(string function) =>
        function == "round_even" ? "RoundEven" : char.ToUpperInvariant(function[0]) + function[1..];

    private ExpressionResult EmitTimeCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments) => operation.Text switch
    {
        "utc_unix_milliseconds" => EmitCoreFunction(call, operation, arguments, VelaType.Long, [], _ => "VelaTime.UtcUnixMilliseconds()"),
        "monotonic_ticks" => EmitCoreFunction(call, operation, arguments, VelaType.Long, [], _ => "VelaTime.MonotonicTicks()"),
        "elapsed_milliseconds" => EmitLocatedFunction(call, operation, arguments, VelaType.Long, [VelaType.Long, VelaType.Long], values => $"VelaTime.ElapsedMilliseconds({values[0]}, {values[1]})"),
        "elapsed_microseconds" => EmitLocatedFunction(call, operation, arguments, VelaType.Long, [VelaType.Long, VelaType.Long], values => $"VelaTime.ElapsedMicroseconds({values[0]}, {values[1]})"),
        "now" => EmitCoreFunction(call, operation, arguments, VelaType.Instant, [], _ => "VelaInstant.Now()"),
        "parse" => EmitCoreFunction(call, operation, arguments, new VelaType("Option", [VelaType.Instant]), [VelaType.Text], values => $"VelaInstant.Parse({values[0]})"),
        "to_text" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Instant], values => $"{values[0]}.ToString()"),
        "format" => EmitLocatedFunction(call, operation, arguments, VelaType.Text, [VelaType.Instant, VelaType.Text, VelaType.Text], values => $"VelaCalendar.Format({values[0]}, {values[1]}, {values[2]})"),
        "add_milliseconds" => EmitLocatedFunction(call, operation, arguments, VelaType.Instant, [VelaType.Instant, VelaType.Long], values => $"{values[0]}.AddMilliseconds({values[1]})"),
        "add_seconds" => EmitLocatedFunction(call, operation, arguments, VelaType.Instant, [VelaType.Instant, VelaType.Long], values => $"{values[0]}.AddSeconds({values[1]})"),
        "add_days" => EmitLocatedFunction(call, operation, arguments, VelaType.Instant, [VelaType.Instant, VelaType.Long], values => $"{values[0]}.AddDays({values[1]})"),
        "milliseconds_between" => EmitCoreFunction(call, operation, arguments, VelaType.Long, [VelaType.Instant, VelaType.Instant], values => $"{values[0]}.MillisecondsTo({values[1]})"),
        "seconds_between" => EmitCoreFunction(call, operation, arguments, VelaType.Long, [VelaType.Instant, VelaType.Instant], values => $"{values[0]}.SecondsTo({values[1]})"),
        "from_unix_milliseconds" => EmitLocatedFunction(call, operation, arguments, VelaType.Instant, [VelaType.Long], values => $"VelaInstant.FromUnixMilliseconds({values[0]})"),
        "to_unix_milliseconds" => EmitCoreFunction(call, operation, arguments, VelaType.Long, [VelaType.Instant], values => $"{values[0]}.ToUnixMilliseconds()"),
        _ => ReportUnknownCoreOperation(operation, "vela.core.time")
    };

    private ExpressionResult EmitRandomCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments) => operation.Text switch
    {
        "next_int" => EmitCoreFunction(call, operation, arguments, VelaType.Int, [VelaType.Int, VelaType.Int], values => $"VelaRandom.NextInt({values[0]}, {values[1]}, {SourceLocationCode(call)})"),
        "next_double" => EmitCoreFunction(call, operation, arguments, VelaType.Double, [], _ => "VelaRandom.NextDouble()"),
        _ => ReportUnknownCoreOperation(operation, "vela.core.random")
    };

    private ExpressionResult EmitIoCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments) => operation.Text switch
    {
        "exists" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.Text], values => $"VelaIo.Exists({values[0]})"),
        "directory_exists" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.Text], values => $"VelaIo.DirectoryExists({values[0]})"),
        "read_text" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text], values => $"VelaIo.ReadText({values[0]}, {SourceLocationCode(call)})"),
        "write_text" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.Text, VelaType.Text], values => $"VelaIo.WriteText({values[0]}, {values[1]}, {SourceLocationCode(call)})"),
        "append_text" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.Text, VelaType.Text], values => $"VelaIo.AppendText({values[0]}, {values[1]}, {SourceLocationCode(call)})"),
        "read_lines" => EmitCoreFunction(call, operation, arguments, new VelaType("Array", [VelaType.Text]), [VelaType.Text], values => $"VelaIo.ReadLines({values[0]}, {SourceLocationCode(call)})"),
        "write_lines" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.Text, new VelaType("List", [VelaType.Text])], values => $"VelaIo.WriteLines({values[0]}, {values[1]}, {SourceLocationCode(call)})"),
        "delete_file" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.Text], values => $"VelaIo.DeleteFile({values[0]}, {SourceLocationCode(call)})"),
        "copy_file" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.Text, VelaType.Text, VelaType.Bool], values => $"VelaIo.CopyFile({values[0]}, {values[1]}, {values[2]}, {SourceLocationCode(call)})"),
        "move_file" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.Text, VelaType.Text, VelaType.Bool], values => $"VelaIo.MoveFile({values[0]}, {values[1]}, {values[2]}, {SourceLocationCode(call)})"),
        "file_size" => EmitCoreFunction(call, operation, arguments, VelaType.Long, [VelaType.Text], values => $"VelaIo.FileSize({values[0]}, {SourceLocationCode(call)})"),
        "create_directory" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.Text], values => $"VelaIo.CreateDirectory({values[0]}, {SourceLocationCode(call)})"),
        "delete_directory" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.Text, VelaType.Bool], values => $"VelaIo.DeleteDirectory({values[0]}, {values[1]}, {SourceLocationCode(call)})"),
        "list_files" => EmitCoreFunction(call, operation, arguments, new VelaType("Array", [VelaType.Text]), [VelaType.Text], values => $"VelaIo.ListFiles({values[0]}, {SourceLocationCode(call)})"),
        "list_directories" => EmitCoreFunction(call, operation, arguments, new VelaType("Array", [VelaType.Text]), [VelaType.Text], values => $"VelaIo.ListDirectories({values[0]}, {SourceLocationCode(call)})"),
        "combine" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text, VelaType.Text], values => $"VelaIo.Combine({values[0]}, {values[1]})"),
        "file_name" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text], values => $"VelaIo.FileName({values[0]})"),
        "extension" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text], values => $"VelaIo.Extension({values[0]})"),
        "full_path" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text], values => $"VelaIo.FullPath({values[0]}, {SourceLocationCode(call)})"),
        "temporary_file" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [], _ => $"VelaIo.TemporaryFile({SourceLocationCode(call)})"),
        "temporary_directory" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [], _ => $"VelaIo.TemporaryDirectory({SourceLocationCode(call)})"),
        "read_bytes" => EmitLocatedFunction(call, operation, arguments, VelaType.Bytes, [VelaType.Text], values => $"VelaIo.ReadBytes({values[0]})"),
        "write_bytes" => EmitLocatedFunction(call, operation, arguments, VelaType.Unit, [VelaType.Text, VelaType.Bytes], values => $"VelaIo.WriteBytes({values[0]}, {values[1]})"),
        "write_text_atomic" => EmitLocatedFunction(call, operation, arguments, VelaType.Unit, [VelaType.Text, VelaType.Text], values => $"VelaIo.WriteTextAtomic({values[0]}, {values[1]})"),
        "write_bytes_atomic" => EmitLocatedFunction(call, operation, arguments, VelaType.Unit, [VelaType.Text, VelaType.Bytes], values => $"VelaIo.WriteBytesAtomic({values[0]}, {values[1]})"),
        "child" => EmitLocatedFunction(call, operation, arguments, new VelaType("Option", [VelaType.Text]), [VelaType.Text, VelaType.Text], values => $"VelaIo.Child({values[0]}, {values[1]})"),
        "modified_at" => EmitLocatedFunction(call, operation, arguments, VelaType.Instant, [VelaType.Text], values => $"VelaIo.ModifiedAt({values[0]})"),
        "list_all_files" => EmitLocatedFunction(call, operation, arguments, new VelaType("Array", [VelaType.Text]), [VelaType.Text], values => $"VelaIo.ListAllFiles({values[0]})"),
        _ => ReportUnknownCoreOperation(operation, "vela.core.io")
    };

    private ExpressionResult EmitSystemCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments) => operation.Text switch
    {
        "exec" => EmitSystemExec(call, operation, arguments),
        "which" => EmitCoreFunction(call, operation, arguments, new VelaType("Option", [VelaType.Text]), [VelaType.Text], values => $"VelaSystem.Which({values[0]})"),
        "process_id" => EmitCoreFunction(call, operation, arguments, VelaType.Int, [], _ => "VelaSystem.ProcessId()"),
        "temporary_directory" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [], _ => "VelaSystem.TemporaryDirectory()"),
        _ => ReportUnknownCoreOperation(operation, "vela.core.system")
    };

    private ExpressionResult EmitSystemExec(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments)
    {
        var values = BindNamedCoreArguments(call, operation, arguments, SystemExecParameters);
        return new ExpressionResult(VelaType.ProcessResult, $"VelaSystem.Exec({values[0]}, {values[1]}, {values[2]}, {values[3]}, {SourceLocationCode(call)})");
    }

    private ExpressionResult EmitConsoleCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments) => operation.Text switch
    {
        "write" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.Text], values => $"VelaConsole.Write({values[0]})"),
        "write_line" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.Text], values => $"VelaConsole.WriteLine({(arguments is [{ Line: { } line }] ? line : values[0])})"),
        "write_error" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.Text], values => $"VelaConsole.WriteError({values[0]})"),
        "write_error_line" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.Text], values => $"VelaConsole.WriteErrorLine({values[0]})"),
        "is_output_redirected" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [], _ => "VelaConsole.IsOutputRedirected()"),
        "supports_color" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [], _ => "VelaConsole.SupportsColor()"),
        "read_line" => EmitLocatedFunction(call, operation, arguments, new VelaType("Option", [VelaType.Text]), [VelaType.Text], values => $"VelaConsole.ReadLine({values[0]})"),
        "read_password" => EmitLocatedFunction(call, operation, arguments, new VelaType("Option", [VelaType.Text]), [VelaType.Text], values => $"VelaConsole.ReadPassword({values[0]})"),
        "read_all" => EmitLocatedFunction(call, operation, arguments, VelaType.Text, [], _ => "VelaConsole.ReadAll()"),
        _ => ReportUnknownCoreOperation(operation, "vela.core.console")
    };

    private ExpressionResult EmitGuiCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments) => operation.Text switch
    {
        "show_message" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.Text, VelaType.Text], values => $"VelaGui.ShowMessage({values[0]}, {values[1]})"),
        "prompt" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text, VelaType.Text, VelaType.Text], values => $"VelaGui.Prompt({values[0]}, {values[1]}, {values[2]})"),
        "run_hello_form" => EmitCoreFunction(
            call,
            operation,
            arguments,
            VelaType.Int,
            [VelaType.Text, VelaType.Text, VelaType.Text, VelaType.Text, VelaType.Text],
            values => $"VelaGui.RunHelloForm({values[0]}, {values[1]}, {values[2]}, {values[3]}, {values[4]})"),
        "run_counter_app" => EmitCoreFunction(
            call,
            operation,
            arguments,
            VelaType.Int,
            [VelaType.Text, VelaType.Text, VelaType.Int],
            values => $"VelaGui.RunCounterApp({values[0]}, {values[1]}, {values[2]})"),
        "create_form" => EmitCoreFunction(call, operation, arguments, VelaType.GuiForm, [VelaType.Text, VelaType.Int, VelaType.Int], values => $"VelaGuiComponents.CreateForm({values[0]}, {values[1]}, {values[2]})"),
        "add_label" => EmitCoreFunction(call, operation, arguments, VelaType.GuiControl, [VelaType.GuiForm, VelaType.Text, VelaType.Int, VelaType.Int], values => $"VelaGuiComponents.AddLabel({values[0]}, {values[1]}, {values[2]}, {values[3]})"),
        "add_button" => EmitCoreFunction(call, operation, arguments, VelaType.GuiControl, [VelaType.GuiForm, VelaType.Text, VelaType.Int, VelaType.Int, VelaType.Int, VelaType.Int], values => $"VelaGuiComponents.AddButton({values[0]}, {values[1]}, {values[2]}, {values[3]}, {values[4]}, {values[5]})"),
        "add_textbox" => EmitCoreFunction(call, operation, arguments, VelaType.GuiControl, [VelaType.GuiForm, VelaType.Text, VelaType.Int, VelaType.Int, VelaType.Int, VelaType.Int], values => $"VelaGuiComponents.AddTextBox({values[0]}, {values[1]}, {values[2]}, {values[3]}, {values[4]}, {values[5]})"),
        "show" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiForm], values => $"VelaGuiComponents.Show({values[0]})"),
        "show_owned" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiForm, VelaType.GuiForm], values => $"VelaGuiComponents.ShowOwned({values[0]}, {values[1]})"),
        "process_events" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiForm], values => $"VelaGuiComponents.ProcessEvents({values[0]})"),
        "is_open" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.GuiForm], values => $"VelaGuiComponents.IsOpen({values[0]})"),
        "close" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiForm], values => $"VelaGuiComponents.Close({values[0]})"),
        "set_text" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl, VelaType.Text], values => $"VelaGuiComponents.SetText({values[0]}, {values[1]})"),
        "get_text" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.GuiControl], values => $"VelaGuiComponents.GetText({values[0]})"),
        "was_clicked" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.GuiControl], values => $"VelaGuiComponents.WasClicked({values[0]})"),
        "on_click" => EmitGuiCallback(call, arguments, "on_click", CreateFunctionType([], VelaType.Unit), "OnClick"),
        "on_text_changed" => EmitGuiCallback(call, arguments, "on_text_changed", CreateFunctionType([VelaType.Text], VelaType.Unit), "OnTextChanged"),
        "on_checked_changed" => EmitGuiCallback(call, arguments, "on_checked_changed", CreateFunctionType([VelaType.Bool], VelaType.Unit), "OnCheckedChanged"),
        "on_value_changed" => EmitGuiCallback(call, arguments, "on_value_changed", CreateFunctionType([VelaType.Int], VelaType.Unit), "OnValueChanged"),
        "run" => EmitCoreFunction(call, operation, arguments, VelaType.Int, [VelaType.GuiForm], values => $"VelaGuiComponents.Run({values[0]})"),
        "create_form_layout" => EmitCoreFunction(call, operation, arguments, VelaType.GuiForm, [VelaType.Text, VelaType.Int, VelaType.Int, VelaType.Text], values => $"VelaGuiComponents.CreateFormLayout({values[0]}, {values[1]}, {values[2]}, {values[3]})"),
        "add_checkbox" => EmitCoreFunction(call, operation, arguments, VelaType.GuiControl, [VelaType.GuiForm, VelaType.Text, VelaType.Int, VelaType.Int], values => $"VelaGuiComponents.AddCheckBox({values[0]}, {values[1]}, {values[2]}, {values[3]})"),
        "add_progress" => EmitCoreFunction(call, operation, arguments, VelaType.GuiControl, [VelaType.GuiForm, VelaType.Int, VelaType.Int, VelaType.Int, VelaType.Int], values => $"VelaGuiComponents.AddProgress({values[0]}, {values[1]}, {values[2]}, {values[3]}, {values[4]})"),
        "add_combo" => EmitCoreFunction(call, operation, arguments, VelaType.GuiControl, [VelaType.GuiForm, VelaType.Int, VelaType.Int, VelaType.Int, VelaType.Int], values => $"VelaGuiComponents.AddComboBox({values[0]}, {values[1]}, {values[2]}, {values[3]}, {values[4]})"),
        "add_list" => EmitCoreFunction(call, operation, arguments, VelaType.GuiControl, [VelaType.GuiForm, VelaType.Int, VelaType.Int, VelaType.Int, VelaType.Int], values => $"VelaGuiComponents.AddList({values[0]}, {values[1]}, {values[2]}, {values[3]}, {values[4]})"),
        "add_grid" => EmitCoreFunction(call, operation, arguments, VelaType.GuiControl, [VelaType.GuiForm, VelaType.Int, VelaType.Int, VelaType.Int, VelaType.Int], values => $"VelaGuiComponents.AddGrid({values[0]}, {values[1]}, {values[2]}, {values[3]}, {values[4]})"),
        "add_slider" => EmitCoreFunction(call, operation, arguments, VelaType.GuiControl, [VelaType.GuiForm, VelaType.Int, VelaType.Int, VelaType.Int, VelaType.Int, VelaType.Int, VelaType.Int, VelaType.Int], values => $"VelaGuiComponents.AddSlider({values[0]}, {values[1]}, {values[2]}, {values[3]}, {values[4]}, {values[5]}, {values[6]}, {values[7]})"),
        "add_textarea" => EmitCoreFunction(call, operation, arguments, VelaType.GuiControl, [VelaType.GuiForm, VelaType.Text, VelaType.Int, VelaType.Int, VelaType.Int, VelaType.Int], values => $"VelaGuiComponents.AddTextArea({values[0]}, {values[1]}, {values[2]}, {values[3]}, {values[4]}, {values[5]})"),
        "add_numeric" => EmitCoreFunction(call, operation, arguments, VelaType.GuiControl, [VelaType.GuiForm, VelaType.Int, VelaType.Int, VelaType.Int, VelaType.Int, VelaType.Int, VelaType.Int, VelaType.Int], values => $"VelaGuiComponents.AddNumeric({values[0]}, {values[1]}, {values[2]}, {values[3]}, {values[4]}, {values[5]}, {values[6]}, {values[7]})"),
        "add_radio" => EmitCoreFunction(call, operation, arguments, VelaType.GuiControl, [VelaType.GuiForm, VelaType.Text, VelaType.Int, VelaType.Int], values => $"VelaGuiComponents.AddRadio({values[0]}, {values[1]}, {values[2]}, {values[3]})"),
        "add_separator" => EmitCoreFunction(call, operation, arguments, VelaType.GuiControl, [VelaType.GuiForm, VelaType.Int, VelaType.Int, VelaType.Int], values => $"VelaGuiComponents.AddSeparator({values[0]}, {values[1]}, {values[2]}, {values[3]})"),
        "get_value" => EmitCoreFunction(call, operation, arguments, VelaType.Int, [VelaType.GuiControl], values => $"VelaGuiComponents.GetValue({values[0]})"),
        "set_value" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl, VelaType.Int], values => $"VelaGuiComponents.SetValue({values[0]}, {values[1]})"),
        "add_menu_item" => EmitGuiCallback(call, arguments, "add_menu_item", CreateFunctionType([], VelaType.Unit), "AddMenuItem", formFirst: true),
        "open_file" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.GuiForm, VelaType.Text], values => $"VelaGuiComponents.OpenFile({values[0]}, {values[1]})"),
        "save_file" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.GuiForm, VelaType.Text, VelaType.Text], values => $"VelaGuiComponents.SaveFile({values[0]}, {values[1]}, {values[2]})"),
        "combo_add" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl, VelaType.Text], values => $"VelaGuiComponents.ComboAdd({values[0]}, {values[1]})"),
        "combo_selected" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.GuiControl], values => $"VelaGuiComponents.ComboSelected({values[0]})"),
        "list_add" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl, VelaType.Text], values => $"VelaGuiComponents.ListAdd({values[0]}, {values[1]})"),
        "list_clear" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl], values => $"VelaGuiComponents.ListClear({values[0]})"),
        "list_selected" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.GuiControl], values => $"VelaGuiComponents.ListSelected({values[0]})"),
        "grid_add_row" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl, VelaType.Text], values => $"VelaGuiComponents.GridAddRow({values[0]}, {values[1]})"),
        "grid_clear" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl], values => $"VelaGuiComponents.GridClear({values[0]})"),
        "is_checked" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.GuiControl], values => $"VelaGuiComponents.IsChecked({values[0]})"),
        "set_checked" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl, VelaType.Bool], values => $"VelaGuiComponents.SetChecked({values[0]}, {values[1]})"),
        "set_progress" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl, VelaType.Int], values => $"VelaGuiComponents.SetProgress({values[0]}, {values[1]})"),
        "set_enabled" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl, VelaType.Bool], values => $"VelaGuiComponents.SetEnabled({values[0]}, {values[1]})"),
        "set_visible" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl, VelaType.Bool], values => $"VelaGuiComponents.SetVisible({values[0]}, {values[1]})"),
        "add_panel" => EmitCoreFunction(call, operation, arguments, VelaType.GuiControl, [VelaType.GuiForm, VelaType.Text, VelaType.Int, VelaType.Int, VelaType.Int, VelaType.Int, VelaType.Int], values => $"VelaGuiComponents.AddPanel({string.Join(", ", values)})"),
        "add_groupbox" => EmitCoreFunction(call, operation, arguments, VelaType.GuiControl, [VelaType.GuiForm, VelaType.Text, VelaType.Int, VelaType.Int, VelaType.Int, VelaType.Int], values => $"VelaGuiComponents.AddGroupBox({string.Join(", ", values)})"),
        "add_tabs" => EmitCoreFunction(call, operation, arguments, VelaType.GuiControl, [VelaType.GuiForm, VelaType.Int, VelaType.Int, VelaType.Int, VelaType.Int], values => $"VelaGuiComponents.AddTabs({string.Join(", ", values)})"),
        "add_tree" => EmitCoreFunction(call, operation, arguments, VelaType.GuiControl, [VelaType.GuiForm, VelaType.Int, VelaType.Int, VelaType.Int, VelaType.Int], values => $"VelaGuiComponents.AddTree({string.Join(", ", values)})"),
        "add_timer" => EmitCoreFunction(call, operation, arguments, VelaType.GuiControl, [VelaType.GuiForm, VelaType.Int], values => $"VelaGuiComponents.AddTimer({values[0]}, {values[1]})"),
        "panel_add" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl, VelaType.GuiControl], values => $"VelaGuiComponents.PanelAdd({values[0]}, {values[1]})"),
        "set_dock" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl, VelaType.Text], values => $"VelaGuiComponents.SetDock({values[0]}, {values[1]})"),
        "tabs_add" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl, VelaType.Text, VelaType.GuiControl], values => $"VelaGuiComponents.TabsAdd({values[0]}, {values[1]}, {values[2]})"),
        "tabs_selected" => EmitCoreFunction(call, operation, arguments, VelaType.Int, [VelaType.GuiControl], values => $"VelaGuiComponents.TabsSelected({values[0]})"),
        "tabs_select" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.GuiControl, VelaType.Int], values => $"VelaGuiComponents.TabsSelect({values[0]}, {values[1]})"),
        "on_tab_changed" => EmitGuiCallback(call, arguments, "on_tab_changed", CreateFunctionType([VelaType.Int], VelaType.Unit), "OnTabChanged"),
        "tree_add" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl, VelaType.Text], values => $"VelaGuiComponents.TreeAdd({values[0]}, {values[1]})"),
        "tree_remove" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.GuiControl, VelaType.Text], values => $"VelaGuiComponents.TreeRemove({values[0]}, {values[1]})"),
        "tree_expand" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.GuiControl, VelaType.Text], values => $"VelaGuiComponents.TreeExpand({values[0]}, {values[1]})"),
        "tree_select" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.GuiControl, VelaType.Text], values => $"VelaGuiComponents.TreeSelect({values[0]}, {values[1]})"),
        "tree_selected" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.GuiControl], values => $"VelaGuiComponents.TreeSelected({values[0]})"),
        "tree_clear" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl], values => $"VelaGuiComponents.TreeClear({values[0]})"),
        "on_tree_selected" => EmitGuiCallback(call, arguments, "on_tree_selected", CreateFunctionType([VelaType.Text], VelaType.Unit), "OnTreeSelected"),
        "on_timer_tick" => EmitGuiCallback(call, arguments, "on_timer_tick", CreateFunctionType([], VelaType.Unit), "OnTimerTick"),
        "timer_start" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl], values => $"VelaGuiComponents.TimerStart({values[0]})"),
        "timer_stop" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl], values => $"VelaGuiComponents.TimerStop({values[0]})"),
        "timer_is_running" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.GuiControl], values => $"VelaGuiComponents.TimerIsRunning({values[0]})"),
        "timer_set_interval" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl, VelaType.Int], values => $"VelaGuiComponents.TimerSetInterval({values[0]}, {values[1]})"),
        "open_folder" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.GuiForm, VelaType.Text], values => $"VelaGuiComponents.OpenFolder({values[0]}, {values[1]})"),
        "confirm" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.GuiForm, VelaType.Text, VelaType.Text], values => $"VelaGuiComponents.Confirm({values[0]}, {values[1]}, {values[2]})"),
        "clipboard_set" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiForm, VelaType.Text], values => $"VelaGuiComponents.ClipboardSet({values[0]}, {values[1]})"),
        "clipboard_get" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.GuiForm], values => $"VelaGuiComponents.ClipboardGet({values[0]})"),
        "invoke" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiForm, CreateFunctionType([], VelaType.Unit)], values => $"VelaGuiComponents.Invoke({values[0]}, {values[1]})"),
        "begin_invoke" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiForm, CreateFunctionType([], VelaType.Unit)], values => $"VelaGuiComponents.BeginInvoke({values[0]}, {values[1]})"),
        "focus" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl], values => $"VelaGuiComponents.Focus({values[0]})"),
        "set_tooltip" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl, VelaType.Text], values => $"VelaGuiComponents.SetToolTip({values[0]}, {values[1]})"),
        "set_bounds" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl, VelaType.Int, VelaType.Int, VelaType.Int, VelaType.Int], values => $"VelaGuiComponents.SetBounds({string.Join(", ", values)})"),
        "set_margin" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl, VelaType.Int, VelaType.Int, VelaType.Int, VelaType.Int], values => $"VelaGuiComponents.SetMargin({string.Join(", ", values)})"),
        "set_font_size" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl, VelaType.Int], values => $"VelaGuiComponents.SetFontSize({values[0]}, {values[1]})"),
        "set_foreground" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl, VelaType.Text], values => $"VelaGuiComponents.SetForeground({values[0]}, {values[1]})"),
        "set_background" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.GuiControl, VelaType.Text], values => $"VelaGuiComponents.SetBackground({values[0]}, {values[1]})"),
        _ => ReportUnknownCoreOperation(operation, "vela.core.gui")
    };

    private ExpressionResult EmitHttpCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments) => operation.Text switch
    {
        "controller" => EmitController(call, operation, arguments),
        "use_jwt" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.HttpServer, VelaType.Text, VelaType.Text, VelaType.Text], v => $"{v[0]}.UseJwt({v[1]}, {v[2]}, {v[3]})"),
        "use_jwt_keys" => EmitCoreFunction(call, operation, arguments, VelaType.Unit,
            [VelaType.HttpServer, VelaType.Text, VelaType.Text, CreateFunctionType([], VelaType.Text)], v => $"{v[0]}.UseJwtKeys({v[1]}, {v[2]}, {v[3]})"),
        "use_jwt_public_keys" => EmitCoreFunction(call, operation, arguments, VelaType.Unit,
            [VelaType.HttpServer, VelaType.Text, VelaType.Text, CreateFunctionType([], VelaType.Text)], v => $"{v[0]}.UseJwtPublicKeys({v[1]}, {v[2]}, {v[3]})"),
        "issue_token" => EmitCoreFunction(call, operation, arguments, VelaType.Text,
            arguments.Length == 5
                ? [VelaType.HttpServer, VelaType.Text, new VelaType("List", [VelaType.Text]), VelaType.Int, new VelaType("HashMap", [VelaType.Text, VelaType.Text])]
                : [VelaType.HttpServer, VelaType.Text, new VelaType("List", [VelaType.Text]), VelaType.Int],
            v => $"{v[0]}.IssueToken({string.Join(", ", v.Skip(1))}, sourceLocation: {SourceLocationCode(call)})"),
        "claim" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.HttpRequest, VelaType.Text], v => $"{v[0]}.Claim({v[1]})"),
        "has_role" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.HttpRequest, VelaType.Text], v => $"{v[0]}.HasRole({v[1]})"),
        "allow_origin" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.HttpServer, VelaType.Text], v => $"{v[0]}.AllowOrigin({v[1]})"),
        "rate_limit" when arguments.Length == 4 => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.HttpServer, VelaType.Int, VelaType.Int, VelaType.Text], v => $"{v[0]}.LimitRequests({v[1]}, {v[2]}, {v[3]})"),
        "rate_limit" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.HttpServer, VelaType.Int, VelaType.Int], v => $"{v[0]}.LimitRequests({v[1]}, {v[2]})"),
        "trust_proxy" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.HttpServer, VelaType.Text], v => $"{v[0]}.TrustProxy({v[1]})"),
        "use_security_headers" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.HttpServer], v => $"{v[0]}.UseSecurityHeaders()"),
        "use_tls" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.HttpServer, VelaType.Text, VelaType.Text], v => $"{v[0]}.UseTls({v[1]}, {v[2]})"),
        "use_logging" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.HttpServer], v => $"{v[0]}.UseLogging()"),
        "health" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.HttpServer, CreateFunctionType([], VelaType.Bool)], v => $"{v[0]}.Health({v[1]})"),
        "websocket" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.HttpServer, VelaType.Text, CreateFunctionType([VelaType.Text], VelaType.Text)], v => $"{v[0]}.WebSocket({v[1]}, {v[2]})"),
        "middleware_async" => EmitCoreFunction(call, operation, arguments, VelaType.Unit,
            [VelaType.HttpServer, CreateFunctionType([VelaType.HttpRequest], new VelaType("Future", [new VelaType("Option", [VelaType.HttpResponse])]))],
            v => $"{v[0]}.MiddlewareAsync({v[1]})"),
        "middleware" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.HttpServer, CreateFunctionType([VelaType.HttpRequest], new VelaType("Option", [VelaType.HttpResponse]))], v => $"{v[0]}.Middleware({v[1]})"),
        "route_async" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.HttpServer, VelaType.Text, VelaType.Text, CreateFunctionType([VelaType.HttpRequest], new VelaType("Future", [VelaType.HttpResponse]))], v => $"{v[0]}.RouteAsync({v[1]}, {v[2]}, {v[3]})"),
        "route" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.HttpServer, VelaType.Text, VelaType.Text, CreateFunctionType([VelaType.HttpRequest], VelaType.HttpResponse)], values => $"{values[0]}.Route({values[1]}, {values[2]}, {values[3]})"),
        "response" => EmitLocatedFunction(call, operation, arguments, VelaType.HttpResponse, [VelaType.Int, VelaType.Text], values => $"VelaHttpResults.Response({values[0]}, {values[1]})"),
        "created" => EmitLocatedFunction(call, operation, arguments, VelaType.HttpResponse, [VelaType.Text, VelaType.Text], values => $"VelaHttpResults.Created({values[0]}, {values[1]})"),
        "with_header" => EmitLocatedFunction(call, operation, arguments, VelaType.HttpResponse, [VelaType.HttpResponse, VelaType.Text, VelaType.Text], values => $"VelaHttpResults.WithHeader({values[0]}, {values[1]}, {values[2]})"),
        "add_header" => EmitLocatedFunction(call, operation, arguments, VelaType.Text, [VelaType.Text, VelaType.Text, VelaType.Text], values => $"VelaHttpClient.AddHeader({values[0]}, {values[1]}, {values[2]})"),
        "contract" => EmitHttpContract(call, operation, arguments),
        "describe_query" => EmitHttpQuery(call, operation, arguments),
        "describe_query_int" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.HttpServer, VelaType.Text, VelaType.Text, VelaType.Text, VelaType.Int, VelaType.Int, VelaType.Int], values => $"{values[0]}.DescribeQueryInt({string.Join(", ", values.Skip(1))})"),
        "param" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.HttpRequest, VelaType.Text], values => $"{values[0]}.Param({values[1]})"),
        "query" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.HttpRequest, VelaType.Text], values => $"{values[0]}.Query({values[1]})"),
        "header" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.HttpRequest, VelaType.Text], values => $"{values[0]}.Header({values[1]})"),
        "param_int" => EmitCoreFunction(call, operation, arguments, new VelaType("Option", [VelaType.Int]), [VelaType.HttpRequest, VelaType.Text], values => $"{values[0]}.ParamInt({values[1]})"),
        "query_int" => EmitCoreFunction(call, operation, arguments, new VelaType("Option", [VelaType.Int]), [VelaType.HttpRequest, VelaType.Text], values => $"{values[0]}.QueryInt({values[1]})"),
        "create_server" => EmitLocatedFunction(call, operation, arguments, VelaType.HttpServer, [VelaType.Text, VelaType.Int], values => $"VelaHttp.CreateServer({values[0]}, {values[1]})"),
        "get" => EmitHttpRouteCallback(call, arguments, "get", CreateFunctionType([], VelaType.Text), "Get"),
        "post" => EmitHttpRouteCallback(call, arguments, "post", CreateFunctionType([VelaType.Text], VelaType.Text), "Post"),
        "put" => EmitHttpRouteCallback(call, arguments, "put", CreateFunctionType([VelaType.Text], VelaType.Text), "Put"),
        "delete" => EmitHttpRouteCallback(call, arguments, "delete", CreateFunctionType([], VelaType.Text), "Delete"),
        "get_with_headers" => EmitHttpRouteCallback(call, arguments, "get_with_headers", CreateFunctionType([VelaType.Text, VelaType.Text], VelaType.Text), "GetWithHeaders"),
        "post_with_headers" => EmitHttpRouteCallback(call, arguments, "post_with_headers", CreateFunctionType([VelaType.Text, VelaType.Text], VelaType.Text), "PostWithHeaders"),
        "put_with_headers" => EmitHttpRouteCallback(call, arguments, "put_with_headers", CreateFunctionType([VelaType.Text, VelaType.Text], VelaType.Text), "PutWithHeaders"),
        "delete_with_headers" => EmitHttpRouteCallback(call, arguments, "delete_with_headers", CreateFunctionType([VelaType.Text, VelaType.Text], VelaType.Text), "DeleteWithHeaders"),
        "use_swagger" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.HttpServer, VelaType.Text, VelaType.Text, VelaType.Text], values => $"VelaHttp.UseSwagger({string.Join(", ", values.Take(4))})"),
        "describe" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.HttpServer, VelaType.Text, VelaType.Text, VelaType.Text, VelaType.Text, VelaType.Text, VelaType.Text, VelaType.Text, VelaType.Bool], values => $"VelaHttp.DescribeRoute({string.Join(", ", values)})"),
        "start" => EmitCoreFunction(call, operation, arguments, VelaType.Int, [VelaType.HttpServer], values => $"VelaHttp.Start({values[0]})"),
        "run" => EmitCoreFunction(call, operation, arguments, VelaType.Int, [VelaType.HttpServer], values => $"VelaHttp.Run({values[0]})"),
        "stop" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.HttpServer], values => $"VelaHttp.Stop({values[0]})"),
        "set_max_body" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.HttpServer, VelaType.Int], values => $"VelaHttp.SetMaxBody({values[0]}, {values[1]})"),
        "set_concurrency" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.HttpServer, VelaType.Int],
            values => $"{values[0]}.SetConcurrency({values[1]})"),
        "cached_get" => EmitCoreFunction(call, operation, arguments, VelaType.Unit,
            [VelaType.HttpServer, VelaType.Text, VelaType.Int, CreateFunctionType([], VelaType.Text)],
            values => $"{values[0]}.CachedGet({values[1]}, {values[2]}, {values[3]})"),
        "client_get" => EmitLocatedFunction(call, operation, arguments, VelaType.Text, [VelaType.Text, VelaType.Int, VelaType.Text], values => $"VelaHttp.ClientGet({values[0]}, {values[1]}, {values[2]})"),
        "client_post" => EmitLocatedFunction(call, operation, arguments, VelaType.Text, [VelaType.Text, VelaType.Int, VelaType.Text, VelaType.Text], values => $"VelaHttp.ClientPost({values[0]}, {values[1]}, {values[2]}, {values[3]})"),
        "request_get" => EmitLocatedFunction(call, operation, arguments, VelaType.Text, [VelaType.Text, VelaType.Int], values => $"VelaHttpClient.Get({values[0]}, {values[1]})"),
        "request_post" => EmitLocatedFunction(call, operation, arguments, VelaType.Text, [VelaType.Text, VelaType.Text, VelaType.Text, VelaType.Int], values => $"VelaHttpClient.Post({values[0]}, {values[1]}, {values[2]}, {values[3]})"),
        "request_send" => EmitLocatedFunction(call, operation, arguments, VelaType.HttpResponse, [VelaType.Text, VelaType.Text, VelaType.Text, VelaType.Text, VelaType.Int, VelaType.Int], values => $"VelaHttpClient.Send({values[0]}, {values[1]}, {values[2]}, {values[3]}, {values[4]}, {values[5]})"),
        "request_get_detailed" => EmitLocatedFunction(call, operation, arguments, VelaType.HttpResponse, [VelaType.Text, VelaType.Text, VelaType.Int], values => $"VelaHttpClient.Send(\"GET\", {values[0]}, null, {values[1]}, {values[2]}, 10)"),
        "request_post_detailed" => EmitLocatedFunction(call, operation, arguments, VelaType.HttpResponse, [VelaType.Text, VelaType.Text, VelaType.Text, VelaType.Int], values => $"VelaHttpClient.Send(\"POST\", {values[0]}, {values[1]}, {values[2]}, {values[3]}, 10)"),
        "request_stream" => EmitLocatedFunction(call, operation, arguments, VelaType.HttpStream, [VelaType.Text, VelaType.Text, VelaType.Int], values => $"VelaHttpClient.OpenStream({values[0]}, {values[1]}, {values[2]}, 10)"),
        "stream_read" => EmitLocatedFunction(call, operation, arguments, VelaType.Text, [VelaType.HttpStream, VelaType.Int], values => $"{values[0]}.ReadText({values[1]})"),
        "stream_close" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.HttpStream], values => $"{values[0]}.Dispose()"),
        "request_get_async" => EmitLocatedFunction(call, operation, arguments, new VelaType("Future", [VelaType.Text]),
            [VelaType.Text, VelaType.Int, VelaType.Cancellation], v => $"VelaHttpClient.GetAsync({string.Join(", ", v)})"),
        "request_post_async" => EmitLocatedFunction(call, operation, arguments, new VelaType("Future", [VelaType.Text]),
            [VelaType.Text, VelaType.Text, VelaType.Text, VelaType.Int, VelaType.Cancellation], v => $"VelaHttpClient.PostAsync({string.Join(", ", v)})"),
        "request_send_async" => EmitLocatedFunction(call, operation, arguments, new VelaType("Future", [VelaType.HttpResponse]),
            [VelaType.Text, VelaType.Text, VelaType.Text, VelaType.Text, VelaType.Int, VelaType.Int, VelaType.Cancellation],
            v => $"VelaHttpClient.SendAsync({string.Join(", ", v)})"),
        "request_get_detailed_async" => EmitLocatedFunction(call, operation, arguments, new VelaType("Future", [VelaType.HttpResponse]),
            [VelaType.Text, VelaType.Text, VelaType.Int, VelaType.Cancellation],
            v => $"VelaHttpClient.SendAsync(\"GET\", {v[0]}, null, {v[1]}, {v[2]}, 10, {v[3]})"),
        "request_post_detailed_async" => EmitLocatedFunction(call, operation, arguments, new VelaType("Future", [VelaType.HttpResponse]),
            [VelaType.Text, VelaType.Text, VelaType.Text, VelaType.Int, VelaType.Cancellation],
            v => $"VelaHttpClient.SendAsync(\"POST\", {v[0]}, {v[1]}, {v[2]}, {v[3]}, 10, {v[4]})"),
        "request_stream_async" => EmitLocatedFunction(call, operation, arguments, new VelaType("Future", [VelaType.HttpStream]),
            [VelaType.Text, VelaType.Text, VelaType.Int, VelaType.Cancellation],
            v => $"VelaHttpClient.OpenStreamAsync({v[0]}, {v[1]}, {v[2]}, 10, {v[3]})"),
        "stream_read_async" => EmitLocatedFunction(call, operation, arguments, new VelaType("Future", [VelaType.Text]),
            [VelaType.HttpStream, VelaType.Int, VelaType.Cancellation], v => $"{v[0]}.ReadTextAsync({v[1]}, {v[2]})"),
        _ => ReportUnknownCoreOperation(operation, "vela.core.http")
    };

    private ExpressionResult EmitHttpRouteCallback(
        CallExpressionSyntax call,
        ExpressionResult[] arguments,
        string operationName,
        VelaType expectedHandler,
        string runtimeMethod)
    {
        if (arguments.Length != 3)
        {
            Report("VEL3006", call.Span, $"Core function 'http.{operationName}' expects 3 argument(s), but received {arguments.Length}.");
        }

        var server = arguments.Length > 0 ? arguments[0] : new ExpressionResult(VelaType.HttpServer, "default!");
        var path = arguments.Length > 1 ? arguments[1] : new ExpressionResult(VelaType.Text, "\"\"");
        var handler = arguments.Length > 2 ? arguments[2] : new ExpressionResult(expectedHandler, "null!");
        if (!server.Type.IsSameAs(VelaType.HttpServer) && !server.Type.IsUnknown)
        {
            Report("VEL3002", call.Span, $"Core function 'http.{operationName}' expects HttpServer for argument 1.");
        }

        if (!path.Type.IsSameAs(VelaType.Text) && !path.Type.IsUnknown)
        {
            Report("VEL3002", call.Span, $"Core function 'http.{operationName}' expects Text for argument 2.");
        }

        if (!handler.Type.IsSameAs(expectedHandler) && !handler.Type.IsUnknown)
        {
            Report("VEL3002", call.Span, $"Core function 'http.{operationName}' expects {expectedHandler}, but received '{handler.Type}'.");
        }

        return new ExpressionResult(VelaType.Unit, $"VelaHttp.{runtimeMethod}({server.Code}.At({SourceLocationCode(call)}), {path.Code}, {handler.Code})");
    }

    private ExpressionResult EmitGraphqlFieldCallback(
        CallExpressionSyntax call,
        ExpressionResult[] arguments,
        string operationName,
        VelaType expectedHandler,
        string runtimeMethod)
    {
        if (arguments.Length != 3)
        {
            Report("VEL3006", call.Span, $"Core function 'graphql.{operationName}' expects 3 argument(s), but received {arguments.Length}.");
        }

        var schema = arguments.Length > 0 ? arguments[0] : new ExpressionResult(VelaType.GraphqlSchema, "default!");
        var name = arguments.Length > 1 ? arguments[1] : new ExpressionResult(VelaType.Text, "\"\"");
        var handler = arguments.Length > 2 ? arguments[2] : new ExpressionResult(expectedHandler, "null!");
        if (!schema.Type.IsSameAs(VelaType.GraphqlSchema) && !schema.Type.IsUnknown)
        {
            Report("VEL3002", call.Span, $"Core function 'graphql.{operationName}' expects GraphqlSchema for argument 1.");
        }

        if (!name.Type.IsSameAs(VelaType.Text) && !name.Type.IsUnknown)
        {
            Report("VEL3002", call.Span, $"Core function 'graphql.{operationName}' expects Text for argument 2.");
        }

        if (!handler.Type.IsSameAs(expectedHandler) && !handler.Type.IsUnknown)
        {
            Report("VEL3002", call.Span, $"Core function 'graphql.{operationName}' expects {expectedHandler}, but received '{handler.Type}'.");
        }

        return new ExpressionResult(VelaType.Unit, $"VelaGraphql.{runtimeMethod}({schema.Code}.At({SourceLocationCode(call)}), {name.Code}, {handler.Code})");
    }

    private ExpressionResult EmitGrpcMapCallback(CallExpressionSyntax call, ExpressionResult[] arguments)
    {
        var expectedHandler = CreateFunctionType([VelaType.Text], VelaType.Text);
        if (arguments.Length != 3)
        {
            Report("VEL3006", call.Span, $"Core function 'grpc.map' expects 3 argument(s), but received {arguments.Length}.");
        }

        var server = arguments.Length > 0 ? arguments[0] : new ExpressionResult(VelaType.GrpcServer, "default!");
        var method = arguments.Length > 1 ? arguments[1] : new ExpressionResult(VelaType.Text, "\"\"");
        var handler = arguments.Length > 2 ? arguments[2] : new ExpressionResult(expectedHandler, "null!");
        if (!server.Type.IsSameAs(VelaType.GrpcServer) && !server.Type.IsUnknown)
        {
            Report("VEL3002", call.Span, "Core function 'grpc.map' expects GrpcServer for argument 1.");
        }

        if (!method.Type.IsSameAs(VelaType.Text) && !method.Type.IsUnknown)
        {
            Report("VEL3002", call.Span, "Core function 'grpc.map' expects Text for argument 2.");
        }

        if (!handler.Type.IsSameAs(expectedHandler) && !handler.Type.IsUnknown)
        {
            Report("VEL3002", call.Span, $"Core function 'grpc.map' expects {expectedHandler}, but received '{handler.Type}'.");
        }

        return new ExpressionResult(VelaType.Unit, $"VelaGrpc.Map({server.Code}.At({SourceLocationCode(call)}), {method.Code}, {handler.Code})");
    }

    private ExpressionResult EmitGuiCallback(
        CallExpressionSyntax call,
        ExpressionResult[] arguments,
        string operationName,
        VelaType expectedHandler,
        string runtimeMethod,
        bool formFirst = false)
    {
        if (arguments.Length != 2 && !(formFirst && arguments.Length == 3))
        {
            var expected = formFirst ? 3 : 2;
            Report("VEL3006", call.Span, $"Core function 'gui.{operationName}' expects {expected} argument(s), but received {arguments.Length}.");
        }

        if (formFirst)
        {
            var form = arguments.Length > 0 ? arguments[0] : new ExpressionResult(VelaType.GuiForm, "default!");
            var path = arguments.Length > 1 ? arguments[1] : new ExpressionResult(VelaType.Text, "\"\"");
            var handler = arguments.Length > 2 ? arguments[2] : new ExpressionResult(expectedHandler, "null!");
            if (!form.Type.IsSameAs(VelaType.GuiForm) && !form.Type.IsUnknown)
            {
                Report("VEL3002", call.Span, $"Core function 'gui.{operationName}' expects GuiForm for argument 1.");
            }

            if (!path.Type.IsSameAs(VelaType.Text) && !path.Type.IsUnknown)
            {
                Report("VEL3002", call.Span, $"Core function 'gui.{operationName}' expects Text for argument 2.");
            }

            if (!handler.Type.IsSameAs(expectedHandler) && !handler.Type.IsUnknown)
            {
                Report("VEL3002", call.Span, $"Core function 'gui.{operationName}' expects {expectedHandler}, but received '{handler.Type}'.");
            }

            return new ExpressionResult(VelaType.Unit, $"VelaGuiComponents.{runtimeMethod}({form.Code}, {path.Code}, {handler.Code})");
        }

        var control = arguments.Length > 0 ? arguments[0] : new ExpressionResult(VelaType.GuiControl, "default!");
        var callback = arguments.Length > 1 ? arguments[1] : new ExpressionResult(expectedHandler, "null!");
        if (!control.Type.IsSameAs(VelaType.GuiControl) && !control.Type.IsUnknown)
        {
            Report("VEL3002", call.Span, $"Core function 'gui.{operationName}' expects GuiControl for argument 1, but received '{control.Type}'.");
        }

        if (!callback.Type.IsSameAs(expectedHandler) && !callback.Type.IsUnknown)
        {
            Report("VEL3002", call.Span, $"Core function 'gui.{operationName}' expects {expectedHandler}, but received '{callback.Type}'.");
        }

        return new ExpressionResult(VelaType.Unit, $"VelaGuiComponents.{runtimeMethod}({control.Code}, {callback.Code})");
    }

    private ExpressionResult EmitEncodingCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments) => operation.Text switch
    {
        "utf8_byte_count" => EmitCoreFunction(call, operation, arguments, VelaType.Int, [VelaType.Text], values => $"VelaEncoding.Utf8ByteCount({values[0]})"),
        "hex_encode" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text], values => $"VelaEncoding.HexEncode({values[0]})"),
        "base64_encode" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text], values => $"VelaEncoding.Base64Encode({values[0]})"),
        "hex_decode" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text], values => $"VelaEncoding.HexDecode({values[0]}, {SourceLocationCode(call)})"),
        "base64_decode" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text], values => $"VelaEncoding.Base64Decode({values[0]}, {SourceLocationCode(call)})"),
        "url_encode" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text], values => $"VelaEncoding.UrlEncode({values[0]})"),
        "url_decode" => EmitLocatedFunction(call, operation, arguments, VelaType.Text, [VelaType.Text], values => $"VelaEncoding.UrlDecode({values[0]})"),
        "html_encode" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text], values => $"VelaEncoding.HtmlEncode({values[0]})"),
        _ => ReportUnknownCoreOperation(operation, "vela.core.encoding")
    };

    private ExpressionResult EmitEnvironmentCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments) => operation.Text switch
    {
        "get" => EmitCoreFunction(call, operation, arguments, new VelaType("Option", [VelaType.Text]), [VelaType.Text], values => $"VelaEnvironment.Get({values[0]})"),
        "get_or" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [VelaType.Text, VelaType.Text], values => $"VelaEnvironment.GetOr({values[0]}, {values[1]})"),
        "argument_count" => EmitCoreFunction(call, operation, arguments, VelaType.Int, [], _ => "VelaEnvironment.ArgumentCount()"),
        "argument" => EmitCoreFunction(call, operation, arguments, new VelaType("Option", [VelaType.Text]), [VelaType.Int], values => $"VelaEnvironment.Argument({values[0]})"),
        "current_directory" => EmitCoreFunction(call, operation, arguments, VelaType.Text, [], _ => $"VelaEnvironment.CurrentDirectory({SourceLocationCode(call)})"),
        _ => ReportUnknownCoreOperation(operation, "vela.core.env")
    };

    private ExpressionResult EmitConcurrentCall(CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments) => operation.Text switch
    {
        "create" => EmitCoreFunction(call, operation, arguments, VelaType.Cancellation, [], _ => "VelaCancellation.Create()"),
        "cancel" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.Cancellation], values => $"{values[0]}.Cancel()"),
        "is_cancelled" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.Cancellation], values => $"{values[0]}.IsCancellationRequested"),
        "sleep_async" => EmitCoreFunction(call, operation, arguments, new VelaType("Future", [VelaType.Unit]), [VelaType.Int, VelaType.Cancellation], values => $"VelaConcurrency.SleepAsync({values[0]}, {values[1]}, {SourceLocationCode(call)})"),
        "mutex_create" => EmitCoreFunction(call, operation, arguments, VelaType.Mutex, [], _ => "VelaMutex.Create()"),
        "mutex_lock" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.Mutex], values => $"{values[0]}.Lock()"),
        "mutex_try_lock" => EmitCoreFunction(call, operation, arguments, VelaType.Bool, [VelaType.Mutex], values => $"{values[0]}.TryLock()"),
        "mutex_unlock" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.Mutex], values => $"{values[0]}.Unlock({SourceLocationCode(call)})"),
        "rwlock_create" => EmitCoreFunction(call, operation, arguments, VelaType.RwLock, [], _ => "VelaRwLock.Create()"),
        "rwlock_read_lock" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.RwLock], values => $"{values[0]}.ReadLock({SourceLocationCode(call)})"),
        "rwlock_read_unlock" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.RwLock], values => $"{values[0]}.ReadUnlock({SourceLocationCode(call)})"),
        "rwlock_write_lock" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.RwLock], values => $"{values[0]}.WriteLock({SourceLocationCode(call)})"),
        "rwlock_write_unlock" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.RwLock], values => $"{values[0]}.WriteUnlock({SourceLocationCode(call)})"),
        "task_group_create" => EmitCoreFunction(call, operation, arguments, VelaType.TaskGroup, [VelaType.Cancellation], values => $"VelaTaskGroup.Create({values[0]})"),
        "task_group_cancellation" => EmitCoreFunction(call, operation, arguments, VelaType.Cancellation, [VelaType.TaskGroup], values => $"{values[0]}.Cancellation"),
        "task_group_spawn" => EmitCoreFunction(call, operation, arguments, VelaType.Unit, [VelaType.TaskGroup, new VelaType("Fn", [VelaType.Unit])], values => $"{values[0]}.Spawn({values[1]}, {SourceLocationCode(call)})"),
        "task_group_join_async" => EmitCoreFunction(call, operation, arguments, new VelaType("Future", [VelaType.Unit]), [VelaType.TaskGroup, VelaType.Cancellation], values => $"{values[0]}.JoinAsync({values[1]}, {SourceLocationCode(call)})"),
        _ => ReportUnknownCoreOperation(operation, "vela.concurrent")
    };

    /// <summary>Adds the Vela source location as the last argument of the emitted call, which a failure then names.</summary>
    private ExpressionResult WithSourceLocation(ExpressionResult operation, SyntaxNode call)
    {
        // A call with a reported error has no code to complete.
        if (!operation.Code.EndsWith(')'))
        {
            return operation;
        }

        var separator = operation.Code.EndsWith("()", StringComparison.Ordinal) ? string.Empty : ", ";
        return operation with { Code = $"{operation.Code[..^1]}{separator}{SourceLocationCode(call)})" };
    }

    private ExpressionResult EmitCoreFunction(
        CallExpressionSyntax call,
        SyntaxToken operation,
        ExpressionResult[] arguments,
        VelaType returnType,
        IReadOnlyList<VelaType> parameterTypes,
        Func<string[], string> emit)
    {
        foreach (var argument in call.Arguments.Where(static argument => argument.IsNamed))
        {
            Report("VEL3023", argument.Name!.Span, $"Core function '{operation.Text}' does not expose named arguments.", "Pass these intrinsic arguments positionally; system.exec supports named limits.");
        }

        if (arguments.Length != parameterTypes.Count)
        {
            Report("VEL3006", call.Span, $"Core function '{operation.Text}' expects {parameterTypes.Count} argument(s), but received {arguments.Length}.");
        }

        var values = new string[parameterTypes.Count];
        for (var index = 0; index < parameterTypes.Count; index++)
        {
            var argument = index < arguments.Length ? arguments[index] : new ExpressionResult(parameterTypes[index], DefaultValue(parameterTypes[index]));
            EnsureAssignable(parameterTypes[index], argument.Type, index < call.Arguments.Count ? call.Arguments[index].Span : call.Span);
            values[index] = CoerceCode(parameterTypes[index], argument, call);
        }

        if (parameterTypes is [{ Name: "HttpServer" or "GrpcServer" or "GraphqlSchema" }, ..])
        {
            // A server and a schema remember where the program configures them, so that a mistake names this line.
            values[0] = $"{values[0]}.At({SourceLocationCode(call)})";
        }

        return new ExpressionResult(returnType, emit(values));
    }

    /// <summary>Emits a core function whose last parameter is the Vela source location, which a failure then names.</summary>
    private ExpressionResult EmitLocatedFunction(
        CallExpressionSyntax call, SyntaxToken operation, ExpressionResult[] arguments, VelaType returnType,
        IReadOnlyList<VelaType> parameterTypes, Func<string[], string> emit) =>
        WithSourceLocation(EmitCoreFunction(call, operation, arguments, returnType, parameterTypes, emit), call);

    private string[] BindNamedCoreArguments(
        CallExpressionSyntax call,
        SyntaxToken operation,
        ExpressionResult[] suppliedValues,
        IReadOnlyList<CoreParameter> parameters)
    {
        var values = new ExpressionResult?[parameters.Count];
        var sources = new SyntaxNode?[parameters.Count];
        var nextPositional = 0;
        for (var sourceIndex = 0; sourceIndex < call.Arguments.Count; sourceIndex++)
        {
            var argument = call.Arguments[sourceIndex];
            var parameterIndex = argument.Name is null
                ? nextPositional++
                : parameters.Select(static (parameter, index) => (parameter, index))
                    .Where(pair => string.Equals(pair.parameter.Name, argument.Name.Text, StringComparison.Ordinal))
                    .Select(static pair => pair.index)
                    .DefaultIfEmpty(-1)
                    .First();
            if (parameterIndex < 0 || parameterIndex >= parameters.Count)
            {
                Report("VEL3023", argument.Span, argument.Name is null
                    ? $"Core function '{operation.Text}' received too many arguments."
                    : $"Core function '{operation.Text}' has no parameter named '{argument.Name.Text}'.");
                continue;
            }

            if (values[parameterIndex] is not null)
            {
                Report("VEL3023", argument.Span, $"Core parameter '{parameters[parameterIndex].Name}' is supplied more than once.", "Pass each parameter only once.");
                continue;
            }

            values[parameterIndex] = sourceIndex < suppliedValues.Length ? suppliedValues[sourceIndex] : new ExpressionResult(VelaType.Unknown, "default");
            sources[parameterIndex] = argument.Expression;
        }

        var codes = new string[parameters.Count];
        for (var index = 0; index < parameters.Count; index++)
        {
            var parameter = parameters[index];
            if (values[index] is null)
            {
                if (parameter.DefaultCode is null)
                {
                    Report("VEL3023", call.Span, $"Required parameter '{parameter.Name}' is missing for core function '{operation.Text}'.", "Supply every required process argument.");
                    values[index] = new ExpressionResult(parameter.Type, DefaultValue(parameter.Type));
                }
                else
                {
                    values[index] = new ExpressionResult(parameter.Type, parameter.DefaultCode);
                }

                sources[index] = call;
            }

            EnsureAssignable(parameter.Type, values[index]!.Type, sources[index]!.Span);
            codes[index] = CoerceCode(parameter.Type, values[index]!, sources[index]!);
        }

        return codes;
    }

    private ExpressionResult ReportUnknownCoreOperation(SyntaxToken operation, string module)
    {
        Report("VEL3005", operation.Span, $"Core module '{module}' does not export '{operation.Text}'.", "Use a documented core module operation.");
        return new ExpressionResult(VelaType.Unknown, "default");
    }
}
