# vela.std.log

Log messages with levels and fields, as text for people or as JSON for tools.

```vela
include vela.std.log as log;

fn main() -> Void {
    let logger = log.logger("worker");
    logger.info("started");
    logger.warn("the queue is almost full");

    let structured = log.logger("worker", json: true, color: false);
    structured.with_field("result", "ok").info("finished");
}
```

| Function | Result |
| --- | --- |
| `log.logger(name, min_level, json, color)` | A logger. It writes `trace` (0), `debug` (1), `info` (2), `warn` (3) and `error` (4) |
| `logger.with_field(key, value)` | Another logger that adds the field to its JSON messages. Text messages do not show fields |
| `log.info(message)`, `log.warn(message)` | One message without creating a logger |
| `log.json(payload)` | One line of JSON that you already have |

Errors go to standard error, and the other levels to standard output.

A message or a name with control characters, such as a line break, is written as a JSON text: `"one\ntwo"`. What somebody
else writes in a message cannot add a line to the log or change the terminal.
