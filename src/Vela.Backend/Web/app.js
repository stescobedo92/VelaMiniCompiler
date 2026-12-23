import { dotnet } from "./_framework/dotnet.js";

const storage = "__STORAGE__";
const output = null;
const root = document.getElementById("app");
const status = document.getElementById("status");
const decoder = new TextDecoder();
// The names of the kinds of view, in the order of ViewKind in Vela.App.Runtime.
const kinds = ["", "column", "row", "card", "screen", "heading", "text", "button", "input", "check", "select", "image", "link", "divider", "progress", "empty"];
const styles = [[1, "v-primary"], [2, "v-danger"], [4, "v-muted"], [8, "v-grow"]];
const views = new Map([[0, { node: root, content: root }]]);
const ids = new WeakMap();
let host;

function report(error) {
    console.error(error);
}

function send(id, kind, text, number) {
    try {
        host.Handle(id, kind, text, number);
    } catch (error) {
        report(error);
    }
}

function element(tag, className, ...children) {
    const node = document.createElement(tag);
    if (className) node.className = className;
    node.append(...children);
    return node;
}

function editor(view, tag) {
    const control = document.createElement(tag);
    if (view.control) {
        control.value = view.control.value;
        view.control.replaceWith(control);
    } else {
        view.node.append(control);
    }
    control.addEventListener("input", () => send(view.id, 2, control.value, 0));
    control.addEventListener("keydown", event => {
        // Enter adds a line to a text of several lines, and confirms a word in an input method.
        if (event.key === "Enter" && !event.isComposing && view.style & 512 && (tag === "input" || event.ctrlKey || event.metaKey)) {
            event.preventDefault();
            send(view.id, 1, "", 0);
        }
    });
    view.control = control;
}

function create(id, kind) {
    const name = kinds[kind];
    const view = { id, name, style: 0 };
    const label = tag => {
        view.label = element("span");
        view.node = element(tag, "", view.label);
    };
    switch (name) {
        case "screen":
            view.label = element("h1");
            view.label.tabIndex = -1;
            view.back = element("button", "v-back");
            view.back.type = "button";
            view.back.hidden = true;
            view.back.setAttribute("aria-label", "__BACK__");
            view.back.addEventListener("click", () => send(id, 1, "", 0));
            view.content = element("main", "v-content");
            view.node = element("div", "", element("header", "v-bar", view.back, view.label), view.content);
            break;
        case "column":
        case "row":
        case "card":
            view.node = view.content = element("div");
            break;
        case "heading":
            view.node = view.label = element("h2");
            break;
        case "text":
            view.node = view.label = element("p");
            break;
        case "button":
            view.node = view.label = view.control = element("button");
            view.control.type = "button";
            view.control.addEventListener("click", () => send(id, 1, "", 0));
            break;
        case "input":
            label("label");
            editor(view, "input");
            break;
        case "check":
            label("label");
            view.control = element("input");
            view.control.type = "checkbox";
            view.control.addEventListener("change", () => send(id, 3, "", view.control.checked ? 1 : 0));
            view.node.prepend(view.control);
            break;
        case "select":
            label("label");
            view.control = element("select");
            view.control.addEventListener("change", () => send(id, 3, "", view.control.selectedIndex));
            view.node.append(view.control);
            break;
        case "image":
            view.node = element("img");
            view.node.loading = "lazy";
            view.node.decoding = "async";
            view.node.alt = "";
            break;
        case "link":
            view.node = view.label = element("a");
            view.node.target = "_blank";
            view.node.rel = "noopener noreferrer";
            break;
        case "divider":
            view.node = element("hr");
            break;
        case "progress":
            view.node = element("progress");
            view.node.max = 100;
            view.node.value = 0;
            break;
        default:
            view.node = element("span");
            view.node.hidden = true;
            break;
    }
    view.node.classList.add("v-" + name);
    views.set(id, view);
    ids.set(view.node, id);
}

function setText(view, text) {
    if (view.label) view.label.textContent = text;
    else view.node.alt = text;
}

function setValue(view, value) {
    if (view.name === "image") {
        if (value) view.node.src = value;
        else view.node.removeAttribute("src");
    } else if (view.name === "link") {
        if (value) view.node.href = value;
        else view.node.removeAttribute("href");
    } else if (view.control.value !== value) {
        view.control.value = value;
    }
}

function setNumber(view, number) {
    if (view.name === "check") view.control.checked = number !== 0;
    else if (view.name === "select") view.control.selectedIndex = number;
    else if (number < 0) view.node.removeAttribute("value");
    else view.node.value = number;
}

function setStyle(view, style) {
    view.style = style;
    for (const [flag, name] of styles) view.node.classList.toggle(name, (style & flag) !== 0);
    if (view.name === "input") {
        const tag = style & 256 ? "textarea" : "input";
        if (view.control.localName !== tag) editor(view, tag);
        if (tag === "input") {
            view.control.type = style & 32 ? "password" : style & 128 ? "email" : "text";
            view.control.inputMode = style & 64 ? "decimal" : style & 128 ? "email" : "";
            view.control.enterKeyHint = style & 512 ? "done" : "";
        }
    }
    if (view.control) view.control.disabled = (style & 16) !== 0;
    if (view.back) view.back.hidden = (style & 512) === 0;
}

