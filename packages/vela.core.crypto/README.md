# vela.core.crypto

Passwords, encryption, digests, signatures and random values.

```vela
include vela.core.crypto as crypto;

fn main() -> Void {
    let stored = crypto.hash_password("correct horse");
    print(crypto.verify_password("correct horse", stored).valid);

    let key = crypto.create_key();
    let sealed = crypto.encrypt(key, "+52 55 1234 5678", "account.phone:7");
    print(crypto.decrypt(key, sealed, "account.phone:7").has_value);
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.13.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `crypto.sha256(Text) -> Text` |
| `crypto.hmac_sha256(Text, Text) -> Text` |
| `crypto.constant_time_equals(Text, Text) -> Bool` |
| `crypto.random_hex(Int) -> Text` |
| `crypto.random_bytes(Int) -> Bytes` |
| `crypto.random_token() -> Text` |
| `crypto.sha256_bytes(Bytes) -> Bytes` |
| `crypto.sha512_bytes(Bytes) -> Bytes` |
| `crypto.hmac_sha256_bytes(Bytes, Bytes) -> Bytes` |
| `crypto.verify_hmac_sha256(Bytes, Bytes, Text) -> Bool` |
| `crypto.hash_password(Text) -> Text` |
| `crypto.verify_password(Text, Text) -> PasswordCheck` |
| `crypto.create_key() -> CryptoKey` |
| `crypto.key_from_base64(Text) -> CryptoKey` |
| `crypto.key_to_base64(CryptoKey) -> Text` |
| `crypto.encrypt(CryptoKey, Text, Text) -> Text` |
| `crypto.decrypt(CryptoKey, Text, Text) -> Option<Text>` |
| `crypto.encrypt_bytes(CryptoKey, Bytes, Text) -> Bytes` |
| `crypto.decrypt_bytes(CryptoKey, Bytes, Text) -> Option<Bytes>` |

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/guides/secrets-and-encryption.html).
