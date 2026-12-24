# vela.core.secret

Values that never appear in the output, in logs or in JSON.

```vela
include vela.core.secret as secret;

fn main() -> Void {
    let password = secret.from_env("DATABASE_PASSWORD");
    print(password);
    print(secret.reveal(password) != "");
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.11.0 and no code. Installing it changes nothing in your program. It needs Vela 0.9.0 or later.

## Functions

| Function |
| --- |
| `secret.of(Text) -> Secret` |
| `secret.from_env(Text) -> Secret` |
| `secret.from_file(Text) -> Secret` |
| `secret.reveal(Secret) -> Text` |
| `secret.bytes(Secret) -> Bytes` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/guides/secrets-and-encryption.html).
