package ru.lanwebcam.app

import android.content.Context
import android.graphics.ImageFormat
import android.hardware.camera2.CameraCharacteristics
import android.hardware.camera2.CameraManager
import androidx.camera.core.CameraSelector

/** Sizes and frame rates reported by the physical camera for the selected side. */
data class CameraHardwareProfile(
    val sizes: List<FrameSize> = emptyList(),
    val fpsUpperBounds: List<Int> = emptyList(),
)

object CameraCapabilities {
    fun query(context: Context, lensFacing: Int): CameraHardwareProfile {
        return try {
            val manager = context.getSystemService(Context.CAMERA_SERVICE) as? CameraManager
                ?: return CameraHardwareProfile()

            val wantedFacing = if (lensFacing == CameraSelector.LENS_FACING_FRONT) {
                CameraCharacteristics.LENS_FACING_FRONT
            } else {
                CameraCharacteristics.LENS_FACING_BACK
            }
            val cameraId = manager.cameraIdList.firstOrNull { id ->
                manager.getCameraCharacteristics(id).get(CameraCharacteristics.LENS_FACING) == wantedFacing
            } ?: return CameraHardwareProfile()

            val characteristics = manager.getCameraCharacteristics(cameraId)
            val sizes = characteristics.get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP)
                ?.getOutputSizes(ImageFormat.YUV_420_888)
                ?.map { FrameSize(it.width, it.height) }
                .orEmpty()
            val fpsUpperBounds = characteristics
                .get(CameraCharacteristics.CONTROL_AE_AVAILABLE_TARGET_FPS_RANGES)
                ?.map { it.upper }
                .orEmpty()

            CameraHardwareProfile(sizes = sizes, fpsUpperBounds = fpsUpperBounds)
        } catch (_: Exception) {
            // Redacted or unavailable camera data: the selector then uses safe defaults.
            CameraHardwareProfile()
        }
    }
}
