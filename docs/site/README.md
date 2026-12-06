# ShutterSpool manual workspace

Use Aspire CLI 17.0.0 and the Node version in [package.json](package.json). Check `npm --version`. If needed, install the pinned npm with `npm install --global --ignore-scripts npm@12.2.3` before restoring dependencies. The build and tests use the exact checkout revision. Set it in the shell that will run Aspire, Nuxt, or the smoke test. Refresh it after switching commits.

```sh
export SHUTTERSPOOL_DOCS_SOURCE_COMMIT="$(git rev-parse --verify HEAD)"
```

```powershell
$env:SHUTTERSPOOL_DOCS_SOURCE_COMMIT = (git rev-parse --verify HEAD)
```

Then run these commands from this folder.

```sh
npm ci --engine-strict --ignore-scripts
aspire start --apphost apphost.cs --non-interactive
aspire wait manual --apphost apphost.cs
aspire describe --apphost apphost.cs
```

Open the `manual` endpoint from the Aspire resource list. When finished, stop this AppHost with `aspire stop --apphost apphost.cs`. Aspire uses the repository's .NET SDK and the AppHost's pinned integrations. For a direct preview use `npm run dev`.

## Build and verify

```sh
npm test
npm run build
docker build --tag shutterspool-manual-preview .
docker run --rm --publish 127.0.0.1:8080:8080 shutterspool-manual-preview
```

Open `http://localhost:8080`. Nginx runs without root privileges. The image serves the same static tree as `.output/public`, with real 404 responses. Reading and bundled Docus search use the static assets. Preview builds exclude sitemaps and use noindex. Set `SHUTTERSPOOL_DOCS_SAMPLE=1` during the build to exercise exact-version Help against the [sample](build/release.example.json). The sample uses a fictional tag. Preview and sample artifacts are for local or CI use. A hosted edition requires a completed release and its matching source, package and release notes.

To run the browser smoke check, install Chromium with `npx --no playwright install chromium` and run `npm run test:static` against the sample image on port 8080.

The static artifact carries [`edition.json`](server/routes/edition.json.get.ts) with its kind, optional version and the producing Git commit. CI names the artifact `docs-site-<sourceCommit>` after the checked-out revision. An archive includes HTML, search data, and assets together.

## Author content

Put public Markdown under [content](content), with `use/index.md`, `operate/index.md` and `develop/index.md` as the entry files. Keep the camera topic at `use/camera.md` and the changelog at `changelog.md`. Use lowercase slugs for new Markdown pages and relative links with the actual extension, such as `./camera.md#send-a-test-photograph`. The build resolves those links to site routes. A relative link to another repository document resolves against the producing commit. Put cleared images under `public/media` and refer to them by relative path from Markdown.

The versioned entry points are `/help?version=<exact-tag>` and `/help/camera?version=<exact-tag>`. The exact current edition opens the relevant hosted page. The archive list uses verified topic paths for published releases. Unsupported, missing and development versions offer an explicit preview and the published release list.
