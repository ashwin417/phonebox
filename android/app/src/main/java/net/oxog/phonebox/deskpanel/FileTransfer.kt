package net.oxog.phonebox.deskpanel

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.os.Handler
import android.os.Looper
import android.provider.MediaStore
import android.provider.OpenableColumns
import android.widget.Toast
import java.io.File
import java.io.InputStream
import java.net.URLEncoder

/**
 * Files between this phone and the computer (Phone bridge › Send and receive files). Both the phone's switch and the
 * computer's must be on. Phone to computer: the Share sheet's "Send to Mac" for photos, videos and any file, streamed to
 * POST /api/bridge/file. Computer to phone: the bridge stream says a file is waiting ("file" event), and it is fetched from
 * GET /api/bridge/file/{id} into Downloads/PhoneBox. Received files are only saved, never opened by themselves.
 */
object FileTransfer {
    private const val CHANNEL = "bridge_files"
    private const val PROGRESS_ID = 71
    /** Sent and fetched one at a time, so two big transfers do not fight for the link. */
    private val worker = java.util.concurrent.Executors.newSingleThreadExecutor()
    /** The ids fetched in this process, so an event replayed after a reconnect does not save the file twice. */
    private val fetched = java.util.Collections.synchronizedSet(LinkedHashSet<String>())

    /** A file picked in another app: its content address, name and size (-1 when the app does not say). */
    class Picked(val uri: Uri, val name: String, val size: Long)

    fun describe(context: Context, uri: Uri): Picked {
        var name: String? = null
        var size = -1L
        try {
            context.contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use { c ->
                if (c.moveToFirst()) {
                    val n = c.getColumnIndex(OpenableColumns.DISPLAY_NAME)
                    val s = c.getColumnIndex(OpenableColumns.SIZE)
                    if (n >= 0 && !c.isNull(n)) name = c.getString(n)
                    if (s >= 0 && !c.isNull(s)) size = c.getLong(s)
                }
            }
        } catch (_: Exception) {}
        return Picked(uri, FileNames.clean(name ?: uri.lastPathSegment), size)
    }

    /** Sends the files one after another, with a progress notification and a toast at the end. */
    fun send(context: Context, files: List<Picked>) {
        val app = context.applicationContext
        val main = Handler(Looper.getMainLooper())
        worker.execute {
            var ok = 0
            var failure: Int? = null
            val link = AgentLink(app)
            try {
                files.forEachIndexed { i, f ->
                    progress(app, app.getString(R.string.files_sending, f.name), i, files.size)
                    when (val r = sendOne(app, link, f)) {
                        SendResult.OK -> ok++
                        else -> failure = messageFor(r)
                    }
                }
            } finally {
                link.close()
                cancelProgress(app)
            }
            val text = if (failure == null) app.resources.getQuantityString(R.plurals.files_sent, ok, ok) else app.getString(failure!!)
            main.post { Toast.makeText(app, text, Toast.LENGTH_LONG).show() }
        }
    }

    private fun sendOne(context: Context, link: AgentLink, f: Picked): SendResult {
        // the size is needed up front (the body has a fixed length); an app that does not say it is asked for the bytes once
        val length = if (f.size >= 0) f.size else countBytes(context, f.uri) ?: return SendResult.UNREACHABLE
        val body = AgentLink.Upload(length) { out ->
            val input: InputStream = context.contentResolver.openInputStream(f.uri) ?: throw java.io.IOException("unreadable")
            input.use { it.copyTo(out, 1 shl 16) }
        }
        return try {
            val reply = link.upload("/api/bridge/file?name=" + URLEncoder.encode(f.name, "UTF-8"), body, "application/octet-stream")
            try { reply.body.close() } catch (_: Exception) {}
            BridgeClip.resultFor(reply.code)
        } catch (_: Exception) { SendResult.UNREACHABLE }
    }

    private fun countBytes(context: Context, uri: Uri): Long? = try {
        context.contentResolver.openInputStream(uri)?.use { input ->
            val buf = ByteArray(1 shl 16)
            var total = 0L
            while (true) { val n = input.read(buf); if (n < 0) break; total += n }
            total
        }
    } catch (_: Exception) { null }

    private fun messageFor(r: SendResult): Int = when (r) {
        SendResult.OFF -> R.string.files_off
        SendResult.TOO_LARGE -> R.string.files_too_large
        SendResult.UNKNOWN -> R.string.bridge_send_unknown
        SendResult.PAIR_AGAIN -> R.string.bridge_pair_again
        else -> R.string.bridge_send_unreachable
    }

