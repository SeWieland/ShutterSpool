plugins {
    id("com.android.application")
    // The Flutter Gradle Plugin must be applied after the Android and Kotlin Gradle plugins.
    id("dev.flutter.flutter-gradle-plugin")
}

val releaseKeystore = providers.environmentVariable("SHUTTERSPOOL_ANDROID_KEYSTORE").orNull
val releaseStorePassword = providers.environmentVariable("SHUTTERSPOOL_ANDROID_KEYSTORE_PASSWORD").orNull
val releaseKeyAlias = providers.environmentVariable("SHUTTERSPOOL_ANDROID_KEY_ALIAS").orNull
val releaseKeyPassword = providers.environmentVariable("SHUTTERSPOOL_ANDROID_KEY_PASSWORD").orNull
val releaseSigningConfigured = listOf(releaseKeystore, releaseStorePassword, releaseKeyAlias, releaseKeyPassword)
    .none { it.isNullOrBlank() }

android {
    namespace = "com.shutterspool.mobile"
    compileSdk = flutter.compileSdkVersion
    ndkVersion = flutter.ndkVersion

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    defaultConfig {
        applicationId = "com.shutterspool.mobile"
        // You can update the following values to match your application needs.
        // For more information, see: https://flutter.dev/to/review-gradle-config.
        minSdk = 31
        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
        targetSdk = flutter.targetSdkVersion
        // Uses the version code from pubspec.yaml. When using split APKs, 1000 * ABI_VERSION
        // is added automatically by Flutter. (https://developer.android.com/studio/build/configure-apk-splits#configure-APK-versions)
        // You can force using the value of versionCode by specifying the `-P force-version-code-ignoring-abi=true`
        // flag during build.
        versionCode = flutter.versionCode
        versionName = flutter.versionName
    }

    if (releaseSigningConfigured) {
        val releaseSigning = signingConfigs.create("release") {
            storeFile = releaseKeystore?.let { file(it) }
            storePassword = releaseStorePassword
            keyAlias = releaseKeyAlias
            keyPassword = releaseKeyPassword
        }
        buildTypes.named("release") {
            signingConfig = releaseSigning
        }
    }
}

val requireReleaseSigning = tasks.register("requireReleaseSigning") {
    doLast {
        check(releaseSigningConfigured) {
            "Set SHUTTERSPOOL_ANDROID_KEYSTORE, SHUTTERSPOOL_ANDROID_KEYSTORE_PASSWORD, " +
                "SHUTTERSPOOL_ANDROID_KEY_ALIAS and SHUTTERSPOOL_ANDROID_KEY_PASSWORD to package a release."
        }
    }
}

tasks.matching { it.name == "packageRelease" || it.name == "packageReleaseBundle" }.configureEach {
    dependsOn(requireReleaseSigning)
}

kotlin {
    compilerOptions {
        jvmTarget = org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17
    }
}

flutter {
    source = "../.."
}
