package com.shutterspool.mobile

import android.database.DatabaseUtils
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteDoneException
import android.os.ParcelFileDescriptor
import org.json.JSONObject
import java.io.File

/** All calls run on the channel's serial worker. Metadata and pixels share one transaction. */
internal class OfflinePhotos(directory: File) : AutoCloseable {
    private val file = File(directory, "offline-photos.sqlite")
    private var connection: SQLiteDatabase? = null
    private val db: SQLiteDatabase
        get() = connection ?: open().also { connection = it }

    private fun open(): SQLiteDatabase {
        val options = SQLiteDatabase.OpenParams.Builder()
            .addOpenFlags(SQLiteDatabase.CREATE_IF_NECESSARY or SQLiteDatabase.NO_LOCALIZED_COLLATORS)
            .setJournalMode("DELETE")
            .setSynchronousMode("FULL")
            .build()
        val opened = SQLiteDatabase.openDatabase(file, options)
        try {
            opened.setForeignKeyConstraintsEnabled(true)
            if (opened.version == 0) {
                opened.execSQL("PRAGMA auto_vacuum=FULL")
                opened.beginTransaction()
                try {
                    opened.execSQL("CREATE TABLE device (mib INTEGER NOT NULL, clearWanted INTEGER NOT NULL)")
                    opened.execSQL("INSERT INTO device VALUES (250, 0)")
                    opened.execSQL("""CREATE TABLE scopes (
                        scope TEXT PRIMARY KEY, account TEXT NOT NULL, workspace TEXT NOT NULL, metadata TEXT NOT NULL,
                        requireUnlock INTEGER NOT NULL CHECK(requireUnlock IN (0,1)), checkedAt INTEGER NOT NULL, visibility TEXT NOT NULL,
                        selected INTEGER NOT NULL DEFAULT 0, locked INTEGER NOT NULL DEFAULT 0,
                        purge INTEGER NOT NULL DEFAULT 0)""")
                    opened.execSQL("""CREATE TABLE photos (
                        pk INTEGER PRIMARY KEY, scope TEXT NOT NULL REFERENCES scopes(scope) ON DELETE CASCADE,
                        capture TEXT NOT NULL, source TEXT NOT NULL, metadata TEXT NOT NULL,
                        viewed INTEGER NOT NULL, eligible INTEGER NOT NULL,
                        needsCheck INTEGER NOT NULL DEFAULT 0, UNIQUE(scope, capture))""")
                    opened.execSQL("CREATE INDEX lastViewed ON photos(viewed)")
                    opened.execSQL(REMAINING_CHECKS_INDEX)
                    opened.execSQL("""CREATE TABLE previews (
                        photo INTEGER NOT NULL REFERENCES photos(pk) ON DELETE CASCADE, quality INTEGER NOT NULL,
                        pixels BLOB NOT NULL, PRIMARY KEY(photo, quality))""")
                    opened.version = 3
                    opened.setTransactionSuccessful()
                } finally {
                    opened.endTransaction()
                }
            } else if (opened.version in 1..2) {
                opened.beginTransaction()
                try {
                    if (opened.version == 1) {
                        opened.execSQL("ALTER TABLE photos ADD COLUMN needsCheck INTEGER NOT NULL DEFAULT 0")
                        opened.execSQL("""UPDATE photos SET needsCheck=1 WHERE eligible=0
                            OR scope IN (SELECT scope FROM scopes WHERE pending=1)""")
                    } else {
                        opened.execSQL("DROP INDEX remainingChecks")
                    }
                    opened.execSQL(REMAINING_CHECKS_INDEX)
                    opened.version = 3
                    opened.setTransactionSuccessful()
                } finally {
                    opened.endTransaction()
                }
            }
            check(opened.version == 3)
            return opened
        } catch (error: Exception) {
            opened.close()
            throw error
        }
    }

    override fun close() {
        connection?.close()
        connection = null
    }

    private fun sql(statement: String, vararg args: Any) = db.execSQL(statement, args)
    private fun number(query: String, vararg args: String) = DatabaseUtils.longForQuery(db, query, args)
    private fun string(query: String, vararg args: String): String? =
        db.rawQuery(query, args).use { if (it.moveToFirst()) it.getString(0) else null }

    private fun <T> transaction(action: () -> T): T {
        db.beginTransaction()
        try {
            val value = action()
            db.setTransactionSuccessful()
            return value
        } finally {
            db.endTransaction()
        }
    }

    // sqlite's FULL auto-vacuum returns the free pages to the filesystem on commit.
    private fun trim() {
        val pageSize = number("PRAGMA page_size")
        val maximumPages = number("SELECT mib FROM device") * 1024 * 1024 / pageSize
        while (number("PRAGMA page_count") - number("PRAGMA freelist_count") > maximumPages) {
            if (db.delete("photos", "pk=(SELECT pk FROM photos ORDER BY viewed LIMIT 1)", null) == 0) break
        }
    }

