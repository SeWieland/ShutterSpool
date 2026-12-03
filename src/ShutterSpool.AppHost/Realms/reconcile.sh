#!/bin/sh
set -eu

/bin/sh /opt/shutterspool/select-login-theme.sh --check

if [ -n "${SHUTTERSPOOL_APP_ORIGIN:-}" ]; then
  case "$SHUTTERSPOOL_APP_ORIGIN" in https://*) ;; *) echo 'The application origin must use HTTPS.' >&2; exit 1;; esac
  case "${SHUTTERSPOOL_APP_ORIGIN#https://}" in ''|*[!][a-zA-Z0-9.:-]*) echo 'The application origin must be a bare HTTPS origin.' >&2; exit 1;; esac
fi

if ! printf '%s\n' "$SHUTTERSPOOL_ADMIN_SUBJECT" | grep -Eq '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$'; then
  printf '%s\n' 'ShutterSpool administrator subject must be a UUID.' >&2
  exit 1
fi
username=$(printf '%s' "$SHUTTERSPOOL_ADMIN_USERNAME" | LC_ALL=C tr -d '\000-\037\177')
if [ -z "$username" ] || [ "$username" != "$SHUTTERSPOOL_ADMIN_USERNAME" ]; then
  printf '%s\n' 'ShutterSpool administrator username must be nonempty and contain no control characters.' >&2
  exit 1
fi

attempt=0
until /opt/keycloak/bin/kcadm.sh config credentials --server http://keycloak:8080 --realm master --user "$KEYCLOAK_ADMIN" --password "$KEYCLOAK_ADMIN_PASSWORD"; do
  attempt=$((attempt + 1))
  [ "$attempt" -lt 30 ] || exit 1
  sleep 2
done

if ! /opt/keycloak/bin/kcadm.sh get realms/shutterspool >/dev/null 2>&1; then
  /opt/keycloak/bin/kcadm.sh create realms -f /opt/shutterspool/shutterspool-realm.json
  # Initial Owner login needs no email; preserve operator profile policy on subsequent runs.
  /opt/keycloak/bin/kcadm.sh update users/profile -r shutterspool -f /opt/shutterspool/shutterspool-user-profile.json
fi

# Email verification is a fresh-realm default; preserve the operator's later policy.
/opt/keycloak/bin/kcadm.sh update realms/shutterspool --no-merge -s registrationAllowed=false
for action in VERIFY_EMAIL UPDATE_PASSWORD; do
  /opt/keycloak/bin/kcadm.sh update "authentication/required-actions/$action" -r shutterspool -s enabled=true
done

/bin/sh /opt/shutterspool/select-login-theme.sh

client_id() {
  /opt/keycloak/bin/kcadm.sh get clients -r shutterspool -q clientId="$1" | sed -n 's/.*"id"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' | head -n 1
}

reconcile_client() {
  local client_name="$1" config_file="$2" id
  id=$(client_id "$client_name")
  if [ -n "$id" ]; then
    /opt/keycloak/bin/kcadm.sh update "clients/$id" -r shutterspool -f "/opt/shutterspool/$config_file"
  else
    /opt/keycloak/bin/kcadm.sh create clients -r shutterspool -f "/opt/shutterspool/$config_file"
    id=$(client_id "$client_name")
  fi
  printf '%s' "$id"
}

mapper_id() {
  local client_uuid="$1" mapper_name="$2"
  /opt/keycloak/bin/kcadm.sh get "clients/$client_uuid/protocol-mappers/models" -r shutterspool | tr '\n' ' ' | sed -n "s/.*\"id\"[[:space:]]*:[[:space:]]*\"\([^\"]*\)\"[[:space:]]*,[[:space:]]*\"name\"[[:space:]]*:[[:space:]]*\"$mapper_name\".*/\1/p"
}

reconcile_mapper() {
  local client_uuid="$1" mapper_name="$2" id
  shift 2
  id=$(mapper_id "$client_uuid" "$mapper_name")
  [ -z "$id" ] || /opt/keycloak/bin/kcadm.sh delete "clients/$client_uuid/protocol-mappers/models/$id" -r shutterspool
  /opt/keycloak/bin/kcadm.sh create "clients/$client_uuid/protocol-mappers/models" -r shutterspool "$@"
}

scope_id() {
  local scope_name="$1" requirement="${2:-required}" scopes rows id
  scopes=$(/opt/keycloak/bin/kcadm.sh get client-scopes -r shutterspool --fields name,id --format csv) || return 1
  rows=$(printf '%s\n' "$scopes" | sed -n "/^\"$scope_name\",/p")
  if [ -z "$rows" ] && [ "$requirement" = optional ]; then return 0; fi
  id=$(printf '%s\n' "$rows" | sed "s/^\"$scope_name\",\"\([a-zA-Z0-9_-]*\)\"$/\1/")
  case "$id" in
    ''|*[!a-zA-Z0-9_-]*) printf 'Expected one Keycloak %s scope.\n' "$scope_name" >&2; return 1;;
    *) printf '%s' "$id";;
  esac
}

