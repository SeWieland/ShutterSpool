# Android companion

Mobile owns Android presentation, system-browser authentication, app-private offline views and native JPEG handoff. The source build targets Android 12 (API 31) and later. Emulator checks and Play internal testing are available; signed-device qualification is pending. See the [workspace access view](../../docs/site/content/develop/architecture.md#when-may-a-protected-read-return-media) for the Server boundary.

## Build and check

Use Flutter stable 3.50.1 with its bundled Dart SDK and Android toolchain. Check tooling and licenses with `flutter doctor -v`. Start an Android emulator and run these commands from this directory.

```sh
flutter pub get
flutter analyze
flutter test
flutter devices
flutter run -d <android-device-id>
```

`flutter build apk --debug` produces an APK with local debug signing. [Mobile CI](../../.github/workflows/mobile-ci.yml) runs analysis and saves test coverage.

## Build a signed Android bundle

Use a registered upload key for Play. Keep the keystore and credentials outside Git. Set `SHUTTERSPOOL_ANDROID_KEYSTORE` to the absolute keystore path and supply `SHUTTERSPOOL_ANDROID_KEYSTORE_PASSWORD`, `SHUTTERSPOOL_ANDROID_KEY_ALIAS` and `SHUTTERSPOOL_ANDROID_KEY_PASSWORD`. Run `flutter build appbundle --release` with its Pub step enabled. The output is `build/app/outputs/bundle/release/app-release.aab`.

## Connect and sign in

Enter the test instance's exact HTTPS origin. The app and issuer need trusted HTTPS, and the callback host must associate `com.shutterspool.mobile` with the installed APK's signing certificate. A Play build uses the Play app-signing certificate fingerprint. Follow [AppHost's Android setup](../ShutterSpool.AppHost/README.md#prepare-a-local-android-sign-in-test) or [the operator's callback setup](../../deploy/README.md#android-sign-in-with-bundled-keycloak).

If mobile sign-in is unavailable, check for `mobile.clientId` in the instance's `/auth/config`. If browser return stops on the retry page, confirm the Android association and signing fingerprint. The [Gallery guide](../../docs/site/content/use/android.md#inspect-a-photograph-on-android) describes actual use after signing in.

### Stay signed in or switch accounts

Keep session and offline media bound to instance and account. Sign-out clears local access and that account's offline copies for the instance, even offline, and requests revocation when possible. For the limits of saved sign-in and offline preview access, see the [bundled Keycloak policy](../../deploy/README.md#bundled-keycloak-session-policy) and [offline Gallery guide](../../docs/site/content/use/android.md#browse-saved-photos-offline-on-android).

## Verification boundaries

Run the Viewer and Curator journeys against synthetic data on an emulator.

```sh
flutter drive --driver=test_driver/integration_test.dart --target=integration_test/companion_test.dart -d <android-device-id>
```

For the Android folder picker and share sheet, launch `flutter run -t integration_test/native_export_probe.dart -d <android-device-id>`. Save **Checkerboard.jpg** twice to a test folder and compare each file against the [fixture bytes](integration_test/synthetic_workspace.dart), then cancel a save and dismiss the share sheet. Verify the original file survives and cancellation leaves no extra file. Rerun the normal app afterwards.

The journeys use a synthetic session and controlled HTTP responses. Live OIDC, signed App Links, the supported Android floor on a signed device, phone performance and third-party recipients require separate checks. Follow the [Mobile product context](PRODUCT.md) for UI changes.

For Gallery and focus changes, check the [Android browsing and inspection tasks](../../docs/site/content/use/android.md#inspect-a-photograph-on-android) with synthetic photographs in both orientations. Check the Gallery's saved column choice and visible photograph after rotation. In fullscreen, check that the photo frame stays fixed while controls hide or return and that Android Back restores the system bars. Use a delayed focus response to verify panning before original detail arrives. Record emulator and physical-device gesture evidence separately.
