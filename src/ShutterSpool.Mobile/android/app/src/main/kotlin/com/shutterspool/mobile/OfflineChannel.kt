package com.shutterspool.mobile

import android.app.Activity
import android.hardware.biometrics.BiometricManager
import android.hardware.biometrics.BiometricPrompt
import android.os.CancellationSignal
import io.flutter.plugin.common.BinaryMessenger
import io.flutter.plugin.common.MethodChannel
import java.util.concurrent.Executors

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
            if (prompt === signal) prompt = null
            result.success(granted && !signal.isCanceled)
        }
        try {
            BiometricPrompt.Builder(activity)
                .setTitle("Unlock offline photos")
                .setAllowedAuthenticators(allowed)
                .build().authenticate(signal, activity.mainExecutor, object : BiometricPrompt.AuthenticationCallback() {
                    override fun onAuthenticationSucceeded(outcome: BiometricPrompt.AuthenticationResult) = finish(true)
                    override fun onAuthenticationError(errorCode: Int, errString: CharSequence) = finish(false)
                })
        } catch (_: RuntimeException) {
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
