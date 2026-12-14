---
title: Invite someone to your workspace
description: Give a photographer access to curate shots or invite a Viewer to see photographs. The person joins with their own sign-in.
---

1. As Owner or Administrator, open **Settings → Members → Invitations**. Enter the recipient’s **Email address**.
2. Choose **Offered role**. Keep **Viewer** for someone who will browse eligible shots, choose **Curator** for someone who will rate and release them, or **Administrator** for someone who will configure the workspace. Check the [permissions for each role](../use/workspace.md#understand-your-role), then choose **Create invitation**.
3. Give the recipient the workspace’s sign-in address. Once signed in, they [review and join the workspace](../use/workspace.md#join-an-invited-workspace). The invitation expires after 24 hours.
4. In **Settings → Members**, choose **Refresh members** to check that the person joined with the intended role.

## Recover or renew an invitation

An existing verified user sees the invitation in ShutterSpool. An account awaiting email verification receives verification steps from the sign-in service and keeps its password. New users receive an account-setup email. Each recipient must join explicitly. ShutterSpool finds the recipient’s account or creates one through the configured Keycloak sign-in service.

Check the saved offer and its setup-email result separately. If the invitation was saved but the email failed, use the offered retry action. If the service accepted the email but it does not arrive, ask the recipient to check spam. Contact the operator if enrollment is unavailable or the account is rejected.

**Renew invitation** supersedes the previous offer and starts a fresh 24 hours with the selected role. **Cancel invitation** stops an unused offer. An issued offer survives the inviter leaving or changing role. Removing the recipient invalidates their pending offers and any old Join retry. To invite a removed member back, choose **Create invitation** with their email. You can renew a pending, expired or cancelled invitation. Accepted offers and offers invalidated by removal require a new invitation if the person later needs to rejoin.

## Change or remove access

In **Settings → Members**, select a Viewer, Curator or Administrator’s new **Role** and choose **Save role**. To revoke access, open **More actions** for the member, choose **Remove member…**, and confirm.

The list shows each member’s preferred username or display name alongside their role. A verified email can appear once an active member opens this workspace and their sign-in provider supplies it. The email serves as the member’s label if no name is available. If you see **Name unavailable** for an active member, ask them to open the workspace, then choose **Refresh members**. Confirm who the member is before changing their access. An invitation leaves the existing membership intact.

When the date is known, **Joined** shows when the member first received access, even if they later rejoined.

Only an Owner can appoint, demote or remove another Owner. To hand over ownership, open **More actions** for the active member taking over, choose **Make Owner…**, and confirm. Once the new Owner is in place, select the previous Owner’s new role under **Demote to**, choose **More actions → Demote Owner…**, and confirm. The workspace must keep at least one active Owner.

For a Viewer, [choose which photographs they can see](./viewers.md).

## Recover Owner access

If an Owner cannot sign in, use the identity provider's native account recovery or ask its trusted administrator to restore access to that same account. Another Owner who can sign in can manage membership normally. If no Owner account can be recovered, contact the deployment operator for exceptional maintenance.
Ordinary restart or an identity-provider administrator role cannot take over a workspace.

## When access changes

A role change or removal applies to new requests, including the next photograph in a bulk action. A read or release already authorized may finish. Removing membership leaves previously authorized delivery work in place and keeps the account signed in.

Live connections recheck access within 60 seconds and on reconnect. Files already delivered stay with the recipient. Android devices check [saved previews after reconnecting](../use/android.md#browse-saved-photos-offline-on-android).

If a membership or Viewer setting changed while you were editing, refresh and check the saved state before trying again. [How the server enforces access changes](../../../architecture/authentication-and-authorization.md#roles-and-access-changes).
