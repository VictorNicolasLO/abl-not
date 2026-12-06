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
 * abl-not calibration: photographs the abl-not test patterns (RAW, manual exposure) and sends the files to the PC.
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
    private lateinit var videoBtn: Button
    private lateinit var ring: ProgressRing
    private lateinit var card: LinearLayout
    private lateinit var cardTitle: TextView
    private lateinit var cardSub: TextView
    private lateinit var barFill: View
    private lateinit var barRest: View
    private lateinit var cardUp: TextView
    private var setupViews: List<View> = emptyList()

    private var rig: CameraRig? = null
    private var worker: Thread? = null
    @Volatile private var stopReq = false
    private var locked = false
    private val prefs by lazy { getSharedPreferences("abl", MODE_PRIVATE) }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        val oldHandler = Thread.getDefaultUncaughtExceptionHandler()
        Thread.setDefaultUncaughtExceptionHandler { t, e -> try { getSharedPreferences("abl", MODE_PRIVATE).edit().putString("lastCrash", e.stackTraceToString().take(1500)).commit() } catch (_: Throwable) {}; oldHandler?.uncaughtException(t, e) }
        buildUi()
        if (checkSelfPermission(Manifest.permission.CAMERA) != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(arrayOf(Manifest.permission.CAMERA), 1)
        }
        pcAddress = prefs.getString("ip", "") ?: ""
        if (pcAddress.isNotEmpty()) { pcState.text = "Last PC remembered"; }
        findPcQuiet()
        val crash = prefs.getString("lastCrash", "") ?: ""
        if (crash.isNotEmpty()) { prefs.edit().remove("lastCrash").apply(); say("The app stopped last time:\n" + crash) }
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
        val sideScroll = android.widget.ScrollView(this); sideScroll.isFillViewport = true; sideScroll.addView(side, ViewGroup.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT))
        root.addView(sideScroll, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MATCH_PARENT, 1f))

        val title = TextView(this); title.text = "abl-not calibration"; title.textSize = 17f; title.setTextColor(cText); title.setTypeface(title.typeface, android.graphics.Typeface.BOLD)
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
        val settleLbl = label("Wait after a window appears (s)")
        side.addView(settleLbl, lp(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT, 0f, 8))
        settleEdit = EditText(this); settleEdit.setSingleLine(); settleEdit.inputType = InputType.TYPE_CLASS_NUMBER or InputType.TYPE_NUMBER_FLAG_DECIMAL; styleEdit(settleEdit)
        settleEdit.setText(prefs.getString("settle", "4"))
        side.addView(settleEdit, lp(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT, 0f, 4))

        lockBtn = Button(this); lockBtn.text = "1. Lock focus + manual"; styleButton(lockBtn, false)
        lockBtn.setOnClickListener { toggleLock() }
        side.addView(lockBtn, lp(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT, 0f, 12))
        setupViews = listOf(pcRow, row, settleLbl, settleEdit, lockBtn)

        // progress card (shown while measuring): ring = windows done, what is being measured, upload bar
        card = LinearLayout(this); card.orientation = LinearLayout.VERTICAL; card.gravity = Gravity.CENTER_HORIZONTAL; card.visibility = View.GONE
        ring = ProgressRing(this); card.addView(ring, lp(dp(112), dp(112)))
        cardTitle = TextView(this); cardTitle.textSize = 15f; cardTitle.setTextColor(cText); cardTitle.gravity = Gravity.CENTER; cardTitle.setTypeface(cardTitle.typeface, android.graphics.Typeface.BOLD)
        card.addView(cardTitle, lp(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT, 0f, 4))
        cardSub = TextView(this); cardSub.textSize = 12f; cardSub.setTextColor(cMuted); cardSub.gravity = Gravity.CENTER
        card.addView(cardSub, lp(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT))
        val bar = LinearLayout(this); bar.orientation = LinearLayout.HORIZONTAL; bar.background = shape(cEdge, 0, 3)
        barFill = View(this); barFill.background = shape(cAccent, 0, 3); barRest = View(this)
        bar.addView(barFill, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MATCH_PARENT, 0f)); bar.addView(barRest, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MATCH_PARENT, 1f))
        card.addView(bar, lp(ViewGroup.LayoutParams.MATCH_PARENT, dp(6), 0f, 8))
        cardUp = TextView(this); cardUp.textSize = 12f; cardUp.setTextColor(cMuted); cardUp.gravity = Gravity.CENTER
        card.addView(cardUp, lp(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT, 0f, 4))
        side.addView(card, lp(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT, 0f, 8))

        videoBtn = Button(this); videoBtn.text = "Start (PC decides the mode)"; styleButton(videoBtn, true)
        videoBtn.setOnClickListener { if (worker?.isAlive == true) stopReq = true else startVideo() }
        side.addView(videoBtn, lp(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT, 0f, 8))
        startBtn = Button(this); startBtn.text = "Old photo measurement"; styleButton(startBtn, false)
        startBtn.setOnClickListener { if (worker?.isAlive == true) stopReq = true else startMeasurement() }
        side.addView(startBtn, lp(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT, 0f, 4))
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
        runOnUiThread { for (v in setupViews) v.visibility = View.GONE; card.visibility = View.VISIBLE; ring.set(0, 1); cardTitle.text = "Starting..."; cardSub.text = ""; cardUp.text = ""; barProgress(0.0) }
        worker = Thread {
            try { measure(r, client, settle) }
            catch (e: Exception) { say("Error: ${e.message}") }
            finally { try { client.cmd("black") } catch (_: Exception) {}; runOnUiThread { startBtn.text = "Old photo measurement"; for (v in setupViews) v.visibility = View.VISIBLE; card.visibility = View.GONE } }
        }.also { it.start() }
    }

    /** Video calibration: the PC plays a timed script (about 5 minutes); the phone films it with locked exposure and uploads one value per frame. */
    private fun startVideo() {
        val r = rig ?: return say("Camera not ready.")
        val addr = pcAddr()
        if (addr.isEmpty()) return say("Tap Find PC first (the test patterns must be running on the PC).")
        val client = pcClient()
        if (codeEdit.text.toString().trim().length < 4) return say("Enter the 4-digit code shown on the PC.")
        if (!locked) { r.lockManual(); locked = true; runOnUiThread { lockBtn.text = "Unlock (auto focus)" } }
        prefs.edit().putString("ip", addr).putString("code", codeEdit.text.toString().trim()).apply()
        stopReq = false
        videoBtn.text = "Stop"; startBtn.isEnabled = false
        worker = Thread {
            try {
                // the PC decides: Calibrate V2 (video run) or the normal Calibrate window (raw photos, as before)
                val mode = try { client.v2Mode() } catch (_: Exception) { "v2" }
                if (mode == "photos") {
                    val settle = settleEdit.text.toString().replace(',', '.').toDoubleOrNull() ?: 4.0
                    say("The PC is in the normal Calibrate window: taking the raw photos.")
                    runOnUiThread { for (v in setupViews) v.visibility = View.GONE; card.visibility = View.VISIBLE; ring.set(0, 1); cardTitle.text = "Starting..."; cardSub.text = ""; cardUp.text = ""; barProgress(0.0) }
                    try { measure(r, client, settle) } finally { runOnUiThread { for (v in setupViews) v.visibility = View.VISIBLE; card.visibility = View.GONE } }
                } else videoRun(r, client)
            }
            catch (e: Throwable) { say("Video run error: ${e}"); prefs.edit().putString("lastCrash", e.stackTraceToString().take(1500)).apply() }
            finally { try { client.cmd("black") } catch (_: Exception) {}; runOnUiThread { videoBtn.text = "Start (PC decides the mode)"; startBtn.isEnabled = true } }
        }.also { it.start() }
    }

    private fun videoRun(r: CameraRig, pc: PcClient) {
        say("Video run: showing a small bright window to set the exposure. Keep the phone still, on a stand, aimed at the centre of the screen.")
        pc.show(2.0)
        Thread.sleep(2500)
        // exposure: the brightest window at about 45 % of the sensor range, lowest ISO
        var exp = snap(4_000_000L, r); val iso = r.minIso
        for (k in 0 until 5) {
            if (stopReq) return
            val sh = r.capture(exp, iso, false) ?: return say("The camera did not deliver a frame.")
            val f = sh.peakFrac
            if (f > 0.40 && f < 0.50) break
            exp = snap(if (f < 0.002) exp * 8 else (exp * (0.45 / f)).toLong().coerceAtLeast(1), r)
        }
        val roi = r.locateWindow(exp, iso) ?: return say("Could not find the bright window. Aim the camera at the screen centre and make the room dark.")
        say("Exposure ${exp / 1000} us, ISO $iso. Window found. Syncing clocks with the PC...")
        // phone clock <-> PC clock: the quickest of 10 round trips
        var bestRtt = Long.MAX_VALUE; var d = 0L
        for (k in 0 until 10) {
            val t0 = android.os.SystemClock.elapsedRealtimeNanos(); val pcNs = pc.clock(); val t1 = android.os.SystemClock.elapsedRealtimeNanos()
            if (t1 - t0 < bestRtt) { bestRtt = t1 - t0; d = pcNs - (t0 + t1) / 2 }
        }
        val v2 = try { pc.v2Start() } catch (_: Exception) { null }
        val isV2 = v2 != null && v2.optString("mode") == "v2"
        val steps = (if (isV2) v2!!.getJSONObject("script") else pc.script()).getJSONArray("steps")
        val last = steps.getJSONObject(steps.length() - 1)
        val total = last.getDouble("t") + last.getDouble("dur")
        val dur = total + 3.0 + 3.0
        say("Recording ${total.toInt()} s of test patterns. Do not touch the phone or the screen. Stops when it is finished.")
        val t00 = System.nanoTime()
        val tick = Thread { while (!stopReq && System.nanoTime() - t00 < (dur * 1e9).toLong()) { say("Video run: ${((System.nanoTime() - t00) / 1e9).toInt()} / ${dur.toInt()} s. Do not touch the phone or the screen."); Thread.sleep(2000) } }
        tick.start()
        val wantExp = java.util.concurrent.atomic.AtomicLong(0L)
        val poller = Thread {
            while (isV2 && !stopReq && System.nanoTime() - t00 < (dur * 1e9).toLong()) {
                try {
                    val c = pc.v2Poll()
                    if (c.optString("cmd") == "exposure") wantExp.set(maxOf(1L, (exp * c.optDouble("mul", 1.0)).toLong()))
                } catch (_: Exception) {}
                Thread.sleep(120)
            }
        }
        poller.start()
        val frames = r.record(dur, exp, iso, roi, { try { pc.play() } catch (_: Exception) {} }, { stopReq }, { wantExp.getAndSet(0L) })
        if (stopReq) { try { pc.cmd("stopvideo") } catch (_: Exception) {}; return say("Stopped." + (if (r.lastRecordError.isNotEmpty()) " Reason: " + r.lastRecordError else "")) }
        if (r.lastRecordError.isNotEmpty()) say("Recording problem: ${r.lastRecordError}. Sending what was recorded...")
        if (frames.size < 100) return say("Only ${frames.size} frames were recorded. This phone may not deliver RAW video; use the normal measurement.")
        val sb = StringBuilder()
        for (f in frames) sb.append(f.tNs).append(',').append(f.expNs).append(',').append(f.iso).append(',')
            .append(String.format(Locale.US, "%.2f,%.2f,%.2f,%.4f", f.r, f.g, f.b, f.sat)).append('\n')
        say("${frames.size} frames recorded (${String.format(Locale.US, "%.1f", frames.size / dur)} per second). Sending to the PC...")
        val resp = pc.uploadStream(sb.toString().toByteArray(Charsets.US_ASCII), d)
        val notes = resp.optJSONArray("notes"); val nt = StringBuilder()
        if (notes != null) for (i in 0 until notes.length()) nt.append("- ").append(notes.getString(i)).append('\n')
        if (resp.optBoolean("ok")) say("Done. The PC analysed the run:\n$nt\nIn abl-not: Calibrate... > pick the newest folder > Analyze.")
        else say("The PC could not use this run: ${resp.optString("error")}\n$nt")
    }

    private fun measure(r: CameraRig, pc: PcClient, settleSec: Double) {
        val st = pc.state()
        val n = st.getInt("count")
        val wins = st.getJSONArray("windows")
        val lvls = st.optJSONArray("levels")            // verify runs: brightness (nits) of each scene
        val verify = st.optBoolean("verify", false)
        val color = st.optString("color", "white")      // white / red / green / blue: channel the test windows drive
        if (st.optString("mode", "list") == "adaptive" && !verify && color == "white") { measureAdaptive(r, pc, settleSec); return }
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
            progress(i, n + 1, "Measuring $pctS % window", "", false)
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


    // ---------------- progress card ----------------
    private fun barProgress(f: Double) {
        val fr = f.coerceIn(0.0, 1.0).toFloat()
        (barFill.layoutParams as LinearLayout.LayoutParams).weight = fr; (barRest.layoutParams as LinearLayout.LayoutParams).weight = 1f - fr
        barFill.requestLayout()
    }

    private fun progress(done: Int, planned: Int, title: String, sub: String, approx: Boolean) {
        runOnUiThread { ring.set(done, planned, approx); cardTitle.text = title; cardSub.text = sub }
    }

    private fun uploadLine(text: String, frac: Double) { runOnUiThread { cardUp.text = text; barProgress(frac) } }

    private fun <T> withRetry(what: String, block: () -> T): T {
        var last: Exception? = null
        for (i in 0 until 4) {
            try { return block() } catch (e: Exception) {
                last = e
                if (stopReq || (e.message ?: "").contains("pairing code")) throw e
                say("$what failed (${e.message}); trying again...")
                Thread.sleep(2000L shl i)
            }
        }
        throw last!!
    }

    /** Brightness (counts per ns at fixed ISO) expected for a window of pct %, from the windows measured so far on this phone: log-log between the neighbours. */
    private fun expectedBrightness(known: java.util.TreeMap<Double, Double>, pct: Double): Double? {
        if (known.isEmpty()) return null
        val lo = known.floorEntry(pct); val hi = known.ceilingEntry(pct)
        if (lo == null) return hi!!.value
        if (hi == null || hi.key == lo.key) return lo.value
        val t = Math.log(pct / lo.key) / Math.log(hi.key / lo.key)
        return Math.exp(Math.log(lo.value) + t * (Math.log(hi.value) - Math.log(lo.value)))
    }

    private fun fmtTime(sec: Double): String { val m = Math.ceil(sec / 60.0).toInt(); return if (m <= 1) "about 1 min" else "about $m min" }

    /**
     * Adaptive run: the PC decides which window to photograph next (a dark frame first, a few seed windows, then only where the curve bends).
     * Each photo is uploaded in the background while the next window is shown; the PC analyses it as it arrives.
     */
    private fun measureAdaptive(r: CameraRig, pc: PcClient, settleSec: Double) {
        val iso = r.minIso
        var exp = snap(1_000_000L, r)
        val known = java.util.TreeMap<Double, Double>()
        val uploader = java.util.concurrent.Executors.newSingleThreadExecutor()
        var pending: java.util.concurrent.Future<*>? = null
        val sent = java.util.concurrent.atomic.AtomicLong(0); val total = java.util.concurrent.atomic.AtomicLong(0)
        var rateBps = 0.0                                  // measured upload speed (bytes/s), smoothed
        var perWindow = 0.0                                // measured seconds per window, smoothed
        var doneJob = -1; var failures = 0; var windowsDone = 0; var planned = 8
        var ticker = true
        val ui = Thread {
            while (ticker) {
                val t = total.get()
                if (t > 0 && sent.get() < t) uploadLine("Sending ${(t / 1_000_000)} MB" + (if (rateBps > 0) " \u00b7 ${fmtTime((t - sent.get()) / rateBps)} left" else ""), sent.get().toDouble() / t)
                try { Thread.sleep(500) } catch (_: Exception) { break }
            }
        }.also { it.isDaemon = true; it.start() }

        fun flush() {   // wait for the last upload (one may still be running)
            val f = pending; pending = null
            if (f != null) try { f.get() } catch (e: Exception) { say("An upload failed (${e.cause?.message ?: e.message}); the PC will ask for that photo again.") }
        }
        fun handOff(name: String, data: ByteArray, meta: Map<String, String>) {
            flush()   // never more than one upload at a time
            sent.set(0); total.set(data.size.toLong())
            val t0 = System.currentTimeMillis()
            pending = uploader.submit(Runnable {
                withRetry("Upload") { pc.upload(name, data, meta) { sent.set(it) } }
                val secs = (System.currentTimeMillis() - t0) / 1000.0
                if (secs > 0.2) { val b = data.size / secs; rateBps = if (rateBps == 0.0) b else 0.6 * rateBps + 0.4 * b }
                sent.set(data.size.toLong()); total.set(0)
            })
        }

        try {
            while (true) {
                if (stopReq) { try { pc.cmd("finish") } catch (_: Exception) {}; flush(); say("Stopped. $windowsDone windows are with the PC: press Analyze there."); return }
                val rep = try { pc.next(doneJob) } catch (e: Exception) {
                    if ((e.message ?: "").contains("pairing code")) throw e
                    progress(windowsDone, planned, "Reconnecting...", "the PC does not answer", true); say("Reconnecting to the PC..."); Thread.sleep(5000); continue
                }
                doneJob = -1
                planned = rep.optInt("planned", planned)
                windowsDone = rep.optInt("done", windowsDone)
                val action = rep.getString("action")
                if (action == "done") break
                if (action == "wait") {
                    progress(windowsDone, planned, "Waiting for the PC", "analysing the last photo", true)
                    Thread.sleep(rep.optLong("retryMs", 1500)); continue
                }
                val job = rep.getInt("job")
                val t0 = System.currentTimeMillis()
                try {
                    if (action == "dark") {
                        progress(windowsDone, planned, "Dark frame", "screen black", true)
                        pc.cmd("black"); Thread.sleep(2000)
                        val dexp = snap(100_000_000L, r)
                        val d = r.capture(dexp, iso, true) ?: throw RuntimeException("Capture failed")
                        handOff("black.dng", d.dng!!, meta("black", -1, 0.0, d, false, 0) + ("Job" to job.toString()))
                        doneJob = job; failures = 0; continue
                    }
                    val pct = rep.getDouble("pct"); val pctS = String.format(Locale.US, "%.2f", pct)
                    progress(windowsDone, planned, "Measuring $pctS % window", "black, then the pattern", true)
                    pc.cmd("black"); Thread.sleep(3000)
                    val sh = pc.show(pct); val want = sh.optInt("seq", 0)
                    var tries = 0
                    while (pc.state().optInt("shown", 0) < want && tries++ < 50) Thread.sleep(100)
                    val shown = System.currentTimeMillis()
                    // exposure: from what the windows measured so far predict (usually right the first time); a retry asks for shorter / longer
                    val eb = expectedBrightness(known, pct)
                    if (eb != null) exp = snap((0.6 / eb).toLong().coerceAtLeast(1), r)
                    val sc = rep.optDouble("expScale", 1.0)
                    if (sc != 1.0) exp = snap((exp * sc).toLong().coerceAtLeast(1), r)
                    Thread.sleep((settleSec * 1000).toLong())
                    progress(windowsDone, planned, "Measuring $pctS % window", "1/${(1e9 / exp).roundToLong()} s \u00b7 ISO $iso", true)
                    var clipped = false
                    var fin = r.capture(exp, iso, true) ?: throw RuntimeException("Capture failed")
                    var k = 0
                    while (fin.peakFrac !in 0.35..0.85 && k++ < 5) {   // the guess was off: fit the exposure, then take the RAW again
                        if (stopReq) break
                        val ne = snap((fin.exposureNs * 0.6 / fin.peakFrac.coerceAtLeast(0.004)).toLong().coerceAtLeast(1), r)
                        if (ne == fin.exposureNs) { if (fin.peakFrac > 0.9) clipped = true; break }
                        progress(windowsDone, planned, "Measuring $pctS % window", "fitting exposure 1/${(1e9 / ne).roundToLong()} s", true)
                        fin = r.capture(ne, iso, true) ?: throw RuntimeException("Capture failed")
                    }
                    if (fin.peakFrac > 0.95) clipped = true
                    exp = fin.exposureNs
                    known[pct] = fin.peakFrac / fin.exposureNs.toDouble()
                    val delay = System.currentTimeMillis() - shown
                    pc.cmd("black")
                    val name = String.format(Locale.US, "a%02d_%s.dng", job, pctS.replace('.', 'p'))
                    handOff(name, fin.dng!!, meta("window", job, pct, fin, clipped, delay) + ("Job" to job.toString()))
                    doneJob = job; failures = 0
                    val secs = (System.currentTimeMillis() - t0) / 1000.0
                    perWindow = if (perWindow == 0.0) secs else 0.6 * perWindow + 0.4 * secs
                    if (windowsDone >= 1) {
                        val left = (planned - windowsDone).coerceAtLeast(0) * perWindow
                        progress(windowsDone + 1, planned, "Measured $pctS % window", "about ${fmtTime(left)} left", true)
                    }
                } catch (e: Exception) {
                    if (stopReq || (e.message ?: "").contains("pairing code")) throw e
                    if (++failures >= 4) throw e
                    say("Photo failed (${e.message}); trying that window again.")   // doneJob stays -1: the PC gives the same job again
                }
            }
            flush()
            pc.cmd("black"); pc.cmd("restart")
            progress(windowsDone, windowsDone.coerceAtLeast(1), "Done", "$windowsDone windows measured", false)
            uploadLine("", 1.0)
            say("Done: $windowsDone window sizes measured and sent to the PC. Press Analyze there (captures folder, newest run).")
        } finally { ticker = false; ui.interrupt(); uploader.shutdown() }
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