server_client=$(reconcile_client shutterspool-server shutterspool-server-client.json)
if [ -n "${SHUTTERSPOOL_ENROLLMENT_CLIENT_SECRET:-}" ]; then
  admin_scope=$(scope_id kc-admin-api)

  enrollment_client=$(reconcile_client shutterspool-enrollment shutterspool-enrollment-client.json)
  # Updating client settings does not reconcile scope mappings. Remove an optional mapping before making it default.
  optional_scopes=$(/opt/keycloak/bin/kcadm.sh get "clients/$enrollment_client/optional-client-scopes" -r shutterspool --fields id --format csv)
  if printf '%s\n' "$optional_scopes" | grep -Fxq "\"$admin_scope\""; then
    /opt/keycloak/bin/kcadm.sh delete "clients/$enrollment_client/optional-client-scopes/$admin_scope" -r shutterspool
  fi
  /opt/keycloak/bin/kcadm.sh update "clients/$enrollment_client/default-client-scopes/$admin_scope" -r shutterspool -n
  /opt/keycloak/bin/kcadm.sh update "clients/$enrollment_client" -r shutterspool -s "secret=$SHUTTERSPOOL_ENROLLMENT_CLIENT_SECRET"
  /opt/keycloak/bin/kcadm.sh add-roles -r shutterspool --uusername service-account-shutterspool-enrollment --cclientid realm-management --rolename manage-users
fi
web_client=$(reconcile_client shutterspool-web shutterspool-web-client.json)
reconcile_mapper "$web_client" shutterspool-server-audience -f /opt/shutterspool/shutterspool-server-audience-mapper.json
reconcile_mapper "$web_client" shutterspool-email-verified -f /opt/shutterspool/shutterspool-email-verified-mapper.json

offline_scope=$(scope_id offline_access optional)
if [ -n "$offline_scope" ]; then
  enrollment_client=${enrollment_client:-$(client_id shutterspool-enrollment)}
  # Keycloak removes either the optional or default assignment of this scope.
  for id in "$web_client" "$server_client" "$enrollment_client"; do
    [ -z "$id" ] || /opt/keycloak/bin/kcadm.sh delete "clients/$id/optional-client-scopes/$offline_scope" -r shutterspool
  done
elif [ -n "${SHUTTERSPOOL_APP_ORIGIN:-}" ]; then
  printf 'Expected one Keycloak offline_access scope for mobile sign-in.\n' >&2
  exit 1
fi

if [ -n "${SHUTTERSPOOL_APP_ORIGIN:-}" ]; then
  /opt/keycloak/bin/kcadm.sh update "clients/$web_client" -r shutterspool \
    -s "redirectUris=[\"$SHUTTERSPOOL_APP_ORIGIN/auth/callback\",\"$SHUTTERSPOOL_APP_ORIGIN/auth/signout\"]" \
    -s "webOrigins=[\"$SHUTTERSPOOL_APP_ORIGIN\"]" \
    -s "attributes.\"post.logout.redirect.uris\"=$SHUTTERSPOOL_APP_ORIGIN/auth/signout"
  mobile_client=$(reconcile_client shutterspool-mobile shutterspool-mobile-client.json)
  /opt/keycloak/bin/kcadm.sh delete "clients/$mobile_client/default-client-scopes/$offline_scope" -r shutterspool
  /opt/keycloak/bin/kcadm.sh update "clients/$mobile_client/optional-client-scopes/$offline_scope" -r shutterspool -n
  # The offline user session is the parent of the mobile client session.
  /opt/keycloak/bin/kcadm.sh update realms/shutterspool --no-merge \
    -s offlineSessionIdleTimeout=7776000 -s offlineSessionMaxLifespanEnabled=true -s offlineSessionMaxLifespan=31536000
  reconcile_mapper "$mobile_client" shutterspool-mobile-resource \
    -s name=shutterspool-mobile-resource -s protocol=openid-connect -s protocolMapper=oidc-audience-mapper \
    -s "config={\"included.custom.audience\":\"$SHUTTERSPOOL_APP_ORIGIN\",\"access.token.claim\":\"true\",\"id.token.claim\":\"false\"}"
fi

administrator_id() {
  /opt/keycloak/bin/kcadm.sh get users -r shutterspool -q username="$SHUTTERSPOOL_ADMIN_USERNAME" -q exact=true --fields id | sed -n 's/.*"id"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p'
}

administrator=$(administrator_id)
new_administrator=false
if [ -z "$administrator" ]; then
  # The normal users endpoint generates its own ID; partial import retains the configured subject.
  username_json=$(printf '%s' "$SHUTTERSPOOL_ADMIN_USERNAME" | sed 's/\\/\\\\/g; s/"/\\"/g')
  /opt/keycloak/bin/kcadm.sh create partialImport -r shutterspool -s ifResourceExists=FAIL \
    -s "users=[{\"id\":\"$SHUTTERSPOOL_ADMIN_SUBJECT\",\"username\":\"$username_json\",\"enabled\":true}]"
  administrator=$(administrator_id)
  new_administrator=true
fi
if [ "$administrator" != "$SHUTTERSPOOL_ADMIN_SUBJECT" ]; then
  printf '%s\n' 'Configured ShutterSpool administrator subject does not match the existing Keycloak account. Correct the deployment subject; the account was preserved.' >&2
  exit 1
fi

# Bootstrap credentials belong only to the account-creation operation. An
# existing passwordless account may be intentionally passwordless; fail closed
# and require an operator to repair an interrupted initial setup explicitly.
if [ "$new_administrator" = true ]; then
  /opt/keycloak/bin/kcadm.sh set-password -r shutterspool --username "$SHUTTERSPOOL_ADMIN_USERNAME" --new-password "$SHUTTERSPOOL_ADMIN_PASSWORD"
else
  credentials=$(/opt/keycloak/bin/kcadm.sh get "users/$administrator/credentials" -r shutterspool --fields type)
  if ! printf '%s' "$credentials" | grep -Eq '"type"[[:space:]]*:[[:space:]]*"password"'; then
    printf '%s\n' 'The existing ShutterSpool administrator has no password credential. Reconcile will not assign the bootstrap password to an existing account; complete credential recovery with a trusted Keycloak administrator, then retry.' >&2
    exit 1
  fi
fi
