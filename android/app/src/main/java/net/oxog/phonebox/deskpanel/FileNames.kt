package net.oxog.phonebox.deskpanel

/** File names that stay inside their folder. Pure: tools/test-bridge-checks.py can run it on a plain JVM. */
object FileNames {
    fun clean(name: String?): String {
        val raw = (name ?: "").replace('\\', '/').substringAfterLast('/')
        val mapped = raw.map { c -> if (c < ' ' || c in "<>:\"|?*") '_' else c }.joinToString("").trim().trimStart('.').trim()
        val short = if (mapped.length <= 120) mapped else {
            val dot = mapped.lastIndexOf('.')
            val ext = if (dot > 0 && mapped.length - dot <= 16) mapped.substring(dot) else ""
            mapped.substring(0, 120 - ext.length) + ext
        }
        return short.ifEmpty { "file" }
    }

    /** "photo (2).jpg" for "photo.jpg". */
    fun numbered(name: String, n: Int): String {
        val dot = name.lastIndexOf('.')
        return if (dot > 0) "${name.substring(0, dot)} ($n)${name.substring(dot)}" else "$name ($n)"
    }
}
