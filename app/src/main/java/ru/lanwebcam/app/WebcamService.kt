package ru.lanwebcam.app

import android.Manifest
import android.annotation.SuppressLint
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.hardware.camera2.CaptureRequest
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.PowerManager
import android.util.Log
import android.util.Range
import android.util.Size
import android.view.Surface
import androidx.camera.camera2.interop.Camera2Interop
import androidx.camera.core.CameraSelector
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageProxy
import androidx.camera.core.Preview
import androidx.camera.core.resolutionselector.AspectRatioStrategy
import androidx.camera.core.resolutionselector.ResolutionSelector
import androidx.camera.core.resolutionselector.ResolutionStrategy
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat
import androidx.lifecycle.LifecycleService
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors

/**
 * Foreground service that owns the camera and the HTTP server. It keeps
 * streaming when the activity is paused, rotated or removed from recents.
 */
class WebcamService : LifecycleService() {

    private val frameHub = FrameHub()
    private var server: MjpegServer? = null
    private var serverPort: Int? = null
    private var cameraProvider: ProcessCameraProvider? = null
    private var analysis: ImageAnalysis? = null
    private var preview: Preview? = null
    private var boundSelector: CameraSelector? = null
    private var previewWanted = false
    private val frameEncoder = YuvFrameEncoder()
    private var analysisExecutor: ExecutorService? = null
    private var wakeLock: PowerManager.WakeLock? = null

    private val previewVisibilityListener: (Boolean) -> Unit = { visible ->
        applyPreviewVisibility(visible)
    }

    private var isActive = false
    private var bindGeneration = 0
    private var quality = StreamQuality.HD
    private var lensFacing = CameraSelector.LENS_FACING_BACK
    private var rotation = Surface.ROTATION_0
    private var currentUrls: List<String> = emptyList()
    private var lastNotifiedUrl: String? = null
    private var statusTicks = 0

    private val mainHandler = Handler(Looper.getMainLooper())

    private val statusTicker = object : Runnable {
        override fun run() {
            if (!isActive) return
            publishStatus()
            mainHandler.postDelayed(this, STATUS_INTERVAL_MS)
        }
    }

    override fun onCreate() {
        super.onCreate()
        createNotificationChannel()
        quality = AppPreferences.quality(this)
        lensFacing = AppPreferences.facing(this)
        WebcamStateHolder.setIdleSettings(quality, lensFacing)
        PreviewVisibility.addListener(previewVisibilityListener)
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        super.onStartCommand(intent, flags, startId)

        when (intent?.action ?: ACTION_START) {
            ACTION_START -> {
                val requestedRotation = intent?.getIntExtra(EXTRA_ROTATION, -1) ?: -1
                if (requestedRotation in 0..3) rotation = requestedRotation
                if (isActive) {
                    updateNotification(currentUrls.firstOrNull())
                } else {
                    startStreaming()
                }
            }

            ACTION_STOP -> {
                AppPreferences.setWantsStreaming(this, false)
                stopStreamingInternal()
                WebcamStateHolder.update { idleState(it) }
            }

            ACTION_SWITCH_CAMERA -> {
                switchCamera()
                if (!isActive) stopSelf()
            }

            ACTION_SET_QUALITY -> {
                applyQuality(intent?.getStringExtra(EXTRA_QUALITY))
                if (!isActive) stopSelf()
            }

            ACTION_UPDATE_ROTATION -> {
                applyRotation(intent?.getIntExtra(EXTRA_ROTATION, rotation) ?: rotation)
                if (!isActive) stopSelf()
            }
        }
        return START_NOT_STICKY
    }

    override fun onBind(intent: Intent): IBinder? {
        super.onBind(intent)
        return null
    }

    override fun onDestroy() {
        isActive = false
        bindGeneration += 1
        PreviewVisibility.removeListener(previewVisibilityListener)
        mainHandler.removeCallbacksAndMessages(null)
        shutdownServer()
        releaseCamera()
        releaseWakeLock()
        analysisExecutor?.shutdownNow()
        analysisExecutor = null

        if (WebcamStateHolder.state.value.isActive) {
            WebcamStateHolder.update { idleState(it) }
        }
        super.onDestroy()
    }

