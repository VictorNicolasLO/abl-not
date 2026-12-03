package io.github.ablnot.camera

import org.json.JSONObject
import java.net.HttpURLConnection
import java.net.URL

/** Talks to the abl-not PC app (pattern window must be open: Patterns... button). */
class PcClient(private val base: String) {

    private fun open(path: String, method: String): HttpURLConnection {
        val c = URL(base + path).openConnection() as HttpURLConnection
        c.requestMethod = method
        c.connectTimeout = 5000
        c.readTimeout = 30000
        return c
    }

    private fun read(c: HttpURLConnection): JSONObject {
        val code = c.responseCode
        val text = (if (code < 400) c.inputStream else c.errorStream).bufferedReader().use { it.readText() }
        c.disconnect()
        if (code >= 400) throw RuntimeException("PC answered $code: $text")
        return JSONObject(text)
    }

    fun state(): JSONObject = read(open("/state", "GET"))

    fun cmd(c: String, extra: String = ""): JSONObject = read(open("/cmd?c=$c$extra", "POST").also { it.doOutput = false })

    fun gotoWindow(i: Int): JSONObject = cmd("goto", "&i=$i")

    fun upload(name: String, data: ByteArray, meta: Map<String, String>) {
        val c = open("/photo", "POST")
        c.doOutput = true
        c.readTimeout = 120000
        c.setFixedLengthStreamingMode(data.size)
        c.setRequestProperty("Content-Type", "application/octet-stream")
        c.setRequestProperty("X-Name", name)
        for ((k, v) in meta) c.setRequestProperty("X-$k", v)
        c.outputStream.use { it.write(data) }
        read(c)
    }
}
