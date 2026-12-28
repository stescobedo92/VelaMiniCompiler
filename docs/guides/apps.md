---
title: Applications
description: Write one application in Vela and publish it for the web, Android and the desktop, with offline storage and tests.
---

# Applications for the web, Android and the desktop

Write the application once with `vela.core.app`. The compiler turns it into a website that can be installed and works without a connection, an Android package with native controls, or a desktop program.

::: info Since Vela 0.8.0
This module needs Vela 0.8.0 or later. In version 0.7.0, `vela new app` creates the smaller [portable application](../overview/platforms#portable-app).
:::

## Create an application {#start}

```sh
vela new app Notes
vela test Notes
vela run Notes
vela build Notes --target web
```

`vela run` opens a window on your computer. The template is also a file of the repository:

<<< @/../examples/apps/notes.vela

## Follow the loop {#loop}

An application has four parts:

| Part | Purpose |
| --- | --- |
| State | A record with everything that the screen shows |
| Action | An enum with everything that can happen. A variant can carry data. |
| `update` | Receives the state and an action, and returns the new state |
| `view` | Receives the state and returns the screen |

`app.run(state, update, view)` shows the first screen. When the user presses a button, `update` runs with the action of that button, and then `view` describes the screen again. The application compares both descriptions and changes only the controls that are different, so a text box keeps its cursor.

Use [`with`](../language/tour#copy-a-record) to copy the state with other values. An input needs a function that turns its text into an action. The name of a variant with data is that function: `Action.Write` receives a `Text` and creates the action.

An optional fourth argument, `start`, is an action that runs after the first screen appears.

## Build the screen {#views}

| Function | Shows |
| --- | --- |
| `screen(title, children, back: action)` | A page. With `back`, it has a button to go back, and the Back button of Android and of the browser do the same. |
| `column(children)`, `row(children)`, `card(children)` | A group. A row continues on the next line when it does not fit. |
| `heading(text)`, `text(text)` | Text |
| `button(label, action)` | A button |
| `input(label, value, fn(Text) -> Action)` | A text box |
| `check(label, value, fn(Bool) -> Action)` | A check box |
| `select(label, options, index, fn(Int) -> Action)` | A list with one selected option |
| `image(address, description)` | A picture from the assets or from an `https` address |
| `link(text, address)` | A link that opens outside the application. The address can start with `https`, `http`, `mailto` or `tel`. |
| `progress(percent)` | A progress bar. Use `-1` when you do not know how much is left. |
| `divider()`, `empty()` | A line, or nothing |

Add methods after a view to change it:

- `.primary()`, `.danger()` and `.muted()` set the importance.
- `.grow()` takes the free width of a row.
- `.enabled(condition)` turns a control on or off.
- `.on(action)` runs when the user presses Enter in a text box.
- `.password()`, `.numeric()`, `.email()` and `.multiline()` select the kind of a text box.
- `.key(text)` identifies an item of a list. Use it when items can move or disappear, so each control stays with its item.

Every control has a visible label, and the page supports the light and dark modes of the system.

### Build only the views you need {#rendering}

- `app.virtual_list(count, start, visible, row)` builds a column for up to `visible` rows starting at `start`. Your application supplies the window. `row` receives the absolute zero-based index. Supply a stable key when rows can move.
- `app.lazy(visible, create)` calls `create` only when visible. `app.memo(key, version, create)` reuses a subtree at the same call site in the same session. Change the version whenever the content **or the captured actions** change. Up to 256 entries survive a render; entries unused in it expire.
- In `update`, `context.batch(actions)` queues actions in order and redraws once after processing them. A single update can enqueue at most 4,096 actions, including those queued by its children.

## Store data on the device {#storage}

`app.save(name, text)` stores a text and returns `false` when the system refuses. `app.load(name)` returns it, or an empty `Option`, and `app.remove(name)` deletes it. Use [`json.serialize` and `json.deserialize<T>`](../examples/data-formats#json) to store your records.

The web version uses `localStorage`, where most browsers allow about 5 MB for each site. The Android and desktop versions use private files of the application. The texts are not encrypted, so do not store passwords in them.

## Call a server {#requests}

An `update` function must return at once. To do slow work, add a third parameter of type `AppContext<Action>`:

```vela
async fn read_async(address: Text) -> Text {
    let result = await app.request_async("GET", address);
    match result {
        case Ok(response) { return $"{response.status}: {response.body}"; }
        case Err(message) { return message; }
    }
}

fn update(state: State, action: Action, context: AppContext<Action>) -> State {
    match action {
        case Load {
            context.perform(read_async(state.address), Action.Loaded);
            return state with { is_loading: true };
        }
        case Loaded(text) { return state with { is_loading: false, text: text }; }
    }
}
```

`context.perform(work, action)` waits without blocking the screen and then sends an action with the result. `context.after(milliseconds, action)` sends an action later.

`app.request_async(method, url, body, headers, timeout_ms)` returns `Result<AppResponse, Text>`. Only the first two arguments are required, and the default time limit is 30 seconds. An answer such as 404 is `Ok` with its status. `Err` means that there was no answer.

- **Web:** the server must [allow the origin](./rest) of the site with `http.allow_origin`.
- **Android:** the system accepts only `https`, except for `localhost`, `127.0.0.1` and `10.0.2.2`, the address of your computer from the emulator.

## Work without a connection {#offline}

The package `examples/packages/tasks-app` is a complete application. It stores each task on the device first. When you set the address of a server, it sends the changes, retries later if there is no connection, and joins the tasks that other devices created.

::: code-group

<<< @/../examples/packages/tasks-app/src/ui/app.vela [ui/app.vela]

<<< @/../examples/packages/tasks-app/src/domain/changes.vela [domain/changes.vela]

<<< @/../examples/packages/tasks-app/src/data/server.vela [data/server.vela]

<<< @/../examples/packages/tasks-app/src/domain/models.vela [domain/models.vela]

<<< @/../examples/packages/tasks-app/tests/app.vela [tests/app.vela]

:::

Its server is the [task API](../overview/tareas) of this repository. Start it, allow the address of your site, and enter `http://127.0.0.1:8081` in the settings of the application:

```powershell
cd examples/packages/tasks-api
$env:TAREAS_ORIGEN = 'http://localhost:8096'
vela run .
```

`app.is_online()` says whether the device has a network. It does not say whether your server answers, so handle `Err` too.

## Test the application {#tests}

`app.test` takes the same arguments as `app.run` and returns an application without a screen. Each test starts with an empty device.

| Method | Use |
| --- | --- |
| `click(text)` | Press a button |
| `write(label, text)`, `submit(label)` | Type in a text box, or press Enter in it |
| `check(label, value)`, `choose(label, option)` | Change a check box or a list |
| `back()` | Go back. It returns `false` when there is no previous screen. |
| `send(action)` | Run an action directly |
| `respond(method, url, status, body)` | Prepare the answer of a server |
| `await test.settled_async()` | Wait until the pending work ends |
| `state`, `screen()` | Read the state, or the screen as text |

A test fails when two controls have the same text, because a person could not tell them apart either.

## Describe the application {#description}

Put a file with the name of the main source and the extension `.app.json` next to it, such as `src/main.app.json`:

<<< @/../examples/apps/notes.app.json

| Setting | Value |
| --- | --- |
| `id` | A lowercase name with dots. It must not change after you publish the application, because it selects the stored data. |
| `title` | Up to 36 characters |
| `version` | Three numbers from 0 to 999. Android installs an update only when the version grows. |
| `color` | The main color, such as `#3557c9`. The compiler adjusts it so that the text stays readable. |
| `language` | A language code such as `en` or `es` |
| `icon` | A square PNG of 512 to 2048 pixels. Without it, the compiler draws one. |
| `assets` | A folder with pictures and other files |

Every setting is optional.

## Publish {#publish}

| Target | Result | Needs |
| --- | --- | --- |
| `--target web` | A folder with static files | Only the .NET SDK |
| `--target android` | An APK for ARM64 and x86-64 | A JDK, Android platform 35 or later, Build Tools and the NDK |
| `--target desktop` | A native program | The [native build tools](./targets) of your system. Add `--mode framework-dependent` for a quick build that needs .NET. |

### Web {#web}

Upload the folder to any static host that uses HTTPS. A browser keeps the application after the first visit, offers to install it, and starts it without a connection. A new version arrives in the background and is used on the next visit.

To try it on your computer, serve the folder over HTTP. Browsers do not run WebAssembly modules from a `file` address.

```sh
vela build Notes --target web --output site
python -m http.server 8096 --bind 127.0.0.1 --directory site
```

### Android {#android}

Set `JAVA_HOME` and `ANDROID_HOME`. The build writes two files:

- `…-test.apk` has a signature that the compiler creates on your computer. Install it with `adb install -r` to try the application. Later builds use the same signature, so they update it and keep its data.
- `…-unsigned.apk` is the file to distribute. Sign it with your own key and the [Android tools](https://developer.android.com/tools/apksigner).

The package asks for network access only when the program sends requests or shows pictures from other addresses. It needs Android 7 or later.

### Desktop {#desktop}

The result is one folder with the program, its libraries and the assets. The first native build takes a couple of minutes. Pass the same `--target desktop` on each system, because a build produces a program only for the system that runs it.

## Know the limits {#limits}

- iOS is not available. Apple requires macOS and Xcode to build and sign an application. An iPhone can install the web version from the Share menu of Safari.
- The module covers forms, lists and pages. It has no canvas, animations, notifications, camera or location.
- Android builds run on x86-64 emulators in our tests. The ARM64 library is built but was not run on a phone.
- The desktop version was tested on Windows and on Linux with X11. It was not tested on macOS.
- The web version was tested in Chromium, Firefox and WebKit, the engine of Safari. It was not tested on an iPhone.
- An application cannot link native Vela libraries. The web version also has no server, database or gRPC modules.

## Size of the example {#size}

These are the results of `tasks-app`, with storage, JSON and requests to a server.

| Version | Size |
| --- | --- |
| Web | 2.6 MB to download |
| Android | 2.6 MB with both processors |
| Desktop on Windows, native | 41 MB on disk, without a separate .NET |
| Desktop on Linux, native | 37 MB on disk, without a separate .NET |
