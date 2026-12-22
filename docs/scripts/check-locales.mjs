import { readFileSync, readdirSync } from 'node:fs';
import { sep } from 'node:path';

// Inspect the generated site, including locale routing and heading IDs.
const dist = new URL('../.vitepress/dist/', import.meta.url);
const base = new URL('https://docs.invalid/VelaMiniCompiler/');
const pages = new Map();
const errors = [];
const exampleFiles = new Set();

// Both translations should render the complete source from the same file.
function checkExamples(path, content) {
  const markdown = readFileSync(new URL('../' + path.replace(/\.html$/, '.md'), import.meta.url), 'utf8');
  const imports = Array.from(markdown.matchAll(/^<<< @\/\.\.\/((?:examples|src)\/[^\s{]+)/gm), match => match[1]);
  if (!imports.length) return imports;
  const blocks = new Set(Array.from(content.matchAll(/<pre\b[^>]*>([\s\S]*?)<\/pre>/g), match =>
    match[1].replace(/<[^>]*>/g, '').replaceAll('&lt;', '<').replaceAll('&gt;', '>')
      .replaceAll('&quot;', '"').replaceAll('&#39;', "'").replaceAll('&amp;', '&').trim()
  ));
  for (const source of imports) {
    const code = readFileSync(new URL('../../' + source, import.meta.url), 'utf8').replaceAll('\r\n', '\n').trim();
    if (!blocks.has(code)) errors.push(path + ' missing complete source of ' + source);
    exampleFiles.add(source);
  }
  return imports;
}

for (const file of readdirSync(dist, { recursive: true })) {
  if (!file.endsWith('.html') || file === '404.html') continue;
  const path = file.split(sep).join('/');
  const html = readFileSync(new URL(path, dist), 'utf8');
  const route = path.replace(/(^|\/)index\.html$/, '$1').replace(/\.html$/, '');
  const lang = route.startsWith('es/') ? 'es-MX' : 'en-US';
  if (!html.includes('<html lang="' + lang + '"')) errors.push(path + ' expected ' + lang);
  // Ignore the navigation bar, where the language switcher intentionally crosses locales.
  const content = html.split('id="VPContent"')[1]?.split('<footer')[0];
  if (!content) throw new Error('Missing page content in ' + path);
  const anchors = new Set(Array.from(html.matchAll(/\bid="([^"]+)"/g), match => match[1]));
  const sections = Array.from(content.matchAll(/<h[23]\b[^>]*\bid="([^"]+)"/g), match => match[1]);
  pages.set(route, { content, lang, anchors, sections, examples: checkExamples(path, content) });
}

for (const [route, { content, lang, sections, examples }] of pages) {
  const counterpart = lang === 'es-MX' ? route.slice(3) : 'es/' + route;
  const translation = pages.get(counterpart);
  if (!translation) {
    errors.push('Missing translation for /' + route);
  } else {
    if (examples.join('\n') !== translation.examples.join('\n')) {
      errors.push(counterpart + ' must include the same source examples as ' + route);
    }
    for (const id of sections) {
      if (!translation.anchors.has(id)) errors.push(counterpart + ' needs a translated section for #' + id);
    }
  }
  const source = new URL(route, base);
  for (const [, href] of content.matchAll(/<a\b[^>]*\bhref="([^"]+)"/g)) {
    const link = new URL(href, source);
    if (link.origin !== base.origin) continue;
    const target = pages.get(link.pathname.slice(base.pathname.length).replace(/\.html$/, ''));
    if (!link.pathname.startsWith(base.pathname) || !target) {
      errors.push(route + ' missing page ' + href);
    } else if (target.lang !== lang) {
      errors.push(route + ' links to another locale ' + href);
    } else if (link.hash && !target.anchors.has(decodeURIComponent(link.hash.slice(1)))) {
      errors.push(route + ' missing heading ' + href);
    }
  }
}

if (!pages.has('') || !pages.has('es/')) errors.push('Missing English or Spanish homepage');
if (errors.length) throw new Error(errors.join('\n'));
console.log('Verified page pairs, languages and internal links across ' + pages.size + ' pages with ' + exampleFiles.size + ' source files.');
