// Uses the published web version of examples/packages/tasks-app in Chromium, Firefox and WebKit, the engine of Safari.
//
//   npm install --no-save playwright && npx playwright install chromium firefox webkit
//   vela build examples/packages/tasks-app --target web --output site
//   node eng/tests/app-browsers.mjs site [chromium firefox webkit]
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import { extname, join, normalize, resolve } from 'node:path';

const playwright = createRequire(join(process.env.PLAYWRIGHT_ROOT ?? process.cwd(), 'package.json'))('playwright');
const [folder, ...names] = process.argv.slice(2);
const site = resolve(folder);
const types = { '.html': 'text/html; charset=utf-8', '.js': 'text/javascript', '.css': 'text/css', '.png': 'image/png', '.webmanifest': 'application/manifest+json' };

/** Serves the site, and a list of tasks with the routes that the application calls. */
async function serve() {
  const tasks = [];
  const server = createServer(async (request, response) => {
    const path = decodeURIComponent(new URL(request.url, 'http://site').pathname);
    const json = (status, value) => response.writeHead(status, { 'Content-Type': 'application/json' }).end(JSON.stringify(value));
    if (path.startsWith('/tareas')) {
      let body = '';
      for await (const part of request.setEncoding('utf8')) body += part;
      const id = Number(path.split('/')[2]);
      if (request.method === 'GET') return json(200, tasks);
      if (request.method === 'POST') {
        const task = { id: tasks.length + 1, titulo: '', estado: 'pendiente', ...JSON.parse(body) };
        tasks.push(task);
        return json(201, task);
      }
      Object.assign(tasks[id - 1], JSON.parse(body));
      return json(200, tasks[id - 1]);
    }
    try {
      const data = await readFile(join(site, normalize(path === '/' ? '/index.html' : path)));
      response.writeHead(200, { 'Cache-Control': 'no-cache', 'Content-Type': types[extname(path) || '.html'] ?? 'application/octet-stream' }).end(data);
    } catch {
      response.writeHead(404).end();
    }
  });
  await new Promise((ready) => server.listen(0, '127.0.0.1', ready));
  return {
    tasks,
    url: `http://127.0.0.1:${server.address().port}`,
    stop: () => new Promise((stopped) => { server.close(stopped); server.closeAllConnections(); }),
  };
}

for (const name of names.length ? names : ['chromium', 'firefox', 'webkit']) {
  const server = await serve();
  const browser = await playwright[name].launch();
  try {
    const page = await browser.newPage();
    page.setDefaultTimeout(15_000);
    const problems = [];
    page.on('pageerror', (error) => problems.push(error.message));
    page.on('console', (message) => message.type() === 'error' && problems.push(message.text()));

    const start = performance.now();
    await page.goto(server.url);
    await page.getByRole('heading', { name: 'Tasks' }).waitFor();
    const started = performance.now() - start;

    // The keyboard and the button both add a task.
    const draft = page.getByLabel('New task');
    await draft.fill('Café ñ 🎉');
    await draft.press('Enter');
    await page.getByRole('checkbox', { name: 'Café ñ 🎉' }).waitFor();
    await draft.fill('Second');
    await page.getByRole('button', { name: 'Add' }).click();
    await page.getByRole('checkbox', { name: 'Second' }).waitFor();
    assert.equal(await draft.inputValue(), '');

    await page.getByRole('checkbox', { name: 'Second' }).check();
    await page.getByLabel('Show').selectOption({ label: 'Done' });
    await page.getByRole('checkbox', { name: 'Café ñ 🎉' }).waitFor({ state: 'detached' });
    assert.equal(await page.getByRole('checkbox').count(), 1);

    // The device keeps the tasks.
    await page.reload();
    await page.getByRole('checkbox', { name: 'Café ñ 🎉' }).waitFor();
    assert.equal(await page.getByRole('checkbox', { name: 'Second' }).isChecked(), true);

    // The changes reach a server.
    await page.getByRole('button', { name: 'Settings' }).click();
    await page.getByLabel('Address of the server').fill(server.url + '/');
    await page.getByRole('button', { name: 'Save' }).click();
    await page.getByText('Everything is on the server.').waitFor();
    assert.deepEqual(server.tasks.map((task) => [task.titulo, task.estado]).sort(), [['Café ñ 🎉', 'pendiente'], ['Second', 'completada']]);
    assert.deepEqual(problems, []);

    // Without a server the application opens and keeps working.
    await page.evaluate(() => navigator.serviceWorker.ready.then(() => undefined));
    await page.reload();
    await page.getByRole('heading', { name: 'Tasks' }).waitFor();
    await server.stop();
    await page.reload();
    await page.getByRole('checkbox', { name: 'Second' }).waitFor();
    await page.getByLabel('New task').fill('Offline');
    await page.getByLabel('New task').press('Enter');
    await page.getByRole('checkbox', { name: 'Offline' }).waitFor();
    console.log(`${name} ${browser.version()}: passed, first screen in ${Math.round(started)} ms`);
  } finally {
    await browser.close();
    await server.stop().catch(() => undefined);
  }
}
