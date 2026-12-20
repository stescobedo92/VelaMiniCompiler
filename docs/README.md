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
- `getting-started/`, `language/`, `guides/`, `examples/`, `reference/`,
  `release/` — Markdown pages (the sidebar in `config.ts` is the table of contents)
- `public/` — favicon and logos served at the site root
- `Vela-language.md`, `Vela-collections.md`, `releasing.md`, `versions/`, and
  `_archive/` are kept in the repo but excluded from the published site

## Production

- Pushes to `master` or `feat/vela-0.5-features` that touch `docs/` (or a
  manual workflow dispatch) build with `npm run docs:build` and deploy
  `docs/.vitepress/dist` through the official Pages actions.
- `npm run docs:build` fails on dead internal links, so a green build is the
  link check.