    // These small, committed intents survive a process death in the subsequent removal.
    private fun recover() {
        if (number("SELECT clearWanted FROM device") != 0L) {
            sql("DELETE FROM photos")
            sql("UPDATE device SET clearWanted=0")
        }
        sql("DELETE FROM scopes WHERE purge=1")
        trim()
    }

    private var recovered = false

    fun call(method: String, args: Map<*, *>): Any? {
        val scope = args["scope"] as? String ?: ""
        val account = args["account"] as? String ?: ""
        val id = args["id"] as? String ?: ""
        val accessWrite = method in setOf("apply", "confirm", "lockIdentity", "removeWorkspace",
            "signOut", "retainWorkspaces", "forgetSelection", "clear", "setBudget")
        try {
            if (!recovered) {
                transaction { recover() }
                recovered = true
            }
            when (method) {
                "selected" -> return string("SELECT workspace FROM scopes WHERE account=? AND selected=1 AND locked=0", account)
                "policy" -> return policy(scope)
                "workspaceInfo" -> return string("SELECT metadata FROM scopes WHERE scope=? AND selected=1 AND locked=0", scope)
                "budget" -> return number("SELECT mib FROM device").toInt()
                "forgetSelection" -> sql("UPDATE scopes SET selected=0 WHERE account=?", account)
                "lockIdentity" -> transaction {
                    sql("UPDATE scopes SET locked=1 WHERE account=?", account)
                    sql("UPDATE photos SET eligible=0,needsCheck=needsCheck+1 WHERE scope IN (SELECT scope FROM scopes WHERE account=?)", account)
                }
                "confirm" -> return transaction { confirm(args, scope, account) }
                "pendingChecks" -> return buildList<String> {
                    db.rawQuery("""SELECT capture FROM photos JOIN scopes USING(scope)
                        WHERE scope=? AND selected=1 AND locked=0 AND needsCheck>0
                        ORDER BY needsCheck DESC,pk LIMIT 100""", arrayOf(scope)).use {
                        while (it.moveToNext()) add(it.getString(0))
                    }
                }
                "photos" -> return buildList<String> {
                    db.rawQuery("""SELECT photos.metadata FROM photos JOIN scopes USING(scope)
                        WHERE scope=? AND selected=1 AND locked=0 AND eligible=1 ORDER BY viewed DESC""", arrayOf(scope)).use {
                        while (it.moveToNext()) add(it.getString(0))
                    }
                }
                "read" -> return read(scope, id, args["source"] as String,
                    args["best"] == true, quality(args["minimumRendition"]))
                "touch" -> sql("""UPDATE photos SET viewed=$NEXT_VIEW WHERE scope=? AND capture=? AND source=?
                    AND eligible=1 AND scope IN (SELECT scope FROM scopes WHERE selected=1 AND locked=0)""",
                    scope, id, args["source"] as String)
                "apply" -> transaction {
                    for ((capture, source) in args["sources"] as Map<*, *>) {
                        if (source == null) sql("DELETE FROM photos WHERE scope=? AND capture=?", scope, capture as String)
                        else {
                            sql("DELETE FROM photos WHERE scope=? AND capture=? AND source<>?", scope, capture as String, source)
                            sql("UPDATE photos SET eligible=1,needsCheck=0 WHERE scope=? AND capture=? AND source=?", scope, capture, source)
                        }
                    }
                }
                "admit" -> transaction { admit(scope, id, args) }
                "clear", "setBudget", "signOut", "removeWorkspace", "retainWorkspaces" -> {
                    transaction {
                        when (method) {
                            "clear" -> sql("UPDATE device SET clearWanted=1")
                            "setBudget" -> {
                                val mib = args["mib"] as Int
                                require(mib in setOf(100, 250, 1024))
                                sql("UPDATE device SET mib=?", mib)
                            }
                            "signOut" -> sql("UPDATE scopes SET purge=1 WHERE account=?", account)
                            "removeWorkspace" -> sql("UPDATE scopes SET purge=1 WHERE scope=?", scope)
                            "retainWorkspaces" -> {
                                val keep = (args["ids"] as List<*>).toSet()
                                val remove = mutableListOf<String>()
                                db.rawQuery("SELECT scope,workspace FROM scopes WHERE account=?", arrayOf(account)).use {
                                    while (it.moveToNext()) if (it.getString(1) !in keep) remove.add(it.getString(0))
                                }
                                for (key in remove) sql("UPDATE scopes SET purge=1 WHERE scope=?", key)
                            }
                        }
                    }
                    recovered = false
                    transaction { recover() }
                    recovered = true
                }
                else -> throw IllegalArgumentException("Unknown offline photo operation")
            }
            return null
        } catch (error: android.database.sqlite.SQLiteException) {
            // If a committed access restriction cannot be recorded, discard the disposable database.
            if (accessWrite) {
                close()
                recovered = false
                check(SQLiteDatabase.deleteDatabase(file) || !file.exists())
            }
            throw error
        }
    }

