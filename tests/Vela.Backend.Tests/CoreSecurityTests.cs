using Vela.Core.Source;
using Xunit;

namespace Vela.Backend.Tests;

/// <summary>Programs with passwords, encryption, secrets, instants, files and encodings.</summary>
public sealed class CoreSecurityTests
{
    [Fact]
    public void AProgramStoresPasswordsAndEncryptsValues() => AssertLines("""
        include vela.core.bytes as bytes;
        include vela.core.crypto as crypto;
        fn main() -> Void {
            let stored = crypto.hash_password("correct horse");
            let check = crypto.verify_password("correct horse", stored);
            print($"{check.valid} {check.needs_rehash} {crypto.verify_password("wrong", stored).valid} {crypto.verify_password("x", "damaged").valid}");
            let old = crypto.verify_password("contraseña segura", "$pbkdf2-sha256$i=1000$AAECAwQFBgcICQoLDA0ODw$sUxl1AoTx6LuGlTOs2cIC97Wd+4vHdBuUlexfg3Rpgs");
            print($"{old.valid} {old.needs_rehash}");
            print(old);
            let key: CryptoKey = crypto.key_from_base64("AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=");
            print(crypto.decrypt(key, "AaChoqOkpaanqKmqq6d2HQ01qmXeQley4yeYQnL7Z5Wywcr5jTefNV5r7deK", "orders.card").value);
            let sealed = crypto.encrypt(key, "año", "a");
            print($"{crypto.decrypt(key, sealed, "a").value} {crypto.decrypt(key, sealed, "b").has_value} {crypto.decrypt(crypto.create_key(), sealed, "a").has_value}");
            let data = crypto.encrypt_bytes(key, bytes.encode("abc"), "a");
            print($"{bytes.length(data)} {bytes.hex(crypto.decrypt_bytes(key, data, "a").value)} {crypto.decrypt_bytes(key, data, "").has_value}");
            print($"{key} {crypto.key_to_base64(key)} {key == crypto.key_from_base64(crypto.key_to_base64(key))}");
        }
        """,
        "True False False False",
        "True True",
        "PasswordCheck(valid: true, needs_rehash: true)",
        "Ana paga 250 €",
        "año False False",
        "32 616263 False",
        "CryptoKey(***) AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8= True");

    [Fact]
    public void AProgramHashesBytesAndChecksSignatures() => AssertLines("""
        include vela.core.bytes as bytes;
        include vela.core.crypto as crypto;
        fn main() -> Void {
            let abc = bytes.encode("abc");
            print(bytes.hex(crypto.sha256_bytes(abc)));
            print(bytes.length(crypto.sha512_bytes(abc)));
            let key = bytes.encode("Jefe");
            let body = bytes.encode("what do ya want for nothing?");
            let signature = "5bdcc146bf60754e6a042426089575c75a003f089d2739839dec58b964ec3843";
            print(bytes.hex(crypto.hmac_sha256_bytes(key, body)));
            print($"{crypto.verify_hmac_sha256(key, body, signature)} {crypto.verify_hmac_sha256(key, abc, signature)}");
            print($"{crypto.random_token() == crypto.random_token()} {bytes.length(crypto.random_bytes(20))}");
        }
        """,
        "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD",
        "64",
        "5BDCC146BF60754E6A042426089575C75A003F089D2739839DEC58B964EC3843",
        "True False",
        "False 20");

    [Fact]
    public void ASecretIsHiddenEverywhere() => AssertLines("""
        include vela.core.bytes as bytes;
        include vela.core.secret as secret;
        record Settings { region: Text; password: Secret; backup: Option<Secret>; }
        fn describe<T>(value: T) -> Text { return $"{value}"; }
        fn main() -> Void {
            let password = secret.of("hunter2");
            print(password);
            print($"[{password}] {describe<Secret>(password)}");
            print(Settings("mx", password, some<Secret>(password)));
            let boxed: Any = password;
            print(boxed);
            print($"{secret.reveal(password)} {bytes.length(secret.bytes(password))} {password == secret.of("hunter2")} {password == secret.of("hunter3")}");
        }
        """,
        "***",
        "[***] ***",
        "Settings { region = mx, password = ***, backup = Some(***) }",
        "***",
        "hunter2 7 True False");

