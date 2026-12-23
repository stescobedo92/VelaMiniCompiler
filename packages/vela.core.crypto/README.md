# vela.core.crypto

SHA-256, HMAC, random values and comparison in constant time.

```vela
include vela.core.crypto as crypto;

fn main() -> Void {
    let signature = crypto.hmac_sha256("secret", "message");
    print(crypto.constant_time_equals(signature, crypto.hmac_sha256("secret", "message")));
    print(crypto.random_hex(16));
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.8.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `crypto.sha256(Text) -> Text` |
| `crypto.hmac_sha256(Text, Text) -> Text` |
| `crypto.constant_time_equals(Text, Text) -> Bool` |
| `crypto.random_hex(Int) -> Text` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/examples/files-and-processes.html#message).
