package io.github.ablnot.camera

import android.content.Context
import android.graphics.ImageFormat
import android.graphics.SurfaceTexture
import android.hardware.camera2.*
import android.media.Image
import android.media.ImageReader
import android.os.Handler
import android.os.HandlerThread
import android.view.Surface
import java.io.ByteArrayOutputStream
import java.nio.ByteOrder
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

/** One RAW photo with the numbers the analyzer needs. */
class Shot(
    val exposureNs: Long,
    val iso: Int,
    val peakFrac: Double,      // brightest area (99.98th percentile) as a fraction of sensor full scale, black level removed
    val whiteLevel: Int,
    val blackLevel: Int,
    val aperture: Float,
    val focus: Float,
    val dng: ByteArray?
)

/** One frame of a video run: mean raw value of the region of interest per colour (black level not removed), clipped fraction. */
class VideoFrameRec(val tNs: Long, val expNs: Long, val iso: Int, val r: Double, val g: Double, val b: Double, val sat: Double)

/** Square region of the RAW frame (sensor pixels). */
class Roi(val cx: Int, val cy: Int, val half: Int)

/**
 * Camera2 wrapper: live preview + manual-exposure RAW capture.
 * Everything is locked manual (exposure, ISO, focus) so photos of different patterns are comparable.
 */
class CameraRig(private val ctx: Context, private val tex: SurfaceTexture) {

    private val mgr = ctx.getSystemService(Context.CAMERA_SERVICE) as CameraManager
    private val thread = HandlerThread("cam").also { it.start() }
    private val handler = Handler(thread.looper)

    private var camera: CameraDevice? = null
    private var session: CameraCaptureSession? = null
    private var reader: ImageReader? = null
    private var previewSurface: Surface? = null
    lateinit var chars: CameraCharacteristics
    @Volatile private var lastResult: TotalCaptureResult? = null

    // manual state
    @Volatile var manual = false
    @Volatile var focusDist = 0f
    @Volatile var previewExposureNs = 8_000_000L
    @Volatile var previewIso = 100
    @Volatile var previewW = 0
    @Volatile var previewH = 0

    val minIso: Int get() = chars.get(CameraCharacteristics.SENSOR_INFO_SENSITIVITY_RANGE)!!.lower
    val minExposureNs: Long get() = chars.get(CameraCharacteristics.SENSOR_INFO_EXPOSURE_TIME_RANGE)!!.lower
    val maxExposureNs: Long get() = minOf(chars.get(CameraCharacteristics.SENSOR_INFO_EXPOSURE_TIME_RANGE)!!.upper, 1_000_000_000L)

    fun pickCamera(): String? {
        for (id in mgr.cameraIdList) {
            val c = mgr.getCameraCharacteristics(id)
            if (c.get(CameraCharacteristics.LENS_FACING) != CameraCharacteristics.LENS_FACING_BACK) continue
            val caps = c.get(CameraCharacteristics.REQUEST_AVAILABLE_CAPABILITIES) ?: continue
            if (caps.contains(CameraCharacteristics.REQUEST_AVAILABLE_CAPABILITIES_RAW) &&
                caps.contains(CameraCharacteristics.REQUEST_AVAILABLE_CAPABILITIES_MANUAL_SENSOR)) return id
        }
        return null
    }

    @Suppress("MissingPermission")
    fun open(onReady: () -> Unit, fail: (String) -> Unit) {
        val id = pickCamera() ?: return fail("No back camera with RAW + manual sensor control found on this phone")
        chars = mgr.getCameraCharacteristics(id)
        mgr.openCamera(id, object : CameraDevice.StateCallback() {
            override fun onOpened(cam: CameraDevice) { camera = cam; createSession(onReady, fail) }
            override fun onDisconnected(cam: CameraDevice) { cam.close(); camera = null }
            override fun onError(cam: CameraDevice, error: Int) { cam.close(); camera = null; fail("Camera error $error") }
        }, handler)
    }

