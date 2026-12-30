# Contributing to ShutterSpool

## Set up a checkout

Follow the [Develop manual](docs/site/content/develop/index.md#prepare-the-checkout) for the pinned tools, locked restore and first check.
Keep generated artifacts, deployment keys, tokens and media outside Git.

Update direct NuGet package versions in [Directory.Packages.props](Directory.Packages.props).
If a version update leaves a stale `packages.lock.json` (`NU1004`), run these commands from the repository root.

```sh
dotnet restore ShutterSpool.slnx --force-evaluate
dotnet restore ShutterSpool.slnx --locked-mode
```

Review and commit the affected lockfiles with the version change, including changes in downstream projects that reference the updated dependencies.
The Server's NuGet notice collector reads packaged license and notice files. For packages with a reviewed standard license expression and repository rule, it checks that the package's exact upstream commit has the same reviewed license and notice text; routine version bumps need no manifest edit. If the check fails, review the changed expression, provenance or documents before updating the [notice manifest](tools/dotnet-notices/manifest.json). Other fallbacks remain version-specific.

Restore, typecheck, test and build the frontend from `src/ShutterSpool.Web` using the [Web instructions](src/ShutterSpool.Web/README.md#build-and-check).
There is no root `package.json`.
Follow [AppHost setup](src/ShutterSpool.AppHost/README.md#start-the-development-environment) to supply persistent development secrets, prepare application data and start the full environment.
Camera edges are opt-in and require their documented ports and certificate setup.

## Make a focused change

Find the code you need in the [source map](src/README.md). The [architecture views](docs/site/content/develop/architecture.md) show how the components work together.
Explain the observable problem and intended result. Preserve durable acceptance, original identity, privacy and recovery boundaries.
Follow [code style](docs/contributing/style.md), [structured logging conventions](docs/contributing/logging.md) for log events, and [UI guidance](docs/contributing/ui.md) for visible changes.
Add meaningful regression checks for changed behavior and choose the relevant real PostgreSQL/filesystem checks when persistence or concurrency changes.
The [test guide](tests/README.md) explains required dependencies, explicit skips and the limits of synthetic evidence.

After an HTTP contract change, build Server and regenerate the affected [participant](src/ShutterSpool.Web/README.md#build-and-check) or [operations](src/ShutterSpool.Operations.Web/README.md) client. Verify repeated generation is deterministic.

## Update the documentation

The [documentation index](docs/README.md) points to guides for photographers, workspace administrators, installation operators and developers.
Update the [owning task](docs/contributing/style.md#documentation-ownership) in the same change as the behavior. Link to that task from other guides, including when a reader needs someone with additional authorization to continue. Use the affected screenshot, architecture view or compatibility evidence where the reader depends on it.

| Change | Update and check |
| --- | --- |
| Camera transfer behavior | Update the [Use Cases camera task](docs/site/content/use/camera.md) for sending and checking photographs, and its [tested camera conditions](docs/site/content/use/camera.md#which-cameras-have-been-tested) for compatibility evidence. Update the [Workspace Administration setup task](docs/site/content/admin/index.md) for Source creation or credentials. Verify the transfer and resulting state. Label synthetic and physical-camera evidence distinctly. |
| Delivery routing or results | Update [Workspace Administration](docs/site/content/admin/delivery.md) for destination and rule setup or [Use Cases](docs/site/content/use/delivery.md) for releasing photographs and checking delivery results. |
| Workspace access or storage | Update the relevant Workspace Administration task for [invitations](docs/site/content/admin/members.md), [Viewer permissions](docs/site/content/admin/viewers.md) or [workspace capacity](docs/site/content/admin/storage.md). Send host, allocation and identity-provider procedures to [Operating ShutterSpool](docs/site/content/operate/index.md). |
| Recovery procedure | Edit the shared [package procedure](deploy/operations/README.md) and check the affected path from [Operate](docs/site/content/operate/index.md). Follow it from the extracted archive with hosted docs unavailable. |
| Renamed project boundary | Update the [project dependencies view](docs/site/content/develop/architecture.md#where-may-server-reference-infrastructure) and relevant component README. Run the [architecture checks](docs/site/README.md#edit-architecture-views) and follow the changed relationship in the view. |

Use the [manual workspace](docs/site/README.md#author-content) for relative Markdown links and assets. Follow its [test and static build commands](docs/site/README.md#build-and-verify) and check that changed links and anchors work in Git.

## Submit a reviewable change

Keep one coherent change per branch and use semantic commit messages, such as `fix: preserve delivery target after retry`.
Describe the concrete behavior, checks performed and material limits in the pull request.
Changes to `main` require a pull request, verified commit signatures, a merge commit, passing `verify` and `Dependency review` checks, and resolved review conversations.
Maintainers can [enable GitHub auto-merge on individual pull requests](https://docs.github.com/en/pull-requests/how-tos/merge-and-close-pull-requests/automatically-merging-a-pull-request) to merge once all requirements are met.
CodeQL merge protection requires completed analysis and blocks qualifying new high/critical security findings or errors in changed code. GitHub exempts Dependabot PRs analyzed by default setup from this gate; `verify` and `Dependency review` remain required.
CI reports a separate `SonarQube Quality Gate` check on pull requests to `main`. Dependabot PRs skip it. For fork contributions that need Sonar analysis, a maintainer can review the change and open a PR from a branch in this repository.
After accepting an issue in SonarQube Cloud, a maintainer can open the Actions run with the latest successful SonarQube analysis for the current PR head and rerun only `SonarQube Quality Gate`. If analysis or its coverage handoff failed, recover the analysis first.
Force-pushing or deleting `main` is blocked. There is no required approval count while the project has one maintainer; this does not replace the review expectations below.
Workflows from external contributors require maintainer approval before running. Keep actions pinned to full commit SHAs and request only the token permissions each job needs.
Review substantive changes for behavior, code quality and documentation. Inspect visible changes with the keyboard and on the devices used for the task. The [manual style guide](docs/contributing/style.md#documentation-ownership) identifies the reading context for each audience.
Use synthetic photographs and controlled endpoints in review evidence.
Do not publish packages, deploy, modify production data or contact external recipients as part of an ordinary contribution.

The [release conventions](docs/contributing/release-policy.md) describe shared versions, artifact identity, compatibility and published notes.
Report vulnerabilities using the [security policy](SECURITY.md), rather than a public issue.

## Contribution rights

Submit only material you have the right to contribute.
Your original contributions are provided under the project's [MIT License](LICENSE).
Identify any third-party material and its source, preserve its license and notices, and explain any redistribution requirements.
Do not submit credentials, private media or material with uncertain provenance.
