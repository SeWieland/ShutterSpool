# Code and documentation style

Prefer readable, intention-revealing code and explicit failure behavior.
Follow [.editorconfig](../../.editorconfig), [Directory.Build.props](../../Directory.Build.props), and pinned toolchains.
Use domain-accurate names and focused types. Comments explain constraints and decisions; warning suppressions need a reason.
Keep orchestration readable and extract substantive decisions when that improves understanding or testing.
Do not extract trivial guards or introduce indirection merely to satisfy a pattern.
Put the operation's `CancellationToken cancellationToken` last in method signatures, including interfaces and test helpers.
Keep optional inputs before it; use a final `cancellationToken = default` when those inputs are optional.

## Dependencies and simplicity

Use [system boundaries](../architecture/system-boundaries.md) as the component vocabulary.
Implement behavior vertically across its participating layers and Web UI, with feature folders only for real code.
Domain must not reference persistence, protocol, cache, preview or hosting packages.
Application owns use cases and ports; Infrastructure implements adapters; Server composes them.
HTTP DTOs stay beside endpoints and the frontend client is generated from OpenAPI.

Reuse existing code, platform features and installed dependencies before adding machinery.
Preserve opaque streamed-original references and honest provider-specific publication semantics.
Possible consumers alone do not justify generic repositories, base entities, event buses, plugin frameworks or empty projects.
Validate inputs at their owning boundary; avoid repeating checks whose guarantees are already established.
Recheck mutable state where an operation relies on it. Preserve accessibility, error handling, security and media-safety checks.
A deliberate shortcut comment names its known limit and upgrade trigger.

## UI and tests

Follow [UI guidance](ui.md), [PRODUCT.md](../../PRODUCT.md), and the implemented [visual system](../../DESIGN.md).
Use typed Vue components and composables for shared behavior, existing Nuxt UI/native controls and shared theme tokens.
Authorization and durable workflow decisions remain on Server.
Tests express observable behavior and realistic failures with independently derived expectations.
Avoid mirrored implementation assertions, test-count targets and speculative test frameworks.
The [test guide](../../tests/README.md) distinguishes policy, persistence, architecture and browser evidence.

## Documentation ownership

| Information | Home |
| --- | --- |
| Purpose and durable design constraints | PRODUCT.md |
| Implemented app visual system | DESIGN.md and .impeccable/design.json. The manual uses the app's visual vocabulary. |
| Sending and saving photographs, curation, release, delivery results and Trash recovery | [Use Cases](../site/content/use/index.md) |
| Creating camera Sources, configuring destinations and rules, inviting members, setting Viewer permissions and managing workspace storage within the installation's allocation | [Workspace Administration](../site/content/admin/index.md) |
| Installation, maintenance and recovery | [Operate manual](../site/content/operate/index.md) and shared [offline package procedures](../../deploy/README.md) |
| First development check and cross-component guidance | [Develop manual](../site/content/develop/index.md) |
| Component behavior and runnable commands | Short component README and source |
| Architecture views | [Development architecture topics](../site/content/develop/architecture.md) and the [LikeC4 model](../site/model) |
| Contribution and agent conventions | CONTRIBUTING.md, AGENTS.md and focused style/UI guides |
| Version and artifact conventions | [Release policy](release-policy.md) |
| Published release notes | The GitHub Release body for the exact tag |

Write for humans first, with bounded pages, short paragraphs and descriptive links.
Use steps for tasks and tables for real comparisons. Put stop conditions immediately before the action they govern.
Keep a detail when it helps a reader act, understand a boundary or recover safely.
Let the picture carry its explanation. Give informative pictures a useful accessible name. Add a visible caption or paragraph only when it supplies a decision, exception or next step the picture leaves open. Keep offline procedures self-contained.
Design manual diagrams for native LikeC4 exploration in the article’s theme. Give Development examples and diagrams room on a laptop or desktop. Read photographer tasks and relevant operating procedures on a phone.
Follow the [manual authoring and verification guide](../site/README.md) for Markdown and LikeC4 changes.
Give each task one owning page. Link to it wherever another reader needs the same steps or must hand work to someone with the required authorization.
State the required role at the handoff so the reader knows whom to ask and where to resume.
Update the fact's owner when behavior changes.
Distinguish implemented capabilities from unavailable features, synthetic evidence from real hardware, and generated candidates from published releases.
Check local paths and anchors when changing navigation.
