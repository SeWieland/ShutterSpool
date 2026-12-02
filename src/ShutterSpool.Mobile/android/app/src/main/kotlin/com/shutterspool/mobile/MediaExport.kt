package com.shutterspool.mobile

import android.app.Activity
import android.content.ClipData
import android.content.Intent
import android.net.Uri
import android.os.CancellationSignal
import android.os.Handler
import android.os.Looper
import android.os.ParcelFileDescriptor
import android.os.SystemClock
import android.provider.DocumentsContract
import androidx.core.content.FileProvider
import io.flutter.plugin.common.BinaryMessenger
import io.flutter.plugin.common.MethodChannel
import java.io.File
import java.util.UUID
import java.util.concurrent.Executors

class MediaExport(private val activity: Activity, messenger: BinaryMessenger) {
    private val directory = File(activity.cacheDir, "exports").apply { mkdirs() }
    private val shared = File(activity.filesDir, "shared-jpeg").apply { mkdirs() }
    private val worker = Executors.newSingleThreadExecutor()
    private val main = Handler(Looper.getMainLooper())
    private val channel = MethodChannel(messenger, "com.shutterspool.mobile/media")
    private var active: Stage? = null
    private var picker: Stage? = null
    private val expire = Runnable { active?.let { stop(it, "incomplete") } }

    private class Stage(val file: File) {
        val deadline = SystemClock.elapsedRealtime() + 10 * 60 * 1000
        val signal = CancellationSignal()
        var folder: Uri? = null
        var reply: MethodChannel.Result? = null
        var saved = false

        fun checkCurrent() = check(!signal.isCanceled && SystemClock.elapsedRealtime() < deadline)
    }

    init {
        channel.setMethodCallHandler { call, result ->
            try {
                when (call.method) {
                    "clean" -> { clean(); result.success(null) }
                    "stage" -> {
                        check(active == null)
                        clean()
                        val stage = Stage(File.createTempFile("jpeg-", ".part", directory))
                        active = stage
                        main.postDelayed(expire, stage.deadline - SystemClock.elapsedRealtime())
                        result.success(stage.file.absolutePath)
                    }
                    "release" -> {
                        active?.takeIf { it.file.absolutePath == call.argument<String>("path") }
                            ?.let { stop(it, "cancelled") }
                        result.success(null)
                    }
                    "cancel" -> { active?.let { stop(it, "cancelled") }; result.success(null) }
                    "browse" -> {
                        val uri = Uri.parse(requireNotNull(call.argument<String>("url")))
                        require(uri.scheme == "https" && !uri.host.isNullOrEmpty() && uri.userInfo == null)
                        activity.startActivity(Intent(Intent.ACTION_VIEW, uri))
                        result.success(null)
                    }
                    "chooseFolder", "save", "share" -> {
                        val stage = requireNotNull(active)
                        stage.checkCurrent()
                        require(stage.file.absolutePath == call.argument<String>("path"))
                        val length = requireNotNull(call.argument<Number>("length")).toLong()
                        require(length in 1..JpegCopy.MAXIMUM && stage.file.length() == length)
                        when (call.method) {
                            "chooseFolder" -> {
                                check(picker == null && stage.reply == null)
                                activity.startActivityForResult(Intent(Intent.ACTION_OPEN_DOCUMENT_TREE), PICK_FOLDER)
                                picker = stage
                                stage.reply = result
                            }
                            "save" -> {
                                val folder = requireNotNull(stage.folder)
                                stage.folder = null
                                val name = requireNotNull(call.argument<String>("name"))
                                require(name.endsWith(".jpg") && name.none { it in "/\\" || it.isISOControl() })
                                stage.reply = result
                                worker.execute { save(stage, folder, name, length) }
                            }
                            "share" -> {
                                share(stage)
                                result.success("shared")
                            }
                        }
                    }
                    else -> result.notImplemented()
                }
            } catch (_: Exception) {
                result.error("EXPORT_UNAVAILABLE", "The platform could not complete this action.", null)
            }
        }
    }

