---
title: Secrets and encryption
description: Store passwords, encrypt values, read secrets without showing them, and check the signature of a message.
---

# Secrets and encryption

`vela.core.crypto` stores passwords, encrypts values and checks signatures. `vela.core.secret` holds a value that the program must not show. The functions choose the algorithms and their parameters, so there is no mode or nonce to select.

::: info Since Vela 0.9.0
`vela.core.secret`, the types `Secret` and `CryptoKey`, and the functions of this page need Vela 0.9.0 or later.
:::

## Run a complete program {#example}

This program creates two accounts, checks a password, moves an encrypted value to the wrong account and checks a signature.

```powershell
vela run examples/secrets-and-encryption.vela
```

<<< @/../examples/secrets-and-encryption.vela{vela}

```text
True
False
+52 55 1234 5678
this text was changed, or it belongs to another account
Settings { region = mx, signing_key = *** }
CryptoKey(***) ***
True
False
the program cannot start without PAYMENTS_KEY
```

## Passwords {#passwords}

`crypto.hash_password(password)` gives a text to store. The password cannot be read from it. Two calls give two different texts, because each one has its own random salt.

`crypto.verify_password(password, stored)` gives a `PasswordCheck`:

| Member | Meaning |
| --- | --- |
| `valid` | The password is the one of the stored text |
| `needs_rehash` | The password is valid, but its stored text costs less than a new one. Call `hash_password` and store the result |

A stored text that is damaged, or that another program wrote in another format, is not valid. It does not raise a failure.

The stored text says how it was made:

```text
$pbkdf2-sha256$i=600000$<salt>$<hash>
```

The algorithm is PBKDF2 with HMAC-SHA-256, 600 000 iterations and 16 bytes of salt. This is what the [OWASP Password Storage Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Password_Storage_Cheat_Sheet.html) recommends for PBKDF2. The salt and the hash are Base64 without padding.

- One check takes tens of milliseconds of one processor core on purpose. Limit how many times a client can try, and the length of the body that it sends.
- Check a password also when the account does not exist, with the stored text of a password that nobody knows. Otherwise the shorter answer tells which accounts exist.
- The same letter can have two forms in Unicode, and they are two different passwords.
- `verify_password` rejects a stored text with more than 6 000 000 iterations, so that nobody can stop the program with one.

OWASP prefers Argon2id, which also needs a lot of memory for each attempt. Vela does not include it, because .NET does not have it. The stored text names its algorithm, so a later version can add another one and still read these texts.

## Encryption {#encryption}

`crypto.encrypt(key, text, context)` gives a text that a column, a file or a URL accepts. `crypto.decrypt(key, sealed, context)` gives the original text, or nothing. `encrypt_bytes` and `decrypt_bytes` do the same with `Bytes`.

The algorithm is AES-256-GCM. It hides the value and also detects any change. `decrypt` gives nothing for a wrong key, a wrong context or a changed text, and does not say which one it was.

### The key {#key}

Create the key once, with a small program, and keep it with the secrets of the server:

```vela
print(crypto.key_to_base64(crypto.create_key()));
```

The program reads it when it starts:

```vela
fn load_key(name: Text) -> CryptoKey {
    return crypto.key_from_base64(secret.reveal(secret.from_env(name)));
}
```

Without the key nobody can read the values again, so keep a copy in a safe place. Do not store it next to the data.

To replace a key, encrypt with the new one and keep the old one until every value has changed:

```vela
fn open(current: CryptoKey, previous: CryptoKey, sealed: Text, context: Text) -> Text? {
    let opened = crypto.decrypt(current, sealed, context);
    if opened.has_value {
        return opened;
    }
    return crypto.decrypt(previous, sealed, context);
}
```

### The context {#context}

The context says what the value is, for example `account.phone:ana@example.com`. It is not secret and it is not inside the encrypted text. `decrypt` needs the same one.

