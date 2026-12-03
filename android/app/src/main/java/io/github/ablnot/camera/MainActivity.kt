package io.github.ablnot.camera

import android.Manifest
import android.app.Activity
import android.content.pm.PackageManager
import android.graphics.Matrix
import android.graphics.RectF
import android.graphics.SurfaceTexture
import android.os.Build
import android.os.Bundle
import android.text.InputType
import android.view.Gravity
import android.view.Surface
import android.view.TextureView
import android.view.View
import android.view.ViewGroup
import android.view.WindowManager
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.TextView
import java.util.Locale
import kotlin.math.roundToLong

/**
 * abl-not camera: photographs the abl-not test patterns (RAW, manual exposure) and sends the files to the PC.
 * 1. On the PC: abl-not > Calibrate... > Start test patterns (the status line shows the address).
 * 2. Here: the PC is found automatically (or tap "Find PC"); type the 4-digit code shown on the PC, point the phone at the middle of the screen (tripod), tap "Lock focus", then "Start measurement".
 */
class MainActivity : Activity() {

    private lateinit var texView: TextureView
    private lateinit var status: TextView
    private var pcAddress = ""                       // set by Find PC (kept for next time); there is no address box any more
    private lateinit var pcDot: View
    private lateinit var pcState: TextView
    private lateinit var codeEdit: EditText
    private lateinit var settleEdit: EditText
    private lateinit var lockBtn: Button
    private lateinit var startBtn: Button

