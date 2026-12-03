package io.github.ablnot.camera

import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.RectF
import android.view.View

/** Flat progress ring: arc = windows done / planned, the number of windows done in the middle. */
class ProgressRing(ctx: Context) : View(ctx) {
    private val d = resources.displayMetrics.density
    private val track = Paint(Paint.ANTI_ALIAS_FLAG).also { it.style = Paint.Style.STROKE; it.color = 0xFF2A3140.toInt(); it.strokeWidth = 8 * d }
    private val arc = Paint(Paint.ANTI_ALIAS_FLAG).also { it.style = Paint.Style.STROKE; it.color = 0xFFFFB547.toInt(); it.strokeWidth = 8 * d; it.strokeCap = Paint.Cap.ROUND }
    private val big = Paint(Paint.ANTI_ALIAS_FLAG).also { it.color = 0xFFEAEFF7.toInt(); it.textAlign = Paint.Align.CENTER; it.textSize = 30 * d; it.isFakeBoldText = true }
    private val small = Paint(Paint.ANTI_ALIAS_FLAG).also { it.color = 0xFF98A2B3.toInt(); it.textAlign = Paint.Align.CENTER; it.textSize = 12 * d }
    private val box = RectF()
    private var done = 0
    private var planned = 1
    private var approx = false

    /** approx = the total can still grow (adaptive run): shows "of about N". */
    fun set(done: Int, planned: Int, approx: Boolean = false) { this.done = done; this.planned = planned.coerceAtLeast(1); this.approx = approx; postInvalidate() }

    override fun onDraw(c: Canvas) {
        val pad = 8 * d
        val s = minOf(width, height).toFloat()
        box.set((width - s) / 2 + pad, (height - s) / 2 + pad, (width + s) / 2 - pad, (height + s) / 2 - pad)
        c.drawOval(box, track)
        c.drawArc(box, -90f, 360f * (done.toFloat() / planned).coerceIn(0f, 1f), false, arc)
        c.drawText(done.toString(), width / 2f, height / 2f + 6 * d, big)
        c.drawText((if (approx) "of about " else "of ") + planned, width / 2f, height / 2f + 24 * d, small)
    }
}
