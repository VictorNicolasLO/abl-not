package io.github.ablnot.camera

import org.json.JSONObject
import java.net.HttpURLConnection
import java.net.URL
import java.util.Locale

/** Talks to the abl-not PC app (pattern window must be open: Calibrate... > Start test patterns). */
class PcClient(private val base: String, private val code: String = "") {

    private fun open(path: String, method: String): HttpURLConnection {
        val c = URL(base + path).openConnection() as HttpURLConnection
        c.requestMethod = method
        c.connectTimeout = 5000
        c.readTimeout = 30000
        c.setRequestProperty("X-Code", code)
        return c
    }

    private fun read(c: HttpURLConnection): JSONObject {
        val rc = c.responseCode
        val text = (if (rc < 400) c.inputStream else c.errorStream).bufferedReader().use { it.readText() }
        c.disconnect()
        if (rc == 401) throw RuntimeException("wrong pairing code (see the code shown on the PC)")
        if (rc >= 400) throw RuntimeException("PC answered $rc: $text")
        return JSONObject(text)
    }

    fun state(): JSONObject = read(open("/state", "GET"))

    fun cmd(c: String, extra: String = ""): JSONObject = read(open("/cmd?c=$c$extra", "POST").also { it.doOutput = false })

    fun gotoWindow(i: Int): JSONObject = cmd("goto", "&i=$i")

    /** Adaptive runs: the PC says what to photograph next (done = id of the job just captured, if any). */
    fun next(done: Int = -1): JSONObject = read(open("/next" + (if (done >= 0) "?done=$done" else ""), "GET"))

    /** Shows any window size (0.1 .. 100 %); the answer has "seq", and the state's "shown" reaches it once the window is on screen. */
    fun show(pct: Double): JSONObject = cmd("show", "&pct=" + String.format(Locale.US, "%.2f", pct))

    fun upload(name: String, data: ByteArray, meta: Map<String, String>, onProgress: ((Long) -> Unit)? = null) {
        val c = open("/photo", "POST")
        c.doOutput = true
        c.readTimeout = 120000
        c.setFixedLengthStreamingMode(data.size)
        c.setRequestProperty("Content-Type", "application/octet-stream")
        c.setRequestProperty("X-Name", name)
        for ((k, v) in meta) c.setRequestProperty("X-$k", v)
        c.outputStream.use { o ->
            var off = 0
            while (off < data.size) { val n = minOf(262144, data.size - off); o.write(data, off, n); off += n; onProgress?.invoke(off.toLong()) }
        }
        read(c)
    }

    /** Video calibration: the script the PC will play (the last step gives the length). */
    fun script(): JSONObject = read(open("/script", "GET"))

    /** Calibration V2: the phone only says start. Answers {"mode":"v2","script":{...}} when the PC armed V2, else {"mode":"none"}. */
    fun v2Mode(): String = read(open("/v2/mode", "GET")).optString("mode")
    fun v2Start(): JSONObject = read(open("/v2/start", "GET"))

    /** Calibration V2: next command from the PC ({} when there is none), e.g. {"cmd":"exposure","mul":4}. */
    fun v2Poll(): JSONObject = read(open("/v2/poll", "GET"))

    /** PC pattern clock in nanoseconds. */
    fun clock(): Long = read(open("/clock", "GET")).getLong("pc")

    /** Starts the script on the PC (it begins 3 s later). */
    fun play(): JSONObject = cmd("play")

    /** Uploads the per-frame table of a video run; the PC analyses it and answers with its notes. */
    fun uploadStream(csv: ByteArray, pcMinusPhoneNs: Long): JSONObject {
        val c = open("/stream", "POST")
        c.doOutput = true
        c.readTimeout = 120000
        c.setFixedLengthStreamingMode(csv.size)
        c.setRequestProperty("Content-Type", "text/csv")
        c.setRequestProperty("X-PcMinusPhoneNs", pcMinusPhoneNs.toString())
        c.outputStream.use { it.write(csv) }
        return read(c)
    }
}