    @Suppress("DEPRECATION")
    private fun createSession(onReady: () -> Unit, fail: (String) -> Unit) {
        val cam = camera ?: return
        val map = chars.get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP)!!
        val rawSize = map.getOutputSizes(ImageFormat.RAW_SENSOR).maxByOrNull { it.width.toLong() * it.height }
            ?: return fail("No RAW output size")
        reader = ImageReader.newInstance(rawSize.width, rawSize.height, ImageFormat.RAW_SENSOR, 5)
        val prevSizes = map.getOutputSizes(SurfaceTexture::class.java)
        val prev = prevSizes.filter { it.width <= 1280 && it.width * rawSize.height == it.height * rawSize.width }
            .maxByOrNull { it.width * it.height }
            ?: prevSizes.filter { it.width <= 1280 }.maxByOrNull { it.width * it.height } ?: prevSizes[0]
        previewW = prev.width; previewH = prev.height
        tex.setDefaultBufferSize(prev.width, prev.height)
        previewSurface = Surface(tex)
        cam.createCaptureSession(listOf(previewSurface!!, reader!!.surface), object : CameraCaptureSession.StateCallback() {
            override fun onConfigured(s: CameraCaptureSession) { session = s; startPreview(); onReady() }
            override fun onConfigureFailed(s: CameraCaptureSession) { fail("Camera session failed") }
        }, handler)
    }

    /** Live preview: auto-focus + auto exposure until the user locks, then the fixed manual values. */
    fun startPreview() {
        val cam = camera ?: return
        val s = session ?: return
        val b = cam.createCaptureRequest(CameraDevice.TEMPLATE_PREVIEW)
        b.addTarget(previewSurface!!)
        if (manual) {
            b.set(CaptureRequest.CONTROL_MODE, CaptureRequest.CONTROL_MODE_OFF)
            b.set(CaptureRequest.CONTROL_AE_MODE, CaptureRequest.CONTROL_AE_MODE_OFF)
            b.set(CaptureRequest.CONTROL_AF_MODE, CaptureRequest.CONTROL_AF_MODE_OFF)
            b.set(CaptureRequest.LENS_FOCUS_DISTANCE, focusDist)
            b.set(CaptureRequest.SENSOR_EXPOSURE_TIME, previewExposureNs)
            b.set(CaptureRequest.SENSOR_SENSITIVITY, previewIso)
        } else {
            b.set(CaptureRequest.CONTROL_AF_MODE, CaptureRequest.CONTROL_AF_MODE_CONTINUOUS_PICTURE)
            b.set(CaptureRequest.CONTROL_AE_MODE, CaptureRequest.CONTROL_AE_MODE_ON)
        }
        s.setRepeatingRequest(b.build(), object : CameraCaptureSession.CaptureCallback() {
            override fun onCaptureCompleted(sess: CameraCaptureSession, req: CaptureRequest, res: TotalCaptureResult) { lastResult = res }
        }, handler)
    }

    /** Freeze the focus where autofocus settled and switch to manual exposure. */
    fun lockManual() {
        focusDist = lastResult?.get(CaptureResult.LENS_FOCUS_DISTANCE) ?: 0f
        previewIso = minIso
        manual = true
        startPreview()
    }

    fun unlock() { manual = false; startPreview() }

    fun close() {
        try { session?.close() } catch (_: Exception) {}
        try { camera?.close() } catch (_: Exception) {}
        try { reader?.close() } catch (_: Exception) {}
        thread.quitSafely()
    }

    private fun blackLevel(): Int = chars.get(CameraCharacteristics.SENSOR_BLACK_LEVEL_PATTERN)?.getOffsetForIndex(0, 0) ?: 0
    private fun whiteLevel(): Int = chars.get(CameraCharacteristics.SENSOR_INFO_WHITE_LEVEL) ?: 1023

    /**
     * Manual RAW still. Blocks until the image and its metadata arrive (call from a worker thread).
     * wantDng = also build the DNG bytes (about 25 MB for 12 MP); skip it for exposure-fitting shots.
     */
    fun capture(exposureNs: Long, iso: Int, wantDng: Boolean): Shot? {
        val cam = camera ?: return null
        val s = session ?: return null
        val rd = reader ?: return null
        val lock = Object()
        var img: Image? = null
        var res: TotalCaptureResult? = null
        val latch = CountDownLatch(2)
        // drop stale images
        while (true) { val old = rd.acquireLatestImage() ?: break; old.close() }
        rd.setOnImageAvailableListener({ r ->
            val i = r.acquireNextImage()
            if (i != null) synchronized(lock) { if (img == null) { img = i; latch.countDown() } else i.close() }
        }, handler)
        val b = cam.createCaptureRequest(CameraDevice.TEMPLATE_STILL_CAPTURE)
        b.addTarget(rd.surface)
        b.set(CaptureRequest.CONTROL_MODE, CaptureRequest.CONTROL_MODE_OFF)
        b.set(CaptureRequest.CONTROL_AE_MODE, CaptureRequest.CONTROL_AE_MODE_OFF)
        b.set(CaptureRequest.CONTROL_AF_MODE, CaptureRequest.CONTROL_AF_MODE_OFF)
        b.set(CaptureRequest.LENS_FOCUS_DISTANCE, focusDist)
        b.set(CaptureRequest.SENSOR_EXPOSURE_TIME, exposureNs)
        b.set(CaptureRequest.SENSOR_SENSITIVITY, iso)
        b.set(CaptureRequest.SENSOR_FRAME_DURATION, maxOf(exposureNs, 33_333_333L))
        b.set(CaptureRequest.NOISE_REDUCTION_MODE, CaptureRequest.NOISE_REDUCTION_MODE_OFF)
        b.set(CaptureRequest.EDGE_MODE, CaptureRequest.EDGE_MODE_OFF)
        b.set(CaptureRequest.SHADING_MODE, CaptureRequest.SHADING_MODE_OFF)
        b.set(CaptureRequest.STATISTICS_LENS_SHADING_MAP_MODE, CaptureRequest.STATISTICS_LENS_SHADING_MAP_MODE_ON)
        s.capture(b.build(), object : CameraCaptureSession.CaptureCallback() {
            override fun onCaptureCompleted(sess: CameraCaptureSession, req: CaptureRequest, r: TotalCaptureResult) {
                synchronized(lock) { res = r }; latch.countDown()
            }
            override fun onCaptureFailed(sess: CameraCaptureSession, req: CaptureRequest, f: CaptureFailure) {
                latch.countDown(); latch.countDown()
            }
        }, handler)
        val timeout = 10_000L + exposureNs / 1_000_000L * 3
        if (!latch.await(timeout, TimeUnit.MILLISECONDS)) { synchronized(lock) { img?.close() }; return null }
        val got = synchronized(lock) { Pair(img, res) }
        val image = got.first
        val result = got.second
        if (image == null || result == null) { image2close(image); return null }
        try {
            val black = blackLevel(); val white = whiteLevel()
            val peak = peakFrac(image, black, white)
            var dng: ByteArray? = null
            if (wantDng) {
                val out = ByteArrayOutputStream(30 * 1024 * 1024)
                val dc = DngCreator(chars, result)
                dc.setOrientation(1)
                dc.writeImage(out, image)
                dc.close()
                dng = out.toByteArray()
            }
            return Shot(
                result.get(CaptureResult.SENSOR_EXPOSURE_TIME) ?: exposureNs,
                result.get(CaptureResult.SENSOR_SENSITIVITY) ?: iso,
                peak, white, black,
                result.get(CaptureResult.LENS_APERTURE) ?: 0f,
                result.get(CaptureResult.LENS_FOCUS_DISTANCE) ?: focusDist,
                dng
            )
        } finally { image.close() }
    }

    // ---------------------------------------------------------------- video calibration

    private fun cfaMap(): IntArray {   // colour (0 R, 1 G, 2 B) of the 2x2 Bayer cell: index (y and 1) * 2 + (x and 1)
        return when (chars.get(CameraCharacteristics.SENSOR_INFO_COLOR_FILTER_ARRANGEMENT) ?: 0) {
            1 -> intArrayOf(1, 0, 2, 1)
            2 -> intArrayOf(1, 2, 0, 1)
            3 -> intArrayOf(2, 1, 1, 0)
            else -> intArrayOf(0, 1, 1, 2)
        }
    }

    private fun roiStats(img: Image, roi: Roi): DoubleArray {
        val plane = img.planes[0]
        val buf = plane.buffer.order(ByteOrder.nativeOrder()).asShortBuffer()
        val rowShorts = plane.rowStride / 2
        val map = cfaMap()
        val sum = DoubleArray(3); val cnt = IntArray(3); var sat = 0; var n = 0
        val satLevel = whiteLevel() * 0.98
        val x0 = (roi.cx - roi.half).coerceIn(0, img.width - 2); val x1 = (roi.cx + roi.half).coerceIn(x0 + 1, img.width - 1)
        val y0 = (roi.cy - roi.half).coerceIn(0, img.height - 2); val y1 = (roi.cy + roi.half).coerceIn(y0 + 1, img.height - 1)
        for (y in y0..y1) {
            val base = y * rowShorts
            for (x in x0..x1) {
                val v = (buf.get(base + x).toInt() and 0xFFFF)
                val c = map[((y and 1) shl 1) or (x and 1)]
                sum[c] += v.toDouble(); cnt[c]++
                if (v >= satLevel) sat++
                n++
            }
        }
        return doubleArrayOf(sum[0] / maxOf(1, cnt[0]), sum[1] / maxOf(1, cnt[1]), sum[2] / maxOf(1, cnt[2]), sat.toDouble() / maxOf(1, n))
    }

    /** One RAW frame with the given manual exposure; finds the bright test window and returns the region well inside the smallest window. */
    fun locateWindow(exposureNs: Long, iso: Int): Roi? {
        val cam = camera ?: return null
        val s = session ?: return null
        val rd = reader ?: return null
        val lock = Object()
        var img: Image? = null
        val latch = CountDownLatch(1)
        while (true) { val old = rd.acquireLatestImage() ?: break; old.close() }
        rd.setOnImageAvailableListener({ r ->
            val i = r.acquireNextImage()
            if (i != null) synchronized(lock) { if (img == null) { img = i; latch.countDown() } else i.close() }
        }, handler)
        val b = cam.createCaptureRequest(CameraDevice.TEMPLATE_STILL_CAPTURE)
        b.addTarget(rd.surface)
        b.set(CaptureRequest.CONTROL_MODE, CaptureRequest.CONTROL_MODE_OFF)
        b.set(CaptureRequest.CONTROL_AE_MODE, CaptureRequest.CONTROL_AE_MODE_OFF)
        b.set(CaptureRequest.CONTROL_AF_MODE, CaptureRequest.CONTROL_AF_MODE_OFF)
        b.set(CaptureRequest.LENS_FOCUS_DISTANCE, focusDist)
        b.set(CaptureRequest.SENSOR_EXPOSURE_TIME, exposureNs)
        b.set(CaptureRequest.SENSOR_SENSITIVITY, iso)
        b.set(CaptureRequest.SENSOR_FRAME_DURATION, maxOf(exposureNs, 33_333_333L))
        s.capture(b.build(), object : CameraCaptureSession.CaptureCallback() {}, handler)
        if (!latch.await(10_000L, TimeUnit.MILLISECONDS)) return null
        val image = synchronized(lock) { img } ?: return null
        try {
            val plane = image.planes[0]
            val buf = plane.buffer.order(ByteOrder.nativeOrder()).asShortBuffer()
            val rowShorts = plane.rowStride / 2
            val w = image.width; val h = image.height
            val step = 8
            // brightness threshold: half of the 99.9th percentile of a subsample (hot pixels do not matter)
            val hist = IntArray(65536); var n = 0
            var y = 0
            while (y < h) { var x = 0; while (x < w) { hist[buf.get(y * rowShorts + x).toInt() and 0xFFFF]++; n++; x += step }; y += step }
            val target = (n * 0.001).toInt().coerceAtLeast(1)
            var acc = 0; var v = 65535
            while (v > 0) { acc += hist[v]; if (acc >= target) break; v-- }
            val black = blackLevel()
            if (v - black < 50) return null
            val thr = black + (v - black) / 2
            val xs = ArrayList<Int>(); val ys = ArrayList<Int>()
            y = 0
            while (y < h) { var x = 0; while (x < w) { if ((buf.get(y * rowShorts + x).toInt() and 0xFFFF) >= thr) { xs.add(x); ys.add(y) }; x += step }; y += step }
            if (xs.size < 20) return null
            xs.sort(); ys.sort()
            val lo = xs.size / 50; val hi = xs.size - 1 - xs.size / 50
            val bw = xs[hi] - xs[lo]; val bh = ys[hi] - ys[lo]
            val cx = (xs[lo] + xs[hi]) / 2; val cy = (ys[lo] + ys[hi]) / 2
            val half = (minOf(bw, bh) / 8).coerceAtLeast(6)   // the test window is 2 % of the screen, the smallest one 0.5 %: a square of a quarter of its side is well inside both
            return Roi(cx, cy, half)
        } finally { try { image.close() } catch (_: Exception) {} }
    }

    /**
     * Films with locked exposure for durationSec and returns one row per frame (RAW, so the values are linear).
     * onStarted runs on the calling thread right after the frames start to flow.
     */
    @Volatile var lastRecordError: String = ""
    fun record(durationSec: Double, exposureNs: Long, iso: Int, roi: Roi, onStarted: () -> Unit, stop: () -> Boolean, newExposure: () -> Long = { 0L }): List<VideoFrameRec> {
        val cam = camera ?: return emptyList()
        val s = session ?: return emptyList()
        val rd = reader ?: return emptyList()
        val stats = java.util.concurrent.ConcurrentHashMap<Long, DoubleArray>()
        val metas = java.util.concurrent.ConcurrentHashMap<Long, LongArray>()
        val shiftRef = java.util.concurrent.atomic.AtomicLong(Long.MIN_VALUE)
        while (true) { val old = rd.acquireLatestImage() ?: break; old.close() }
        rd.setOnImageAvailableListener({ r ->
            val i = r.acquireNextImage()
            if (i != null) { try { stats[i.timestamp] = roiStats(i, roi) } catch (_: Exception) {} finally { i.close() } }
        }, handler)
        val map = chars.get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP)!!
        val rawSize = android.util.Size(rd.width, rd.height)
        val minDur = try { map.getOutputMinFrameDuration(ImageFormat.RAW_SENSOR, rawSize) } catch (_: Exception) { 33_333_333L }
        val cb = object : CameraCaptureSession.CaptureCallback() {
            override fun onCaptureCompleted(sess: CameraCaptureSession, req: CaptureRequest, r: TotalCaptureResult) {
                val ts = r.get(CaptureResult.SENSOR_TIMESTAMP) ?: return
                metas[ts] = longArrayOf(r.get(CaptureResult.SENSOR_EXPOSURE_TIME) ?: exposureNs, (r.get(CaptureResult.SENSOR_SENSITIVITY) ?: iso).toLong())
                shiftRef.compareAndSet(Long.MIN_VALUE, android.os.SystemClock.elapsedRealtimeNanos() - ts)   // sensor clock -> phone realtime clock (accurate to tens of ms; the sync flashes refine it)
            }
        }
        fun issue(expNs: Long) {
            val b = cam.createCaptureRequest(CameraDevice.TEMPLATE_PREVIEW)
            b.addTarget(rd.surface)
            b.set(CaptureRequest.CONTROL_MODE, CaptureRequest.CONTROL_MODE_OFF)
            b.set(CaptureRequest.CONTROL_AE_MODE, CaptureRequest.CONTROL_AE_MODE_OFF)
            b.set(CaptureRequest.CONTROL_AF_MODE, CaptureRequest.CONTROL_AF_MODE_OFF)
            b.set(CaptureRequest.CONTROL_AWB_MODE, CaptureRequest.CONTROL_AWB_MODE_OFF)
            b.set(CaptureRequest.LENS_FOCUS_DISTANCE, focusDist)
            b.set(CaptureRequest.SENSOR_EXPOSURE_TIME, expNs)
            b.set(CaptureRequest.SENSOR_SENSITIVITY, iso)
            b.set(CaptureRequest.SENSOR_FRAME_DURATION, maxOf(expNs, minDur, 16_666_666L))
            b.set(CaptureRequest.NOISE_REDUCTION_MODE, CaptureRequest.NOISE_REDUCTION_MODE_OFF)
            b.set(CaptureRequest.EDGE_MODE, CaptureRequest.EDGE_MODE_OFF)
            b.set(CaptureRequest.SHADING_MODE, CaptureRequest.SHADING_MODE_OFF)
            s.setRepeatingRequest(b.build(), cb, handler)
        }
        lastRecordError = ""
        issue(exposureNs)
        try { onStarted() } catch (_: Exception) {}
        val end = System.nanoTime() + (durationSec * 1e9).toLong()
        while (System.nanoTime() < end && !stop()) {
            Thread.sleep(50)
            val ne = newExposure()
            if (ne > 0) { try { issue(ne.coerceIn(minExposureNs, maxExposureNs)) } catch (e: Exception) { lastRecordError = "exposure change failed: " + e.message } }
            if (camera == null) { lastRecordError = "the camera was closed by the system"; break }   // the PC asked for another exposure class (the frames carry their real exposure time)
        }
        try { s.stopRepeating() } catch (_: Exception) {}
        Thread.sleep(400)
        rd.setOnImageAvailableListener(null, null)
        startPreview()
        val sh = if (shiftRef.get() == Long.MIN_VALUE) 0L else shiftRef.get()
        val out = ArrayList<VideoFrameRec>()
        for ((ts, st) in stats.entries.sortedBy { it.key }) {
            val m = metas[ts]
            out.add(VideoFrameRec(ts + sh, m?.get(0) ?: exposureNs, (m?.get(1) ?: iso.toLong()).toInt(), st[0], st[1], st[2], st[3]))
        }
        return out
    }

    private fun image2close(i: Image?) { try { i?.close() } catch (_: Exception) {} }

    /** Brightest area of the frame as a fraction of full scale: 99.98th percentile of a 1/16 subsample (ignores hot pixels). */
    private fun peakFrac(img: Image, black: Int, white: Int): Double {
        val plane = img.planes[0]
        val buf = plane.buffer.order(ByteOrder.nativeOrder()).asShortBuffer()
        val rowShorts = plane.rowStride / 2
        val w = img.width; val h = img.height
        val hist = IntArray(65536)
        var n = 0
        var y = 0
        while (y < h) {
            val base = y * rowShorts
            var x = 0
            while (x < w) { hist[buf.get(base + x).toInt() and 0xFFFF]++; n++; x += 4 }
            y += 4
        }
        val target = (n * 0.0002).toInt().coerceAtLeast(1)
        var acc = 0
        var v = 65535
        while (v > 0) { acc += hist[v]; if (acc >= target) break; v-- }
        return ((v - black).toDouble() / (white - black).toDouble()).coerceIn(0.0, 1.5)
    }
}