    private fun policy(scope: String): Map<String, Any>? =
        db.rawQuery("""SELECT workspace,metadata,requireUnlock,checkedAt,
            EXISTS(SELECT 1 FROM photos WHERE scope=scopes.scope AND needsCheck>0) FROM scopes
            WHERE scope=? AND selected=1 AND locked=0 AND typeof(requireUnlock)='integer'
            AND requireUnlock IN (0,1)""", arrayOf(scope)).use {
            if (!it.moveToFirst()) return null
            val required = it.getInt(2) != 0
            mapOf("workspace" to if (required) JSONObject().put("id", it.getString(0)).toString() else it.getString(1),
                "requireUnlock" to required, "checkedAt" to it.getLong(3), "checksPending" to (it.getInt(4) != 0))
        }

    private fun confirm(args: Map<*, *>, scope: String, account: String): Boolean {
        val visibility = args["visibility"] as String
        val required = args["requireUnlock"] as Boolean? ?: when (string(
            "SELECT requireUnlock FROM scopes WHERE scope=? AND typeof(requireUnlock)='integer'", scope)) {
            "0" -> false
            "1" -> true
            else -> return false
        }
        val prior = string("SELECT visibility FROM scopes WHERE scope=?", scope)
        if (prior != null && prior != visibility) {
            sql("UPDATE photos SET eligible=0,needsCheck=needsCheck+1 WHERE scope=?", scope)
        } else if (args["checkPhotos"] == true) {
            // Recheck every copy on a new connection, oldest outstanding checks first.
            sql("UPDATE photos SET needsCheck=needsCheck+1 WHERE scope=?", scope)
        }
        sql("UPDATE scopes SET selected=0 WHERE account=? AND selected=1 AND scope<>?", account, scope)
        var metadata = args["metadata"] as String
        if (JSONObject(metadata).isNull("name")) {
            metadata = string("SELECT metadata FROM scopes WHERE scope=?", scope) ?: metadata
        }
        sql("""INSERT INTO scopes(scope,account,workspace,metadata,requireUnlock,visibility,checkedAt,selected)
            VALUES(?,?,?,?,?,?,?,1) ON CONFLICT(scope) DO UPDATE SET metadata=excluded.metadata,
            requireUnlock=excluded.requireUnlock,visibility=excluded.visibility,checkedAt=excluded.checkedAt,
            selected=1,locked=0""", scope, account, args["workspace"] as String, metadata,
            if (required) 1 else 0, visibility, args["checkedAt"] as Number)
        return number("SELECT EXISTS(SELECT 1 FROM photos WHERE scope=? AND needsCheck>0)", scope) != 0L
    }

    private fun admit(scope: String, id: String, args: Map<*, *>) {
        if (number("SELECT COUNT(*) FROM scopes WHERE scope=? AND locked=0 AND selected=1", scope) == 0L) return
        val bytes = args["bytes"] as ByteArray
        require(bytes.size in 1..4 * 1024 * 1024)
        val source = args["source"] as String
        val quality = quality(args["rendition"])
        sql("""INSERT INTO photos(scope,capture,source,metadata,viewed,eligible) VALUES(?,?,?,?,$NEXT_VIEW,1)
            ON CONFLICT(scope,capture) DO UPDATE SET metadata=excluded.metadata,viewed=excluded.viewed
            WHERE source=excluded.source AND eligible=1""", scope, id, source, args["metadata"] as String)
        sql("""INSERT INTO previews(photo,quality,pixels)
            SELECT pk,?,? FROM photos WHERE scope=? AND capture=? AND source=? AND eligible=1
            ON CONFLICT(photo,quality) DO UPDATE SET pixels=excluded.pixels WHERE pixels<>excluded.pixels""",
            quality, bytes, scope, id, source)
        trim()
    }

    private fun quality(rendition: Any?): Int = when (rendition) {
        "grid" -> 0
        "detail" -> 1
        "inspection" -> 2
        else -> throw IllegalArgumentException("Unsupported preview")
    }

    private fun read(scope: String, id: String, source: String, best: Boolean, minimumQuality: Int): ByteArray? {
        val order = if (best) "DESC" else "ASC"
        // Android's default CursorWindow cannot hold a full inspection preview.
        val query = """SELECT pixels FROM previews JOIN photos ON photo=pk JOIN scopes USING(scope)
            WHERE scope=? AND capture=? AND source=? AND quality>=? AND eligible=1
            AND selected=1 AND locked=0 ORDER BY quality $order LIMIT 1"""
        val fd = try {
            DatabaseUtils.blobFileDescriptorForQuery(db, query, arrayOf(scope, id, source, minimumQuality.toString()))
        } catch (_: SQLiteDoneException) {
            null
        } ?: return null
        return ParcelFileDescriptor.AutoCloseInputStream(fd).use { it.readBytes() }
    }

    companion object {
        private const val REMAINING_CHECKS_INDEX = "CREATE INDEX remainingChecks ON photos(scope,needsCheck DESC,pk) WHERE needsCheck>0"
        private const val NEXT_VIEW = "(SELECT COALESCE(MAX(viewed),0)+1 FROM photos)"
    }
}
