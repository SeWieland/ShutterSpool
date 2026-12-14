# ShutterSpool manual workspace

Use Aspire CLI 17.0.1 and the Node version in [package.json](package.json). Check `npm --version`. If needed, install the pinned npm with `npm install --global --ignore-scripts npm@12.2.3` before restoring dependencies. The build and tests use the exact checkout revision. Set it in the shell that will run Aspire, Nuxt, or the smoke test. Refresh it after switching commits.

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

Open `http://127.0.0.1:8080`. The Python 3 standard library server serves the static files on loopback. The command sets the WebP media type so full-size photographs open in the browser even when the host lacks a file association. Missing pages return HTTP 404. Reading and bundled Docus search use the static assets. Preview and sample builds exclude sitemaps and use noindex.

For the browser smoke check, use the [sample edition](build/release.example.json). Set its flag in the build shell before running `npm run build` and serving the output on port 8080. The fixture includes fictional editions and a historical archive.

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

Release indexing and its tests use the system Git installation. For a different installation, set `SHUTTERSPOOL_GIT_EXECUTABLE` to the absolute path to Git.

## Publish the manual

In the repository's Pages settings, select **GitHub Actions** as the source, set the custom domain to `docs.shutterspool.com`, and enforce HTTPS. Restrict the `github-pages` environment to `main`. [GitHub Pages setup](https://docs.github.com/en/pages/getting-started-with-github-pages/configuring-a-publishing-source-for-your-github-pages-site)

The [Publish manual workflow](../../.github/workflows/manual-pages.yml) runs after pushes to `main` and after a [tagged release publishes](../../.github/workflows/release.yml). To rebuild manually, choose **Run workflow** on `main` in the Actions tab. The workflow builds `docs/site/.output/public` and deploys it to the `github-pages` environment. The public manual includes a sitemap and records the source commit in `/edition.json`.

## Author content

Put public Markdown under [content](content). The manual opens on [Use Cases](content/use/index.md) at `/`, with `/use` as its canonical address. Desktop and mobile navigation continue with [Workspace Administration](content/admin/index.md), [Operating ShutterSpool](content/operate/index.md), [Development](content/develop/index.md), [Roadmap](content/roadmap.md) and [Feedback](content/feedback.md), in that order. Put new tasks under the section that [owns them](../contributing/style.md#documentation-ownership). Link to the owning page where a reader needs someone with additional authorization to continue.

Keep the camera topic at `use/camera.md` and the changelog at `changelog.md`. Use lowercase slugs for new Markdown pages and relative links with the actual extension, such as `../admin/index.md#create-a-source-for-the-camera`. The build resolves those links to site routes. A relative link to another repository document resolves against the producing commit. Put cleared images under `public/media` and refer to them by relative path from Markdown.

Put the title and opening sentence in the Docus frontmatter (`title` and `description`). Begin the body with the first task heading. Use the same installation, certificate and recovery Markdown in Operating and in the extracted package. Place each stop condition immediately before the action it governs. Follow the [documentation style guide](../contributing/style.md#documentation-ownership) for pictures and diagrams.

The versioned entry points are `/help?version=<exact-tag>` and `/help/camera?version=<exact-tag>`. The Pages build indexes published release tags and checks their documentation paths. When the site's source commit matches a release, its Help links open the hosted edition. Other indexed releases link to the documentation in their exact tags. Once the Pages build for a new release finishes, check both Help routes with its tag. Unrecognized or missing versions can open the current manual or the published release list.

## Edit architecture views

Edit [architecture.c4](model/architecture.c4) to change a view or its relationships. Both `npm run dev` and `npm run build` generate the local web component with the locked LikeC4 1.61.1. Run `npm run diagrams` to regenerate the component on its own, or `npm --prefix model run validate` for model diagnostics. Commit the model and its article together. The generated script belongs to the static artifact.

To embed a view, give its Markdown link a paragraph of its own. Use the model's view ID after `likec4:` in the link title. The optional GitHub line range lets a source reader jump to the same decision. For example, from [the architecture article](content/develop/architecture.md):

```markdown
[Read the project dependencies in the model](../../model/architecture.c4#L40-L44 "likec4:dependencies")
```

Open **Explore diagram**, or Tab to a relationship and press Enter. In a sequence, activate **Start** and use the arrow keys to follow the branches. Press Escape to leave the walkthrough, then Escape again to close the explorer and return to the article.