    /** A "file" event from the bridge stream: fetches the file in the background unless it is meant for another phone. */
    fun onEvent(context: Context, data: String, deviceId: String) {
        val event = BridgeClip.parseFileEvent(data) ?: return
        if (event.to != null && event.to != deviceId) return
        if (!fetched.add(event.id)) return
        val app = context.applicationContext
        worker.execute {
            val link = AgentLink(app)
            try { receive(app, link, event) } finally { link.close() }
        }
    }

    private fun receive(context: Context, link: AgentLink, event: BridgeClip.FileEvent) {
        if (!BridgePrefs.filesEnabled(context)) return
        progress(context, context.getString(R.string.files_receiving, event.name), 0, 1)
        try {
            val reply = link.request("GET", "/api/bridge/file/" + event.id, 120_000)
            if (reply.code != 200) { try { reply.body.close() } catch (_: Exception) {}; return }
            val saved = reply.body.use { save(context, event.name, event.size, it) } ?: return
            done(context, event.name, saved)
        } catch (_: Exception) {
            fetched.remove(event.id) // a later replay may try again
        } finally {
            cancelProgress(context)
        }
    }

    /** Saves into Downloads/PhoneBox (MediaStore from Android 10; the app's own Downloads folder before, which needs no permission). */
    private fun save(context: Context, name: String, size: Long, input: InputStream): Uri? {
        val clean = FileNames.clean(name)
        if (Build.VERSION.SDK_INT >= 29) {
            val resolver = context.contentResolver
            val values = ContentValues().apply {
                put(MediaStore.Downloads.DISPLAY_NAME, clean)
                put(MediaStore.Downloads.RELATIVE_PATH, Environment.DIRECTORY_DOWNLOADS + "/PhoneBox")
                put(MediaStore.Downloads.IS_PENDING, 1)
                if (size >= 0) put(MediaStore.Downloads.SIZE, size)
            }
            val uri = resolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values) ?: return null
            try {
                resolver.openOutputStream(uri)?.use { input.copyTo(it, 1 shl 16) } ?: throw java.io.IOException("no output")
                resolver.update(uri, ContentValues().apply { put(MediaStore.Downloads.IS_PENDING, 0) }, null, null)
                return uri
            } catch (e: Exception) {
                try { resolver.delete(uri, null, null) } catch (_: Exception) {} // no half file in Downloads
                throw e
            }
        }
        val folder = File(context.getExternalFilesDir(Environment.DIRECTORY_DOWNLOADS) ?: context.filesDir, "PhoneBox").apply { mkdirs() }
        var target = File(folder, clean)
        var i = 2
        while (target.exists()) { target = File(folder, FileNames.numbered(clean, i++)) }
        val part = File(folder, ".${target.name}.part")
        try {
            part.outputStream().use { input.copyTo(it, 1 shl 16) }
            if (!part.renameTo(target)) throw java.io.IOException("rename")
        } finally { part.delete() }
        return Uri.fromFile(target)
    }

    private fun channel(context: Context): NotificationManager {
        val manager = context.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        if (Build.VERSION.SDK_INT >= 26)
            manager.createNotificationChannel(NotificationChannel(CHANNEL, context.getString(R.string.files_channel), NotificationManager.IMPORTANCE_DEFAULT))
        return manager
    }

    @Suppress("DEPRECATION")
    private fun builder(context: Context): Notification.Builder =
        if (Build.VERSION.SDK_INT >= 26) Notification.Builder(context, CHANNEL) else Notification.Builder(context)

    private fun progress(context: Context, text: String, done: Int, total: Int) {
        try {
            channel(context).notify(PROGRESS_ID, builder(context).setSmallIcon(R.drawable.ic_tile).setContentTitle(text)
                .setProgress(total, done, total <= 1).setOngoing(true).setOnlyAlertOnce(true).build())
        } catch (_: Exception) {} // no notification permission: the transfer goes on without it
    }

    private fun cancelProgress(context: Context) {
        try { channel(context).cancel(PROGRESS_ID) } catch (_: Exception) {}
    }

    /** "photo.jpg from your Mac": a tap opens it with the app the owner chooses. */
    private fun done(context: Context, name: String, uri: Uri) {
        try {
            val immutable = if (Build.VERSION.SDK_INT >= 23) PendingIntent.FLAG_IMMUTABLE else 0
            val view = Intent(Intent.ACTION_VIEW).setDataAndType(uri, context.contentResolver.getType(uri) ?: "*/*")
                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK)
            val open = PendingIntent.getActivity(context, name.hashCode(), Intent.createChooser(view, name).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
                immutable or PendingIntent.FLAG_UPDATE_CURRENT)
            channel(context).notify(name.hashCode(), builder(context).setSmallIcon(R.drawable.ic_tile)
                .setContentTitle(context.getString(R.string.files_received_title, name))
                .setContentText(context.getString(R.string.files_received_text))
                .setContentIntent(open).setAutoCancel(true).build())
        } catch (_: Exception) {}
    }
}
