package ru.lanwebcam.app

import android.content.Context
import androidx.camera.core.CameraSelector

/** Stores the settings that must survive an activity or service restart. */
object AppPreferences {
    private const val FILE = "lan_webcam_prefs"
    private const val KEY_QUALITY = "quality"
    private const val KEY_FACING = "facing"
    private const val KEY_WANTS_STREAMING = "wants_streaming"

    fun quality(context: Context): StreamQuality =
        StreamQuality.fromName(prefs(context).getString(KEY_QUALITY, null))

    fun setQuality(context: Context, quality: StreamQuality) {
        prefs(context).edit().putString(KEY_QUALITY, quality.name).apply()
    }

    fun facing(context: Context): Int {
        val saved = prefs(context).getInt(KEY_FACING, CameraSelector.LENS_FACING_BACK)
        return if (saved == CameraSelector.LENS_FACING_FRONT) {
            CameraSelector.LENS_FACING_FRONT
        } else {
            CameraSelector.LENS_FACING_BACK
        }
    }

    fun setFacing(context: Context, facing: Int) {
        prefs(context).edit().putInt(KEY_FACING, facing).apply()
    }

    /** False after the user stops the stream manually, so it does not restart by itself. */
    fun wantsStreaming(context: Context): Boolean =
        prefs(context).getBoolean(KEY_WANTS_STREAMING, true)

    fun setWantsStreaming(context: Context, wants: Boolean) {
        prefs(context).edit().putBoolean(KEY_WANTS_STREAMING, wants).apply()
    }

    private fun prefs(context: Context) =
        context.applicationContext.getSharedPreferences(FILE, Context.MODE_PRIVATE)
}
