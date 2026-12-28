import { readFileSync } from 'node:fs';
import { defineConfig, type DefaultTheme } from 'vitepress';

const version = readFileSync(new URL('../../VERSION', import.meta.url), 'utf8').trim();
const base = '/VelaMiniCompiler/';
const github = 'https://github.com/stescobedo92/VelaMiniCompiler';

// Use identical relative paths so VitePress switches language on the current page.
type Link = [path: string, en: string, es: string];
type Section = [en: string, es: string, pages: Link[]];

const sections: Section[] = [
  ['Overview', 'Panorama general', [
    ['/overview/', 'Scope and support', 'Alcance y soporte'],
    ['/overview/support', 'End-to-end checks', 'Pruebas de extremo a extremo'],
    ['/overview/next', 'Vela 0.7.0 in practice', 'Vela 0.7.0 en la práctica'],
    ['/overview/platforms', 'Application and firmware targets', 'Destinos para aplicaciones y firmware'],
    ['/overview/release-06', 'Vela 0.6.0 in practice', 'Vela 0.6.0 en la práctica'],
    ['/overview/development', 'Development examples', 'Ejemplos de desarrollo'],
    ['/overview/performance', 'Performance', 'Rendimiento'],
    ['/overview/produccion', 'Production readiness', 'Preparación para producción'],
    ['/overview/modulos', 'Projects and modules', 'Proyectos y módulos'],
    ['/overview/tareas', 'Tasks API', 'API de tareas'],
    ['/overview/evolucion', 'Compiler roadmap', 'Evolución del compilador'],
  ]],
  ['Getting started', 'Primeros pasos', [
    ['/', 'Introduction', 'Introducción'],
    ['/getting-started/install', 'Installation', 'Instalación'],
    ['/getting-started/first-program', 'Quick start', 'Primer programa'],
    ['/getting-started/examples', 'First projects', 'Primeros proyectos'],
  ]],
  ['Language', 'Lenguaje', [
    ['/language/specification', 'Language contracts', 'Contratos del lenguaje'],
    ['/language/grammar', 'Grammar', 'Gramática'],
    ['/language/tour', 'Tour', 'Recorrido'],
    ['/language/collections', 'Collections', 'Colecciones'],
    ['/language/diagnostics', 'Diagnostics', 'Diagnósticos'],
  ]],
  ['Guides', 'Guías', [
    ['/guides/apps', 'Web, Android and desktop apps', 'Aplicaciones web, Android y escritorio'],
    ['/guides/gui', 'Desktop GUI', 'Interfaz de escritorio'],
    ['/guides/ui-strategy', 'UI strategy', 'Estrategia de interfaz'],
    ['/guides/text-and-numbers', 'Text and numbers', 'Texto y números'],
    ['/guides/failures', 'Handle failures', 'Controlar los fallos'],
    ['/guides/data', 'Databases', 'Bases de datos'],
    ['/guides/secrets-and-encryption', 'Secrets and encryption', 'Secretos y cifrado'],
    ['/guides/json', 'JSON', 'JSON'],
    ['/guides/date-and-time', 'Date and time', 'Fecha y hora'],
    ['/guides/rest', 'REST APIs and HTTP client', 'API REST y cliente HTTP'],
    ['/guides/protect-api', 'Protect an API', 'Proteger una API'],
    ['/guides/swagger', 'OpenAPI and Swagger', 'OpenAPI y Swagger'],
    ['/guides/dependency-injection', 'Dependency injection', 'Inyección de dependencias'],
    ['/guides/graphql', 'GraphQL', 'GraphQL'],
    ['/guides/grpc', 'gRPC', 'gRPC'],
    ['/guides/packages', 'Packages and registries', 'Paquetes y registros'],
    ['/guides/publish-packages', 'Publish and consume packages', 'Publicar y consumir paquetes'],
    ['/guides/run-registry', 'Run your own registry', 'Ejecutar un registro propio'],
    ['/guides/testing', 'Testing and coverage', 'Pruebas y cobertura'],
    ['/guides/performance-tuning', 'Measure and improve performance', 'Medir y mejorar el rendimiento'],
    ['/guides/debugging', 'Debugging with vela-dap', 'Depuración con vela-dap'],
    ['/guides/concurrency', 'Structured concurrency', 'Concurrencia estructurada'],
    ['/guides/parallel', 'Use several cores', 'Usar varios núcleos'],
    ['/guides/simd', 'Compute four numbers at a time', 'Calcular cuatro números a la vez'],
    ['/guides/native-interop', 'Native interop (FFI/ABI)', 'Interoperabilidad nativa'],
    ['/guides/targets', 'Targets and publishing', 'Destinos y publicación'],
  ]],
  ['Examples', 'Ejemplos', [
    ['/examples/', 'Find an example', 'Buscar un ejemplo'],
    ['/examples/language-lab', 'Functions, types and failures', 'Funciones, tipos y errores'],
    ['/examples/collection-types', 'Choosing collections', 'Elegir colecciones'],
    ['/examples/files-and-processes', 'Files and processes', 'Archivos y procesos'],
    ['/examples/project-tools', 'CLI and package workflows', 'CLI y paquetes'],
    ['/examples/network-services', 'HTTP, GraphQL, gRPC and TCP', 'HTTP, GraphQL, gRPC y TCP'],
    ['/examples/http-pipeline', 'Controllers and access rules', 'Controladores y acceso'],
    ['/examples/data-formats', 'JSON, YAML and binary streams', 'JSON, YAML y flujos binarios'],
    ['/examples/sql-engines', 'SQL on three engines', 'SQL en tres motores'],
    ['/examples/desktop', 'Desktop controls', 'Controles de escritorio'],
    ['/examples/native-targets', 'Native code and WebAssembly', 'Código nativo y WebAssembly'],
  ]],
  ['Step-by-step lessons', 'Lecciones paso a paso', [
    ['/examples/hello-control-flow', 'Hello and control flow', 'Saludo y flujo de control'],
    ['/examples/records-enums-match', 'Records, enums and match', 'Registros, enumeraciones y match'],
    ['/examples/advanced-collections', 'Advanced collections', 'Colecciones avanzadas'],
    ['/examples/json-file-report', 'JSON file report', 'Informe JSON'],
    ['/examples/sqlite-notes', 'SQLite notes', 'Notas con SQLite'],
    ['/examples/rest-api', 'REST API with authorization', 'API REST con autorización'],
    ['/examples/swagger-api', 'API with Swagger', 'API con Swagger'],
    ['/examples/dependency-injection', 'Dependency injection', 'Inyección de dependencias'],
    ['/examples/concurrent-pipeline', 'Concurrent pipeline', 'Procesamiento concurrente'],
    ['/examples/package-flow', 'Publish and consume a package', 'Publicar y consumir un paquete'],
    ['/examples/gui-form', 'Desktop GUI form', 'Formulario de escritorio'],
    ['/examples/gui-workspace', 'GUI workspace', 'Ventana con pestañas y árbol'],
    ['/examples/native-library', 'Native library and C caller', 'Biblioteca nativa y cliente C'],
    ['/examples/debug-session', 'Debug a stopped program', 'Depurar un programa en pausa'],
  ]],
  ['Reference', 'Referencia', [
    ['/reference/cli', 'CLI', 'CLI'],
    ['/reference/core-modules', 'Core modules', 'Módulos principales'],
    ['/reference/standard-library', 'Standard library', 'Biblioteca estándar'],
    ['/reference/stability', 'Stability policy', 'Política de estabilidad'],
    ['/reference/security', 'Security model', 'Modelo de seguridad'],
    ['/registry-security', 'Registry security', 'Seguridad del registro'],
    ['/security-semantic-review', '0.4 security review', 'Revisión de seguridad 0.4'],
    ['/reference/architecture', 'Architecture', 'Arquitectura'],
  ]],
  ['Release', 'Versiones', [
    ['/release/installers', 'Installers', 'Instaladores'],
    ['/release/changelog', 'Changelog', 'Historial de cambios'],
  ]],
];

