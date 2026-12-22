package com.shutterspool.mobile

import android.database.sqlite.SQLiteDatabase
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assert.*
import org.junit.Test
import java.io.File
import java.util.UUID

class OfflinePhotosTest {
    @Test fun privateCopiesSurviveRestartAndHonorWithdrawals() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val dir = File(context.noBackupFilesDir, "cache-test-${UUID.randomUUID()}")
        check(dir.mkdir())
        val file = File(dir, "offline-photos.sqlite")
        var store = OfflinePhotos(dir)
        var scope = "one"
        var account = "A"
        fun call(method: String, vararg args: Pair<String, Any?>): Any? =
            store.call(method, mapOf("scope" to scope, "account" to account, "workspace" to scope, *args))
        fun confirm(visibility: String, unlock: Boolean? = false, checkPhotos: Boolean = true) =
            call("confirm", "metadata" to """{"name":"Private"}""", "requireUnlock" to unlock,
                "visibility" to visibility, "checkedAt" to 123L, "checkPhotos" to checkPhotos)
        val pixels = ByteArray(4 * 1024 * 1024) { (it % 239).toByte() }
        fun admit(id: String, bytes: ByteArray = pixels) {
            call("admit", "id" to id, "source" to "jpeg", "metadata" to id, "rendition" to "inspection", "bytes" to bytes)
        }
        fun read(id: String, source: String = "jpeg", minimum: String = "grid") =
            call("read", "id" to id, "source" to source, "best" to true,
                "minimumRendition" to minimum) as ByteArray?
        try {
            confirm("all", true)
            assertFalse((call("policy") as Map<*, *>)["workspace"].toString().contains("Private"))
            for (i in 0..100) admit("batch$i", byteArrayOf(7))
            assertEquals(true, confirm("all", null))
            val batch = call("pendingChecks") as List<*>
            assertEquals(100, batch.size)
            assertArrayEquals(byteArrayOf(7), read("batch100"))
            call("apply", "sources" to batch.associateWith { "jpeg" })
            assertEquals(true, confirm("all", null, checkPhotos = false))
            assertEquals(listOf("batch100"), call("pendingChecks"))
            store.close()
            store = OfflinePhotos(dir)
            assertEquals(true, (call("policy") as Map<*, *>)["checksPending"])
            assertEquals(true, confirm("all", null))
            val rechecks = call("pendingChecks") as List<*>
            assertEquals(listOf("batch100") + batch.take(99), rechecks)
            call("apply", "sources" to rechecks.associateWith { if (it == "batch0") null else "jpeg" })
            assertNull(read("batch0"))
            assertEquals(listOf(batch.last()), call("pendingChecks"))
            call("apply", "sources" to mapOf(batch.last() to "jpeg"))
            assertEquals(false, (call("policy") as Map<*, *>)["checksPending"])
            call("clear")
            admit("first")
            store.close()
            store = OfflinePhotos(dir)
            assertEquals("one", call("selected"))
            assertArrayEquals(pixels, read("first"))
            assertNull(read("first", source = "changed"))
            call("admit", "id" to "gridOnly", "source" to "jpeg", "metadata" to "gridOnly",
                "rendition" to "grid", "bytes" to byteArrayOf(8))
            assertArrayEquals(byteArrayOf(8), read("gridOnly"))
            assertNull(read("gridOnly", minimum = "detail"))
            assertArrayEquals(pixels, read("first", minimum = "detail"))
            call("apply", "sources" to mapOf("gridOnly" to null))
            confirm("released", null)
            assertEquals(true, (call("policy") as Map<*, *>)["requireUnlock"])
            assertNull(read("first"))
            assertEquals(listOf("first"), call("pendingChecks"))
            call("apply", "sources" to mapOf("first" to "jpeg"))
            assertArrayEquals(pixels, read("first"))
            call("apply", "sources" to mapOf("first" to "replacement"))
            assertNull(read("first"))
            admit("seed")
            scope = "two"
            account = "B"
            confirm("all")
            for (i in 0..24) admit("photo$i")
            call("setBudget", "mib" to 100)
            assertTrue(file.length() <= 100L * 1024 * 1024)
            assertNull(read("photo0"))
            assertArrayEquals(pixels, read("photo24"))
            scope = "one"
            account = "A"
            assertNull(read("seed"))
            admit("retained")
            call("lockIdentity")
            assertNull(call("selected"))
            assertNull(read("retained"))
            confirm("all")
            assertNull(read("retained"))
            call("apply", "sources" to mapOf("retained" to "jpeg"))
            assertArrayEquals(pixels, read("retained"))
            call("removeWorkspace")
            assertNull(call("selected"))
            scope = "two"
            account = "B"
            assertArrayEquals(pixels, read("photo24"))
            // End the process after the Clear intent commits and before deleting the photos.
            store.close()
            SQLiteDatabase.openDatabase(file.path, null, SQLiteDatabase.OPEN_READWRITE).use {
                it.execSQL("UPDATE device SET clearWanted=1")
            }
            store = OfflinePhotos(dir)
            assertEquals(emptyList<String>(), call("photos"))
            assertEquals(100, call("budget"))
            assertEquals("two", call("selected"))
            admit("final")
            call("signOut")
            assertNull(read("final"))
            assertNull(call("selected"))
        } finally {
            store.close()
            SQLiteDatabase.deleteDatabase(file)
            dir.delete()
        }
    }
}