    private fun clean() {
        directory.listFiles()?.filter { it.isFile && it != active?.file &&
            (it.extension == "part" || expired(it)) }?.forEach { it.delete() }
        shared.listFiles()?.filter(::expired)?.forEach { it.delete() }
    }

    private fun expired(file: File) = System.currentTimeMillis() - file.lastModified() >= SHARE_LIFETIME

    private fun stop(stage: Stage, status: String) {
        main.removeCallbacks(expire)
        active = null
        val reported = synchronized(stage) {
            stage.signal.cancel()
            if (stage.saved) "saved" else status
        }
        if (picker === stage) {
            // Reserve this request code until Android returns the cancelled picker.
            activity.finishActivity(PICK_FOLDER)
        }
        stage.file.delete()
        stage.reply?.success(reported)
        stage.reply = null
    }

    private fun share(stage: Stage) {
        val jpeg = File(shared, "${UUID.randomUUID()}.jpg")
        check(stage.file.renameTo(jpeg))
        try {
            val uri = FileProvider.getUriForFile(activity, "${activity.packageName}.exports", jpeg)
            val send = Intent(Intent.ACTION_SEND).apply {
                type = "image/jpeg"
                putExtra(Intent.EXTRA_STREAM, uri)
                clipData = ClipData.newRawUri("JPEG", uri)
                addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
            }
            stage.checkCurrent()
            activity.startActivity(Intent.createChooser(send, "Share JPEG"))
            jpeg.setLastModified(System.currentTimeMillis())
            main.postDelayed({ jpeg.delete() }, SHARE_LIFETIME)
        } catch (error: Exception) { jpeg.delete(); throw error }
    }

    fun result(request: Int, code: Int, data: Intent?): Boolean {
        if (request != PICK_FOLDER) return false
        val stage = picker ?: return true
        picker = null
        if (active !== stage) return true
        val folder = data?.data
        val selected = code == Activity.RESULT_OK && folder != null && folder.scheme == "content" &&
            DocumentsContract.isTreeUri(folder) && data.flags and Intent.FLAG_GRANT_WRITE_URI_PERMISSION != 0
        stage.folder = if (selected) folder else null
        stage.reply?.success(if (selected) "selected" else if (code == Activity.RESULT_CANCELED) "cancelled" else "incomplete")
        stage.reply = null
        return true
    }

    private fun save(stage: Stage, folder: Uri, name: String, length: Long) {
        val resolver = activity.contentResolver
        var created: Uri? = null
        try {
            stage.checkCurrent()
            val parent = DocumentsContract.buildDocumentUriUsingTree(folder, DocumentsContract.getTreeDocumentId(folder))
            // A picker can return an overwrite target. Only a child we create is ours to modify or remove.
            val child = requireNotNull(DocumentsContract.createDocument(resolver, parent, "image/jpeg", name))
            created = child
            stage.checkCurrent()
            val descriptor = requireNotNull(resolver.openFileDescriptor(child, "w", stage.signal))
            JpegCopy.write(stage.file, ParcelFileDescriptor.AutoCloseOutputStream(descriptor), length, stage::checkCurrent)
            synchronized(stage) {
                stage.checkCurrent()
                stage.saved = true
            }
        } catch (_: Exception) {
            created?.let { try { DocumentsContract.deleteDocument(resolver, it) } catch (_: Exception) { } }
        }
        main.post {
            stage.reply?.success(if (stage.saved) "saved" else "incomplete")
            stage.reply = null
        }
    }

    fun close() {
        channel.setMethodCallHandler(null)
        active?.let { stop(it, "cancelled") }
        worker.shutdown()
    }

    companion object {
        private const val PICK_FOLDER = 701
        private const val SHARE_LIFETIME = 24 * 60 * 60 * 1000L
    }
}
