import { readFileSync } from 'node:fs';
import { defineConfig } from 'vitepress';

const version = readFileSync(new URL('../../VERSION', import.meta.url), 'utf8').trim();
const base = '/VelaMiniCompiler/';

export default defineConfig({
  title: 'Vela',
  description:
    'Native-first language and compiler for desktop GUI and networked APIs: checked semantics, Native AOT output, packages, LSP and a debug adapter.',
  lang: 'en-US',
  cleanUrls: true,
  lastUpdated: true,
  base,

  srcExclude: ['README.md', 'releasing.md', 'Vela-language.md', 'Vela-collections.md', '_archive/**', 'versions/**'],

  markdown: {
    // Vela syntax is brace-and-keyword close to C#, which highlights it faithfully.
    languageAlias: { vela: 'csharp' },
  },

  head: [
    ['link', { rel: 'icon', href: `${base}favicon.svg` }],
    ['meta', { name: 'theme-color', content: '#2DD4BF' }],
    ['meta', { property: 'og:title', content: 'Vela' }],
    ['meta', { property: 'og:description', content: 'Native-first language and compiler for desktop GUI and networked APIs.' }],
    ['meta', { property: 'og:type', content: 'website' }],
  ],

  themeConfig: {
    siteTitle: 'Vela',
    logo: { light: '/logo/light.svg', dark: '/logo/dark.svg', alt: 'Vela' },

    nav: [
      { text: 'Overview', link: '/overview/' },
      { text: 'Guide', link: '/getting-started/install' },
      { text: 'Language', link: '/language/tour' },
      { text: 'Examples', link: '/examples/' },
      { text: 'Reference', link: '/reference/cli' },
      {
        text: `v${version}`,
        items: [
          { text: 'Releases', link: 'https://github.com/stescobedo92/VelaMiniCompiler/releases' },
          { text: 'Changelog', link: '/release/changelog' },
          { text: 'Installers', link: '/release/installers' },
        ],
      },
    ],

    sidebar: {
      '/': [
        {
          text: 'Overview',
          items: [
            { text: 'Alcance y soporte', link: '/overview/' },
            { text: 'Preparación para producción', link: '/overview/produccion' },
            { text: 'Proyectos y módulos', link: '/overview/modulos' },
            { text: 'API de tareas', link: '/overview/tareas' },
            { text: 'Evolución del compilador', link: '/overview/evolucion' },
          ],
        },
        {
          text: 'Getting started',
          items: [
            { text: 'Introduction', link: '/' },
            { text: 'Installation', link: '/getting-started/install' },
            { text: 'Quick start', link: '/getting-started/first-program' },
            { text: 'Example gallery', link: '/getting-started/examples' },
          ],
        },
        {
          text: 'Language',
          collapsed: false,
          items: [
            { text: 'Tour', link: '/language/tour' },
            { text: 'Collections', link: '/language/collections' },
            { text: 'Diagnostics', link: '/language/diagnostics' },
          ],
        },
        {
          text: 'Guides',
          collapsed: false,
          items: [
            { text: 'Desktop GUI', link: '/guides/gui' },
            { text: 'UI strategy', link: '/guides/ui-strategy' },
            { text: 'Databases', link: '/guides/data' },
            { text: 'REST APIs and HTTP client', link: '/guides/rest' },
            { text: 'OpenAPI and Swagger', link: '/guides/swagger' },
            { text: 'Dependency injection', link: '/guides/dependency-injection' },
            { text: 'GraphQL', link: '/guides/graphql' },
            { text: 'gRPC', link: '/guides/grpc' },
            { text: 'Packages and registries', link: '/guides/packages' },
            { text: 'Testing and coverage', link: '/guides/testing' },
            { text: 'Debugging with vela-dap', link: '/guides/debugging' },
            { text: 'Structured concurrency', link: '/guides/concurrency' },
            { text: 'Native interop (FFI/ABI)', link: '/guides/native-interop' },
            { text: 'Targets and publishing', link: '/guides/targets' },
          ],
        },
        {
          text: 'Examples',
          collapsed: false,
          items: [
            { text: 'Overview (simple to complex)', link: '/examples/' },
            { text: 'Hello and control flow', link: '/examples/hello-control-flow' },
            { text: 'Records, enums and match', link: '/examples/records-enums-match' },
            { text: 'Advanced collections', link: '/examples/advanced-collections' },
            { text: 'JSON file report', link: '/examples/json-file-report' },
            { text: 'SQLite notes (parameterized)', link: '/examples/sqlite-notes' },
            { text: 'REST API with an authorized route', link: '/examples/rest-api' },
            { text: 'Swagger-enabled API', link: '/examples/swagger-api' },
            { text: 'Dependency injection', link: '/examples/dependency-injection' },
            { text: 'Concurrent pipeline', link: '/examples/concurrent-pipeline' },
            { text: 'Publish and consume a package', link: '/examples/package-flow' },
            { text: 'Desktop GUI form', link: '/examples/gui-form' },
            { text: 'GUI workspace', link: '/examples/gui-workspace' },
            { text: 'Native library + C caller', link: '/examples/native-library' },
            { text: 'Debug a stopped program', link: '/examples/debug-session' },
          ],
        },
        {
          text: 'Reference',
          collapsed: false,
          items: [
            { text: 'CLI', link: '/reference/cli' },
            { text: 'Core modules', link: '/reference/core-modules' },
            { text: 'Standard library', link: '/reference/standard-library' },
            { text: 'Security model', link: '/reference/security' },
            { text: 'Architecture', link: '/reference/architecture' },
          ],
        },
        {
          text: 'Release',
          items: [
            { text: 'Installers', link: '/release/installers' },
            { text: 'Changelog', link: '/release/changelog' },
          ],
        },
      ],
    },

    socialLinks: [
      { icon: 'github', link: 'https://github.com/stescobedo92/VelaMiniCompiler' },
    ],

    search: {
      provider: 'local',
    },

    editLink: {
      pattern:
        'https://github.com/stescobedo92/VelaMiniCompiler/edit/master/docs/:path',
      text: 'Edit this page on GitHub',
    },

    footer: {
      message: 'Official Vela documentation · Native-first compiler',
      copyright: 'Copyright © 2026 Sergio Triana Escobedo',
    },

    outline: {
      level: [2, 3],
      label: 'On this page',
    },
  },
});
