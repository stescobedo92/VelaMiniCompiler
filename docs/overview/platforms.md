---
title: "Application and firmware targets"
description: "Build a shared Vela application, boot a Multiboot guest and test a fixed-cycle ATmega2560 image."
---

# Application and firmware targets

Install [Vela 0.7.0](https://github.com/stescobedo92/VelaMiniCompiler/releases/tag/v0.7.0) and replace `Invoke-VelaLocal` with `vela` in the examples. To reproduce the checks from [the tagged source](https://github.com/stescobedo92/VelaMiniCompiler/tree/v0.7.0), run this block at the repository root with PowerShell 7 and the .NET 10 SDK.

~~~powershell
dotnet build Vela.slnx -c Release
$compiler = (Resolve-Path src/Vela.Cli/bin/Release/net10.0/vela.dll).Path
function Invoke-VelaLocal { & dotnet $compiler @args }
Invoke-VelaLocal targets
~~~

| Target | Output | Tested configuration |
| --- | --- | --- |
| `desktop` | Windowed Avalonia app | Windows x64 with .NET and Native AOT, actual button invocations and displayed values |
| `web` | Static HTML and a standalone Wasm module | Chromium, plus Node for the module |
| `android` | Test-signed APK and aligned unsigned APK | Android 35 x86-64 emulator. ARM64 library built only |
| `kernel-x86` | 32-bit Multiboot ELF guest | QEMU, serial I/O, PS/2, VGA text memory and shutdown |
| `realtime-x86` | ELF guest and timing report | QEMU, PIT and COM1 sample streams |
| `realtime-avr` | Intel HEX and timing report | ATmega2560 model in simavr, generated code compared with GNU AVR assembler |

## Create a project {#start}

~~~powershell
Invoke-VelaLocal new app Stock
Invoke-VelaLocal build Stock --target desktop
Invoke-VelaLocal new kernel Terminal
Invoke-VelaLocal new realtime Filter
Invoke-VelaLocal build Filter --target realtime-avr
~~~

Use a single `.vela` file or an application package without package or NuGet dependencies. Packages collect source files under `src`. The default output is `target/<target>/release/bin` under the source directory or package root. `publish` accepts the same targets. Use `--output` for a dedicated destination.

## One app on three platforms {#app}

The Stockroom example is in `examples/platforms/stock.vela`. A package created by `new app` uses `src/main.vela` and `src/main.app.json`.

~~~json
{
  "id": "org.vela.stock",
  "title": "Stockroom",
  "fields": ["Units in stock", "Free spaces", "Value (USD)"],
  "actions": ["Receive", "Dispatch", "Reset"]
}
~~~

~~~vela
public fn initial() -> Int { return 12; }

public fn update(state: Int, action: Int) -> Int {
    if action == 0 && state < 40 { return state + 1; }
    if action == 1 && state > 0 { return state - 1; }
    if action == 2 { return initial(); }
    return state;
}

public fn view(state: Int, field: Int) -> Int {
    if field == 0 { return state; }
    if field == 1 { return 40 - state; }
    return state * 25;
}
~~~

The host supplies `main`. Action and field indices start at zero and follow manifest order. State is one `Int`. Use one to six numeric fields and one to eight actions. Each label is a single line of up to 36 UTF-16 units. The app ID uses lowercase dotted identifiers. The shared code uses the [portable subset](./next#targets). Keep the handlers short and check inputs because a failed arithmetic check can stop a native app.

~~~powershell
$stock = 'examples/platforms/stock.vela'
$out = 'artifacts/platforms'
Invoke-VelaLocal build $stock --target desktop --output "$out/desktop"
Invoke-VelaLocal build $stock --target web --output "$out/web"
Invoke-VelaLocal build $stock --target android --output "$out/android"
~~~

Press **Receive** to change the displayed values from `12 / 28 / 300` to `13 / 27 / 325`. **Dispatch** reverses that change. **Reset** restores the initial state. Stock stays between 0 and 40.

### Desktop {#desktop}

Launch `artifacts/platforms/desktop/stock.exe` on Windows. The default build needs the .NET 10 runtime. Use `--mode native-aot` with the native build tools for your host. The Windows build uses a windowed executable and initializes Avalonia before creating controls. For a full [desktop GUI](../guides/gui), use `vela.core.gui` directly with your own `main` and skip the manifest.

~~~powershell
Invoke-VelaLocal build examples/ui-workspace.vela --target desktop --output "$out/workspace"
./eng/tests/application.ps1 -Executable "$out/desktop/stock.exe"
~~~

### Browser {#web}

Install Clang with the WebAssembly backend and `wasm-ld`. Set `VELA_CLANG` to the absolute path of Clang if needed. On Windows the CLI also searches the LLVM and Visual Studio installation directories. Open `artifacts/platforms/web/stock.web/offline.html` directly to use the embedded module. To publish the site, serve `index.html` and `app.wasm` together over HTTP. The page calls `vela_initial`, `vela_update` and `vela_view` directly and renders labels as text. The separate [managed browser target](./next#targets) supports a different language and runtime surface.

~~~powershell
node eng/tests/app-web.mjs "$out/web/stock.web"
python -m http.server 8096 --bind 127.0.0.1 --directory "$out/web/stock.web"
~~~

Open [the local application](http://127.0.0.1:8096/) and stop the server with Ctrl+C when done.

### Android {#android}

Set `JAVA_HOME` to a JDK and `ANDROID_HOME` to the SDK. Tests used JDK 21 and 24, Build Tools 36.1.0 and NDK 29. Install platform 35 or later, Build Tools, platform tools and a side-by-side NDK. `ANDROID_NDK_HOME` selects a specific NDK. The host uses Android widgets and calls the Vela shared library through JNI. It saves the current state when Android recreates the activity. The APK targets API 35, requires API 24 or later and includes `arm64-v8a` and `x86_64`. This profile covers Android only.

~~~powershell
adb devices
# Use the serial number of a disposable test emulator.
$device = 'emulator-5554'
adb -s $device install "$out/android/stock-test.apk"
./eng/tests/application.ps1 -Emulator $device
~~~

Each build uses a new local test key and discards it. A different signature prevents an in-place update. For repeated installs or distribution, sign `stock-unsigned.apk` with your own stable key following the [Android signing instructions](https://developer.android.com/tools/apksigner). Protect release credentials separately.

## Bare-metal guest and device drivers {#kernel}

Use Clang with the i386 backend and `ld.lld`. Set `VELA_LLD` if it lives outside Clang's directory. The [Multiboot](https://www.gnu.org/software/grub/manual/multiboot/multiboot.html) host sets up the stack and dispatches events to Vela. The example `serial.vela` decodes a subset of translated set 1 key codes and remembers a case toggle between events.

~~~powershell
Invoke-VelaLocal build examples/platforms/serial.vela --target kernel-x86 --output "$out/kernel-x86"
~~~

~~~vela
public record Effect { state: Int; serial: Int; screen: Int; }

public fn handle(state: Int, device: Int, value: Int) -> Effect {
    if device == 0 { return Effect(0, 62, 62); }
    if device == 1 { return Effect(state, value, value); }
    return Effect(state, -2, -1);
}
~~~

| Event or result | Meaning |
| --- | --- |
| `device` | 0 boot, 1 COM1 receive, 2 PS/2 scan code, 3 PIT timer |
| `state` | Initially zero. The returned value is passed to the next event |
| `serial` | 0–255 writes a byte, −2 skips a write, −1 halts |
| `screen` | 0–255 writes VGA text, −1 skips. 8 is backspace and 10 starts a new line |

Run the following from Linux or WSL with QEMU. Type `vela` to get `VELA`, send `!` to toggle case and press Ctrl+D to halt. The test uses QEMU's optional debug-exit device. A successful guest exit value of zero maps to host status 1.

~~~sh
qemu-system-i386 -nodefaults -nic none -display none -monitor none -serial stdio -vga std -no-reboot -device isa-debug-exit,iobase=0xf4,iosize=4 -kernel artifacts/platforms/kernel-x86/serial.elf
~~~

This is a single-address-space, polling kernel. It has no process isolation, storage stack, general scheduler or Windows/Linux driver installer. Test in a disposable guest.

## Time-bounded control {#time}

Both profiles use a byte state, initially zero, and a byte input. The output becomes the next state.

~~~vela
public fn tick(state: Int, sample: Int) -> Int {
    return (state + sample) >> 1;
}
~~~

The compiler checks all calls and both branches. It permits immutable bindings, conditions, direct calls and a subset of `Int` and `Bool` operations. It rejects recursion, loops, mutable locals, assertions, indirect calls, unsupported operations, possible integer overflow and outputs outside 0–255. The budget is 512 expanded syntax nodes and 16 active calls. The conservative analysis may reject valid programs. Node counts describe work in the compiler's model. Hardware timing is evaluated separately.

~~~powershell
$filter = 'examples/platforms/filter.vela'
Invoke-VelaLocal build $filter --target realtime-x86 --output "$out/realtime-x86"
Invoke-VelaLocal build $filter --target realtime-avr --output "$out/realtime-avr"
~~~

- **x86** uses PIT channel 2 in one-shot mode with 11,932 counts, roughly 10 ms per interval. Each release reads at most one COM1 byte and holds the last sample. A UART error or missed deadline halts the guest. Detection around the write cannot undo a byte already transmitted. The report leaves `WcetVerified` false. Guest scheduling can add jitter.
- **ATmega2560** precomputes all 65,536 transitions. The upper address byte is the state and the lower byte comes from PINA. A fixed sequence reads the table at flash byte address `0x10000` and writes PORTC. From the start of `IN` through `OUT` the sequence takes five CPU cycles. Each period uses 160,000 cycles, or 10 ms at 16 MHz. The loop has no input-dependent branches. The timing report leaves `HardwareVerified` false.

The AVR calculation assumes reset at address zero, a 16 MHz CPU clock, watchdog disabled, interrupts disabled, normal GPIO and exclusive use of ports A and C. See the [device data sheet](https://www.microchip.com/en-us/product/atmega2560). Input synchronization, output propagation and external hardware require measurements on the deployed board. The image targets this configuration only. Validate the physical system before relying on a deadline.

## Reproduce the guest checks {#verify}

From Linux or WSL install Python 3, `qemu-system-x86`, SeaBIOS, GNU AVR binutils, a C compiler and simavr development headers. Use the same output directories as above.

~~~sh
python3 eng/tests/guest.py artifacts/platforms/kernel-x86/serial.elf artifacts/platforms/realtime-x86/filter.elf
sh eng/tests/avr-timing.sh artifacts/platforms/realtime-avr/filter.hex
~~~

The first test injects keyboard and serial input, reads VGA memory and checks two step responses. The second compares the reset code with `eng/tests/atmega2560.S`, checks every transition of the filter and measures 32 samples in simavr. Both tests run without writing to physical devices.
