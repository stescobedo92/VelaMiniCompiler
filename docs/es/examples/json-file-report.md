---
title: "Informe en un archivo JSON"
description: "Genera un informe mediante módulos de archivos, JSON y texto."
---

# Informe en un archivo JSON

El programa `examples/file-json-report.vela` usa tres módulos y una clase con constructor primario.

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

El programa muestra `Vela: valid` y escribe `vela-report.json` en el directorio de trabajo.

- Los módulos adicionales a `vela.core` requieren una importación explícita.
- `json.try_get_text` devuelve un valor opcional. El acceso a `.value` se comprueba al ejecutar. Usa `match` si puede faltar la clave.
- El programa solo carga los módulos que importa.

Siguiente paso · [Notas en SQLite con parámetros](/es/examples/sqlite-notes).
