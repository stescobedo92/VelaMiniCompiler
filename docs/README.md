# Vela documentation (VitePress)

The public documentation site is a VitePress build of this directory,
published to GitHub Pages by `.github/workflows/docs.yml` — the same setup as
the swagger-cpp documentation.

## Preview locally

```powershell
cd docs
npm ci
npm run docs:dev
```

Open the printed local URL (VitePress serves under the `/VelaMiniCompiler/`
base path in production builds; the dev server handles it transparently).

## Structure

- `.vitepress/config.ts` — site title, base path, navigation, sidebar, search
- `.vitepress/theme/` — the default theme plus Vela's teal palette
- `overview/`, `getting-started/`, `language/`, `guides/`, `examples/`, `reference/`,
  `release/` — Markdown pages (the sidebar in `config.ts` is the table of contents)
- `public/` — favicon and logos served at the site root
- `Vela-language.md`, `Vela-collections.md`, `releasing.md`, `versions/`, and
  `_archive/` are kept in the repo but excluded from the published site

## English and Spanish

English is the default at the site root. Add each translation at the same
relative path under `es/`. Keep links within the selected locale and add both
labels in `.vitepress/config.ts`. Use the original heading ID on translated
sections, for example `## Pruebas {#tests}`. The language switcher preserves
the current route and fragment. Import runnable examples with
`<<< @/../examples/...` from either locale.

## Production

- Pushes to `master` or `feat/vela-0.5-features` that touch `docs/` (or a
  manual workflow dispatch) build with `npm run docs:build` and deploy
  `docs/.vitepress/dist` through the official Pages actions.
- The workflow also rebuilds on changes to the stock, Tasks API and integration
  examples imported by the Overview.
- `npm run docs:build` checks internal links, translated page pairs, language
  tags and section anchors in the generated site before deployment.
