package net.oxog.phonebox.deskpanel

import android.app.Activity
import android.app.AlertDialog
import android.content.Intent
import android.content.res.Configuration
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.text.format.Formatter

/**
 * "Send to Mac" in the Share sheet for photos, videos and any file. See-through, with a confirmation that names the files
 * and their size: any app can start it with any file, so nothing goes to the computer until the owner taps Send (the button
 * works only after [BridgeClip.CONFIRM_DELAY_MS], as for text). Enabled only while Phone bridge › files is on.
 */
class SendFilesActivity : Activity() {
    private var dialog: AlertDialog? = null
    private val main = Handler(Looper.getMainLooper())
    private var enableSend: Runnable? = null

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        if (!BridgePrefs.filesEnabled(this)) {
            startActivity(Intent(this, BridgeActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
            finish()
            return
        }
        // exported: extras that cannot be read must not crash the process (they count as nothing to send)
        val uris: List<Uri> = try { streams(intent) } catch (_: RuntimeException) { emptyList() }
        if (uris.isEmpty()) {
            // a shared text, not a file: the text "Send to Mac" handles it while the clipboard switch is on
            if (intent?.action == Intent.ACTION_SEND && BridgePrefs.clipboardEnabled(this))
                try { startActivity(Intent(intent).setClass(this, SendToMacActivity::class.java)) } catch (_: RuntimeException) {}
            finish()
            return
        }
        val picked = uris.take(MAX_FILES).map { FileTransfer.describe(this, it) }
        val total = picked.sumOf { maxOf(0L, it.size) }
        val names = picked.take(5).joinToString("\n") { it.name } + if (picked.size > 5) "\n…" else ""
        val night = resources.configuration.uiMode and Configuration.UI_MODE_NIGHT_MASK == Configuration.UI_MODE_NIGHT_YES
        val theme = if (night) android.R.style.Theme_Material_Dialog_Alert else android.R.style.Theme_Material_Light_Dialog_Alert
        dialog = AlertDialog.Builder(this, theme)
            .setTitle(resources.getQuantityString(R.plurals.files_confirm_title, picked.size, picked.size, Formatter.formatShortFileSize(this, total)))
            .setMessage(names)
            .setPositiveButton(getString(R.string.bridge_send_to_mac)) { _, _ -> FileTransfer.send(this, picked) }
            .setNegativeButton(getString(R.string.pair_negative), null)
            .setOnDismissListener { finish() }
            .show()
            .apply {
                listOf(AlertDialog.BUTTON_POSITIVE, AlertDialog.BUTTON_NEGATIVE).forEach { getButton(it)?.isAllCaps = false }
                window?.decorView?.filterTouchesWhenObscured = true
                getButton(AlertDialog.BUTTON_POSITIVE)?.let { send ->
                    send.isEnabled = false
                    enableSend = Runnable { send.isEnabled = true }.also { main.postDelayed(it, BridgeClip.CONFIRM_DELAY_MS) }
                }
            }
    }

    @Suppress("DEPRECATION") // the typed getParcelableExtra is API 33; the app installs on 21
    private fun streams(intent: Intent?): List<Uri> = when (intent?.action) {
        Intent.ACTION_SEND -> listOfNotNull(intent.getParcelableExtra<Uri>(Intent.EXTRA_STREAM))
        Intent.ACTION_SEND_MULTIPLE -> intent.getParcelableArrayListExtra<Uri>(Intent.EXTRA_STREAM)?.filterNotNull() ?: emptyList()
        else -> emptyList()
    }.filter { it.scheme == "content" } // a file:// address could name this app's own private files

    override fun onDestroy() {
        enableSend?.let { main.removeCallbacks(it) }
        enableSend = null
        dialog?.setOnDismissListener(null)
        dialog?.dismiss()
        dialog = null
        super.onDestroy()
    }

    companion object { const val MAX_FILES = 100 }
}