Without it, a person who can write to the database could copy the encrypted value of one row to another, and the program would open it. Put in the context the name of the field and the key of its row. Use values that do not change, because a new context means encrypting again.

### Limits {#limits}

- Use one key for at most 2^32 encryptions, about 4000 million. Each one has a random nonce of 12 bytes, and after that number a repeated nonce is no longer unlikely enough. [NIST SP 800-38D](https://csrc.nist.gov/pubs/sp/800/38/d/final) sets this limit.
- The size of the encrypted text shows the size of the original.
- The same text gives a different result each time, so a database cannot search or compare encrypted columns.
- The complete value is in memory. These functions are not for very large files.
- AES-GCM does not exist in the browser. There, and on any other system without it, these functions raise `VelaIoException`: `This system has no AES-GCM, so this program cannot encrypt or decrypt here.`

### The format {#format}

The format will not change, so that a later version of Vela, or another language, can read the values. The bytes of `encrypt_bytes` are:

| Bytes | Content |
| --- | --- |
| 1 | Version, always `01` |
| 12 | Nonce, random |
| As many as the original | Ciphertext of AES-256-GCM |
| 16 | Authentication tag |

The additional data of AES-GCM are the byte `01` followed by the UTF-8 bytes of the context. `encrypt` writes these bytes as Base64url without padding. The result has 29 bytes more than the original.

Use this example to check another implementation:

| Part | Value |
| --- | --- |
| Key, in Base64 | `AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=` |
| Context | `orders.card` |
| Text | `Ana paga 250 €` |
| Encrypted | `AaChoqOkpaanqKmqq6d2HQ01qmXeQley4yeYQnL7Z5Wywcr5jTefNV5r7deK` |

## Secrets {#secrets}

A `Secret` holds a password, a token or a key of another service. `print`, `$"{...}"`, the text of a record, a log and JSON write `***` instead of its value.

| Function | Result |
| --- | --- |
| `secret.from_env(name)` | The value of an environment variable |
| `secret.from_file(path)` | The text of a file, without the line break at its end. Docker and Kubernetes give secrets in this way |
| `secret.of(text)` | A secret from a text that the program already has |
| `secret.reveal(value)` | The text. Call it only where the value is used |
| `secret.bytes(value)` | The UTF-8 bytes, for a signature |

A variable that is missing or empty raises `VelaIoException`, so read the secrets when the program starts. The message has the name of the variable and never a value.

- `json.deserialize` can read a `Secret`. `json.serialize` writes `"***"`, so a program that reads a settings file and writes it again loses the secret.
- A `Secret` is not a column of a database and not the key of a map.
- The text of `reveal` is a normal `Text`. Nothing hides it after that.
- The value stays in the memory of the program. Vela does not promise to erase it, so a memory dump can contain it.

## Signatures {#signatures}

A service that calls your program often signs the body with HMAC-SHA-256 and sends the result as hexadecimal text. `crypto.verify_hmac_sha256(key, body, expected)` compares it in constant time, and accepts capital and small letters. Give it the exact bytes that arrived, before reading them as JSON.

`crypto.constant_time_equals` compares two texts exactly. It is right for a token, but not for a digest: `crypto.hmac_sha256` writes small letters and `bytes.hex` writes capital letters, so two equal digests can be different texts. Use `verify_hmac_sha256` for them.

An empty key raises `VelaFormatException`, because anybody can sign with it.

## Random values {#random}

| Function | Use |
| --- | --- |
| `crypto.random_token()` | A session, an invitation or a link to change a password. It has 256 bits in 43 characters that a URL accepts |
| `crypto.random_bytes(count)` | Bytes for another protocol, up to 1 048 576 |
| `crypto.random_hex(count)` | The same as hexadecimal text |

Store the SHA-256 digest of a token, not the token. A person who reads the database then cannot use it. A fast digest is enough here because a random token cannot be guessed. It is not enough for a password.

Do not use `vela.core.random` for any of this. Its numbers can be predicted.