    private fun startStreaming() {
        if (isActive) return
        if (!hasCameraPermission()) {
            fail(getString(R.string.error_no_camera_permission))
            return
        }

        quality = AppPreferences.quality(this)
        lensFacing = AppPreferences.facing(this)
        isActive = true
        statusTicks = 0
        currentUrls = emptyList()
        lastNotifiedUrl = null
        frameHub.resetForNewSource()

        analysisExecutor?.shutdownNow()
        analysisExecutor = Executors.newSingleThreadExecutor { runnable ->
            Thread(runnable, "lanwebcam-camera").apply { isDaemon = true }
        }

        WebcamStateHolder.update { current ->
            current.copy(
                phase = StreamPhase.STARTING,
                error = null,
                preview = null,
                urls = emptyList(),
                port = null,
                clients = 0,
                fps = 0,
                width = 0,
                height = 0,
                quality = quality,
                lensFacing = lensFacing,
                rotation = rotation,
            )
        }

        if (!promoteToForeground()) return
        acquireWakeLock()

        try {
            val viewerHtml = assets.open("viewer.html").readBytes()
            val embedHtml = assets.open("embed.html").readBytes()
            val newServer = MjpegServer(frameHub, viewerHtml, embedHtml, ::buildStatusJson)
            val port = newServer.start()
            server = newServer
            serverPort = port

            WebcamStateHolder.update { it.copy(port = port) }
            publishStatus(refreshNetwork = true)
            mainHandler.removeCallbacks(statusTicker)
            mainHandler.postDelayed(statusTicker, STATUS_INTERVAL_MS)
            bindCamera()
        } catch (e: Exception) {
            Log.e(TAG, "Cannot start the stream", e)
            fail(getString(R.string.error_start_failed, e.message ?: getString(R.string.error_unknown)))
        }
    }

    private fun promoteToForeground(): Boolean {
        return try {
            ServiceCompat.startForeground(
                this,
                NOTIFICATION_ID,
                buildNotification(null),
                ServiceInfo.FOREGROUND_SERVICE_TYPE_CAMERA,
            )
            true
        } catch (e: Exception) {
            Log.e(TAG, "startForeground failed", e)
            fail(getString(R.string.error_foreground_failed, e.message ?: getString(R.string.error_unknown)))
            false
        }
    }

