# Android companion

The source build targets Android 12 (API 31) and later. Current development checks use an Android emulator.
Invited testers can install the companion through Google Play internal testing. Signed-device qualification is pending.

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

## Build a signed Android bundle

Use the registered upload key for a bundle intended for Play. To sign locally with your own key, [create a keystore](https://docs.flutter.dev/deployment/android#create-an-upload-keystore) and back it up.
Keep the keystore, credentials and generated build output outside Git. Set these environment variables for the build process.

| Variable | Value |
| --- | --- |
| `SHUTTERSPOOL_ANDROID_KEYSTORE` | Absolute path to the upload keystore |
| `SHUTTERSPOOL_ANDROID_KEYSTORE_PASSWORD` | Keystore password |
| `SHUTTERSPOOL_ANDROID_KEY_ALIAS` | Upload key alias |
| `SHUTTERSPOOL_ANDROID_KEY_PASSWORD` | Upload key password |

Run `flutter build appbundle --release` from this directory. The bundle is written to `build/app/outputs/bundle/release/app-release.aab`.
Leave Flutter's pub step enabled so it regenerates the Android plugin registrant for release mode.

## Connect and sign in

Enter your test instance's HTTPS address, including its non-default port if it uses one. The field starts at `https://demo.shutterspool.com`.
Both the instance and its issuer must be reachable over trusted HTTPS, and the callback host must publish an Android association for `com.shutterspool.mobile` and the certificate that signed the installed APK.
For a Play installation, the association uses the SHA-256 fingerprint of the Play app-signing certificate.
See the [bundled Keycloak and callback setup](../../deploy/README.md#android-sign-in-with-bundled-keycloak) or [AppHost setup](../ShutterSpool.AppHost/README.md#prepare-a-local-android-sign-in-test).

Authentication uses the system browser, PKCE and protected operating-system session storage.
The bundled identity profile uses RS256 and binds each bearer to one instance origin and the signed-in account.
The API separately enforces workspace access and mobile token audience.
If the app reports that mobile sign-in is unavailable, check the instance address or ask the operator whether the instance advertises `mobile.clientId` in `/auth/config`.
If sign-in ends on the browser retry page, confirm the installed APK's association with the test operator before starting again.
You can exercise the [synthetic emulator journeys](#verification-boundaries) before the live callback is ready.

After sign-in, choose a workspace. If you have an invitation and no membership yet, select **Open Join workspace in browser**, then return to the app and select **Refresh workspaces**.
Follow the Gallery guides to [inspect a photo fullscreen](../../docs/gallery.md#inspect-a-photograph-on-android), [mark a Favorite](../../docs/gallery.md#mark-or-remove-a-favorite-on-android) or [save and share a JPEG](../../docs/gallery.md#save-or-share-a-jpeg-on-android).

### Stay signed in or switch accounts

On an instance using the [updated bundled Keycloak policy](../../deploy/README.md#bundled-keycloak-session-policy), the app can restore a saved sign-in after it closes.
The offline session expires after 90 days without a refresh or 365 days from sign-in, whichever comes first.
If you still have an ordinary session from before the update, sign out and sign in again to request a long-lived session.

If the identity provider explicitly rejects the offline scope, the app tries ordinary sign-in once.
If the provider uses an ordinary session for this app, you may need to sign in again sooner.

To switch accounts, open **Account and workspaces → Sign out**. Choose **Sign in with browser** and sign in with the other account.
Sign-out clears local access and requests revocation of the saved grant when possible.
It also clears this account’s offline photos across workspaces on the selected instance, including when the phone is disconnected.
If the app says remote sign-out could not be confirmed, revoke app access in the previous identity account or ask your operator for help.

The Keycloak session limits govern the saved sign-in. Temporary service failures preserve the connection details even if the access token expires. Saved previews have no time limit while the phone stays offline.
If the provider rejects the grant or the app cannot verify the saved identity, reconnect and sign in to the same instance and account. The app checks workspace and photo access before it can reopen those offline copies.
See [offline viewing and device storage](../../docs/gallery.md#browse-saved-photos-offline-on-android).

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
Synthetic Android API 31 emulator checks exercised app-private storage excluded from backup, removal recovery and device PIN unlock, including cancellation and an unconfigured device.
Live OIDC, signed App Links, the API 31 floor, physical-phone performance and third-party recipients require separate qualification.
Use the tester signing identity and a mobile-enabled instance when qualifying live browser return.

The shared [product context](PRODUCT.md) defines the Android presentation conventions.
The [source map](../README.md) describes the Server and persistence owners.