    [Fact]
    public void FailuresNameTheLineAndNeverTheValue() => AssertLines("""
        include vela.core.bytes as bytes;
        include vela.core.crypto as crypto;
        include vela.core.date as date;
        include vela.core.encoding as encoding;
        include vela.core.io as io;
        include vela.core.secret as secret;
        include vela.core.time as time;
        fn attempt(action: Fn<(), Void>) -> Void {
            try { action(); print("no failure"); }
            catch VelaRuntimeException error { print(error.message); }
        }
        fn main() -> Void {
            attempt(fn() -> Void { crypto.key_from_base64("hunter2"); });
            attempt(fn() -> Void { crypto.random_bytes(0); });
            attempt(fn() -> Void { crypto.verify_hmac_sha256(bytes.encode(""), bytes.encode("a"), "00"); });
            attempt(fn() -> Void { secret.from_env("VELA_TEST_MISSING"); });
            attempt(fn() -> Void { date.today("Mars/Olympus"); });
            attempt(fn() -> Void { date.from_parts(2026, 2, 30); });
            attempt(fn() -> Void { date.add_months(date.from_parts(9999, 12, 1), 1); });
            attempt(fn() -> Void { time.add_days(time.now(), 9000000); });
            attempt(fn() -> Void { time.format(time.now(), "", "UTC"); });
            attempt(fn() -> Void { encoding.url_decode("%zz"); });
            attempt(fn() -> Void { io.write_text_atomic("", "a"); });
            attempt(fn() -> Void { io.write_text("", "a"); });
        }
        """,
        "A key is the Base64 text of 32 bytes, such as the one that crypto.key_to_base64 gives. (program.vela:13:28)",
        "Crypto random byte count must be between 1 and 1048576. (program.vela:14:28)",
        "The key of a signature cannot be empty. (program.vela:15:28)",
        "The secret 'VELA_TEST_MISSING' is missing. Set this environment variable to its value. (program.vela:16:28)",
        "The time zone 'Mars/Olympus' does not exist here. Use a name such as 'America/Mexico_City' or 'UTC'." + (OperatingSystem.IsLinux() ? " A Linux container also needs the package tzdata." : "") + " (program.vela:17:28)",
        "There is no day 30 of the month 2 of the year 2026. (program.vela:18:28)",
        "Arithmetic overflow during 'Date addition'. (program.vela:19:28)",
        "Arithmetic overflow during 'instant outside the years 1 to 9999'. (program.vela:20:28)",
        "'' is not a pattern of a date, such as 'yyyy-MM-dd HH:mm'. (program.vela:21:28)",
        "A percent sign needs two hexadecimal digits after it. (program.vela:22:28)",
        "The path is empty. (program.vela:23:28)",
        "The path is empty. (program.vela:24:28)");

    [Fact]
    public void InstantsAndDatesCompareSortAndAreKeys() => AssertLines("""
        include vela.core.date as date;
        include vela.core.time as time;
        fn latest<T: Comparable>(left: T, right: T) -> T { return if left < right { right } else { left }; }
        fn main() -> Void {
            let start = time.parse("2026-12-23T04:00:00-06:00").value;
            let finish = time.add_milliseconds(start, 1500);
            print($"{start} {time.to_text(finish)}");
            print($"{start < finish} {start <= start} {start > finish} {start >= finish} {start == time.parse("2026-12-23T10:00:00Z").value} {start != finish}");
            print(latest<Instant>(finish, start));
            let rooms = HashMap<Instant, Text>();
            rooms[start] = "a";
            print(rooms[time.from_unix_milliseconds(time.to_unix_milliseconds(start))]);
            let queue = SortedMap<Instant, Int>();
            queue[finish] = 2;
            queue[start] = 1;
            for entry in queue { print(entry); }
            print($"{time.milliseconds_between(start, finish)} {time.seconds_between(finish, start)} {time.add_days(start, -1)} {time.add_seconds(start, 60)}");
            print(time.format(start, "yyyy-MM-dd HH:mm", "America/Mexico_City"));
            let day = date.from_parts(2024, 2, 29);
            let later = date.add_months(day, 12);
            print($"{date.to_text(later)} {day < later} {day >= later} {date.year(day)} {date.month(day)} {date.day(day)} {date.weekday(day)} {date.days_between(day, later)}");
            print(date.to_text(latest<Date>(day, later)));
            print(date.today("Pacific/Kiritimati") > date.today("Pacific/Pago_Pago"));
            print(time.parse("2026-12-23T10:00:00").has_value);
        }
        """,
        "2026-12-23T10:00:00Z 2026-12-23T10:00:01.500Z",
        "True True False False True True",
        "2026-12-23T10:00:01.500Z",
        "a",
        "(2026-12-23T10:00:00Z, 1)",
        "(2026-12-23T10:00:01.500Z, 2)",
        "1500 -1 2026-12-22T10:00:00Z 2026-12-23T10:01:00Z",
        "2026-12-23 04:00",
        "2025-02-28 True False 2024 2 29 4 365",
        "2025-02-28",
        "True",
        "False");

