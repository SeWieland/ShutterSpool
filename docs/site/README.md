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
python -m http.server 8080 --bind 127.0.0.1 --directory .output/public
```

Open `http://127.0.0.1:8080`. The Python 3 standard library server serves `.output/public` on loopback and returns HTTP 404 for missing pages. Reading and bundled Docus search use the static assets. Preview builds exclude sitemaps and use noindex. A hosted edition requires a completed release and its matching source, package and release notes.

For the browser smoke check, use the [sample edition](build/release.example.json). Set its flag in the build shell before running `npm run build` and serving the output on port 8080. The sample uses a fictional tag.

```sh
export SHUTTERSPOOL_DOCS_SAMPLE=1
```

```powershell
$env:SHUTTERSPOOL_DOCS_SAMPLE = '1'
```

Keep the Python server running. In a second terminal in `docs/site`, set `SHUTTERSPOOL_DOCS_SOURCE_COMMIT` to the same checkout revision, then run these commands.

```sh
npx --no playwright install chromium
npm run test:static
```

The static artifact carries [`edition.json`](server/routes/edition.json.get.ts) with its kind, optional version and the producing Git commit. CI names the artifact `docs-site-<sourceCommit>-attempt-<n>` after the checked-out revision and workflow attempt. The archive includes the tested HTML, search data, and assets. Source maps used for coverage stay out of the archive.

## Author content

Put public Markdown under [content](content), with `use/index.md`, `operate/index.md` and `develop/index.md` as the entry files. Keep the camera topic at `use/camera.md` and the changelog at `changelog.md`. Use lowercase slugs for new Markdown pages and relative links with the actual extension, such as `./camera.md#send-a-test-photograph`. The build resolves those links to site routes. A relative link to another repository document resolves against the producing commit. Put cleared images under `public/media` and refer to them by relative path from Markdown.

Put the title and opening sentence in the Docus frontmatter (`title` and `description`). Begin the body with the first task heading. Use the same installation, certificate and recovery Markdown in Operating and in the extracted package. Place each stop condition immediately before the action it governs. Give every diagram a descriptive full-size link and a visible sentence that answers the question with images unavailable.

The versioned entry points are `/help?version=<exact-tag>` and `/help/camera?version=<exact-tag>`. The exact current edition opens the relevant hosted page. The archive list uses verified topic paths for published releases. Unsupported, missing and development versions offer an explicit preview and the published release list.

## Edit architecture views

The [model](model/architecture.c4) defines the diagrams in [Architecture](content/develop/architecture.md). From `docs/site/model`, use the pinned Node and npm versions above.

```sh
npm ci --engine-strict --ignore-scripts
npm run validate
npx --no playwright install chromium
npm run render
```

On Linux hosts missing Chromium system libraries, use `npx --no playwright install --with-deps chromium`. Review the affected labelled PNGs in [public/media/architecture](public/media/architecture), update the decision beside each view, then commit the model and its exports together. The normal manual build serves those checked-in images.

For a new diagram, add its filename, title and explanation heading to the [full-size viewer](app/pages/diagrams/%5Bname%5D.vue). Keep the Markdown link pointed at the PNG so it also opens in the source checkout.
