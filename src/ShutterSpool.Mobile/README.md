# Android companion

The source build targets Android 12 (API 31) and later. Current development checks use an Android emulator.
Google Play has `v0.4.0-alpha.1` (build 2) for internal testing. Signed-device qualification is pending.

## Build and check

Use Flutter stable 3.50.1 with its bundled Dart SDK and the Android toolchain. Check your SDK, JDK and Android licenses with `flutter doctor -v`.
Start an Android emulator before running the app.
Run these commands from this directory:

```sh
flutter pub get
flutter analyze
flutter test
flutter devices
flutter run -d <android-device-id>
```

`flutter build apk --debug` builds an APK signed with your local debug certificate.

[Mobile CI](../../.github/workflows/mobile-ci.yml) runs analysis and `flutter test --coverage` for mobile changes. Its `dart-coverage-<attempt>` artifact contains `dart-lcov.info` with repository-relative source paths.

## Build for Play Internal testing

You can build and sign the bundle locally without a Play Console account.

If Play has an upload certificate registered for `com.shutterspool.mobile`, use the matching upload key.
For a first upload with no registered certificate, [create a dedicated upload keystore](https://docs.flutter.dev/deployment/android#create-an-upload-keystore) and back it up.
Keep the keystore, credentials and generated build output outside Git. Set these environment variables for the build process.

| Variable | Value |
| --- | --- |
| `SHUTTERSPOOL_ANDROID_KEYSTORE` | Absolute path to the upload keystore |
| `SHUTTERSPOOL_ANDROID_KEYSTORE_PASSWORD` | Keystore password |
| `SHUTTERSPOOL_ANDROID_KEY_ALIAS` | Upload key alias |
| `SHUTTERSPOOL_ANDROID_KEY_PASSWORD` | Upload key password |

Run `flutter build appbundle --release` from this directory. The bundle is written to `build/app/outputs/bundle/release/app-release.aab`.
Leave Flutter's pub step enabled so it regenerates the Android plugin registrant for release mode.
Use an unused, increasing Android version code for each upload. Set it in `pubspec.yaml` or pass `--build-number` when building.
Uploading to the Internal testing track requires authorized access to the app in Play Console.
Before testing sign-in from a Play install, use the SHA-256 fingerprint of the **Play app-signing certificate** in the [callback host's Android association](../../deploy/README.md#android-sign-in-with-bundled-keycloak).

## Publish to Google Play from GitHub

In `SeWieland/ShutterSpool`, the [tagged release workflow](../../.github/workflows/release.yml) runs for eligible `vX.Y.Z` and `vX.Y.Z-suffix` tags pushed on commits in `main`. After the matching GitHub Release is public, the workflow submits the Android bundle to **Internal testing**, including for stable tags. Configure Google and the GitHub environment before pushing the next release tag.

The Play release notes use the generated GitHub Release notes in English (US), after removing the server installation preamble. Google Play limits notes to 500 Unicode characters per language, so longer notes are truncated with an ellipsis. Empty notes fail the Play job.

### Google Cloud and Play Console

1. Use a Google Cloud project with billing enabled. Enable the Google Play Android Developer API (`androidpublisher.googleapis.com`), IAM, Resource Manager, IAM Service Account Credentials and Security Token Service APIs. Create a dedicated service account for Play uploads. [Play Developer API setup](https://developers.google.com/android-publisher/getting_started)
2. In Play Console **Users and permissions**, invite the service account email. Under **App permissions**, select the existing ShutterSpool app (`com.shutterspool.mobile`) and grant **View app information (read-only)** and **Release apps to testing tracks**. Under **Testing → Internal testing → Testers**, confirm the tester list and copy the opt-in link.
3. In Google Cloud **IAM & Admin → Workload Identity Federation**, create a dedicated pool and an OIDC provider. Set the issuer to `https://token.actions.githubusercontent.com` and use the default audience. Add these attribute mappings.

   ```text
   google.subject=assertion.sub
   attribute.repository_id=assertion.repository_id
   attribute.event_name=assertion.event_name
   attribute.environment=assertion.environment
   attribute.ref=assertion.ref
   attribute.workflow_ref=assertion.workflow_ref
   ```

   Get the numeric repository ID with `gh api repos/SeWieland/ShutterSpool --jq .id`. Set this provider attribute condition, substituting the numeric ID inside the quotes.

   ```text
   assertion.repository_id == 'REPOSITORY_ID' &&
   assertion.event_name == 'push' &&
   assertion.environment == 'play-internal' &&
   assertion.ref.startsWith('refs/tags/v') &&
   assertion.workflow_ref == 'SeWieland/ShutterSpool/.github/workflows/release.yml@' + assertion.ref
   ```

4. On the service account, grant **Workload Identity User** (`roles/iam.workloadIdentityUser`) to `principalSet://iam.googleapis.com/projects/PROJECT_NUMBER/locations/global/workloadIdentityPools/POOL_ID/attribute.repository_id/REPOSITORY_ID`. Use the pool's project **number**. GitHub exchanges its OIDC token for short-lived Play access. [Google federation setup](https://cloud.google.com/iam/docs/workload-identity-federation-with-deployment-pipelines) · [Play Console permissions](https://support.google.com/googleplay/android-developer/answer/9844686)

### GitHub

Under **Settings → Environments**, create `play-internal`. Set **Deployment branches and tags** to **Selected branches and tags** and add a **tag** rule for `v*`. Use a tag ruleset to restrict creation, modification and deletion of release tags to trusted maintainers. Add these values to the environment. [GitHub environment settings](https://docs.github.com/en/actions/how-tos/deploy/configure-and-manage-deployments/manage-environments)

| Kind | Name | Value |
| --- | --- | --- |
| Variable | `PLAY_WORKLOAD_IDENTITY_PROVIDER` | `projects/PROJECT_NUMBER/locations/global/workloadIdentityPools/POOL_ID/providers/PROVIDER_ID` |
| Variable | `PLAY_SERVICE_ACCOUNT` | Service account email invited to Play Console |
| Variable | `ANDROID_UPLOAD_KEY_ALIAS` | Alias of the registered upload key |
| Secret | `ANDROID_UPLOAD_KEYSTORE_BASE64` | Single-line Base64 of the keystore containing the existing upload key |
| Secret | `ANDROID_UPLOAD_STORE_PASSWORD` | Keystore password |
| Secret | `ANDROID_UPLOAD_KEY_PASSWORD` | Password for the key alias (may equal the keystore password) |

From PowerShell in the repository, send the encoded keystore directly to GitHub.

```powershell
[Convert]::ToBase64String([IO.File]::ReadAllBytes('C:\secure\upload.jks')) | gh secret set ANDROID_UPLOAD_KEYSTORE_BASE64 --env play-internal
```

### Verify or retry a release

The Android version name is the exact Git tag, including the leading `v` and any prerelease suffix (for example, `v0.4.0-alpha.2`). The numeric version code sequence starts from the existing Play build 2 and tagged-release workflow run 5 for `v0.4.0-alpha.1`. Run 6 uses code 3. Later runs increase the code and retries keep it. Reserve the code sequence for the workflow once enabled.

Before tagging, check **Publishing overview** in Play Console. Wait for in-progress reviews to finish and clear unrelated changes from **Changes not yet sent for review**. A Play API commit can submit queued Console changes for review. Avoid manual edits while the Play job runs. [Google Play edit behavior](https://developers.google.com/android-publisher/concurrency-considerations)

After the Play job succeeds, confirm the tag and build number under **Internal testing → Releases** and check availability through the tester opt-in link. A successful API submission can precede availability to testers.

If GitHub publication succeeded and the Play job failed, inspect **Internal testing → Releases** for the tag and build number. Correct the reported problem and choose **Re-run failed jobs** on the original Actions run. A completed release with matching tag, build number and notes succeeds without another upload. Different notes, a newer build, a conflicting code or an unfinished internal rollout requires inspection in Play Console.

## Connect and sign in

Enter your test instance's HTTPS address, including its non-default port if it uses one. The field starts at `https://demo.shutterspool.com`.
Both the instance and its issuer must be reachable over trusted HTTPS, and the callback host must publish an Android association for `com.shutterspool.mobile` and the certificate that signed the installed APK.
See the [bundled Keycloak and callback setup](../../deploy/README.md#android-sign-in-with-bundled-keycloak) or [AppHost setup](../ShutterSpool.AppHost/README.md#prepare-a-local-android-sign-in-test).

Authentication uses the system browser, PKCE and protected operating-system session storage.
The bundled identity profile uses RS256 and binds each bearer to one instance origin and the signed-in account.
The API separately enforces workspace access and mobile token audience.
If the app reports that mobile sign-in is unavailable, check the instance address or ask the operator whether the instance advertises `mobile.clientId` in `/auth/config`.
If sign-in ends on the browser retry page, confirm the installed APK's association with the test operator before starting again.
You can exercise the [synthetic emulator journeys](#verification-boundaries) before the live callback is ready.

After sign-in, choose a workspace. If you have an invitation and no membership yet, select **Open Join workspace in browser**, then return to the app and select **Refresh workspaces**.
Follow the Gallery guides to [mark a Favorite](../../docs/gallery.md#mark-or-remove-a-favorite-on-android) or [save and share a JPEG](../../docs/gallery.md#save-or-share-a-jpeg-on-android).

### Stay signed in or switch accounts

On an instance using the [updated bundled Keycloak policy](../../deploy/README.md#bundled-keycloak-session-policy), the app can restore a saved sign-in after it closes.
The offline session expires after 90 days without a refresh or 365 days from sign-in, whichever comes first.
If you still have an ordinary session from before the update, sign out and sign in again to request a long-lived session.

If the identity provider explicitly rejects the offline scope, the app tries ordinary sign-in once.
If the provider uses an ordinary session for this app, you may need to sign in again sooner.

To switch accounts, open **Account and workspaces → Sign out**. Choose **Sign in with browser** and sign in with the other account.
Sign-out clears local access and requests revocation of the saved grant when possible.
If the app says remote sign-out could not be confirmed, revoke app access in the previous identity account or ask your operator for help.

## Verification boundaries

Run the synthetic Viewer and Curator journeys on a connected Android emulator:

```sh
flutter drive --driver=test_driver/integration_test.dart --target=integration_test/companion_test.dart -d <android-device-id>
```

Screenshots are written to `build/screenshots`. The harness uses the production UI and API client
with an in-memory transport, synthetic session and generated checkerboard media; it does not sign in.
For a manual check of Android's actual folder picker and share sheet, run:

```sh
flutter run -t integration_test/native_export_probe.dart -d <android-device-id>
```

Open **Checkerboard.jpg** and save the same JPEG twice into a test folder. Compare the files with `jpegBytes` in the [synthetic fixture](integration_test/synthetic_workspace.dart) and confirm the first file stays intact.
Cancel a third save and confirm the folder has no extra file. Open and dismiss the share sheet.
Rerun the normal `lib/main.dart` build afterwards.

Use JDK 17 or later to run the bounded native copy check without an emulator. It verifies byte equality and failure on write, flush and close errors.

```sh
javac --release 17 -d build/jpeg-copy-check android/app/src/main/java/com/shutterspool/mobile/JpegCopy.java test/native/JpegCopyCheck.java
java -cp build/jpeg-copy-check com.shutterspool.mobile.JpegCopyCheck
```

Unit and widget tests use controlled responses and synthetic media.
Emulator journeys can exercise app interactions and Android file handoff without the public callback service.
Live OIDC, signed App Links, the API 31 floor, physical-phone performance and third-party recipients require separate qualification.
Use the tester signing identity and a mobile-enabled instance when qualifying live browser return.

The shared [product context](PRODUCT.md) defines the Android presentation conventions.
The [source map](../README.md) describes the Server and persistence owners.
