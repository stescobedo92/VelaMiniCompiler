---
title: JSON file report
description: Write a file, read it back, parse JSON, and model the result with a class.
---

# JSON file report

From `examples/file-json-report.vela`. It combines three core modules (I/O,
JSON, text) and a class with a primary constructor.

```vela
include vela.core;
include vela.core.io;
include vela.core.json;
include vela.core.text;

class Report(report_title: Text, report_valid: Bool) {
    title: Text = report_title;
    valid: Bool = report_valid;

    fn summary() -> Text {
        if self.valid {
            return self.title + ": valid";
        }
        return self.title + ": invalid";
    }
}

fn main() -> Int {
    let path: Text = "vela-report.json";
    let payload: Text = "{ \"title\": \"Vela\" }";
    io.write_text(path, payload);
    let stored = io.read_text(path);
    let title = json.try_get_text(stored, "title");
    let report = Report(title.value, json.is_valid(stored));
    print(report.summary());
    return 0;
}
```

```powershell
vela run file-json-report.vela
```

Output: `Vela: valid`, and a `vela-report.json` file next to the program.

Notes:

- Imports are explicit: nothing beyond `vela.core` loads until you include it.
- `json.try_get_text` returns an option-shaped result; `.value` is checked at
  runtime, so prefer `match` when the key may be absent.
- Modules load per program, so this small tool links only the I/O and JSON
  helpers it uses.

Next: [SQLite notes with bound parameters](/examples/sqlite-notes).
