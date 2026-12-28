package com.shutterspool.mobile

import io.flutter.embedding.android.FlutterActivity
import io.flutter.embedding.engine.FlutterEngine
import io.flutter.plugin.common.MethodChannel
import android.content.Intent
import android.view.WindowInsets
import android.view.WindowInsetsController
import android.view.WindowManager

class MainActivity : FlutterActivity() {
    private lateinit var exports: MediaExport
    private lateinit var offline: OfflineChannel
    private lateinit var inspection: MethodChannel
    private var immersive = false
    override fun configureFlutterEngine(flutterEngine: FlutterEngine) {
        super.configureFlutterEngine(flutterEngine)
        window.addFlags(WindowManager.LayoutParams.FLAG_SECURE)
        exports = MediaExport(this, flutterEngine.dartExecutor.binaryMessenger)
        offline = OfflineChannel(this, flutterEngine.dartExecutor.binaryMessenger)
        inspection = MethodChannel(
            flutterEngine.dartExecutor.binaryMessenger,
            "com.shutterspool.mobile/inspection"
        )
        inspection.setMethodCallHandler { call, result ->
            if (call.method != "immersive" || call.arguments !is Boolean) {
                result.notImplemented()
            } else {
                immersive = call.arguments as Boolean
                updateSystemBars()
                result.success(null)
            }
        }
    }

    // Flutter's immersive SystemUiModes are ignored for apps targeting API 36+.
    private fun updateSystemBars() {
        val controller = window.insetsController ?: return
        val types = WindowInsets.Type.statusBars() or WindowInsets.Type.navigationBars()
        if (immersive) {
            controller.systemBarsBehavior =
                WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            controller.hide(types)
        } else {
            controller.systemBarsBehavior = WindowInsetsController.BEHAVIOR_DEFAULT
            controller.show(types)
        }
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus && immersive) updateSystemBars()
    }
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        if (::exports.isInitialized && exports.result(requestCode, resultCode, data)) return
        super.onActivityResult(requestCode, resultCode, data)
    }

    override fun cleanUpFlutterEngine(flutterEngine: FlutterEngine) {
        if (::inspection.isInitialized) inspection.setMethodCallHandler(null)
        if (immersive) {
            immersive = false
            updateSystemBars()
        }
        if (::exports.isInitialized) exports.close()
        if (::offline.isInitialized) offline.close()
        super.cleanUpFlutterEngine(flutterEngine)
    }
}