    private var rig: CameraRig? = null
    private var worker: Thread? = null
    @Volatile private var stopReq = false
    private var locked = false
    private val prefs by lazy { getSharedPreferences("abl", MODE_PRIVATE) }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        buildUi()
        if (checkSelfPermission(Manifest.permission.CAMERA) != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(arrayOf(Manifest.permission.CAMERA), 1)
        }
        pcAddress = prefs.getString("ip", "") ?: ""
        if (pcAddress.isNotEmpty()) { pcState.text = "Last PC remembered"; }
        findPcQuiet()
    }

    /** On start: look for the PC without bothering the user if it is not there yet. */
    private fun findPcQuiet() {
        Thread {
            val found = Discovery.find(1500)
            if (found.isNotEmpty()) runOnUiThread { setPc(found.keys.first(), found.values.first()) }
        }.start()
    }

    // ---- flat design: same colours, radii and type as the desktop app ----
    private val cGround = 0xFF0B0E14.toInt(); private val cSurface = 0xFF161B25.toInt(); private val cEdge = 0xFF2A3140.toInt()
    private val cText = 0xFFEAEFF7.toInt(); private val cMuted = 0xFF98A2B3.toInt(); private val cAccent = 0xFFFFB547.toInt(); private val cAccentInk = 0xFF1A1203.toInt()
    private fun dp(v: Int) = (v * resources.displayMetrics.density).toInt()
    private fun shape(fill: Int, stroke: Int, radiusDp: Int) = android.graphics.drawable.GradientDrawable().also {
        it.setColor(fill); it.cornerRadius = dp(radiusDp).toFloat(); if (stroke != 0) it.setStroke(dp(1), stroke)
    }
    private fun styleButton(b: Button, primary: Boolean) {
        b.isAllCaps = false; b.textSize = 15f; b.setTypeface(b.typeface, android.graphics.Typeface.BOLD)
        b.setTextColor(if (primary) cAccentInk else cText)
        b.background = if (primary) shape(cAccent, 0, 12) else shape(0, 0xFF3A4357.toInt(), 10)
        b.minHeight = dp(48); b.minimumHeight = dp(48); b.stateListAnimator = null
    }
    private fun styleEdit(e: EditText) {
        e.setTextColor(cText); e.setHintTextColor(cMuted); e.textSize = 15f
        e.background = shape(cSurface, cEdge, 10); e.setPadding(dp(12), 0, dp(12), 0); e.minHeight = dp(44)
    }
    private fun lp(w: Int, h: Int, weight: Float = 0f, top: Int = 0, left: Int = 0) =
        LinearLayout.LayoutParams(w, h, weight).also { it.topMargin = dp(top); it.leftMargin = dp(left) }

    private fun buildUi() {
        val root = LinearLayout(this); root.orientation = LinearLayout.HORIZONTAL
        root.setBackgroundColor(cGround); root.setPadding(dp(12), dp(12), dp(12), dp(12))

        // camera space: as large as possible, no overlay except one dismissible hint
        val camBox = android.widget.FrameLayout(this)
        camBox.background = shape(cSurface, cEdge, 14); camBox.clipToOutline = true
        texView = TextureView(this)
        camBox.addView(texView, android.widget.FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT))
        val hint = LinearLayout(this); hint.orientation = LinearLayout.HORIZONTAL; hint.gravity = Gravity.CENTER_VERTICAL
        hint.background = shape(0xCC0B0E14.toInt(), 0, 10); hint.setPadding(dp(14), dp(4), dp(4), dp(4))
        val hintText = TextView(this); hintText.text = "Centre the monitor in the camera view and calibrate in a dark room."
        hintText.setTextColor(cText); hintText.textSize = 14f
        hint.addView(hintText, lp(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        val close = TextView(this); close.text = "\u2715"; close.textSize = 18f; close.setTextColor(cMuted); close.gravity = Gravity.CENTER
        close.contentDescription = "Close message"; close.setOnClickListener { hint.visibility = View.GONE }
        hint.addView(close, lp(dp(44), dp(44)))
        val hlp = android.widget.FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.BOTTOM)
        hlp.setMargins(dp(10), dp(10), dp(10), dp(10)); camBox.addView(hint, hlp)
        root.addView(camBox, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MATCH_PARENT, 2.3f))

        val side = LinearLayout(this); side.orientation = LinearLayout.VERTICAL; side.setPadding(dp(16), dp(4), dp(4), dp(4))
        root.addView(side, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MATCH_PARENT, 1f))

        val title = TextView(this); title.text = "abl-not camera"; title.textSize = 17f; title.setTextColor(cText); title.setTypeface(title.typeface, android.graphics.Typeface.BOLD)
        side.addView(title)
        val pcRow = LinearLayout(this); pcRow.orientation = LinearLayout.HORIZONTAL; pcRow.gravity = Gravity.CENTER_VERTICAL
        pcDot = View(this); pcDot.background = shape(cMuted, 0, 6)
        pcRow.addView(pcDot, lp(dp(10), dp(10)))
        pcState = TextView(this); pcState.textSize = 14f; pcState.setTextColor(cMuted); pcState.text = "Looking for your PC..."
        pcRow.addView(pcState, lp(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT, 0f, 0, 10))
        side.addView(pcRow, lp(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT, 0f, 12))
        val row = LinearLayout(this); row.orientation = LinearLayout.HORIZONTAL
        codeEdit = EditText(this); codeEdit.setSingleLine(); codeEdit.hint = "code"; styleEdit(codeEdit)
        codeEdit.inputType = InputType.TYPE_CLASS_NUMBER
        codeEdit.filters = arrayOf(android.text.InputFilter.LengthFilter(4))
        codeEdit.setText(prefs.getString("code", ""))
        row.addView(codeEdit, lp(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        val findBtn = Button(this); findBtn.text = "Find PC"; styleButton(findBtn, false)
        findBtn.setOnClickListener { findPc() }
        row.addView(findBtn, lp(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f, 0, 8))
        side.addView(row, lp(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT, 0f, 10))
        side.addView(label("Wait after a window appears (s)"), lp(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT, 0f, 8))
        settleEdit = EditText(this); settleEdit.setSingleLine(); settleEdit.inputType = InputType.TYPE_CLASS_NUMBER or InputType.TYPE_NUMBER_FLAG_DECIMAL; styleEdit(settleEdit)
        settleEdit.setText(prefs.getString("settle", "4"))
        side.addView(settleEdit, lp(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT, 0f, 4))

        lockBtn = Button(this); lockBtn.text = "1. Lock focus + manual"; styleButton(lockBtn, false)
        lockBtn.setOnClickListener { toggleLock() }
        side.addView(lockBtn, lp(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT, 0f, 12))
        startBtn = Button(this); startBtn.text = "2. Start measurement"; styleButton(startBtn, true)
        startBtn.setOnClickListener { if (worker?.isAlive == true) stopReq = true else startMeasurement() }
        side.addView(startBtn, lp(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT, 0f, 8))
        status = TextView(this); status.text = "Open Calibrate... in abl-not and start the test patterns on the PC: it shows the address and a 4-digit code. This app finds the PC by itself; type the code, aim at the centre of the screen."
        status.gravity = Gravity.TOP; status.textSize = 13f; status.setTextColor(cMuted)
        val sv = android.widget.ScrollView(this); sv.addView(status)
        side.addView(sv, lp(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f, 8))
        setContentView(root)

        texView.surfaceTextureListener = object : TextureView.SurfaceTextureListener {
            override fun onSurfaceTextureAvailable(st: SurfaceTexture, w: Int, h: Int) { openCamera(st) }
            override fun onSurfaceTextureSizeChanged(st: SurfaceTexture, w: Int, h: Int) { configureTransform() }
            override fun onSurfaceTextureDestroyed(st: SurfaceTexture): Boolean { closeCamera(); return true }
            override fun onSurfaceTextureUpdated(st: SurfaceTexture) {}
        }
    }

    private fun findPc() {
        say("Looking for abl-not on the Wi-Fi (the PC needs the Patterns window open)...")
        Thread {
            val found = Discovery.find()
            if (found.isEmpty()) { runOnUiThread { pcState.text = "PC not found"; pcState.setTextColor(0xFFFF7A7A.toInt()); pcDot.background = shape(0xFFFF7A7A.toInt(), 0, 6) }; say("No PC answered. Start the test patterns (Calibrate...) on the PC, check both are on the same Wi-Fi (not a guest network), and allow abl-not in the Windows firewall.") }
            else {
                val first = found.entries.first()
                runOnUiThread { setPc(first.key, first.value) }
                say("Found ${first.value.ifEmpty { first.key }} (${first.key})" + (if (found.size > 1) " and ${found.size - 1} more" else "") + ". Type the 4-digit code shown on the PC screen.")
            }
        }.start()
    }

    private fun setPc(addr: String, name: String) {
        pcAddress = addr.trim().removePrefix("http://").trimEnd('/')
        pcState.text = "PC found" + (if (name.isNotEmpty()) ": $name" else ""); pcState.setTextColor(0xFF7FE8DB.toInt()); pcDot.background = shape(0xFF3DD6C6.toInt(), 0, 6)
    }
    private fun pcAddr() = pcAddress
    private fun pcClient(): PcClient = PcClient("http://" + pcAddr(), codeEdit.text.toString().trim())

    private fun label(t: String) = TextView(this).also { it.text = t; it.textSize = 12f; it.setTextColor(cMuted) }

    private fun say(s: String) { runOnUiThread { status.text = s } }

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        if (grantResults.isNotEmpty() && grantResults[0] == PackageManager.PERMISSION_GRANTED && texView.isAvailable) openCamera(texView.surfaceTexture!!)
        else if (grantResults.isNotEmpty()) say("Camera permission is needed.")
    }

    private fun openCamera(st: SurfaceTexture) {
        if (checkSelfPermission(Manifest.permission.CAMERA) != PackageManager.PERMISSION_GRANTED) return
        closeCamera()
        val r = CameraRig(this, st)
        rig = r
        r.open({ runOnUiThread { configureTransform() }; say("Camera ready (RAW, ${Build.MODEL}). Aim at the screen, then tap 'Lock focus'.") }, { say("Error: $it") })
    }

    private fun closeCamera() { stopReq = true; rig?.close(); rig = null; locked = false }

    override fun onDestroy() { closeCamera(); super.onDestroy() }

    /** Rotate/scale the preview so it is upright and shows the whole frame (landscape activity, sensor is rotated). */
    @Suppress("DEPRECATION")
    private fun configureTransform() {
        val r = rig ?: return
        val vw = texView.width.toFloat(); val vh = texView.height.toFloat()
        if (vw == 0f || vh == 0f || r.previewW == 0) return
        val rot = windowManager.defaultDisplay.rotation
        val m = Matrix()
        val cx = vw / 2f; val cy = vh / 2f
        if (rot == Surface.ROTATION_90 || rot == Surface.ROTATION_270) {
            val viewRect = RectF(0f, 0f, vw, vh)
            val bufRect = RectF(0f, 0f, r.previewH.toFloat(), r.previewW.toFloat())
            bufRect.offset(cx - bufRect.centerX(), cy - bufRect.centerY())
            m.setRectToRect(viewRect, bufRect, Matrix.ScaleToFit.FILL)
            val scale = minOf(vh / r.previewH, vw / r.previewW)
            m.postScale(scale, scale, cx, cy)
            m.postRotate(90f * (rot - 2), cx, cy)
        } else if (rot == Surface.ROTATION_180) {
            m.postRotate(180f, cx, cy)
        }
        texView.setTransform(m)
    }

    private fun toggleLock() {
        val r = rig ?: return
        if (locked) {
            r.unlock(); locked = false; lockBtn.text = "1. Lock focus + manual"; say("Auto focus again.")
            return
        }
        lockBtn.isEnabled = false
        say("Showing a bright window on the PC so autofocus has something to lock on...")
        val addr = pcAddr()
        val client = pcClient()
        Thread {
            // an OLED black screen cannot be focused on: ask the PC for a mid-size white window first
            if (addr.isNotEmpty()) {
                try {
                    val pc = client
                    val stt = pc.state()
                    val wins = stt.getJSONArray("windows")
                    val lv = stt.optJSONArray("levels")
                    var best = 0; var bd = Double.MAX_VALUE; var bl = -1.0
                    for (i in 0 until wins.length()) {
                        val d = Math.abs(wins.getDouble(i) - 25.0); val l = lv?.optDouble(i, 0.0) ?: 0.0
                        if (d < bd - 1e-9 || (Math.abs(d - bd) <= 1e-9 && l > bl)) { bd = d; best = i; bl = l }   // closest to 25 %, then the brightest level
                    }
                    pc.gotoWindow(best)
                } catch (e: Exception) { say("PC not reachable ($addr): ${e.message}. Focusing without a pattern.") }
            }
            Thread.sleep(3000)
            runOnUiThread {
                r.lockManual(); locked = true; lockBtn.text = "Unlock (auto focus)"; lockBtn.isEnabled = true
                say("Focus locked, exposure manual. Check that the pattern looks sharp; if not, tap Unlock and try again.")
            }
        }.start()
    }

    private fun snap(ns: Long, rg: CameraRig): Long {
        val frame = 4_166_667L   // 1/240 s: whole refresh periods avoid banding from the panel
        var e = ns
        if (e >= frame) e = (e.toDouble() / frame).roundToLong().coerceAtLeast(1) * frame
        return e.coerceIn(rg.minExposureNs, rg.maxExposureNs)
    }

    private fun startMeasurement() {
        val r = rig ?: return say("Camera not ready.")
        val addr = pcAddr()
        if (addr.isEmpty()) return say("Tap Find PC first (the test patterns must be running on the PC).")
        val client = pcClient()
        if (codeEdit.text.toString().trim().length < 4) return say("Enter the 4-digit code shown on the PC.")
        if (!locked) { r.lockManual(); locked = true; runOnUiThread { lockBtn.text = "Unlock (auto focus)" } }
        val settle = settleEdit.text.toString().replace(',', '.').toDoubleOrNull() ?: 4.0
        prefs.edit().putString("ip", addr).putString("code", codeEdit.text.toString().trim()).putString("settle", settle.toString()).apply()
        stopReq = false
        startBtn.text = "Stop"
        worker = Thread {
            try { measure(r, client, settle) }
            catch (e: Exception) { say("Error: ${e.message}") }
            finally { try { client.cmd("black") } catch (_: Exception) {}; runOnUiThread { startBtn.text = "2. Start measurement" } }
        }.also { it.start() }
    }

    private fun measure(r: CameraRig, pc: PcClient, settleSec: Double) {
        val st = pc.state()
        val n = st.getInt("count")
        val wins = st.getJSONArray("windows")
        val lvls = st.optJSONArray("levels")            // verify runs: brightness (nits) of each scene
        val verify = st.optBoolean("verify", false)
        val color = st.optString("color", "white")      // white / red / green / blue: channel the test windows drive
        val iso = r.minIso
        var exp = snap(1_000_000L, r)          // 1/1000 s first guess, refined per window
        var longest = exp
        for (i in 0 until n) {
            if (stopReq) { say("Stopped."); return }
            val pct = wins.getDouble(i)
            val pctS = String.format(Locale.US, "%.2f", pct)
            val level = lvls?.optDouble(i, 0.0) ?: 0.0
            val lvTxt = if (verify && level > 0) " at ${level.roundToLong()} nits" else ""
            say("Window $pctS %$lvTxt (${i + 1}/$n): black, then pattern...")
            pc.cmd("black"); Thread.sleep(3000)
            pc.gotoWindow(i)
            var tries = 0
            while (pc.state().getInt("index") != i && tries++ < 50) Thread.sleep(100)
            val shown = System.currentTimeMillis()
            Thread.sleep((settleSec * 1000).toLong())

            // fit the exposure so the brightest area sits at about 60 % of full scale (never clipped)
            var clipped = false
            for (k in 0 until 6) {
                if (stopReq) { say("Stopped."); return }
                say("Window $pctS %: exposure fit ${k + 1}, 1/${(1e9 / exp).roundToLong()} s")
                val s = r.capture(exp, iso, false) ?: throw RuntimeException("Capture failed")
                val f = s.peakFrac
                if (f in 0.35..0.85) break
                val ne = snap((exp * 0.6 / f.coerceAtLeast(0.004)).toLong().coerceAtLeast(1), r)
                if (ne == exp) { if (f > 0.9) clipped = true; break }
                exp = ne
            }
            say("Window $pctS %: taking the RAW photo...")
            val fin = r.capture(exp, iso, true) ?: throw RuntimeException("Capture failed")
            if (fin.peakFrac > 0.95) clipped = true
            val delay = System.currentTimeMillis() - shown
            if (exp > longest) longest = exp
            pc.cmd("black")
            say("Window $pctS %: sending ${(fin.dng!!.size / 1024)} KB...")
            val name = String.format(Locale.US, "w%02d_%s%s.dng", i, pctS.replace('.', 'p'), (if (verify && level > 0) "_L" + level.roundToLong() else "") + (if (color != "white") "_" + color else ""))
            pc.upload(name, fin.dng!!, meta("window", i, pct, fin, clipped, delay, level, verify, color))
        }
        if (stopReq) { say("Stopped."); return }
        // dark frame: black screen, same ISO, longest exposure used
        say("Dark frame...")
        pc.cmd("black"); Thread.sleep(2000)
        val d = r.capture(longest, iso, true) ?: throw RuntimeException("Capture failed")
        pc.upload("black.dng", d.dng!!, meta("black", -1, 0.0, d, false, 0, 0.0, verify, color))
        pc.cmd("restart")
        say("Done: ${n + 1} photos sent to the PC (captures folder next to abl-not.json). Close the Patterns window on the PC.")
    }

    private fun meta(kind: String, i: Int, pct: Double, s: Shot, clipped: Boolean, delayMs: Long, level: Double = 0.0, verify: Boolean = false, color: String = "white"): Map<String, String> = mapOf(
        "Color" to color,
        "Level" to String.format(Locale.US, "%.1f", level),
        "Verify" to verify.toString(),
        "Kind" to kind,
        "Index" to i.toString(),
        "Pct" to String.format(Locale.US, "%.3f", pct),
        "ExposureNs" to s.exposureNs.toString(),
        "Iso" to s.iso.toString(),
        "Aperture" to String.format(Locale.US, "%.3f", s.aperture),
        "Focus" to String.format(Locale.US, "%.4f", s.focus),
        "PeakFrac" to String.format(Locale.US, "%.4f", s.peakFrac),
        "White" to s.whiteLevel.toString(),
        "Black" to s.blackLevel.toString(),
        "Clipped" to clipped.toString(),
        "DelayMs" to delayMs.toString(),
        "Device" to (Build.MANUFACTURER + " " + Build.MODEL).replace(Regex("[^A-Za-z0-9 ._-]"), "")
    )
}