function theme(spanish: boolean): DefaultTheme.Config {
  const t = (en: string, es: string) => spanish ? es : en;
  const page = ([path, en, es]: Link) => ({ text: t(en, es), link: (spanish ? '/es' : '') + path });
  return {
    nav: [
      page(['/overview/', 'Overview', 'Resumen']),
      page(['/getting-started/install', 'Guide', 'Guía']),
      page(['/language/tour', 'Language', 'Lenguaje']),
      page(['/examples/', 'Examples', 'Ejemplos']),
      page(['/reference/cli', 'Reference', 'Referencia']),
      {
        text: `v${version}`,
        items: [
          { text: t('Releases', 'Versiones'), link: github + '/releases' },
          page(['/release/changelog', 'Changelog', 'Historial de cambios']),
          page(['/release/installers', 'Installers', 'Instaladores']),
        ],
      },
    ],
    sidebar: sections.map(([en, es, pages]) => ({
      text: t(en, es), items: pages.map(page), collapsed: false,
    })),
    editLink: {
      pattern: github + '/edit/master/docs/:path',
      text: t('Edit this page on GitHub', 'Editar esta página en GitHub'),
    },
    footer: {
      message: t('Official Vela documentation · Native-first compiler', 'Documentación oficial de Vela · Compilador nativo'),
      copyright: 'Copyright © 2026 Sergio Triana Escobedo',
    },
    outline: { level: [2, 3], label: t('On this page', 'En esta página') },
    docFooter: { prev: t('Previous page', 'Anterior'), next: t('Next page', 'Siguiente') },
    lastUpdated: { text: t('Last updated', 'Última actualización') },
    langMenuLabel: t('Change language', 'Cambiar idioma'),
    sidebarMenuLabel: t('Menu', 'Menú'),
    returnToTopLabel: t('Return to top', 'Volver arriba'),
    skipToContentLabel: t('Skip to content', 'Ir al contenido'),
    darkModeSwitchLabel: t('Appearance', 'Apariencia'),
    darkModeSwitchTitle: t('Switch to dark theme', 'Activar tema oscuro'),
    lightModeSwitchTitle: t('Switch to light theme', 'Activar tema claro'),
    notFound: {
      title: t('Page not found', 'Página no encontrada'),
      quote: t('Check the address or return to the documentation.', 'Comprueba la dirección o vuelve a la documentación.'),
      linkLabel: t('Home', 'Inicio'), linkText: t('Go home', 'Ir al inicio'),
    },
  };
}