function forget(view) {
    view.node.remove();
    views.delete(view.id);
    // The patch names only the outer view, so the views inside it are found through the page.
    for (const node of view.node.getElementsByTagName("*")) views.delete(ids.get(node));
}

function apply(patch, canGoBack) {
    const bytes = patch.slice();
    const data = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
    let at = 0;
    const int = () => {
        const value = data.getInt32(at, true);
        at += 4;
        return value;
    };
    const text = () => {
        const length = int();
        at += length;
        return decoder.decode(bytes.subarray(at - length, at));
    };
    const title = document.title;
    while (at < bytes.length) {
        const operation = bytes[at++];
        const id = int();
        const view = views.get(id);
        switch (operation) {
            case 1: create(id, bytes[at++]); break;
            case 2: setText(view, text()); break;
            case 3: setValue(view, text()); break;
            case 4: setNumber(view, int()); break;
            case 5: setStyle(view, int()); break;
            case 6: {
                const options = Array.from({ length: int() }, () => new Option(text()));
                view.control.replaceChildren(...options);
                view.control.selectedIndex = -1;
                break;
            }
            case 7: {
                const child = views.get(int()).node;
                view.content.insertBefore(child, view.content.children[int()] ?? null);
                break;
            }
            case 8: view.node.remove(); break;
            case 9: forget(view); break;
            default: throw new Error("Unknown operation " + operation);
        }
    }

    const heading = root.querySelector("h1");
    if (heading?.textContent && heading.textContent !== title) {
        document.title = heading.textContent;
        // The control that the user pressed is gone, so the next screen starts at its title.
        if (started && (document.activeElement === document.body || !document.activeElement)) heading.focus();
    }
    wanted = canGoBack;
    synchronize();
}

// The back button of the browser goes back inside the application while a screen has somewhere to go back to.
let started = false;
let wanted = false;
let pushed = history.state?.vela === true;
let leaving = false;

function synchronize() {
    if (leaving || wanted === pushed) return;
    pushed = wanted;
    if (wanted) {
        history.pushState({ vela: true }, "");
    } else {
        leaving = true;
        history.back();
    }
}

addEventListener("popstate", event => {
    if (leaving) {
        leaving = false;
        synchronize();
        return;
    }
    const isInside = event.state?.vela === true;
    if (pushed === isInside) return;
    pushed = isInside;
    if (isInside) {
        synchronize();
        return;
    }
    try {
        if (!host.Back()) synchronize();
    } catch (error) {
        report(error);
        synchronize();
    }
});

// A message is not delayed in a page that is in the background, unlike a timer.
const channel = new MessageChannel();
channel.port1.onmessage = () => {
    try {
        host.RunWork();
    } catch (error) {
        report(error);
    }
};

function load(name) {
    try {
        return localStorage.getItem(storage + name);
    } catch (error) {
        report(error);
        return null;
    }
}

function save(name, text) {
    try {
        if (text === null || text === undefined) localStorage.removeItem(storage + name);
        else localStorage.setItem(storage + name, text);
        return true;
    } catch (error) {
        report(error);
        return false;
    }
}

async function request(method, address, body, headers, timeout) {
    const list = new Headers();
    for (let index = 0; index < headers.length; index += 2) list.append(headers[index], headers[index + 1]);
    const signal = AbortSignal.timeout(timeout);
    try {
        const response = await fetch(address, { method, headers: list, body: body === "" ? undefined : body, signal });
        return response.status + " " + await response.text();
    } catch (error) {
        // .NET shows an Error with its class before the message, and a text as it is.
        throw signal.aborted ? `The server did not answer in ${timeout} ms.` : `The request failed: ${error.message}`;
    }
}

/** Stores the application on the device, and looks for a new version now and when the user returns after an hour. */
async function keepOnDevice() {
    const isStored = Boolean(navigator.serviceWorker?.controller);
    const registration = await navigator.serviceWorker?.register("./vela-worker.js", { updateViaCache: "none" });
    if (!registration) return;
    let last = 0;
    const update = () => {
        if (document.visibilityState !== "visible" || !navigator.onLine || Date.now() - last < 3600000) return;
        last = Date.now();
        // Without a connection to the server, the application goes on with the version that it has.
        registration.update().catch(() => {});
    };
    if (isStored) update();
    else last = Date.now();
    document.addEventListener("visibilitychange", update);
}

try {
    const runtime = await dotnet
        .withConfig({ globalizationMode: "invariant" })
        .withModuleConfig({ print: line => console.log(line), printErr: line => console.error(line) })
        .create();
    runtime.setModuleImports("vela-app", { apply, schedule: () => channel.port2.postMessage(0), online: () => navigator.onLine, load, save, request });
    const main = runtime.getConfig().mainAssemblyName;
    host = (await runtime.getAssemblyExports("Vela.App.Runtime.dll")).Vela.App.BrowserHost;
    await runtime.runMain(main, []);
    started = true;
    status.textContent = "";
    if (isSecureContext) await keepOnDevice().catch(report);
} catch (error) {
    status.textContent = root.childElementCount ? "" : "__FAILED__\n" + error;
    report(error);
}
