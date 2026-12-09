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
npm ci --prefix model --engine-strict --ignore-scripts
aspire start --apphost apphost.cs --non-interactive
aspire wait manual --apphost apphost.cs
aspire describe --apphost apphost.cs
```

Open the `manual` endpoint from the Aspire resource list. When finished, stop this AppHost with `aspire stop --apphost apphost.cs`. Aspire uses the repository's .NET SDK and the AppHost's pinned integrations. For a direct preview use `npm run dev`.

## Build and verify

```sh
npm test
npm run build
python -c "import mimetypes, runpy; mimetypes.add_type('image/webp', '.webp'); runpy.run_module('http.server', run_name='__main__')" 8080 --bind 127.0.0.1 --directory .output/public
```

Open `http://127.0.0.1:8080`. The Python 3 standard library server serves the static files on loopback. The command sets the WebP media type so full-size photographs open in the browser even when the host lacks a file association. Missing pages return HTTP 404. Reading and bundled Docus search use the static assets. Preview builds exclude sitemaps and use noindex. A hosted edition requires a completed release and its matching source, package and release notes.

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

## Publish or restore a manual edition

Use the **Publish manual edition** workflow on `main`. Its `prepare` operation takes a completed GitHub Release tag. It verifies the Compose archive, manifest, tag and final notes, builds from the tag and checks the static files in Chromium. The run summary identifies the archive SHA-256. Download `manual-candidate` and inspect the edition, roadmap, Feedback, changelog, search and Help before the first cutover.

Configure GitHub Pages to use GitHub Actions, the custom domain `docs.shutterspool.com` and enforced HTTPS. Restrict its `github-pages` environment to `main` and require the designated reviewer. Keep the `manual-pages-archive` data branch available to the trusted publisher and restrict other writers. The workflow creates this branch on the first authorized switch and stores each selected archive by SHA-256, independently of Actions artifact expiry.

1. For a reviewed archive, dispatch `publish` with its exact tag, SHA-256 and preparation run ID. Review the staged identity before approving the deployment environment. After approval, the publisher rechecks the completed release, tag, package and notes against the selected archive before reserving the switch.
2. To restore a previously deployed edition, dispatch `rollback` with its original tag and archive SHA-256. Cached pages can still load their own scripts, search database, images, diagrams and route data. Check `/edition.json`, the changelog and both Help routes after the switch.
3. Rollback pauses forward publication. Dispatch `resume` for the latest selected release or a newer completed release, with its exact digest. A stored archive needs no preparation run ID. A later reservation rejects stale workflow reruns.

If a switch loses its confirmation, later switches stop. Open the recorded run and attempt, check the Pages deployment step and compare the live `/edition.json` with the pending and previous archives. Dispatch `recover` with the pending tag and digest. A successful Pages step restores rollback eligibility without republishing. When the request definitely failed and the prior site still serves, select **abandon_failed**. Recovery checks the exact attempt and terminal provider result before restoring the previous publication state. An ambiguous outcome keeps the switch pending. Retry a failed publication in a fresh dispatch after recovery.

If the `github-pages` artifact expired while awaiting approval, the deployment step reports that it could not find the artifact. Use **abandon_failed** when recovery verifies that the step stopped before requesting deployment. A fresh publication dispatch stages the stored archive again.

The workflow retains immutable assets from earlier switches. If the combined site approaches the host's size limit, leave the current generation serving while the maintainer selects a retention or hosting change.

## Author content

Put public Markdown under [content](content). The manual opens on [Use Cases](content/use/index.md) at `/`, with `/use` as its canonical address. Desktop and mobile navigation continue with [Workspace Administration](content/admin/index.md), [Operating ShutterSpool](content/operate/index.md), [Development](content/develop/index.md), [Roadmap](content/roadmap.md) and [Feedback](content/feedback.md), in that order. Put new tasks under the section that [owns them](../contributing/style.md#documentation-ownership). Link to the owning page where a reader needs someone with additional authorization to continue.

Keep the camera topic at `use/camera.md` and the changelog at `changelog.md`. Use lowercase slugs for new Markdown pages and relative links with the actual extension, such as `../admin/index.md#create-a-source-for-the-camera`. The build resolves those links to site routes. A relative link to another repository document resolves against the producing commit. Put cleared images under `public/media` and refer to them by relative path from Markdown.

Put the title and opening sentence in the Docus frontmatter (`title` and `description`). Begin the body with the first task heading. Use the same installation, certificate and recovery Markdown in Operating and in the extracted package. Place each stop condition immediately before the action it governs. Follow the [documentation style guide](../contributing/style.md#documentation-ownership) for pictures and diagrams.

The versioned entry points are `/help?version=<exact-tag>` and `/help/camera?version=<exact-tag>`. The exact current edition opens the relevant hosted page. The archive list uses verified topic paths for published releases. Unsupported, missing and development versions offer an explicit preview and the published release list.

## Edit architecture views

Edit [architecture.c4](model/architecture.c4) to change a view or its relationships. Both `npm run dev` and `npm run build` validate the model and generate the local web component with the locked LikeC4 1.61.1. To run just that step from `docs/site`, use `npm run diagrams`. The [model build script](model/package.json) runs `likec4 codegen webcomponent --customization ./manual-view.mjs -o ../public/architecture.js .`. Commit the model and its article together. The generated script belongs to the static artifact.

To embed a view, give its Markdown link a paragraph of its own. Use the model's view ID after `likec4:` in the link title. The optional GitHub line range lets a source reader jump to the same decision. For example, from [the architecture article](content/develop/architecture.md):

```markdown
[Read the project dependencies in the model](../../model/architecture.c4#L40-L44 "likec4:dependencies")
```

Open **Explore diagram**, or Tab to a relationship and press Enter. In a sequence, activate **Start** and use the arrow keys to follow the branches. Press Escape to leave the walkthrough, then Escape again to close the explorer and return to the article.
