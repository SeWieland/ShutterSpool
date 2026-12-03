package com.shutterspool.mobile

import android.app.Activity
import android.hardware.biometrics.BiometricManager
import android.hardware.biometrics.BiometricPrompt
import android.os.CancellationSignal
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import io.flutter.plugin.common.BinaryMessenger
import io.flutter.plugin.common.MethodChannel
import java.security.SecureRandom
import java.util.concurrent.Executors
import javax.crypto.KeyGenerator
import javax.crypto.Mac

internal class OfflineChannel(private val activity: Activity, messenger: BinaryMessenger) {
    private val channel = MethodChannel(messenger, "com.shutterspool.mobile/offline")
    private val photos = OfflinePhotos(activity.noBackupFilesDir)
    private var prompt: CancellationSignal? = null

    init {
        channel.setMethodCallHandler { call, result ->
            if (call.method == "unlock") {
                unlock(result)
            } else {
                worker.execute {
                    try {
                        result.success(photos.call(call.method, call.arguments as? Map<*, *> ?: emptyMap<String, Any>()))
                    } catch (_: Exception) {
                        result.error("offline_storage_unavailable", "Offline photos are unavailable.", null)
                    }
                }
            }
        }
    }

    private fun unlock(result: MethodChannel.Result) {
        val allowed = BiometricManager.Authenticators.BIOMETRIC_STRONG or BiometricManager.Authenticators.DEVICE_CREDENTIAL
        val manager = activity.getSystemService(BiometricManager::class.java)
        if (prompt != null || manager.canAuthenticate(allowed) != BiometricManager.BIOMETRIC_SUCCESS) {
            result.success(false)
            return
        }
        val signal = CancellationSignal()
        prompt = signal
        fun finish(granted: Boolean) {
            if (prompt !== signal) return
            prompt = null
            result.success(granted && !signal.isCanceled)
        }
        try {
            val algorithm = KeyProperties.KEY_ALGORITHM_HMAC_SHA256
            val generator = KeyGenerator.getInstance(algorithm, "AndroidKeyStore")
            generator.init(KeyGenParameterSpec.Builder("offline-photo-unlock", KeyProperties.PURPOSE_SIGN)
                .setUserAuthenticationRequired(true)
                .setUserAuthenticationParameters(0, KeyProperties.AUTH_BIOMETRIC_STRONG or KeyProperties.AUTH_DEVICE_CREDENTIAL)
                .build())
            // Only this prompt's Keystore operation can authenticate this challenge.
            val mac = Mac.getInstance(algorithm).apply { init(generator.generateKey()) }
            val challenge = ByteArray(32).also { SecureRandom().nextBytes(it) }
            BiometricPrompt.Builder(activity)
                .setTitle("Unlock offline photos")
                .setAllowedAuthenticators(allowed)
                .build().authenticate(BiometricPrompt.CryptoObject(mac), signal, activity.mainExecutor, object : BiometricPrompt.AuthenticationCallback() {
                    override fun onAuthenticationSucceeded(outcome: BiometricPrompt.AuthenticationResult) {
                        val authenticated = outcome.cryptoObject?.mac
                        try {
                            finish(authenticated === mac && authenticated.doFinal(challenge).size == mac.macLength)
                        } catch (_: RuntimeException) {
                            finish(false)
                        }
                    }
                    override fun onAuthenticationError(errorCode: Int, errString: CharSequence) = finish(false)
                })
        } catch (_: Exception) {
            finish(false)
        }
    }

    fun close() {
        prompt?.cancel()
        channel.setMethodCallHandler(null)
        worker.execute { photos.close() }
    }

    private companion object {
        // Serial across Flutter engine restarts as well as across method calls.
        val worker = Executors.newSingleThreadExecutor()
    }
}