    [Fact]
    public void AProgramWritesFilesAndRefusesNamesThatLeave() => AssertLines("""
        include vela.core.bytes as bytes;
        include vela.core.io as io;
        include vela.core.time as time;
        fn main() -> Void {
            let folder = io.temporary_directory();
            defer io.delete_directory(folder, true);
            let photo = io.child(folder, "photo.bin").value;
            io.write_bytes(photo, bytes.from_hex("00ff0d0a").value);
            print(bytes.hex(io.read_bytes(photo)));
            io.write_bytes_atomic(photo, bytes.encode("new"));
            io.write_text_atomic(io.combine(folder, "text.txt"), "ñ");
            io.create_directory(io.combine(folder, "deep"));
            io.write_text(io.combine(io.combine(folder, "deep"), "last.txt"), "");
            print($"{io.file_size(photo)} {io.read_text(io.combine(folder, "text.txt"))}");
            for path in io.list_all_files(folder) { print(io.file_name(path)); }
            print($"{io.child(folder, "../secret").has_value} {io.child(folder, "/etc/passwd").has_value} {io.child(folder, "").has_value}");
            print(time.seconds_between(io.modified_at(photo), time.now()) < 60);
        }
        """,
        "00FF0D0A",
        "3 ñ",
        "last.txt",
        "photo.bin",
        "text.txt",
        "False False False",
        "True");

    [Fact]
    public void AProgramChangesTextAndBytes() => AssertLines("""
        include vela.core.bytes as bytes;
        include vela.core.encoding as encoding;
        fn main() -> Void {
            let data = bytes.concat(bytes.encode("ûï"), bytes.encode("¾ÿ"));
            print($"{bytes.to_base64(data)} {bytes.to_base64_url(data)}");
            print(bytes.decode(bytes.from_base64(bytes.to_base64(data)).value).value);
            print(bytes.decode(bytes.from_base64_url(bytes.to_base64_url(data)).value).value);
            print($"{bytes.from_base64("a").has_value} {bytes.from_base64_url("a+b=").has_value}");
            print($"{encoding.url_encode("café & té")} {encoding.url_decode("caf%C3%A9%20%26%20t%C3%A9")}");
            print(encoding.html_encode("<b title=\"x\">Añil</b>"));
        }
        """,
        "w7vDr8K+w78= w7vDr8K-w78",
        "ûï¾ÿ",
        "ûï¾ÿ",
        "False False",
        "caf%C3%A9%20%26%20t%C3%A9 café & té",
        "&lt;b title=&quot;x&quot;&gt;Añil&lt;/b&gt;");

    [Fact]
    public void ATypeOfTheProgramKeepsItsName() => AssertLines("""
        record Secret { name: Text; }
        record Instant { ticks: Int; }
        enum CryptoKey { Old, New }
        class PasswordCheck(value: Int) { valid: Int = value; }
        fn main() -> Void {
            let secret = Secret("a");
            let time: Instant = Instant(3);
            print($"{secret.name} {time.ticks} {CryptoKey.New} {PasswordCheck(4).valid}");
        }
        """, "a 3 New 4");

