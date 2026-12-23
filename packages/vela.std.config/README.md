# vela.std.config

Settings from environment variables and JSON files, with a value for when they are missing.

```vela
include vela.std.config as config;

fn main() -> Int {
    let settings = "{ \"name\": \"Vela\", \"retries\": 3 }";
    print(config.get_text(settings, "name", "nobody"));
    print(config.get_int(settings, "retries", 0));
    print(config.get_int(settings, "timeout", 30));
    return 0;
}
```

Prints `Vela`, `3` and `30`.

| Function | Result |
| --- | --- |
| `config.from_environment(name, fallback)` | An environment variable |
| `config.read_json(path)` | The content of a JSON file. It fails if the file does not exist or is not JSON |
| `config.get_text(payload, key, fallback)` | A text field of the first level |
| `config.get_int(payload, key, fallback)` | An integer field of the first level |
