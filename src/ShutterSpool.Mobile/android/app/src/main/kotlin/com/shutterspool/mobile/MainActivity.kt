package com.shutterspool.mobile

import io.flutter.embedding.android.FlutterActivity
import io.flutter.embedding.engine.FlutterEngine
import android.content.Intent
import android.view.WindowManager

class MainActivity : FlutterActivity() {
    private lateinit var exports: MediaExport
    private lateinit var offline: OfflineChannel
    override fun configureFlutterEngine(flutterEngine: FlutterEngine) {
        super.configureFlutterEngine(flutterEngine)
        window.addFlags(WindowManager.LayoutParams.FLAG_SECURE)
        exports = MediaExport(this, flutterEngine.dartExecutor.binaryMessenger)
        offline = OfflineChannel(this, flutterEngine.dartExecutor.binaryMessenger)
    }
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        if (::exports.isInitialized && exports.result(requestCode, resultCode, data)) return
        super.onActivityResult(requestCode, resultCode, data)
    }

    override fun cleanUpFlutterEngine(flutterEngine: FlutterEngine) {
        if (::exports.isInitialized) exports.close()
        if (::offline.isInitialized) offline.close()
        super.cleanUpFlutterEngine(flutterEngine)
    }
}