export default defineConfig({
  title: 'Vela',
  description: 'Vela language and compiler. Native AOT, desktop software, web APIs and development tools.',
  lang: 'en-US',
  cleanUrls: true,
  lastUpdated: true,
  base,
  locales: {
    root: { label: 'English', lang: 'en-US', themeConfig: theme(false) },
    es: {
      label: 'Español',
      lang: 'es-MX',
      description: 'Lenguaje y compilador Vela. Native AOT, aplicaciones de escritorio, API web y herramientas de desarrollo.',
      themeConfig: theme(true),
    },
  },
  srcExclude: ['README.md', 'releasing.md', 'Vela-language.md', 'Vela-collections.md', '_archive/**', 'versions/**'],
  markdown: { languageAlias: { vela: 'csharp' } },
  head: [
    ['link', { rel: 'icon', href: `${base}favicon.svg` }],
    ['meta', { name: 'theme-color', content: '#2DD4BF' }],
    ['meta', { property: 'og:title', content: 'Vela' }],
    ['meta', { property: 'og:type', content: 'website' }],
  ],
  themeConfig: {
    siteTitle: 'Vela',
    logo: { light: '/logo/light.svg', dark: '/logo/dark.svg', alt: 'Vela' },
    i18nRouting: true,
    socialLinks: [{ icon: 'github', link: github }],
    search: {
      provider: 'local',
      options: {
        locales: {
          es: {
            translations: {
              button: { buttonText: 'Buscar', buttonAriaLabel: 'Buscar en la documentación' },
              modal: {
                displayDetails: 'Mostrar detalles', resetButtonTitle: 'Limpiar búsqueda',
                backButtonTitle: 'Volver', noResultsText: 'Sin resultados para',
                footer: {
                  selectText: 'Seleccionar', selectKeyAriaLabel: 'Intro',
                  navigateText: 'Navegar', navigateUpKeyAriaLabel: 'Flecha arriba',
                  navigateDownKeyAriaLabel: 'Flecha abajo', closeText: 'Cerrar', closeKeyAriaLabel: 'Escape',
                },
              },
            },
          },
        },
      },
    },
  },
});