    [Theory]
    [InlineData("let keys = HashMap<Secret, Int>();", "Type 'Secret' cannot be used as a hash key.")]
    [InlineData("print(json.serialize(Keys(crypto.create_key())));", "JSON cannot have a value of type CryptoKey.")]
    [InlineData("print(time.now() < date.today(\"UTC\"));", "Operator '<' requires numeric operands.")]
    [InlineData("print(secret.of(\"a\") < secret.of(\"b\"));", "Operator '<' requires numeric operands.")]
    [InlineData("let text: Text = secret.of(\"a\");", "Secret")]
    [InlineData("crypto.encrypt(\"key\", \"text\", \"context\");", "CryptoKey")]
    [InlineData("crypto.encrypt(crypto.create_key(), \"text\");", "expects 3 argument(s)")]
    [InlineData("date.today();", "expects 1 argument(s)")]
    [InlineData("print(crypto.verify_password(\"a\", \"b\").ok);", "ok")]
    [InlineData("sqlite.execute_typed(sqlite.open(\":memory:\"), \"insert into a values ($1)\", Hidden(secret.of(\"a\")));", "Expected a non-empty record of supported SQL scalar fields")]
    public void TheCompilerRefusesAWrongUse(string statement, string message)
    {
        var source = new SourceText($$"""
            include vela.core.crypto as crypto;
            include vela.core.date as date;
            include vela.core.json as json;
            include vela.core.secret as secret;
            include vela.core.sqlite as sqlite;
            include vela.core.time as time;
            record Keys { key: CryptoKey; }
            record Hidden { value: Secret; }
            fn main() -> Void { {{statement}} }
            """, "program.vela");

        Assert.Contains(VelaCompiler.Compile(source).Diagnostics, diagnostic => diagnostic.Message.Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task InstantsAndSecretsGoThroughJsonAndDatabases()
    {
        var result = await RuntimeFailureTests.RunAsync("""
            include vela.core.duckdb as duckdb;
            include vela.core.json as json;
            include vela.core.secret as secret;
            include vela.core.sqlite as sqlite;
            include vela.core.time as time;
            include vela.core.yaml as yaml;
            @table("visit")
            record Visit { id: Int; moment: Instant; }
            record Since { moment: Instant; }
            record Login { user: Text; password: Secret; }
            fn main() -> Void {
                let first = time.parse("2026-12-23T04:00:00-06:00").value;
                let second = time.parse("2026-12-23T10:00:00.000001Z").value;
                let text = json.serialize([Visit(1, first), Visit(2, second)]);
                print(text);
                print(json.deserialize<List<Visit>>(text).value[1].moment == second);
                print(json.deserialize<Visit>("{\"id\":1,\"moment\":\"2026-12-23T10:00:00\"}").has_value);
                let login = json.deserialize<Login>("{\"user\":\"ana\",\"password\":\"hunter2\"}").value;
                print($"{json.serialize(login)} {login} {secret.reveal(login.password)}");
                print(yaml.deserialize<Since>("moment: 2026-12-23T10:00:00Z\n").value.moment == first);

                let lite = sqlite.open(":memory:");
                sqlite.create_table<Visit>(lite);
                sqlite.execute_typed(lite, "insert into visit values ($1, $2)", Visit(2, second));
                sqlite.execute_checked(lite, "INSERT INTO visit (id, moment) VALUES ($1, $2)", Visit(1, first));
                print(sqlite.query(lite, "select moment from visit order by moment"));
                print($"{sqlite.matches_table<Visit>(lite)} {sqlite.query_many<Visit>(lite, "select id, moment from visit where moment > $1", Since(first))[0].id}");
                print(sqlite.query_one<Visit>(lite, "select id, moment from visit where moment = $1", Since(first)).value.moment == first);
                sqlite.close(lite);

                let duck = duckdb.open(":memory:");
                duckdb.create_table<Visit>(duck);
                duckdb.execute_typed(duck, "insert into visit values ($1, $2)", Visit(2, second));
                duckdb.execute_checked(duck, "INSERT INTO visit (id, moment) VALUES ($1, $2)", Visit(1, first));
                print($"{duckdb.matches_table<Visit>(duck)} {duckdb.query_many<Visit>(duck, "select id, moment from visit where moment > $1", Since(first))[0].id}");
                print(duckdb.query_one<Visit>(duck, "select id, moment from visit where moment = $1", Since(second)).value.moment);
                duckdb.close(duck);
            }
            """);

        Assert.Equal("", result.Error);
        Assert.Equal(
        [
            """[{"id":1,"moment":"2026-12-23T10:00:00Z"},{"id":2,"moment":"2026-12-23T10:00:00.000001Z"}]""",
            "True",
            "False",
            """{"user":"ana","password":"***"} Login { user = ana, password = *** } hunter2""",
            "True",
            """[{"moment":"2026-12-23T10:00:00.000000Z"},{"moment":"2026-12-23T10:00:00.000001Z"}]""",
            "True 2",
            "True",
            "True 2",
            "2026-12-23T10:00:00.000001Z"
        ], result.Output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'));
    }

    [Fact]
    public async Task AProgramReadsItsInputAsUtf8()
    {
        const string Code = """
            include vela.core.console as console;
            fn show(value: Text?) -> Void {
                if value.has_value { print($"[{value.value}]"); } else { print("none"); }
            }
            fn main() -> Void {
                show(console.read_line("Name: "));
                show(console.read_password("Password: "));
                show(console.read_line(""));
                print($"[{console.read_all()}]");
                show(console.read_line(""));
                show(console.read_password(""));
                print($"[{console.read_all()}]");
            }
            """;

        var full = await RuntimeFailureTests.RunWithInputAsync(Code, "\uFEFFJosé 漢\r\nseñal \n\nrest 😀\nend");
        Assert.Equal(["[José 漢]", "[señal ]", "[]", "[rest 😀", "end]", "none", "none", "[]"], full.Output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'));
        // The questions do not mix with the data of the program.
        Assert.Equal("Name: Password: ", full.Error);

        var empty = await RuntimeFailureTests.RunWithInputAsync(Code, "");
        Assert.Equal(["none", "none", "none", "[]", "none", "none", "[]"], empty.Output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'));
    }

    private static void AssertLines(string source, params string[] expected) =>
        Assert.Equal(expected, GeneratedProgram.RunBothWays(source).ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'));
}