    // CameraX 1.4 has no direct frame-rate API for ImageAnalysis, so this one method
    // uses the optional Camera2 interop extension. The opt-in is limited to this scope.
    @SuppressLint("UnsafeOptInUsageError")
    private fun bindCamera() {
        val generation = ++bindGeneration
        val facing = lensFacing
        val preset = quality
        val targetRotation = rotation
        val future = ProcessCameraProvider.getInstance(this)

        future.addListener({
            if (!isActive || generation != bindGeneration) return@addListener
            try {
                val provider = future.get()
                cameraProvider = provider

                val selector = CameraSelector.Builder().requireLensFacing(facing).build()
                if (!provider.hasCamera(selector)) {
                    throw IllegalStateException(getString(R.string.error_camera_unavailable))
                }

                val targets = if (preset == StreamQuality.MAX) {
                    val hardware = CameraCapabilities.query(this, facing)
                    CaptureTargetSelector.buildCandidates(
                        hardware.sizes,
                        hardware.fpsUpperBounds,
                    )
                } else {
                    listOf(CaptureTarget(preset.width, preset.height, targetFps = null))
                }

                provider.unbindAll()
                analysis = null
                preview = null
                boundSelector = null
                frameHub.resetForNewSource()

                var boundPreview: Preview? = null
                var lastError: Exception? = null
                var bound = false

                for (target in targets) {
                    if (!isActive || generation != bindGeneration) return@addListener

                    val newPreview = if (previewWanted) {
                        Preview.Builder()
                            .setTargetRotation(targetRotation)
                            .build()
                    } else {
                        null
                    }
                    val aspectRatioStrategy = if (target.isWide) {
                        AspectRatioStrategy.RATIO_16_9_FALLBACK_AUTO_STRATEGY
                    } else {
                        AspectRatioStrategy.RATIO_4_3_FALLBACK_AUTO_STRATEGY
                    }
                    val fallbackRule = if (preset == StreamQuality.MAX) {
                        ResolutionStrategy.FALLBACK_RULE_CLOSEST_LOWER_THEN_HIGHER
                    } else {
                        ResolutionStrategy.FALLBACK_RULE_CLOSEST_HIGHER_THEN_LOWER
                    }
                    val resolutionSelector = ResolutionSelector.Builder()
                        .setAspectRatioStrategy(aspectRatioStrategy)
                        .setResolutionStrategy(
                            ResolutionStrategy(
                                Size(target.width, target.height),
                                fallbackRule,
                            ),
                        )
                        .build()

                    val analysisBuilder = ImageAnalysis.Builder()
                        .setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST)
                        .setOutputImageFormat(ImageAnalysis.OUTPUT_IMAGE_FORMAT_YUV_420_888)
                        .setTargetRotation(targetRotation)
                        .setResolutionSelector(resolutionSelector)

                    val fps = target.targetFps
                    if (preset == StreamQuality.MAX && fps != null) {
                        // CameraX 1.4 has no direct frame-rate setter for ImageAnalysis,
                        // so the supported Camera2 capture key is applied to the request.
                        Camera2Interop.Extender(analysisBuilder).setCaptureRequestOption(
                            CaptureRequest.CONTROL_AE_TARGET_FPS_RANGE,
                            Range(fps, fps),
                        )
                    }

                    val newAnalysis = analysisBuilder.build()
                    newAnalysis.setAnalyzer(analysisExecutor!!) { image ->
                        analyzeFrame(image, preset)
                    }

                    try {
                        if (newPreview != null) {
                            provider.bindToLifecycle(this, selector, newPreview, newAnalysis)
                        } else {
                            provider.bindToLifecycle(this, selector, newAnalysis)
                        }
                        analysis = newAnalysis
                        preview = newPreview
                        boundSelector = selector
                        boundPreview = newPreview
                        bound = true
                        break
                    } catch (e: Exception) {
                        lastError = e
                        Log.w(
                            TAG,
                            "Cannot bind ${target.width}x${target.height}@${target.targetFps}, trying next target",
                            e,
                        )
                        try {
                            provider.unbindAll()
                        } catch (_: Exception) {
                        }
                    }
                }

                if (!bound) {
                    throw lastError
                        ?: IllegalStateException(getString(R.string.error_camera_unavailable))
                }

                WebcamStateHolder.update { current ->
                    current.copy(
                        phase = StreamPhase.STREAMING,
                        error = null,
                        preview = boundPreview,
                        lensFacing = facing,
                        quality = preset,
                        rotation = targetRotation,
                        width = 0,
                        height = 0,
                        fps = 0,
                    )
                }
            } catch (e: Exception) {
                Log.e(TAG, "Cannot bind the camera", e)
                if (isActive && generation == bindGeneration) {
                    fail(getString(R.string.error_camera_failed, e.message ?: getString(R.string.error_unknown)))
                }
            }
        }, ContextCompat.getMainExecutor(this))
    }

    private fun analyzeFrame(image: ImageProxy, preset: StreamQuality) {
        try {
            val jpeg = frameEncoder.encode(image, preset.jpegQuality)
            if (jpeg != null) {
                frameHub.publish(jpeg.data, jpeg.width, jpeg.height)
            } else {
                Log.w(TAG, "Cannot encode a frame")
            }
        } catch (e: Exception) {
            Log.w(TAG, "Cannot encode a frame", e)
        } catch (e: OutOfMemoryError) {
            Log.w(TAG, "Not enough memory for a frame", e)
        } finally {
            image.close()
        }
    }

    private fun applyPreviewVisibility(visible: Boolean) {
        if (previewWanted == visible) return
        previewWanted = visible
        if (!isActive) return
        if (WebcamStateHolder.state.value.phase != StreamPhase.STREAMING) return
        val provider = cameraProvider ?: return
        val selector = boundSelector ?: return

        if (visible) {
            if (preview != null) return
            try {
                val newPreview = Preview.Builder()
                    .setTargetRotation(rotation)
                    .build()
                provider.bindToLifecycle(this, selector, newPreview)
                preview = newPreview
                WebcamStateHolder.update { it.copy(preview = newPreview) }
            } catch (e: Exception) {
                Log.w(TAG, "Cannot bind the preview", e)
                WebcamStateHolder.update { it.copy(preview = null) }
            }
        } else {
            val oldPreview = preview
            preview = null
            WebcamStateHolder.update { it.copy(preview = null) }
            if (oldPreview != null) {
                try {
                    provider.unbind(oldPreview)
                } catch (e: Exception) {
                    Log.w(TAG, "Cannot unbind the preview", e)
                }
            }
        }
    }

    private fun switchCamera() {
        val next = if (lensFacing == CameraSelector.LENS_FACING_FRONT) {
            CameraSelector.LENS_FACING_BACK
        } else {
            CameraSelector.LENS_FACING_FRONT
        }
        lensFacing = next
        AppPreferences.setFacing(this, next)

        if (!isActive) {
            WebcamStateHolder.update { it.copy(lensFacing = next) }
            return
        }
        WebcamStateHolder.update { it.copy(lensFacing = next, width = 0, height = 0, fps = 0) }
        bindCamera()
    }

    private fun applyQuality(name: String?) {
        val next = StreamQuality.fromName(name)
        quality = next
        AppPreferences.setQuality(this, next)

        if (!isActive) {
            WebcamStateHolder.update { it.copy(quality = next) }
            return
        }
        WebcamStateHolder.update { it.copy(quality = next, width = 0, height = 0, fps = 0) }
        bindCamera()
    }

    private fun applyRotation(newRotation: Int) {
        if (newRotation !in 0..3 || newRotation == rotation) return
        rotation = newRotation
        if (isActive) {
            analysis?.targetRotation = newRotation
            preview?.targetRotation = newRotation
            WebcamStateHolder.update { it.copy(rotation = newRotation) }
        }
    }

    private fun publishStatus(refreshNetwork: Boolean = false) {
        statusTicks += 1
        val port = serverPort
        if (port != null && (refreshNetwork || statusTicks % 4 == 0 || currentUrls.isEmpty())) {
            currentUrls = try {
                LanAddress.urls(port)
            } catch (_: Exception) {
                emptyList()
            }
        }

        val frame = frameHub.latestFrame()
        val fps = frameHub.fps()
        val clients = server?.clientCount() ?: 0
        WebcamStateHolder.update { current ->
            current.copy(
                urls = currentUrls,
                clients = clients,
                fps = fps,
                width = frame?.width ?: 0,
                height = frame?.height ?: 0,
            )
        }

        val primaryUrl = currentUrls.firstOrNull()
        if (primaryUrl != lastNotifiedUrl) {
            lastNotifiedUrl = primaryUrl
            updateNotification(primaryUrl)
        }
    }

    private fun buildStatusJson(): String {
        val frame = frameHub.latestFrame()
        return buildString {
            append('{')
            append("\"state\":\"").append(if (isActive) "streaming" else "idle").append("\",")
            append("\"width\":").append(frame?.width ?: 0).append(',')
            append("\"height\":").append(frame?.height ?: 0).append(',')
            append("\"fps\":").append(frameHub.fps()).append(',')
            append("\"clients\":").append(server?.clientCount() ?: 0).append(',')
            append("\"frames\":").append(frameHub.totalFrames()).append(',')
            append("\"camera\":\"")
                .append(if (lensFacing == CameraSelector.LENS_FACING_FRONT) "front" else "back")
                .append("\",")
            append("\"quality\":\"").append(quality.name.lowercase()).append("\",")
            append("\"port\":").append(serverPort ?: 0)
            append('}')
        }
    }

    private fun createNotificationChannel() {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return
        val channel = NotificationChannel(
            CHANNEL_ID,
            getString(R.string.notification_channel_name),
            NotificationManager.IMPORTANCE_LOW,
        ).apply {
            description = getString(R.string.notification_channel_description)
            setShowBadge(false)
            lockscreenVisibility = Notification.VISIBILITY_PRIVATE
        }
        getSystemService(NotificationManager::class.java)?.createNotificationChannel(channel)
    }

    private fun buildNotification(url: String?): Notification {
        val openIntent = Intent(this, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP
        }
        val openPendingIntent = PendingIntent.getActivity(
            this,
            1,
            openIntent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        val stopIntent = Intent(this, WebcamService::class.java).setAction(ACTION_STOP)
        val stopPendingIntent = PendingIntent.getService(
            this,
            2,
            stopIntent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )

        return NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_stat_videocam)
            .setContentTitle(getString(R.string.notification_title))
            .setContentText(
                if (url != null) {
                    getString(R.string.notification_text_url, url)
                } else {
                    getString(R.string.notification_text_waiting)
                },
            )
            .setContentIntent(openPendingIntent)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setSilent(true)
            .setCategory(NotificationCompat.CATEGORY_SERVICE)
            .setVisibility(NotificationCompat.VISIBILITY_PRIVATE)
            .setPriority(NotificationCompat.PRIORITY_LOW)
            .addAction(R.drawable.ic_stat_stop, getString(R.string.stop_stream), stopPendingIntent)
            .build()
    }

    private fun updateNotification(url: String?) {
        try {
            getSystemService(NotificationManager::class.java)?.notify(NOTIFICATION_ID, buildNotification(url))
        } catch (e: Exception) {
            Log.w(TAG, "Cannot update the notification", e)
        }
    }

    private fun fail(message: String) {
        Log.e(TAG, message)
        stopStreamingInternal()
        AppPreferences.setWantsStreaming(this, false)
        WebcamStateHolder.update { current ->
            idleState(current).copy(phase = StreamPhase.ERROR, error = message)
        }
    }

    private fun stopStreamingInternal() {
        isActive = false
        bindGeneration += 1
        mainHandler.removeCallbacks(statusTicker)
        shutdownServer()
        releaseCamera()
        releaseWakeLock()
        frameHub.resetForNewSource()
        currentUrls = emptyList()
        lastNotifiedUrl = null
        ServiceCompat.stopForeground(this, ServiceCompat.STOP_FOREGROUND_REMOVE)
        stopSelf()
    }

    private fun shutdownServer() {
        try {
            server?.stop()
        } catch (e: Exception) {
            Log.w(TAG, "Cannot stop the server", e)
        }
        server = null
        serverPort = null
    }

    private fun releaseCamera() {
        try {
            cameraProvider?.unbindAll()
        } catch (e: Exception) {
            Log.w(TAG, "Cannot unbind the camera", e)
        }
        cameraProvider = null
        analysis = null
        preview = null
        boundSelector = null
    }

    private fun acquireWakeLock() {
        if (wakeLock?.isHeld == true) return
        try {
            val powerManager = getSystemService(Context.POWER_SERVICE) as PowerManager
            wakeLock = powerManager.newWakeLock(
                PowerManager.PARTIAL_WAKE_LOCK,
                "$packageName:lanwebcam-stream",
            ).apply {
                setReferenceCounted(false)
                acquire()
            }
        } catch (e: Exception) {
            Log.w(TAG, "Cannot acquire the wake lock", e)
        }
    }

    private fun releaseWakeLock() {
        try {
            if (wakeLock?.isHeld == true) wakeLock?.release()
        } catch (e: Exception) {
            Log.w(TAG, "Cannot release the wake lock", e)
        }
        wakeLock = null
    }

    private fun hasCameraPermission(): Boolean =
        ContextCompat.checkSelfPermission(this, Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED

    private fun idleState(current: WebcamState): WebcamState = current.copy(
        phase = StreamPhase.IDLE,
        error = null,
        preview = null,
        urls = emptyList(),
        port = null,
        clients = 0,
        fps = 0,
        width = 0,
        height = 0,
    )

    companion object {
        private const val TAG = "WebcamService"
        private const val CHANNEL_ID = "lanwebcam_stream"
        private const val NOTIFICATION_ID = 4101
        private const val STATUS_INTERVAL_MS = 500L

        const val ACTION_START = "ru.lanwebcam.app.action.START"
        const val ACTION_STOP = "ru.lanwebcam.app.action.STOP"
        const val ACTION_SWITCH_CAMERA = "ru.lanwebcam.app.action.SWITCH_CAMERA"
        const val ACTION_SET_QUALITY = "ru.lanwebcam.app.action.SET_QUALITY"
        const val ACTION_UPDATE_ROTATION = "ru.lanwebcam.app.action.UPDATE_ROTATION"
        const val EXTRA_QUALITY = "quality"
        const val EXTRA_ROTATION = "rotation"

        fun startIntent(context: Context, rotation: Int): Intent =
            Intent(context, WebcamService::class.java)
                .setAction(ACTION_START)
                .putExtra(EXTRA_ROTATION, rotation)

        fun stop(context: Context) {
            context.startService(
                Intent(context, WebcamService::class.java).setAction(ACTION_STOP),
            )
        }

        fun switchCamera(context: Context) {
            context.startService(
                Intent(context, WebcamService::class.java).setAction(ACTION_SWITCH_CAMERA),
            )
        }

        fun setQuality(context: Context, quality: StreamQuality) {
            context.startService(
                Intent(context, WebcamService::class.java)
                    .setAction(ACTION_SET_QUALITY)
                    .putExtra(EXTRA_QUALITY, quality.name),
            )
        }

        fun updateRotation(context: Context, rotation: Int) {
            context.startService(
                Intent(context, WebcamService::class.java)
                    .setAction(ACTION_UPDATE_ROTATION)
                    .putExtra(EXTRA_ROTATION, rotation),
            )
        }
    }
}
