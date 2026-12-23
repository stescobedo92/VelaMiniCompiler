---
title: "Pruebas y cobertura"
description: "Define funciones de prueba, mide sentencias y reproduce casos generados."
---

# Pruebas y cobertura

[Prueba un workspace y mide la cobertura](../examples/project-tools#checks).

Marca funciones de nivel superior con `@test` y ejecuta `vela test`. Una prueba no recibe parámetros, devuelve `Void` y admite `async fn`. Falla si una aserción no se cumple o escapa un error de ejecución.

```vela
fn add(a: Int, b: Int) -> Int {
    return a + b;
}

@test
fn adds_small_numbers() -> Void {
    assert add(2, 2) == 4, "2 + 2 must be 4";
}
```

```powershell
vela test .
vela test . --filter adds
vela test . --coverage
vela watch . --test
```

## Cobertura {#coverage}
`--coverage` instrumenta el programa en su propia caché. Informa de sentencias por archivo, con su ruta en el proyecto, y de líneas pendientes y escribe `coverage.json` en `coverage/` o en `--output`. El código de salida conserva el resultado de las pruebas para la integración continua.

## Pruebas basadas en propiedades {#property-based-tests}
`vela.std.test` genera casos deterministas, permite repetir una semilla y reduce el caso que falla. La salida contiene los datos necesarios para reproducirlo.

```powershell
vela test . --filter forall
```

Usa propiedades para comprobar invariantes de analizadores, codificadores y colecciones, y conserva pruebas concretas `@test` para límites conocidos.

## Ejemplo de fallo {#failure-output}

```text
running 2 tests
test suma_funciona ... ok (0.23 ms)
test suma_negativos ... FAILED (0.06 ms)

failures:
  suma_negativos (suma.vela:15:4)
    assertion failed: suma(-2, -3) == -4 (at suma.vela:16:5)

test result: FAILED. 1 passed; 1 failed; 0 filtered out; finished in 0.97 ms
```

Se ejecutan las pruebas de la aplicación y se excluyen las de las bibliotecas de código fuente. `VEL3038` indica una firma inválida y `VELW007` avisa si no hay pruebas. Consulta la [referencia CLI](/es/reference/cli#tests).

## Programas de prueba independientes {#standalone-test-programs}
Fuera de un paquete utiliza archivos `*_test.vela` y pasa el directorio a `vela test`. Cada archivo se compila como programa normal y aprueba si sale con código 0. Puedes usar instrucciones de nivel superior y `assert`.

```powershell
vela test .\checks
```

Este descubrimiento solo se aplica a directorios sin `vela.toml`. Los paquetes usan `@test`. También se incluyen los archivos de `tests/` del paquete raíz.
