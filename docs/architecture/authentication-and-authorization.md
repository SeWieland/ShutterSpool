# Authentication and authorization

## The short version

[Workspace access](../site/content/develop/architecture.md#when-may-a-protected-read-return-media) shows when Server may return private data. A signed-in person still needs current local authority in the selected workspace.

## Why there are two decisions

The configured OpenID Connect issuer identifies a person by issuer and subject. PostgreSQL holds the workspace grant. Revoking that grant blocks new admissions even while the token remains valid. An invitation instead requires its exact bound recipient.

## Protected request and revocation

Server verifies signature, issuer, audience and expiry, then checks current permission and media visibility. Bulk commands recheck each independently committed item. An admitted workflow may still finish after revocation. Cached derivatives require current authorization. Android offline previews use the last confirmed scope until reconnect. [Offline viewing limits](../site/content/use/android.md#browse-saved-photos-offline-on-android)

The live hub closes at token expiry and rechecks local authority every 30 seconds. The legacy event stream also rechecks. Cache loss cannot grant access.

## Roles and access changes

[Workspace roles](../site/content/use/workspace.md#understand-your-role) describes Owner, Administrator, Curator and Viewer capabilities. Server enforces named endpoint policies. Infrastructure applies media visibility before filters and paging.

Membership, Owner and Viewer-policy changes recheck actor authority, target role, revision and remaining Owners inside the tenant transaction. The mutation, audit and operation result commit together. An Administrator cannot change an Owner. The last active Owner cannot leave or be demoted or removed. Only Owners change the offline unlock requirement.

## Invited membership

Keycloak handles account creation, verification and recovery. The tenant offer binds the trusted issuer and subject to a non-Owner role. Joining requires the exact recipient, an unexpired pending offer and a fresh access token with verified email. Completing a native setup link alone grants no membership.

Native account creation, local offer persistence and setup-mail submission may succeed independently. Inspect saved offer state before retrying. An issued offer survives later demotion of its inviter. Removing a recipient invalidates their pending offers. With the independent recovery checkpoint enabled, the transaction also checks the inviter’s current authority. [Operator procedure](../../deploy/operations/README.md#prepare-invited-accounts-and-recipients) · [Recipient guide](../site/content/use/workspace.md#join-an-invited-workspace)

## Bootstrap and recovery

[Provisioning](../../deploy/operations/README.md#workspace-provisioning) records the verified initial Owner once. Restart never grants membership. Provider administration can recover the same identity. For loss of every recoverable Owner identity, follow [Owner login recovery](../../deploy/operations/README.md#owner-login-recovery). Optional member display names authorize nothing.

## Workspace selection

Only complete discovery of one accessible workspace permits automatic selection. Invalid explicit selections fail closed. Selection belongs to the page and each request. Changing it reloads private state. SignalR negotiation tokens bind to the selected workspace. Camera callbacks resolve a private routing handle before Source authorization. [Camera and management requests](../site/content/develop/architecture.md#where-do-camera-and-management-requests-enter)

## Credentials and encryption

### Source credentials: verify, never recover

Use [credential handling](../site/content/develop/architecture.md#which-secret-can-be-recovered) to distinguish generated, custom and stored credentials. When the original Source password is lost, explicitly replace it. A previously admitted upload may finish.

### Destination credentials: encrypt, recover only for delivery

Keep the persistent deployment or enrolled workspace key with the corresponding database backup and outside PostgreSQL. Secret material must stay out of Valkey, logs, telemetry and routine fixtures. [Server configuration](../../src/ShutterSpool.Server/README.md#local-security-configuration)

## Constraints for changes

Keep authorization at Server admission, pure role and visibility policies in Domain, and tenant-local transactional rechecks for access mutations. The browser and provider roles cannot grant workspace membership.

## Current limits

The runtime uses one Server and separate workspace databases and allocations. External OIDC needs the correct client, audience and claims. Automatic account enrollment requires the supported Keycloak integration.
