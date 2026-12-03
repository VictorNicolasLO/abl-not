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
        reader = ImageReader.newInstance(rawSize.width, rawSize.height, ImageFormat.RAW_SENSOR, 3)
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
